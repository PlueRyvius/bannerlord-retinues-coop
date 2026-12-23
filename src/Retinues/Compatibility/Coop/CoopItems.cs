using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Retinues.Behaviors.Unlocks;
using Retinues.Domain;
using Retinues.Domain.Equipments;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Item unlocks and stocks in co-op. They are the campaign's (kept on each <see cref="WItem"/>),
    /// so the server holds them: it sends every item with progress or stock to players' games when
    /// they join and whenever one changes, under the snapshot key <see cref="Key"/>. A player's game
    /// takes them as they are. Kills and discards happen on players' games, so the progress they earn
    /// goes to the server as the relayed op <see cref="ReportOp"/>, and the server adds it under its
    /// own options.
    /// </summary>
    [SafeClass]
    public static class CoopItems
    {
        /// <summary>The snapshot key the items travel under (no faction has it).</summary>
        public const string Key = "retinues:items";

        /// <summary>Player -> server: unlock progress earned on the player's game.</summary>
        public const string ReportOp = "coop.unlockProgress";

        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

        // Server: the payload last sent, and when it last looked.
        private static string _lastSent;
        private static DateTime _lastCheck = DateTime.MinValue;

        // Player's game: whether the join's items arrived, and why this game reported items, so an
        // unlock the server sends back is announced the way single player announces it.
        private static bool _applied;
        private static readonly Dictionary<string, ItemUnlockNotifier.UnlockMethod> Reported = new(
            StringComparer.Ordinal
        );

        /// <summary>The session ended: forget what was sent and applied.</summary>
        internal static void Reset()
        {
            _lastSent = null;
            _lastCheck = DateTime.MinValue;
            _applied = false;
            Reported.Clear();
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Server                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Server: every item's progress and stock, for a joining player.</summary>
        internal static string ForJoin() => Capture();

        /// <summary>Server, every application tick: sends the items when any changed.</summary>
        internal static void Tick()
        {
            var broadcast = CoopBridge.Broadcast;
            if (broadcast == null || !CoopState.IsServer || Campaign.Current == null)
                return;

            if (DateTime.UtcNow - _lastCheck < CheckEvery)
                return;
            _lastCheck = DateTime.UtcNow;

            var payload = Capture();
            if (payload == _lastSent)
                return;

            _lastSent = payload;
            broadcast(Key, payload);
        }

        /// <summary>
        /// One line per item with progress or stock in the server's pool: "id progress stock", by
        /// id. Then, when the host shares unlocks by clan or player, each such pool's items as
        /// "key id progress stock"; a player's game takes its own pool's lines instead.
        /// </summary>
        private static string Capture()
        {
            var lines = new List<string>();
            foreach (var pool in UnlockScopes.All)
            foreach (var id in pool.Value.Progress.Keys.Union(pool.Value.Stock.Keys))
                lines.Add(
                    string.Join(
                        "\t",
                        pool.Key,
                        id,
                        UnlockScopes.Pool.Get(pool.Value.Progress, id).ToString(CultureInfo.InvariantCulture),
                        UnlockScopes.Pool.Get(pool.Value.Stock, id).ToString(CultureInfo.InvariantCulture)
                    )
                );
            // A pool with no items still counts (the player sees nothing unlocked, not the server's).
            foreach (var pool in UnlockScopes.All)
                if (pool.Value.Progress.Count == 0 && pool.Value.Stock.Count == 0)
                    lines.Add(pool.Key);

            foreach (var item in WItem.All)
            {
                var progress = item.RawUnlockProgress;
                var stock = item.RawStock;
                if (progress == 0 && stock == 0)
                    continue;

                lines.Add(
                    string.Join(
                        "\t",
                        item.StringId,
                        progress.ToString(CultureInfo.InvariantCulture),
                        stock.ToString(CultureInfo.InvariantCulture)
                    )
                );
            }

            lines.Sort(StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// Server: adds the progress a player's game reported (args: the method, then item id and
        /// amount pairs), if the server's options count that method.
        /// </summary>
        internal static (bool Ok, string Message) ApplyReport(Hero hero, IList<string> args)
        {
            if (
                args.Count < 3
                || !Enum.TryParse(args[0], out ItemUnlockNotifier.UnlockMethod method)
            )
                return (false, "");

            if (!Configuration.EquipmentNeedsUnlocking)
                return (true, "");
            if (
                method == ItemUnlockNotifier.UnlockMethod.Kills
                && !Configuration.UnlockItemsThroughKills
            )
                return (true, "");
            if (
                method == ItemUnlockNotifier.UnlockMethod.Discards
                && !Configuration.UnlockItemsThroughDiscards
            )
                return (true, "");
            if (
                method != ItemUnlockNotifier.UnlockMethod.Kills
                && method != ItemUnlockNotifier.UnlockMethod.Discards
            )
                return (false, "");

            var progress = new List<(WItem Item, int Amount)>();
            for (int i = 1; i + 1 < args.Count; i += 2)
            {
                var item = WItem.Get(args[i]);
                if (
                    item == null
                    || !int.TryParse(
                        args[i + 1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var amount
                    )
                )
                    continue;

                amount = Math.Min(amount, WItem.UnlockThreshold);
                if (amount > 0)
                    progress.Add((item, amount));
            }

            using (Player.ActAs(hero))
                UnlockProgress.Apply(method, progress);

            Log.Debug(
                $"Co-op: {hero?.Name} reported {method} progress on {progress.Count} item(s)."
            );
            return (true, ""); // The next tick sends the items to everyone.
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Player's game                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Player's game: the server unlocked these items for this player this way, so their
        /// announcement says so when the items arrive.
        /// </summary>
        internal static void Expect(
            ItemUnlockNotifier.UnlockMethod method,
            IEnumerable<string> itemIds
        )
        {
            foreach (var id in itemIds)
                if (!string.IsNullOrEmpty(id))
                    Reported[id] = method;
        }

        /// <summary>
        /// Player's game: sends progress earned here to the server. False if nothing was sent.
        /// </summary>
        internal static bool Report(
            ItemUnlockNotifier.UnlockMethod method,
            IReadOnlyList<(WItem Item, int Amount)> progress
        )
        {
            var send = CoopBridge.SendAction;
            if (send == null)
            {
                Log.Debug(
                    $"Co-op: {method} progress not sent; the server has not accepted this game."
                );
                return false;
            }

            var args = new List<string> { method.ToString() };
            foreach (var (item, amount) in progress)
            {
                if (string.IsNullOrEmpty(item?.StringId) || amount <= 0)
                    continue;

                args.Add(item.StringId);
                args.Add(amount.ToString(CultureInfo.InvariantCulture));
                Reported[item.StringId] = method;
            }

            if (args.Count <= 1)
                return false;

            CoopBridge.Send(ReportOp, args);
            return true;
        }

        /// <summary>Relayed op: a player's game unlocked a culture's vassal reward items (args: the culture id).</summary>
        public const string VassalSecretsOp = "coop.vassalSecrets";

        /// <summary>Player's game: asks the server to unlock a culture's vassal reward items.</summary>
        internal static void ReportVassalSecrets(string cultureId)
        {
            if (CoopBridge.SendAction == null)
            {
                Log.Debug("Co-op: vassal secrets not sent; the server has not accepted this game.");
                return;
            }
            CoopBridge.Send(VassalSecretsOp, new List<string> { cultureId });
        }

        /// <summary>Server: unlocks a culture's vassal reward items a player's ruler capture revealed.</summary>
        internal static (bool Ok, string Message) VassalSecrets(Hero hero, IList<string> args)
        {
            if (args.Count < 1)
                return (false, "");
            var culture = TaleWorlds.ObjectSystem.MBObjectManager.Instance?.GetObject<TaleWorlds.CampaignSystem.CultureObject>(args[0]);
            if (culture == null)
                return (true, "");
            using (Player.ActAs(hero))
                Behaviors.Unlocks.Patches.VassalRewardSecretsPatch.UnlockVassalRewards(culture);
            return (true, "");
        }

        /// <summary>Player's game: takes the server's unlocks and stocks.</summary>
        internal static void Apply(string payload)
        {
            if (!CoopState.IsClient)
                return;

            var listed = new HashSet<string>(StringComparer.Ordinal);
            var unlocked = new List<WItem>();

            // This player's own pool when the host shares unlocks by clan or player, and the
            // server keeps one for them; else the server's pool.
            var lines = (payload ?? "").Split('\n');
            var mine = UnlockScopes.KeyFor(Hero.MainHero, Configuration.UnlockSharing.Value);
            var useMine =
                mine != null
                && lines.Any(l => l == mine || l.StartsWith(mine + "\t", StringComparison.Ordinal));

            foreach (var line in lines)
            {
                var parts = line.Split('\t');
                if (useMine)
                {
                    if (parts.Length != 4 || parts[0] != mine)
                        continue;
                    parts = [parts[1], parts[2], parts[3]];
                }
                if (parts.Length != 3)
                    continue;

                var item = WItem.Get(parts[0]);
                if (
                    item == null
                    || !int.TryParse(
                        parts[1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var progress
                    )
                    || !int.TryParse(
                        parts[2],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var stock
                    )
                )
                    continue;

                listed.Add(item.StringId);
                if (Set(item, progress, stock))
                    unlocked.Add(item);
            }

            // The server lists every item with progress or stock; the rest are at nothing there.
            foreach (var item in WItem.All)
            {
                if (listed.Contains(item.StringId))
                    continue;
                if (item.RawUnlockProgress != 0 || item.RawStock != 0)
                    Set(item, 0, 0);
            }

            // The join's items are the campaign's state, not news.
            if (_applied && unlocked.Count > 0)
            {
                foreach (var group in unlocked.GroupBy(MethodOf))
                    ItemUnlockNotifier.ItemsUnlocked(group.Key, [.. group]);
            }
            foreach (var item in unlocked)
                Reported.Remove(item.StringId);

            _applied = true;
            Log.Debug(
                $"Co-op: loaded {listed.Count} item(s) with unlocks or stock from the server."
            );
        }

        /// <summary>Sets an item's progress and stock; true if that unlocked it.</summary>
        private static bool Set(WItem item, int progress, int stock)
        {
            var was = item.RawUnlockProgress >= WItem.UnlockThreshold;
            item.RawUnlockProgress = progress;
            item.RawStock = stock;
            return !was && item.RawUnlockProgress >= WItem.UnlockThreshold;
        }

        private static ItemUnlockNotifier.UnlockMethod MethodOf(WItem item) =>
            Reported.TryGetValue(item.StringId, out var method)
                ? method
                : ItemUnlockNotifier.UnlockMethod.Other;
    }
}
