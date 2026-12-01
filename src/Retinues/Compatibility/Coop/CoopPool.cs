using System;
using System.Globalization;
using Retinues.Behaviors.Experience;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// The shared skill points pool in co-op. It is the campaign's, as in single player, so the
    /// server holds it: troops earn into it there, and the server spends from it when it runs a
    /// player's edit. The server sends its value to players' games when they join and within a
    /// few seconds of a change, under the snapshot key <see cref="Key"/>, and a player's game
    /// takes it as it is, so the editor there shows and checks the server's pool.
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

            if (
                int.TryParse(
                    payload,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var points
                )
            )
                SharedSkillPoolBehavior.SharedSkillPoints = points;
        }

        private static string Capture() =>
            SharedSkillPoolBehavior.SharedSkillPoints.ToString(CultureInfo.InvariantCulture);
    }
}
