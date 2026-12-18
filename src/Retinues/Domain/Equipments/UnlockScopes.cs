using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Settings;
using TaleWorlds.CampaignSystem;

namespace Retinues.Domain.Equipments
{
    /// <summary>
    /// Who shares item unlocks and stocks in co-op (<see cref="Configuration.UnlockSharing"/>):
    /// the whole server, each clan or each player. The server's own pool stays on each
    /// <see cref="WItem"/> as it always was, so single player and the "Server" choice are
    /// unchanged; clan and player pools are kept here, keyed "c:clanId" or "p:heroId", and are
    /// read and written while the server runs something as a player (<see cref="Player.ActAs"/>).
    /// A pool starts as a copy of the server's, so a new player keeps the starting unlocks.
    /// </summary>
    internal static class UnlockScopes
    {
        internal sealed class Pool
        {
            public readonly Dictionary<string, int> Progress = new(StringComparer.Ordinal);
            public readonly Dictionary<string, int> Stock = new(StringComparer.Ordinal);

            internal static int Get(Dictionary<string, int> map, string id) =>
                id != null && map.TryGetValue(id, out var v) ? v : 0;

            internal static void Set(Dictionary<string, int> map, string id, int value)
            {
                if (id == null)
                    return;
                if (value == 0)
                    map.Remove(id);
                else
                    map[id] = value;
            }

            internal Pool Copy()
            {
                var copy = new Pool();
                foreach (var kv in Progress)
                    copy.Progress[kv.Key] = kv.Value;
                foreach (var kv in Stock)
                    copy.Stock[kv.Key] = kv.Value;
                return copy;
            }

            /// <summary>Keeps the higher progress and the larger stock of each item.</summary>
            internal void MergeMax(Pool other)
            {
                foreach (var kv in other.Progress)
                    if (kv.Value > Get(Progress, kv.Key))
                        Progress[kv.Key] = kv.Value;
                foreach (var kv in other.Stock)
                    if (kv.Value > Get(Stock, kv.Key))
                        Stock[kv.Key] = kv.Value;
            }
        }

        private static readonly Dictionary<string, Pool> Pools = new(StringComparer.Ordinal);

        /// <summary>The choice the pools are keyed for; null until the first use or load.</summary>
        private static Configuration.UnlockSharingMode? _keyedFor;

        /// <summary>
        /// Multiplayer integration hook: true while pools apply here (the co-op server). Players'
        /// games and single player keep everything on the items.
        /// </summary>
        public static Func<bool> Enabled;

        private static bool IsEnabled => TroopOwners.IsMultiplayer && Enabled?.Invoke() == true;

        private static Configuration.UnlockSharingMode Mode => Configuration.UnlockSharing.Value;

        /// <summary>The pool key for a hero under a choice, or null for the server's own pool.</summary>
        internal static string KeyFor(Hero hero, Configuration.UnlockSharingMode mode)
        {
            if (hero == null)
                return null;
            return mode switch
            {
                Configuration.UnlockSharingMode.Clan => hero.Clan != null
                    ? "c:" + hero.Clan.StringId
                    : null,
                Configuration.UnlockSharingMode.Player => "p:" + hero.StringId,
                _ => null,
            };
        }

        /// <summary>
        /// The acting player's pool, or null when the caller uses the item's own value (single
        /// player, a player's game, the "Server" choice, or code not running as a player).
        /// </summary>
        internal static Pool Acting
        {
            get
            {
                if (!IsEnabled || !Player.IsActingForOther)
                    return null;

                var mode = Mode;
                EnsureKeyedFor(mode);
                var key = KeyFor(Player.ActingHero, mode);
                if (key == null)
                    return null;

                if (!Pools.TryGetValue(key, out var pool))
                    Pools[key] = pool = ServerPool();
                return pool;
            }
        }

        /// <summary>Every clan or player pool, by key (the co-op server sends them).</summary>
        internal static IReadOnlyDictionary<string, Pool> All
        {
            get
            {
                if (IsEnabled)
                    EnsureKeyedFor(Mode);
                return Pools;
            }
        }

