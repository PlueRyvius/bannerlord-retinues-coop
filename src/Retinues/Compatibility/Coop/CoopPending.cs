using System;
using System.Collections.Generic;
using Retinues.Framework.Runtime;
using Retinues.Utilities;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// A player's game: holds the server's snapshots back while its own edits are unanswered.
    /// An edit runs here at once and goes to the server, which answers each one and later sends
    /// its troops. A snapshot taken after an earlier edit, arriving while later ones are still on
    /// their way, put back what those later clicks did here (skill points jumping back when a
    /// player clicked quickly). So while any edit is unanswered, and for a moment after the last
    /// answer, troops, items, the skill pool and doctrines are kept, and applied in order once the
    /// server has caught up. Settings and notices are never held.
    /// </summary>
    [SafeClass]
    internal static class CoopPending
    {
        /// <summary>How long after the last answer snapshots are still held: the server sends
        /// a change on its next tick, after the answer.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);

        /// <summary>With no answer for this long, edits are taken as lost: the count is dropped
        /// and the server's troops are asked for whole.</summary>
        private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(3);

        private static int _unanswered;
        private static DateTime _lastActivity = DateTime.MinValue;
        private static readonly List<(string Key, string Payload)> Held = [];

        /// <summary>Edits sent and not answered yet.</summary>
        internal static int Unanswered => _unanswered;

        /// <summary>Snapshots waiting.</summary>
        internal static int HeldCount => Held.Count;

        /// <summary>An edit went to the server.</summary>
        internal static void Sent()
        {
            _unanswered++;
            _lastActivity = DateTime.UtcNow;
        }

        /// <summary>The server answered an edit.</summary>
        internal static void Answered()
        {
            if (_unanswered > 0)
                _unanswered--;
            _lastActivity = DateTime.UtcNow;
        }

        private static bool Holding =>
            _unanswered > 0 || DateTime.UtcNow - _lastActivity < Settle;

        /// <summary>
        /// Keeps a snapshot for later if edits are pending; false when it should apply now.
        /// </summary>
        internal static bool TryHold(string key, string payload)
        {
            if (!CoopState.IsClient || (!Holding && Held.Count == 0))
                return false;
            Held.Add((key, payload));
            return true;
        }

        /// <summary>Every tick on a player's game: applies what was held once the server caught up.</summary>
        internal static void Tick()
        {
            if (_unanswered > 0 && DateTime.UtcNow - _lastActivity > GiveUp)
            {
                Log.Warning(
                    $"Co-op: {_unanswered} troop edit(s) unanswered for {GiveUp.TotalSeconds:0} s; taking the server's troops whole."
                );
                _unanswered = 0;
                _lastActivity = DateTime.MinValue;
                CoopSnapshots.RequestResync();
            }

            if (Holding || Held.Count == 0)
                return;

            var all = Held.ToArray();
            Held.Clear();
            foreach (var (key, payload) in all)
            {
                try
                {
                    CoopBridge.ApplySnapshotNow(key, payload);
                }
                catch (Exception e)
                {
                    Log.Exception(e, $"Co-op: applying held snapshot '{key}' failed.");
                }
            }
        }

        /// <summary>The session ended.</summary>
        internal static void Reset()
        {
            _unanswered = 0;
            _lastActivity = DateTime.MinValue;
            Held.Clear();
        }
    }
}
