using System;
using System.Globalization;
using System.Linq;
using Retinues.Behaviors.Experience;
using Retinues.Domain;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// The shared skill points pools in co-op: one per player clan. The server holds them: a
    /// player's troops earn into their clan's pool there, and the server spends from it when it
    /// runs that player's edit. The server sends every player clan's pool to players' games when
    /// they join and within a second of a change, under the snapshot key <see cref="Key"/>, one
    /// "clanId=points|progress" line each (progress: the fraction of a point earned toward the next), and a player's game takes them as they are, so the editor there
    /// shows and checks its own clan's pool as the server has it.
    /// </summary>
    [SafeClass]
    public static class CoopPool
    {
        /// <summary>The snapshot key the pool travels under (no faction has it).</summary>
        public const string Key = "retinues:pool";

        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);

        private static string _lastSent;
        private static DateTime _lastCheck = DateTime.MinValue;

        /// <summary>The session ended: forget what was sent.</summary>
        internal static void Reset()
        {
            _lastSent = null;
            _lastCheck = DateTime.MinValue;
        }

        /// <summary>Server: the pool, for a joining player.</summary>
        internal static string ForJoin() => Capture();

        /// <summary>Server, every application tick: sends the pool when it changed.</summary>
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

        /// <summary>Player's game: takes the server's pool.</summary>
        internal static void Apply(string payload)
        {
            if (!CoopState.IsClient)
                return;

            foreach (var line in (payload ?? "").Split('\n'))
            {
                var at = line.IndexOf('=');
                if (at <= 0)
                    continue;
                var clanId = line.Substring(0, at);
                var fields = line.Substring(at + 1).Split('|');
                if (
                    int.TryParse(
                        fields[0],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var points
                    )
                )
                    SharedSkillPoolBehavior.SetPoints(clanId, points);
                if (
                    fields.Length > 1
                    && double.TryParse(
                        fields[1],
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var progress
                    )
                )
                    SharedSkillPoolBehavior.SetProgress(clanId, progress);
            }
        }

        private static string Capture() =>
            string.Join(
                "\n",
                TroopOwners
                    .Clans.Select(c => c.StringId)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .Select(id =>
                        id
                        + "="
                        + SharedSkillPoolBehavior
                            .GetPoints(id)
                            .ToString(CultureInfo.InvariantCulture)
                        + "|"
                        + SharedSkillPoolBehavior
                            .GetProgress(id)
                            .ToString("R", CultureInfo.InvariantCulture)
                    )
            );
    }
}
