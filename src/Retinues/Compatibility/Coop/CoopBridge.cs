using System;
using System.Collections.Generic;
using Retinues.Framework.Runtime;
using Retinues.Interface.Services;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// What Retinues.Coop.dll (the network side) and Retinues share. The adapter fills the senders when a session
    /// arms and calls the receivers when a message arrives; everything else in Retinues talks to this class only.
    /// </summary>
    [SafeClass]
    public static class CoopBridge
    {
        /// <summary>
        /// Goes up whenever a message or payload changes shape; both sides must agree. 1.x forks used 1 to 5; 2.0
        /// payloads (editor actions by name, wrapper XML snapshots) start at 6. 7: item unlocks and stocks.
        /// </summary>
        public const int ProtocolVersion = 7;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Adapter-filled                     //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Client: true once the server accepted this game's hello for the current session.</summary>
        public static bool Ready { get; set; }

        /// <summary>Client: sends (op, args) to the server.</summary>
        public static Action<string, IList<string>> SendAction { get; set; }

        /// <summary>Server: sends (factionId, payload) to every accepted player.</summary>
        public static Action<string, string> Broadcast { get; set; }

        /// <summary>Raised when the session ends, so per-session state elsewhere can reset.</summary>
        public static event Action Ended;

        /// <summary>The session ended: nothing is sent or held any more.</summary>
        public static void SessionEnded()
        {
            Ready = false;
            SendAction = null;
            Broadcast = null;
            CoopSnapshots.Reset();
            CoopItems.Reset();
            try
            {
                Ended?.Invoke();
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: session reset failed.");
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                    Session settings                    //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Options that are off in co-op on every game. Applied when a session arms.</summary>
        public static void ApplyForcedSettings() { }

        /// <summary>Server: its settings as "key=value" lines, for a joining player.</summary>
        public static List<string> SettingsForJoin() => [];

        /// <summary>Client: the server's settings win for this session.</summary>
        public static void ApplyServerSettings(IList<string> lines)
        {
            Log.Info($"Co-op: the server sent {lines?.Count ?? 0} Retinues settings.");
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Edits                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Server: carries out a player's relayed edit as that player's hero. Returns whether it worked and a line
        /// to show the player when it did not.
        /// </summary>
        public static (bool Ok, string Message) RunAction(Hero hero, string op, IList<string> args)
        {
            if (!CoopState.IsServer)
                return (false, "Not the server.");
            if (op == CoopItems.ReportOp)
                return CoopItems.ApplyReport(hero, args ?? []);
            return CoopActions.Run(hero, op, args ?? []);
        }

        /// <summary>Client: the server refused or failed an edit, or did one that has something to say.</summary>
        public static void ShowResult(bool ok, string message)
        {
            if (!string.IsNullOrEmpty(message))
                Notify(message);
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Snapshots                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Server: every troop-owning faction's troops, for a joining player.</summary>
        public static List<(string FactionId, string Payload)> SnapshotsForJoin()
        {
            var all = CoopSnapshots.ForJoin();
            all.Add((CoopItems.Key, CoopItems.ForJoin()));
            return all;
        }

        /// <summary>Client: the server sent a faction's troops, or the items' unlocks and stocks.</summary>
        public static void ApplySnapshot(string factionId, string payload)
        {
            if (factionId == CoopItems.Key)
                CoopItems.Apply(payload);
            else
                CoopSnapshots.Apply(factionId, payload);
        }

        /// <summary>Every application tick: sends what changed (server).</summary>
        public static void SnapshotTick()
        {
            CoopSnapshots.Tick();
            CoopItems.Tick();
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Helpers                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>A line in the game's message log (players' games; the server has no screen).</summary>
        public static void Notify(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            Log.Info("Co-op: " + text);
            if (!CoopState.IsServerProcess)
                Notifications.Message(text);
        }
    }
}
