using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Hospitality by Orion</summary>
    /// <see href="https://github.com/OrionFive/Hospitality"/>
    /// <see href="https://steamcommunity.com/workshop/filedetails/?id=753498552"/>
    [MpCompatFor("Orion.Hospitality")]
    public class Hospitality
    {
        // CompUtility
        private static AccessTools.FieldRef<IDictionary> guestCompsField;
        // RelationUtility
        private static AccessTools.FieldRef<IDictionary> relationCacheField;
        // GenericUtility
        private static AccessTools.FieldRef<IDictionary> travelDaysCacheField;
        // GuestUtility
        private static AccessTools.FieldRef<IDictionary> relatedCacheField;
        private static AccessTools.FieldRef<int> relatedCacheNextClearTickField;

        // CompUtility
        private static FastInvokeHandler compGuestMethod;
        // Multiplayer
        private static AccessTools.FieldRef<ISyncField[]> syncFields;

        // RelationsCache
        private static AccessTools.FieldRef<object, IDictionary> relationsCacheSetsField;
        private static ConstructorInfo relationsCacheSetCtor;
        private static FastInvokeHandler relationsCacheSetUpdateMethod;
        // RelationUtility
        private static ConstructorInfo relationInfoCtor;
        private static FastInvokeHandler relationInfoUpdateMethod;
        // MapComponentCache
        private static AccessTools.FieldRef<Array> mapComponentCacheField;
        private static HashSet<NeedDef> guestNeeds;
        private static bool loadingMap;

        public Hospitality(ModContentPack mod)
        {
            // TODO: Check Hospitality.Patches.MinifiedThing_Patch.DrawAt:Prefix, specifically the HospitalityModBase.RegisterTickAction call

            LongEventHandler.ExecuteWhenFinished(LatePatch);

            // Alerts
            {
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod("Hospitality.Alert_Guest:GetReport"),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(NoAlertInMp)));
            }

            // Gizmos
            {
                MP.RegisterSyncMethod(AccessTools.DeclaredMethod("Hospitality.CompVendingMachine:SetEmptyThreshold"));
            }

            // A separate late patch, so an exception in LatePatch does not stop it
            LongEventHandler.ExecuteWhenFinished(LatePatchGuestState);
        }

        private static void LatePatchGuestState()
        {
            // Relation caches
            {
                // The guest tab and the Hospitality tab columns read the relation caches. A read can refresh a cache
                // and set its refresh tick, but only for the player who looks at it. The simulation reads the same
                // caches for recruitment, friendship and guest join checks, so the players can get different values.
                // In the interface, return the stored values. For a pawn without an entry, calculate a temporary
                // entry and do not store it. Only GetSetFor and the load code call the TryUpdate methods,
                // so a prefix on GetSetFor is enough.
                var type = AccessTools.TypeByName("Hospitality.Utilities.RelationsCache");
                relationsCacheSetsField = AccessTools.FieldRefAccess<IDictionary>(type, "allCacheSets");
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, "GetSetFor", [typeof(Pawn)]),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreGetSetFor)));

                type = AccessTools.Inner(type, "RelationsCacheSet");
                relationsCacheSetCtor = AccessTools.DeclaredConstructor(type, [typeof(Pawn)]);
                relationsCacheSetUpdateMethod = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(type, "TryUpdate", Type.EmptyTypes));

                type = AccessTools.TypeByName("Hospitality.Utilities.RelationUtility");
                relationCacheField ??= AccessTools.StaticFieldRefAccess<IDictionary>(AccessTools.DeclaredField(type, "relationCache"));
                relationInfoCtor = AccessTools.DeclaredConstructor(AccessTools.Inner(type, "RelationInfo"), Type.EmptyTypes);
                relationInfoUpdateMethod = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(type, "UpdateInfo"));
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, "GetRelationInfo", [typeof(Pawn)]),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreGetRelationInfo)));

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod("Hospitality.Utilities.GuestUtility:IsRelated", [typeof(Pawn), typeof(Pawn)]),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreIsRelated)));
            }

            // Guest needs during map load
            {
                // Hospitality gives guests the joy, comfort, beauty and room size needs. To find a guest, it uses
                // a static array of map components. It fills the array after the map spawns its things.
                // A player who joins starts with an empty array, so the guests lose their saved needs when they spawn.
                // Hospitality adds the needs again after the load, at a new level.
                // The host reloads the game at a join point. Its array still holds the old components, with the same
                // pawn IDs, so the guests keep their needs. The players then have different joy levels for the guests.
                // Clear the array before each load, and keep the saved needs of non-player pawns while a map loads.
                // Hospitality checks the needs of all guests again in Game.FinalizeInit.
                mapComponentCacheField = AccessTools.StaticFieldRefAccess<Array>(
                    AccessTools.DeclaredField("Hospitality.Utilities.MapComponentCache:cachedComponents"));
                guestNeeds = new HashSet<NeedDef>(new[] { "Joy", "Comfort", "Beauty", "RoomSize" }
                    .Select(name => DefDatabase<NeedDef>.GetNamedSilentFail(name))
                    .Where(def => def != null));

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.LoadGame)),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreLoadGame)));
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Map), nameof(Map.FinalizeLoading)),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreMapFinalizeLoading)),
                    finalizer: new HarmonyMethod(typeof(Hospitality), nameof(PostMapFinalizeLoading)));
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Pawn_NeedsTracker), "ShouldHaveNeed"),
                    postfix: new HarmonyMethod(typeof(Hospitality), nameof(KeepSavedGuestNeed)));
            }
        }

        private static void LatePatch()
        {
            // Cache
            {
                var type = AccessTools.TypeByName("Hospitality.Utilities.CompUtility");
                guestCompsField = AccessTools.StaticFieldRefAccess<IDictionary>(AccessTools.DeclaredField(type, "guestComps"));

                type = AccessTools.TypeByName("Hospitality.Utilities.RelationUtility");
                relationCacheField = AccessTools.StaticFieldRefAccess<IDictionary>(AccessTools.DeclaredField(type, "relationCache"));

                type = AccessTools.TypeByName("Hospitality.Utilities.GenericUtility");
                travelDaysCacheField = AccessTools.StaticFieldRefAccess<IDictionary>(AccessTools.DeclaredField(type, "travelDaysCache"));

                type = AccessTools.TypeByName("Hospitality.Utilities.GuestUtility");
                relatedCacheField = AccessTools.StaticFieldRefAccess<IDictionary>(AccessTools.DeclaredField(type, "relatedCache"));
                relatedCacheNextClearTickField = AccessTools.StaticFieldRefAccess<int>(AccessTools.DeclaredField(type, "relatedCacheNextClearTick"));

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                    postfix: new HarmonyMethod(typeof(Hospitality), nameof(ClearCache)));
            }

            // Sync fields
            {
                // Hospitality starts watching the fields way too late (inside of PawnColumnWorker_Relationship.DoCell),
                // causing it to fail syncing in some situations. For example, shift-clicking on the header of make friends/entertain guests checkboxes.
                syncFields = AccessTools.StaticFieldRefAccess<ISyncField[]>(AccessTools.DeclaredField("Hospitality.Multiplayer:guestFields"));

                // Basically an extension method to pawn.GetComp<CompGuest>, but with extra caching and null.
                compGuestMethod = MethodInvoker.GetHandler(AccessTools.DeclaredMethod("Hospitality.Utilities.CompUtility:CompGuest"));

                // Hospitality starts watching in this DoHeader is called before DoCell, so it should be good enough of a place to put it in.
                var type = AccessTools.TypeByName("Hospitality.MainTab.PawnColumnWorker_Relationship");

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, nameof(PawnColumnWorker.DoHeader)),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreHeader)));
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, nameof(PawnColumnWorker.DoCell)),
                    prefix: new HarmonyMethod(typeof(Hospitality), nameof(PreCell)),
                    finalizer: new HarmonyMethod(typeof(Hospitality), nameof(PostCell)));
            }
        }

        private static bool NoAlertInMp(ref AlertReport __result)
        {
            if (!MP.IsInMultiplayer)
                return true;

            __result = AlertReport.Inactive;
            return false;
        }

        private static void ClearCache()
        {
            // CompUtility
            guestCompsField().Clear();

            // RelationUtility
            relationCacheField().Clear();

            // GenericUtility
            // This one probably doesn't need clearing, but it will just keep on filling up with
            // more data each time someone desyncs, or a game is loaded, etc.
            travelDaysCacheField().Clear();

            // GuestUtility
            relatedCacheField().Clear();
            relatedCacheNextClearTickField() = 0;

            // Hospitality.Patches.ThingFilter_Patch.Allows:bedNameToThing doesn't look like it needs clearing
            // Hospitality.Utilities.ThoughtResultCache clears the caches on load (but not when hosting new game).
        }

        // When making the PR to Hospitality, put it after MP WatchBegin in Hospitality.MainTab.MainTabWindow_Hospitality:DoWindowContents.
        // Also remember to remove the sync field watch from Hospitality.MainTab.PawnColumnWorker_Relationship:DoCell.
        private static void PreHeader(PawnTable table)
        {
            if (!MP.IsInMultiplayer)
                return;
            ref var fields = ref syncFields();
            if (fields == null)
                return;

            foreach (var pawn in table.PawnsListForReading)
            {
                var comp = compGuestMethod(null, pawn);

                if (comp != null)
                {
                    foreach (var field in fields)
                        field.Watch(comp);
                }
            }
        }

        // Stop watching sync fields for the second time, as it breaks syncing area syncing.
        private static void PreCell(ref ISyncField[] __state)
        {
            if (MP.IsInMultiplayer)
            {
                // Hospitality doesn't sync those if the field is null, so temporarily change it to null
                __state = syncFields();
                syncFields() = null;
            }
        }

        private static void PostCell(ISyncField[] __state)
        {
            // Restore data to the state it was beforehand
            if (__state != null)
                syncFields() = __state;
        }

        private static bool PreGetSetFor(object __instance, Pawn pawn, ref object __result)
        {
            if (!MP.InInterface)
                return true;

            var sets = relationsCacheSetsField(__instance);
            if (sets.Contains(pawn))
            {
                __result = sets[pawn];
                return false;
            }

            __result = relationsCacheSetCtor.Invoke([pawn]);
            relationsCacheSetUpdateMethod(__result);
            return false;
        }

        private static bool PreGetRelationInfo(Pawn pawn, ref object __result)
        {
            if (!MP.InInterface)
                return true;

            var cache = relationCacheField();
            if (cache.Contains(pawn.thingIDNumber))
            {
                __result = cache[pawn.thingIDNumber];
                return false;
            }

            __result = relationInfoCtor.Invoke([]);
            relationInfoUpdateMethod(null, __result, pawn);
            return false;
        }

        private static bool PreIsRelated(Pawn pawn, Pawn guest, ref bool __result)
        {
            if (!MP.InInterface)
                return true;

            // Same check as Hospitality, without the cache and its clear timer
            __result = guest.relations.RelatedPawns.Any(rel => rel == pawn);
            return false;
        }

        private static void PreLoadGame()
        {
            if (!MP.IsInMultiplayer)
                return;

            var components = mapComponentCacheField();
            if (components != null)
                Array.Clear(components, 0, components.Length);
        }

        private static void PreMapFinalizeLoading() => loadingMap = true;

        private static Exception PostMapFinalizeLoading(Exception __exception)
        {
            loadingMap = false;
            return __exception;
        }

        private static void KeepSavedGuestNeed(Pawn_NeedsTracker __instance, NeedDef nd, Pawn ___pawn, ref bool __result)
        {
            if (__result || !loadingMap || !MP.IsInMultiplayer || !guestNeeds.Contains(nd))
                return;
            if (___pawn.Faction == null || ___pawn.Faction.IsPlayer)
                return;

            if (__instance.TryGetNeed(nd) != null)
                __result = true;
        }
    }
}