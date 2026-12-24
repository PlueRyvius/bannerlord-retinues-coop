using System.Collections.Generic;
using Retinues.Compatibility.Coop;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;

namespace Retinues.Behaviors.Unlocks
{
    /// <summary>
    /// Adds unlock progress to items, the one place kills and discards do it. Unlocks are the
    /// campaign's, so on a Bannerlord Coop player's game the progress goes to the server instead,
    /// which adds it and sends the items back to every player.
    /// </summary>
    [SafeClass]
    internal static class UnlockProgress
    {
        /// <summary>
        /// Adds each item's progress. Returns the items that became unlocked. On a co-op player's
        /// game the server decides, so these are the items the reported progress should unlock (for
        /// the battle results); the unlock itself comes with the server's items.
        /// </summary>
        internal static IReadOnlyList<WItem> Add(
            ItemUnlockNotifier.UnlockMethod method,
            IReadOnlyList<(WItem Item, int Amount)> progress
        )
        {
            if (progress == null || progress.Count == 0)
                return [];

            if (CoopState.IsClient)
            {
                if (!CoopItems.Report(method, progress))
                    return [];

                var expected = new List<WItem>();
                foreach (var (item, amount) in progress)
                    if (
                        item?.IsValidEquipment == true
                        && !item.IsUnlocked
                        && item.UnlockProgress + amount >= WItem.UnlockThreshold
                    )
                        expected.Add(item);
                return expected;
            }

            return Apply(method, progress);
        }

        /// <summary>Adds the progress here and announces the items it unlocked.</summary>
        internal static IReadOnlyList<WItem> Apply(
            ItemUnlockNotifier.UnlockMethod method,
            IReadOnlyList<(WItem Item, int Amount)> progress
        )
        {
            var unlocked = new List<WItem>();
            long totalAdded = 0;
            var itemsTouched = 0;

            foreach (var (item, amount) in progress)
            {
                if (item == null || !item.IsValidEquipment || amount <= 0)
                    continue;

                var wasUnlocked = item.IsUnlocked;
                var isUnlocked = item.IncreaseUnlockProgress(amount);

                itemsTouched++;
                totalAdded += amount;

                if (!wasUnlocked && isUnlocked)
                    unlocked.Add(item);
            }

            if (unlocked.Count > 0)
                ItemUnlockNotifier.ItemsUnlocked(method, unlocked);

            if (itemsTouched > 0)
                Log.Debug(
                    $"[Unlocks] {method} progress applied: items={itemsTouched}, newlyUnlocked={unlocked.Count}, totalAdded={totalAdded}."
                );

            return unlocked;
        }
    }
}
