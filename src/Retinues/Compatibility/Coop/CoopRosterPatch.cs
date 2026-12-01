using HarmonyLib;
using Retinues.Framework.Runtime;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Co-op: Bannerlord Coop skips <see cref="MBEquipmentRoster"/>'s constructor on a player's
    /// game and creates the server's new rosters there itself, so those rosters have no equipment
    /// list. It also syncs each troop's roster field from the server, so such a roster can replace
    /// a troop's roster at any time, and the game's own equipment reads (the editor's troop model,
    /// for one) then throw. On a player's game this gives a list-less roster an empty list before
    /// the game reads it; the server's next troop snapshot fills it.
    /// </summary>
    [HarmonyPatch(typeof(MBEquipmentRoster))]
    internal static class CoopRosterPatch
    {
        private static readonly AccessTools.FieldRef<MBEquipmentRoster, MBList<Equipment>> List =
            AccessTools.FieldRefAccess<MBEquipmentRoster, MBList<Equipment>>("_equipments");

        [HarmonyPrefix]
        [HarmonyPatch(nameof(MBEquipmentRoster.AllEquipments), MethodType.Getter)]
        [SafeMethod]
        private static void AllEquipments(MBEquipmentRoster __instance) => Ensure(__instance);

        [HarmonyPrefix]
        [HarmonyPatch(nameof(MBEquipmentRoster.DefaultEquipment), MethodType.Getter)]
        [SafeMethod]
        private static void DefaultEquipment(MBEquipmentRoster __instance) => Ensure(__instance);

        private static void Ensure(MBEquipmentRoster roster)
        {
            if (roster != null && List(roster) == null && CoopState.IsClient)
                List(roster) = new MBList<Equipment>();
        }
    }
}
