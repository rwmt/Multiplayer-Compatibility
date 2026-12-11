using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Vanilla Furniture Expanded - Props and Decor by Oskar Potocki, Sarg Bjornson</summary>
/// <see href="https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Props"/>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2102143149"/>
[MpCompatFor("VanillaExpanded.VFEPropsandDecor")]
public class VanillaFurnitureExpandedProps
{
    public VanillaFurnitureExpandedProps(ModContentPack mod)
    {
        MpCompatPatchLoader.LoadPatch<VanillaFurnitureExpandedProps>();

        // Current map usage
        {
            // Building_SubstractsSilver.SpawnSetup checks and removes the silver cost on the current
            // map instead of the prop's map. Props placed with a designator spawn in a synced map
            // command, where MP sets the current map. Use the prop's map in case a prop with a
            // silver cost spawns outside of a command.
            PatchingUtilities.ReplaceCurrentMapUsage("VFEProps.Building_SubstractsSilver:CheckSilverInMap");
            PatchingUtilities.ReplaceCurrentMapUsage("VFEProps.Building_SubstractsSilver:RemoveSilverFromMap");
        }
    }

    #region Dev mode cost

    private static bool DevModeOutsideOfMultiplayer() => Prefs.DevMode && !MP.IsInMultiplayer;

    [MpCompatTranspiler("VFEProps.Utils", "CostCalculator")]
    private static IEnumerable<CodeInstruction> ReplaceDevModeCheck(IEnumerable<CodeInstruction> instr, MethodBase baseMethod)
    {
        // The silver cost is 0 when the local player has dev mode enabled. During the map tick
        // this is a setting of each player, so the players would refund a different amount of
        // silver when a pawn deconstructs a prop.
        var target = AccessTools.DeclaredPropertyGetter(typeof(Prefs), nameof(Prefs.DevMode));
        var replacement = MpMethodUtil.MethodOf(DevModeOutsideOfMultiplayer);
        var replacedCount = 0;

        foreach (var ci in instr)
        {
            if (ci.Calls(target))
            {
                ci.operand = replacement;
                replacedCount++;
            }

            yield return ci;
        }

        const int expected = 1;
        if (replacedCount != expected)
        {
            var name = (baseMethod.DeclaringType?.Namespace).NullOrEmpty() ? baseMethod.Name : $"{baseMethod.DeclaringType!.Name}:{baseMethod.Name}";
            Log.Warning($"Patched incorrect number of Prefs.DevMode calls (patched {replacedCount}, expected {expected}) for method {name}");
        }
    }

    #endregion
}
