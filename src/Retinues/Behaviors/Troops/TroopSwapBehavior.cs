using Retinues.Behaviors.Doctrines.Catalogs;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Domain;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Settings;

namespace Retinues.Behaviors.Troops
{
    /// <summary>
    /// Behavior to swap militia parties in settlements when certain doctrines are acquired.
    /// </summary>
    public sealed partial class TroopSwapBehavior : BaseCampaignBehavior
    {
        /// <summary>
        /// Called when a doctrine is acquired, swaps militia parties in settlements with militia overrides.
        /// </summary>
        protected override void OnDoctrineAcquired(Doctrine doctrine)
        {
            if (doctrine.Category.Id != DoctrineCatalog.CategoryTroops.Id)
                return; // Not a troop-related doctrine.

            foreach (var party in WParty.All)
            {
                if (doctrine.Id == DoctrineCatalog.StalwartMilitia.Id && party.IsMilitia)
                    DoSwapForParty(party); // Stalwart militia affects militia parties

                if (doctrine.Id == DoctrineCatalog.ArmedPeasantry.Id && party.IsVillager)
                    DoSwapForParty(party); // Armed peasantry affects villager parties

                if (doctrine.Id == DoctrineCatalog.RoadWardens.Id && party.IsCaravan)
                    DoSwapForParty(party); // Road wardens affect caravan parties
            }
        }

        /// <summary>
        /// Called on daily tick for a settlement, swaps militia party if overrides are defined.
        /// </summary>
        protected override void OnDailyTickParty(WParty party) => DoSwapForParty(party);

        /// <summary>
        /// A new militia or villager party takes the owner's custom troops straight away. This was a Harmony
        /// postfix on their Create...Party methods; patching those let the runtime inline the components' small
        /// constructors into the patched copy, which skipped other mods' constructor patches (Bannerlord Coop
        /// never registered the new component, and players' games showed the party as "unnamedMobileParty").
        /// </summary>
        protected override void OnMobilePartyCreated(WParty party)
        {
            if (party == null)
                return;

            // The doctrines do not exist yet while a new campaign makes its first parties.
            var owner = Patches.PartyDoctrineOwner.Of(party.Base);
            if (party.IsMilitia && DoctrineCatalog.StalwartMilitia?.IsAcquiredBy(owner) == true)
                party.SwapTroops(filter: t => t.IsMilitia);

            if (party.IsVillager && DoctrineCatalog.ArmedPeasantry?.IsAcquiredBy(owner) == true)
                party.SwapTroops(filter: t => t.IsVillager);
        }

        /// <summary>
        /// Performs troop swap for the given party if it is a valid militia/villager/caravan party.
        /// </summary>
        private void DoSwapForParty(WParty party)
        {
            if (party == null)
                return;

            // AI "Everywhere": convert a non-player clan's lord-party recruits into that clan's own
            // custom troops, wherever they were recruited. SwapTroops() resolves the party's own clan
            // via GetSwapTargetFaction and no-ops for clans that have no custom troops. A human
            // player's own party is left alone: in Coop it is not the server's main party, and this
            // swapped a player's culture troops into their clan's (report tp1g-x47q-b3qz-d1zq).
            if (
                party.IsLordParty
                && !TroopOwners.IsPlayerParty(party.Base)
                && Configuration.AIClanTroopsAvailability.Value == Configuration.AITroopsMode.Everywhere
            )
                party.SwapTroops();

            // Stalwart militia affects militia parties
            var owner = Patches.PartyDoctrineOwner.Of(party.Base);
            if (party.IsMilitia && DoctrineCatalog.StalwartMilitia.IsAcquiredBy(owner))
                party.SwapTroops(filter: t => t.IsMilitia);

            // Road wardens affects caravan parties
            if (party.IsCaravan && DoctrineCatalog.RoadWardens.IsAcquiredBy(owner))
                party.SwapTroops(filter: t => t.IsCaravan);

            // Armed peasantry affects villager parties
            if (party.IsVillager && DoctrineCatalog.ArmedPeasantry.IsAcquiredBy(owner))
                party.SwapTroops(filter: t => t.IsVillager);
        }
    }
}
