using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>More Faction Interaction by Mehni</summary>
    /// <see href="https://github.com/emipa606/MoreFactionInteraction"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2379076640"/>
    [MpCompatFor("Mlie.MoreFactionInteraction")]
    internal class MoreFactionInteraction
    {
        public MoreFactionInteraction(ModContentPack mod)
        {
            var type = AccessTools.TypeByName("MoreFactionInteraction.ChoiceLetter_ReverseTradeRequest");
            var methods = MpMethodUtil.GetLambda(type, "Choices", MethodType.Getter, null, 0, 3).ToArray();
            MP.RegisterSyncDelegate(type, methods[0].DeclaringType.Name, methods[0].Name);
            MP.RegisterSyncMethod(methods[1]);
            MP.RegisterDefaultLetterChoice(methods[1], type);

            var typeNames = new[]
            {
                "MoreFactionInteraction.ChoiceLetter_DiplomaticMarriage",
                "MoreFactionInteraction.ChoiceLetter_ExtortionDemand",
                "MoreFactionInteraction.ChoiceLetter_MysticalShaman",
            };

            foreach (var typeName in typeNames)
            {
                type = AccessTools.TypeByName(typeName);
                methods = MpMethodUtil.GetLambda(type, "Choices", MethodType.Getter, null, 0, 1).ToArray();
                MP.RegisterSyncMethod(methods[0]);
                MP.RegisterSyncMethod(methods[1]);
                MP.RegisterDefaultLetterChoice(methods[1], type);
            }

            typeNames = new[]
            {
                "MoreFactionInteraction.FactionWarPeaceTalks",
                "MoreFactionInteraction.More_Flavour.AnnualExpo",
            };

            foreach (var typeName in typeNames)
            {
                type = AccessTools.TypeByName(typeName);
                MP.RegisterSyncDialogNodeTree(type, "Notify_CaravanArrived");
            }

            type = AccessTools.TypeByName("MoreFactionInteraction.IncidentWorker_MysticalShaman");
            MP.RegisterSyncDialogNodeTree(type, "TryExecuteWorker");

            typeNames = new[]
            {
                "MoreFactionInteraction.IncidentWorker_MysticalShaman",
                "MoreFactionInteraction.IncidentWorker_ReverseTradeRequest",
                "MoreFactionInteraction.IncidentWorker_RoadWorks",
                "MoreFactionInteraction.MoreFactionWar.IncidentWorker_WoundedCombatants",
            };

            foreach (var typeName in typeNames)
            {
                type = AccessTools.TypeByName(typeName);
                MP.RegisterSyncDialogNodeTree(type, "TryExecuteWorker");
            }

            // Caravan -> Help with Crops
            MP.RegisterSyncMethod(AccessTools.Method("MoreFactionInteraction.World_Incidents.WorldObjectComp_SettlementBumperCropComp:NotifyCaravanArrived"));

            // More Faction Interaction puts Faction.GetHashCode() into the random seed of the first event from each faction.
            // Faction has no GetHashCode of its own, so each player gets other dates for these events.
            MpCompat.harmony.Patch(AccessTools.DeclaredPropertyGetter("MoreFactionInteraction.MapComponent_GoodWillTrader:NextFactionInteraction"),
                transpiler: new HarmonyMethod(typeof(MoreFactionInteraction), nameof(ReplaceFactionHashCode)));
        }

        private static IEnumerable<CodeInstruction> ReplaceFactionHashCode(IEnumerable<CodeInstruction> instr, MethodBase baseMethod)
        {
            var target = AccessTools.DeclaredMethod(typeof(object), nameof(GetHashCode));
            var replacement = MpMethodUtil.MethodOf(GetFactionHashSameOnAllClients);

            return instr.ReplaceMethod(target, replacement, baseMethod, expectedReplacements: 1);
        }

        private static int GetFactionHashSameOnAllClients(Faction faction)
            => MP.IsInMultiplayer ? faction.loadID.HashOffset() : faction.GetHashCode();
    }
}
