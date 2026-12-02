using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Retinues.Behaviors.Doctrines;
using Retinues.Domain;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Doctrines and feats in co-op: one set per player clan. The server holds them: a player's
    /// feats progress there, and the server acquires a doctrine when it runs that player's edit.
    /// It sends every player clan's state to players' games when they join and within a second
    /// of a change, under the snapshot key <see cref="Key"/>. A player's game takes its own clan's
    /// lines as its own doctrines (its doctrines page), and keeps the other clans' too: a battle is
    /// fought on one player's game for every player in it, so effects there use each troop's
    /// own clan's doctrines (<see cref="Behaviors.Doctrines.Definitions.Doctrine.IsAcquiredFor"/>).
    /// Lines: "clanId|a|doctrineId" (acquired), "clanId|d|doctrineId|progress",
    /// "clanId|f|featId|progress".
    /// </summary>
    [SafeClass]
    public static class CoopDoctrines
    {
        /// <summary>The snapshot key doctrines travel under (no faction has it).</summary>
        public const string Key = "retinues:doctrines";

        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);

        private static string _lastSent;
        private static DateTime _lastCheck = DateTime.MinValue;

        /// <summary>The session ended: forget what was sent.</summary>
        internal static void Reset()
        {
            _lastSent = null;
            _lastCheck = DateTime.MinValue;
        }

        /// <summary>Server: every player clan's doctrines, for a joining player.</summary>
        internal static string ForJoin() => Capture();

        /// <summary>Server, every application tick: sends the doctrines when they changed.</summary>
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

        /// <summary>Player's game: takes its own clan's doctrines from the server.</summary>
        internal static void Apply(string payload)
        {
            if (!CoopState.IsClient)
                return;

            var clanId = Hero.MainHero?.Clan?.StringId;
            if (string.IsNullOrEmpty(clanId))
                return;

            var acquired = new HashSet<string>(StringComparer.Ordinal);
            var doctrines = new Dictionary<string, int>(StringComparer.Ordinal);
            var feats = new Dictionary<string, int>(StringComparer.Ordinal);
            var others = new Dictionary<
                string,
                (HashSet<string> A, Dictionary<string, int> D, Dictionary<string, int> F)
            >(StringComparer.Ordinal);
            foreach (var line in (payload ?? "").Split('\n'))
            {
                var f = line.Split('|');
                if (f.Length < 3 || string.IsNullOrEmpty(f[0]))
                    continue;

                if (f[0] != clanId)
                {
                    if (!others.TryGetValue(f[0], out var o))
                        others[f[0]] = o = (
                            new HashSet<string>(StringComparer.Ordinal),
                            new Dictionary<string, int>(StringComparer.Ordinal),
                            new Dictionary<string, int>(StringComparer.Ordinal)
                        );
                    int.TryParse(
                        f.Length > 3 ? f[3] : "0",
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var v
                    );
                    if (f[1] == "a")
                        o.A.Add(f[2]);
                    else if (f[1] == "d")
                        o.D[f[2]] = v;
                    else if (f[1] == "f")
                        o.F[f[2]] = v;
                    continue;
                }

                int.TryParse(
                    f.Length > 3 ? f[3] : "0",
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var value
                );
                if (f[1] == "a")
                    acquired.Add(f[2]);
                else if (f[1] == "d")
                    doctrines[f[2]] = value;
                else if (f[1] == "f")
                    feats[f[2]] = value;
            }

            DoctrineStates.Clear();
            foreach (var kv in others)
                DoctrineStates.Set(kv.Key, kv.Value.A, kv.Value.D, kv.Value.F);

            // Not acting for anyone, so these write this game's own clan.
            foreach (var doctrine in DoctrinesRegistry.GetDoctrines())
            {
                doctrine.ForceSet(DoctrineStates.Get(doctrines, doctrine.Id));
                doctrine.IsAcquired = acquired.Contains(doctrine.Id);
                foreach (var feat in doctrine.Feats)
                    feat.ForceSet(DoctrineStates.Get(feats, feat.Id));
            }
        }

        private static string Capture()
        {
            var sb = new StringBuilder();
            foreach (var clan in TroopOwners.Clans)
            {
                if (clan?.Leader == null)
                    continue;

                using (Player.ActAs(clan.Leader))
                {
                    foreach (var doctrine in DoctrinesRegistry.GetDoctrines())
                    {
                        if (doctrine.IsAcquired)
                            sb.Append(clan.StringId).Append("|a|").Append(doctrine.Id).Append('\n');
                        Line(sb, clan.StringId, "d", doctrine.Id, doctrine.Progress);
                        foreach (var feat in doctrine.Feats)
                            Line(sb, clan.StringId, "f", feat.Id, feat.Progress);
                    }
                }
            }
            return sb.ToString();
        }

        private static void Line(StringBuilder sb, string clan, string kind, string id, int value)
        {
            if (value == 0)
                return;
            sb.Append(clan)
                .Append('|')
                .Append(kind)
                .Append('|')
                .Append(id)
                .Append('|')
                .Append(value.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }
    }
}
