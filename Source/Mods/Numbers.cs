using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Numbers by Mehni</summary>
    /// <see href="https://github.com/Mehni/kNumbers"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1414302321"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3513829896"/>
    [MpCompatFor("Mehni.Numbers")]
    [MpCompatFor("DawnsGlow.Numbers")]
    internal class Numbers
    {
        private static ISyncField syncIdeoForConversion;
        private static MethodInfo getHumanLikeStatDefsMethod;
        private static MethodInfo populateListsMethod;
        private static bool tablePatched = false;

        public Numbers(ModContentPack mod)
        {
            // Self-tend checkbox
            MP.RegisterSyncMethod(AccessTools.TypeByName("Numbers.PawnColumnWorker_SelfTend"), "SetValue");
            // Drop all items from the inventory
            MP.RegisterSyncMethod(AccessTools.TypeByName("Numbers.PawnColumnWorker_InventoryDropAll"), "ClickedIcon");
            // Right-click menu of an item, "Drop" option. The other options of the equipment
            // column (remove apparel, drop equipment) give an ordered job, which is synced.
            MpCompat.RegisterLambdaDelegate("Numbers.PawnColumnWorker_Inventory", "DrawThing", 1);
            MpCompat.RegisterLambdaDelegate("Numbers.PawnColumnWorker_Equipment", "DropThing", 2);

            // Prisoner interaction column. SetExclusiveInteraction is synced, but if the mode is
            // "convert", the column also sets the ideo for conversion directly.
            var type = AccessTools.TypeByName("Multiplayer.Client.SyncFields");
            syncIdeoForConversion = (ISyncField)AccessTools.Field(type, "SyncIdeoForConversion").GetValue(null);
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod("Numbers.PawnColumnWorker_PrisonerInteraction:DrawInteractionRadioButton"),
                prefix: new HarmonyMethod(typeof(Numbers), nameof(PreDrawInteractionRadioButton)),
                postfix: new HarmonyMethod(typeof(Numbers), nameof(StopWatch)));

            // The constructor of the table window generates an ancient soldier and a thrumbo to
            // get the lists of stats and needs. It runs in interface code on one player only. The
            // generated pawns get relations with existing pawns and become world pawns.
            // The static constructor of the window reads Find.World, and patching a method of
            // the window can run it. So patch it when the first game is initialized. Get the
            // methods now, so a missing method gives an error at startup.
            type = AccessTools.TypeByName("Numbers.MainTabWindow_Numbers");
            getHumanLikeStatDefsMethod = AccessTools.DeclaredMethod(type, "GetHumanLikeStatDefs")
                ?? throw new MissingMethodException("Numbers.MainTabWindow_Numbers", "GetHumanLikeStatDefs");
            populateListsMethod = AccessTools.DeclaredMethod(type, "PopulateLists")
                ?? throw new MissingMethodException("Numbers.MainTabWindow_Numbers", "PopulateLists");
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                postfix: new HarmonyMethod(typeof(Numbers), nameof(PatchTableWindow)));
        }

        private static void PreDrawInteractionRadioButton(Pawn pawn)
        {
            if (!MP.IsInMultiplayer)
                return;

            MP.WatchBegin();
            syncIdeoForConversion.Watch(pawn);
        }

        private static void StopWatch()
        {
            if (MP.IsInMultiplayer)
                MP.WatchEnd();
        }

        private static void PatchTableWindow()
        {
            if (tablePatched)
                return;
            tablePatched = true;

            // This runs while a game loads, so do not let an error stop the load
            try
            {
                MpCompat.harmony.Patch(getHumanLikeStatDefsMethod,
                    prefix: new HarmonyMethod(typeof(Numbers), nameof(PreGetHumanLikeStatDefs)));
                MpCompat.harmony.Patch(populateListsMethod,
                    prefix: new HarmonyMethod(typeof(Numbers), nameof(PrePopulateLists)));
            }
            catch (Exception e)
            {
                Log.Error($"MPCompat :: Encountered an error patching the table window of Numbers - opening it may cause desyncs!\n{e}");
            }
        }

        // In multiplayer, build the lists from pawns and corpses that exist, or from the defs.

        private static bool PreGetHumanLikeStatDefs(ref List<StatDef> __result)
        {
            if (!MP.IsInMultiplayer)
                return true;

            var pawn = PawnsFinder.AllMaps_FreeColonistsSpawned.FirstOrDefault();
            // Numbers adds these stats always, as they can be missing from a pawn
            var flakyStats = new[] { "EatingSpeed", "ForagedNutritionPerDay", "VacuumResistance", "ToxicEnvironmentResistance" }
                .Select(DefDatabase<StatDef>.GetNamedSilentFail)
                .Where(stat => stat != null);

            __result = StatsOf(pawn, ThingDefOf.Human)
                .Concat(SpecialStatsOf(pawn, ThingDefOf.Human))
                .Concat(flakyStats)
                .Distinct()
                .OrderBy(stat => stat.LabelCap.Resolve())
                .ToList();
            return false;
        }

        private static bool PrePopulateLists(ref (List<NeedDef>, List<StatDef>, List<StatDef>) __result)
        {
            if (!MP.IsInMultiplayer)
                return true;

            var race = PawnKindDefOf.Thrumbo.race;
            var animal = Find.Maps.SelectMany(map => map.mapPawns.AllPawnsSpawned)
                .FirstOrDefault(p => p.RaceProps.Animal && p.needs != null);
            var corpse = Find.Maps.SelectMany(map => map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                .FirstOrDefault(c => c is Corpse { InnerPawn: not null } k && k.InnerPawn.RaceProps.Animal);

            var needs = animal != null
                ? animal.needs.AllNeeds.Where(need => need.def.showOnNeedList).Select(need => need.def).ToList()
                : new List<NeedDef> { NeedDefOf.Food, NeedDefOf.Rest };
            var animalStats = StatsOf(animal, race)
                .Distinct()
                .OrderBy(stat => stat.LabelCap.Resolve())
                .ToList();
            var corpseStats = StatsOf(corpse, race.race.corpseDef)
                .Concat(SpecialStatsOf(animal, animal?.def ?? race))
                .Distinct()
                .OrderBy(stat => stat.LabelCap.Resolve())
                .ToList();

            __result = (needs, animalStats, corpseStats);
            return false;
        }

        private static IEnumerable<StatDef> StatsOf(Thing thing, ThingDef def)
        {
            var entries = thing != null
                ? StatsReportUtility.StatsToDraw(thing)
                : StatsReportUtility.StatsToDraw(def, null);
            return entries.Where(entry => entry.stat is { Worker: not null } && entry.ShouldDisplay()).Select(entry => entry.stat);
        }

        private static IEnumerable<StatDef> SpecialStatsOf(Thing thing, ThingDef def)
        {
            var request = thing != null ? StatRequest.For(thing) : StatRequest.For(def, null);
            return def.SpecialDisplayStats(request)
                .Where(entry => entry.stat is { Worker: not null } && entry.ShouldDisplay())
                .Select(entry => entry.stat);
        }
    }
}
