using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Retinues.Domain;
using TaleWorlds.CampaignSystem;

namespace Retinues.Behaviors.Doctrines
{
    /// <summary>
    /// Doctrine and feat state of player clans other than this game's own. Each player clan has
    /// its own doctrines: <see cref="Definitions.Doctrine"/> and <see cref="Definitions.Feat"/>
    /// read and write the acting player's clan (<see cref="Player.ActAs"/>). This game's own clan
    /// keeps the fields it always had, so single player is unchanged; other clans (co-op players,
    /// on the server) are kept here.
    /// </summary>
    internal static class DoctrineStates
    {
        internal sealed class ClanState
        {
            public readonly HashSet<string> Acquired = new(StringComparer.Ordinal);
            public readonly Dictionary<string, int> DoctrineProgress = new(StringComparer.Ordinal);
            public readonly Dictionary<string, int> FeatProgress = new(StringComparer.Ordinal);
        }

        private static readonly Dictionary<string, ClanState> Clans = new(StringComparer.Ordinal);

        /// <summary>
        /// The state of the acting player's clan when it is not this game's own clan, else null
        /// (the caller uses its own fields).
        /// </summary>
        internal static ClanState Acting
        {
            get
            {
                if (!Player.IsActingForOther)
                    return null;

                var id = Player.ActingHero?.Clan?.StringId;
                if (string.IsNullOrEmpty(id) || id == Hero.MainHero?.Clan?.StringId)
                    return null;

                if (!Clans.TryGetValue(id, out var state))
                    Clans[id] = state = new ClanState();
                return state;
            }
        }

        internal static int Get(Dictionary<string, int> map, string id) =>
            map.TryGetValue(id, out var v) ? v : 0;

        /// <summary>Replaces another clan's state (a co-op player's game, from the server).</summary>
        internal static void Set(
            string clanId,
            HashSet<string> acquired,
            Dictionary<string, int> doctrines,
            Dictionary<string, int> feats
        )
        {
            var state = new ClanState();
            state.Acquired.UnionWith(acquired);
            foreach (var kv in doctrines)
                state.DoctrineProgress[kv.Key] = kv.Value;
            foreach (var kv in feats)
                state.FeatProgress[kv.Key] = kv.Value;
            Clans[clanId] = state;
        }

        /// <summary>Forgets every other clan's state (a new or loaded campaign).</summary>
        internal static void Clear() => Clans.Clear();

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Persistence                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        // Lines: "clan|a|doctrineId" (acquired), "clan|d|doctrineId|progress", "clan|f|featId|progress".
        internal static string Write()
        {
            var sb = new StringBuilder();
            foreach (var kv in Clans)
            {
                foreach (var id in kv.Value.Acquired)
                    sb.Append(kv.Key).Append("|a|").Append(id).Append('\n');
                foreach (var p in kv.Value.DoctrineProgress)
                    Line(sb, kv.Key, "d", p.Key, p.Value);
                foreach (var p in kv.Value.FeatProgress)
                    Line(sb, kv.Key, "f", p.Key, p.Value);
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

        internal static void Read(string text)
        {
            Clans.Clear();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var f = line.Split('|');
                if (f.Length < 3 || string.IsNullOrEmpty(f[0]) || string.IsNullOrEmpty(f[2]))
                    continue;

                if (!Clans.TryGetValue(f[0], out var state))
                    Clans[f[0]] = state = new ClanState();

                int.TryParse(
                    f.Length > 3 ? f[3] : "0",
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var value
                );
                switch (f[1])
                {
                    case "a":
                        state.Acquired.Add(f[2]);
                        break;
                    case "d":
                        state.DoctrineProgress[f[2]] = value;
                        break;
                    case "f":
                        state.FeatProgress[f[2]] = value;
                        break;
                }
            }
        }
    }
}
