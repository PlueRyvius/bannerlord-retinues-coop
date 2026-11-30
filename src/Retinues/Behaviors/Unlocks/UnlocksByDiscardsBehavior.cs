using System;
using System.Collections.Generic;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Settings;
using TaleWorlds.CampaignSystem.Roster;

namespace Retinues.Behaviors.Unlocks
{
    /// <summary>
    /// Applies equipment unlock progress from items discarded by the player.
    /// </summary>
    public sealed class UnlocksByDiscardsBehavior : BaseCampaignBehavior
    {
        public override bool IsActive => Configuration.UnlockItemsThroughDiscards;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Events                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Called when the player discards items.
        /// </summary>
        protected override void OnItemsDiscardedByPlayer(ItemRoster roster) =>
            UnlockProgress.Add(ItemUnlockNotifier.UnlockMethod.Discards, ProgressFor(roster));

        /// <summary>
        /// The unlock progress the discarded items earn. Also read on a co-op player's game, where
        /// Coop's inventory Done keeps the game's discard event from firing (CoopDiscardPatch).
        /// </summary>
        internal static List<(WItem Item, int Amount)> ProgressFor(ItemRoster roster)
        {
            var progress = new List<(WItem Item, int Amount)>();

            roster = CheatDiscardFilter.ForUnlocks(roster);
            if (roster == null || roster.Count == 0)
                return progress;

            var required = (int)Configuration.RequiredDiscardsToUnlock;
            if (required <= 0)
                return progress;

            var perDiscard = Math.Max(1, WItem.UnlockThreshold / required);

            for (var i = 0; i < roster.Count; i++)
            {
                var e = roster[i];
                if (e.Amount <= 0)
                    continue;

                var item = e.EquipmentElement.Item;
                if (item == null)
                    continue;

                var wItem = WItem.Get(item);
                if (wItem == null || !wItem.IsValidEquipment)
                    continue;

                var add = perDiscard * e.Amount;
                if (add > 0)
                    progress.Add((wItem, add));
            }

            return progress;
        }
    }
}
