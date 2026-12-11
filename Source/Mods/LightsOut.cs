using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>LightsOut by juanlopez2008</summary>
    /// <see href="https://github.com/NathanIkola/LightsOut"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2584269293"/>
    [MpCompatFor("juanlopez2008.LightsOut")]
    internal class LightsOut
    {
        public LightsOut(ModContentPack mod)
        {
            // Gizmos
            {
                MP.RegisterSyncMethod(AccessTools.PropertySetter("LightsOut.ThingComps.KeepOnComp:KeepOn"));
            }

            // Patched sync methods
            {
                PatchingUtilities.PatchCancelInInterface(
                    // From the patches we care for, PatchTableOff affects gene extractor and subcore scanner
                    "LightsOut.Common.TablesHelper:PatchTableOff",
                    // PatchTableOn doesn't look like it needs a patch, as it's not used on any sync methods
                    "LightsOut.Patches.ModCompatibility.Biotech.PatchGeneAssembly:OnStart",
                    "LightsOut.Patches.ModCompatibility.Biotech.PatchWasteAtomiser:UpdateWorking",
                    // Disables loudspeakers near a ritual. Count is also called by interface code (ritual descriptions).
                    "LightsOut.Patches.ModCompatibility.Ideology.PatchCount:Prefix");
            }

            // Static state
            {
                // LightsOut keeps the state of buildings, lights and sleeping pawns in static collections
                // that are not saved. They survive a reload in the same process, and every player reloads
                // at each join point. The old entries then act on the new map on some players only, while
                // a player that starts the game in a new process has empty collections.
                // Clear them before a game loads, so that the state comes from the loaded game only.
                // Check all members here, so a missing member gives an error at startup.
                dictionaryGetters = new[]
                {
                    "LightsOut.Common.Resources:BuildingStatus",
                    "LightsOut.Common.Resources:CompRechargeables",
                    "LightsOut.Common.Lights:KeepOnComps",
                    "LightsOut.Common.Glowers:CachedGlowers",
                    "LightsOut.Patches.ModCompatibility.PatchDisablePowerDraw:MemoizedIsPrinter",
                    "LightsOut.Patches.ModCompatibility.QuestionableEthics.PatchDisablePowerDraw:MemoizedIsVat",
                }.Select(GetterOf<IDictionary>).ToArray();
                pendingShutoffGetter = GetterOf<Queue<Pair<ThingWithComps, int>>>("LightsOut.Common.Resources:PendingShutoff");
                const string sleepersName = "LightsOut.Patches.Lights.FixBuildingsOnPawnSpawn:Sleepers";
                sleepersField = AccessTools.DeclaredField(sleepersName);
                if (sleepersField is not { IsStatic: true } || !typeof(IDictionary).IsAssignableFrom(sleepersField.FieldType))
                    throw new MissingFieldException($"Could not find static dictionary field {sleepersName}");
                // Counts ticks to enable loudspeakers during a ritual
                loudspeakerTickField = AccessTools.StaticFieldRefAccess<int>(
                    AccessTools.DeclaredField("LightsOut.Patches.ModCompatibility.Ideology.PatchTick:_tick"));

                var prefix = new HarmonyMethod(typeof(LightsOut), nameof(ClearStaticState));
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.LoadGame)), prefix: prefix);
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.InitNewGame)), prefix: prefix);
            }
        }

        private static MethodInfo[] dictionaryGetters;
        private static MethodInfo pendingShutoffGetter;
        private static FieldInfo sleepersField;
        private static AccessTools.FieldRef<int> loudspeakerTickField;

        private static MethodInfo GetterOf<T>(string name)
        {
            var getter = AccessTools.DeclaredPropertyGetter(name);
            if (getter is not { IsStatic: true } || !typeof(T).IsAssignableFrom(getter.ReturnType))
                throw new MissingMethodException($"Could not find static property {name} of type {typeof(T)}");
            return getter;
        }

        private static void ClearStaticState()
        {
            // Get the collections here and not in the constructor of this module,
            // so the static constructors of LightsOut do not run at startup
            try
            {
                foreach (var getter in dictionaryGetters)
                    ((IDictionary)getter.Invoke(null, null))?.Clear();
                ((Queue<Pair<ThingWithComps, int>>)pendingShutoffGetter.Invoke(null, null))?.Clear();
                ((IDictionary)sleepersField.GetValue(null))?.Clear();
                loudspeakerTickField() = 0;
            }
            catch (Exception e)
            {
                Log.Error($"MPCompat :: Encountered an error clearing the static state of LightsOut - this may cause desyncs!\n{e}");
            }
        }
    }
}
