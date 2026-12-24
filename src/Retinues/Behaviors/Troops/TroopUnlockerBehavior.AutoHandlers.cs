using System;
using Retinues.Behaviors.Presets;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Settlements.Wrappers;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace Retinues.Behaviors.Troops
{
    public sealed partial class TroopUnlockerBehavior
    {
        /// <summary>
        /// Called after character creation completes; triggers bootstrap unlock checks.
        /// Skipped if the preset hasn't been chosen yet - OptionChanged will run the unlock
        /// once the player picks a preset from the welcome prompt.
        /// </summary>
        protected override void OnCharacterCreationIsOver()
        {
            if (!PresetSelectionBehavior.IsPresetSelected)
                return;

            TryUnlockFromCurrentState(fromBootstrap: true);
        }

        /// <summary>
        /// Called when game load is finished; triggers bootstrap unlock checks.
        /// Skipped if the preset hasn't been chosen yet (first-time load of an existing save).
        /// </summary>
        protected override void OnGameLoadFinished()
        {
            if (!PresetSelectionBehavior.IsPresetSelected)
                return;

            TryUnlockFromCurrentState(fromBootstrap: true);
        }

        /// <summary>
        /// Handles settlement owner changes to trigger clan troop unlocks when player gains a fief.
        /// </summary>
        protected override void OnSettlementOwnerChanged(
            WSettlement settlement,
            bool openToClaim,
            WHero newOwner,
            WHero oldOwner,
            WHero capturerHero,
            ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail
        )
        {
            try
            {
                var clan = newOwner?.Base?.Clan;
                if (clan == null || !TroopOwners.IsOwnerClan(clan))
                    return;

                // Event-driven unlock: should popup (for the player who gained the fief).
                using (Player.ActAs(clan.Leader))
                    TryUnlockClanTroops(Player.Clan, fromBootstrap: false);
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
            }
        }

        /// <summary>
        /// Handles kingdom creation events to unlock kingdom troops when applicable.
        /// </summary>
        protected override void OnKingdomCreated(Kingdom kingdom)
        {
            try
            {
                if (kingdom == null || !TroopOwners.IsOwnerKingdom(kingdom))
                    return;

                // Event-driven unlock: should popup (for the player who rules the kingdom).
                using (Player.ActAs(kingdom.Leader))
                    TryUnlockKingdomTroops(Player.Kingdom, fromBootstrap: false);
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
            }
        }

        /// <summary>
        /// Co-op server: unlocks kingdom troops when the crown passes to a player's clan (an
        /// election, an abdication). Single player unlocks them at the next load, but a server can
        /// run for days without one. While a kingdom is being founded its ruler is not in it yet,
        /// so nothing happens here and <see cref="OnKingdomCreated"/> unlocks its troops.
        /// </summary>
        private void OnRulingClanChanged(Kingdom kingdom, Clan oldRulingClan)
        {
            if (!TroopOwners.IsMultiplayer || SkipsCampaignLogicHere)
                return;
            if (Safety.Uninstall.UninstallBehavior.IsPrepared)
                return;

            try
            {
                if (!TroopOwners.IsOwnerKingdom(kingdom))
                    return;

                using (Player.ActAs(kingdom.Leader))
                    TryUnlockKingdomTroops(Player.Kingdom, fromBootstrap: false);
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
            }
        }
    }
}