        /// <summary>The server's own pool as it is on the items.</summary>
        private static Pool ServerPool()
        {
            var pool = new Pool();
            foreach (var item in WItem.All)
            {
                Pool.Set(pool.Progress, item.StringId, item.RawUnlockProgress);
                Pool.Set(pool.Stock, item.StringId, item.RawStock);
            }
            return pool;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                    Changing the choice                 //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Re-keys the pools when the host changed the choice, so nobody loses an unlock:
        /// to "Server", every pool merges into the server's; to "Clan", each clan takes the best
        /// of its players' pools; to "Player", each player starts from their clan's pool.
        /// </summary>
        private static void EnsureKeyedFor(Configuration.UnlockSharingMode mode)
        {
            if (_keyedFor == mode)
                return;

            var was = _keyedFor;
            _keyedFor = mode;
            if (was == null || Pools.Count == 0)
                return;

            var old = Pools.ToList();
            Pools.Clear();

            switch (mode)
            {
                case Configuration.UnlockSharingMode.Server:
                    var merged = ServerPool();
                    foreach (var kv in old)
                        merged.MergeMax(kv.Value);
                    foreach (var item in WItem.All)
                    {
                        item.RawUnlockProgress = Pool.Get(merged.Progress, item.StringId);
                        item.RawStock = Pool.Get(merged.Stock, item.StringId);
                    }
                    break;

                case Configuration.UnlockSharingMode.Clan:
                    foreach (var kv in old)
                    {
                        var hero = HeroOf(kv.Key);
                        var key = KeyFor(hero, mode);
                        if (key == null)
                            continue;
                        if (Pools.TryGetValue(key, out var clanPool))
                            clanPool.MergeMax(kv.Value);
                        else
                            Pools[key] = kv.Value.Copy();
                    }
                    break;

                case Configuration.UnlockSharingMode.Player:
                    foreach (var kv in old)
                    {
                        var clan = ClanOf(kv.Key);
                        if (clan == null)
                            continue;
                        foreach (var hero in TroopOwners.PlayerHeroes.Where(h => h.Clan == clan))
                            Pools["p:" + hero.StringId] = kv.Value.Copy();
                    }
                    break;
            }
        }

        private static Hero HeroOf(string key) =>
            key.StartsWith("p:", StringComparison.Ordinal)
                ? Hero.FindFirst(h => h.StringId == key.Substring(2))
                : null;

        private static Clan ClanOf(string key) =>
            key.StartsWith("c:", StringComparison.Ordinal)
                ? Clan.All.FirstOrDefault(c => c.StringId == key.Substring(2))
                : null;

        /// <summary>Forgets every pool (a new or loaded campaign).</summary>
        internal static void Clear()
        {
            Pools.Clear();
            _keyedFor = null;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Persistence                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        // Lines: "@mode|Clan", then "key|itemId|progress|stock".
        internal static string Write()
        {
            if (Pools.Count == 0 && _keyedFor == null)
                return "";

            var sb = new StringBuilder();
            sb.Append("@mode|").Append(_keyedFor?.ToString() ?? "").Append('\n');
            foreach (var kv in Pools)
            {
                foreach (var id in kv.Value.Progress.Keys.Union(kv.Value.Stock.Keys))
                    sb.Append(kv.Key)
                        .Append('|')
                        .Append(id)
                        .Append('|')
                        .Append(Pool.Get(kv.Value.Progress, id).ToString(CultureInfo.InvariantCulture))
                        .Append('|')
                        .Append(Pool.Get(kv.Value.Stock, id).ToString(CultureInfo.InvariantCulture))
                        .Append('\n');
            }
            return sb.ToString();
        }

        internal static void Read(string text)
        {
            Clear();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var f = line.Split('|');
                if (f.Length == 2 && f[0] == "@mode")
                {
                    if (Enum.TryParse<Configuration.UnlockSharingMode>(f[1], out var m))
                        _keyedFor = m;
                    continue;
                }
                if (f.Length != 4 || f[0].Length == 0 || f[1].Length == 0)
                    continue;

                if (!Pools.TryGetValue(f[0], out var pool))
                    Pools[f[0]] = pool = new Pool();
                Pool.Set(pool.Progress, f[1], ParseInt(f[2]));
                Pool.Set(pool.Stock, f[1], ParseInt(f[3]));
            }
        }

        private static int ParseInt(string s) =>
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
