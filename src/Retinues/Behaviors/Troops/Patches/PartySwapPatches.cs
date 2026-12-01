using HarmonyLib;
using Retinues.Behaviors.Doctrines.Catalogs;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;

namespace Retinues.Behaviors.Troops.Patches
{
    /// <summary>
    /// Harmony postfix patch for caravan party creation.
    /// Swaps troops to match player faction logic after caravan is created.
    /// </summary>
    [HarmonyPatch(typeof(CaravanPartyComponent), "CreateCaravanParty")]
    static class CaravanSwap_Initialize_Postfix
    {
        [SafeMethod]
        static void Postfix(CaravanPartyComponent __instance, MobileParty __result)
        {
            if (DoctrineCatalog.RoadWardens?.IsAcquiredBy(PartyDoctrineOwner.Of(__result)) == false)
                return; // No need to swap if doctrine not acquired

            if (__result == null)
                return; // should not happen

            var party = WParty.Get(__result);
            if (party == null)
                return;

            // Hero-safe swap: caravans always have a hero leader
            party.SwapTroops(filter: t => t.IsCaravan);
        }
    }

    /// <summary>
    /// Harmony postfix patch for militia party creation.
    /// Swaps troops to match player faction logic after militia is created.
    /// </summary>
    [HarmonyPatch(typeof(MilitiaPartyComponent), "CreateMilitiaParty")]
    static class MilitiaSwap_Initialize_Postfix
    {
        [SafeMethod]
        static void Postfix(MilitiaPartyComponent __instance, MobileParty __result)
        {
            if (
                DoctrineCatalog.StalwartMilitia?.IsAcquiredBy(PartyDoctrineOwner.Of(__result))
                == false
            )
                return; // No need to swap if doctrine not acquired

            if (__result == null)
                return; // should not happen

            var party = WParty.Get(__result);
            if (party == null)
                return;

            // Hero-safe swap: caravans always have a hero leader
            party.SwapTroops(filter: t => t.IsMilitia);
        }
    }

    /// <summary>
    /// Harmony postfix patch for villager party creation.
    /// Swaps troops to match player faction logic after a villager party is created.
    /// </summary>
    [HarmonyPatch(typeof(VillagerPartyComponent), "CreateVillagerParty")]
    static class VillagerSwap_Initialize_Postfix
    {
        [SafeMethod]
        static void Postfix(VillagerPartyComponent __instance, MobileParty __result)
        {
            if (
                DoctrineCatalog.ArmedPeasantry?.IsAcquiredBy(PartyDoctrineOwner.Of(__result))
                == false
            )
                return; // No need to swap if doctrine not acquired

            if (__result == null)
                return; // should not happen

            var party = WParty.Get(__result);
            if (party == null)
                return;

            // Hero-safe swap: caravans always have a hero leader
            party.SwapTroops(filter: t => t.IsVillager);
        }
    }

    internal static class PartyDoctrineOwner
    {
        /// <summary>The clan whose doctrines apply to a party: its own, else its home settlement's owner.</summary>
        internal static Clan Of(MobileParty party) =>
            party == null ? null : party.ActualClan ?? party.HomeSettlement?.OwnerClan;
    }
}
