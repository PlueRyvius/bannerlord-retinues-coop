using Retinues.Domain;
using Retinues.Framework.Behaviors;
using Retinues.Settings;
using TaleWorlds.CampaignSystem;

namespace Retinues.Behaviors.Troops
{
    /// <summary>
    /// Unlocks and assigns custom troops for the player clan and kingdom by cloning culture roots/trees.
    /// </summary>
    public sealed partial class TroopUnlockerBehavior : BaseCampaignBehavior<TroopUnlockerBehavior>
    {
        protected override void RegisterCustomEvents()
        {
            ConfigurationManager.OptionChanged -= OnOptionChanged;
            ConfigurationManager.OptionChanged += OnOptionChanged;

            CampaignEvents.RulingClanChanged.AddNonSerializedListener(this, OnRulingClanChanged);
        }

        private void OnOptionChanged(string key, object value)
        {
            // Unlocking troops is the co-op server's.
            if (SkipsCampaignLogicHere)
                return;

            if (
                key == nameof(Configuration.ClanTroopsUnlock)
                || key == nameof(Configuration.KingdomTroopsUnlock)
            )
            {
                TryUnlockFromCurrentState(fromBootstrap: false);
            }
        }

        /// <summary>
        /// Public API to attempt unlocking faction troops immediately.
        /// </summary>
        public static void TryUnlockNow(bool fromBootstrap = false)
        {
            if (!TryGetInstance(out var behavior) || behavior == null)
                return;

            behavior.TryUnlockFromCurrentState(fromBootstrap);
        }

        /// <summary>
        /// Attempts to unlock clan and kingdom troops for every player (only the main hero in
        /// single player), each as that player.
        /// </summary>
        private void TryUnlockFromCurrentState(bool fromBootstrap)
        {
            foreach (var hero in TroopOwners.PlayerHeroes)
            {
                using (Player.ActAs(hero))
                {
                    TryUnlockClanTroops(Player.Clan, fromBootstrap);
                    TryUnlockKingdomTroops(Player.Kingdom, fromBootstrap);

                    TryUnlockDoctrineTroopsForPlayerFactions(fromBootstrap);
                }
            }
        }
    }
}
