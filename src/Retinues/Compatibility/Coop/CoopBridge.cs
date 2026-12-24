using System;
using System.Collections.Generic;
using System.Globalization;
using Retinues.Framework.Runtime;
using Retinues.Interface.Services;
using Retinues.Settings;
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
        /// payloads (editor actions by name, wrapper XML snapshots) start at 6. 7: item unlocks and stocks. 8: the shared skill pool. 9: notices for one player. 10: troop snapshots
        /// hold only what changed. 11: one skill pool per player clan. 12: doctrines per player clan.
        /// 13: library import relayed. 14: the skill pool sends its progress toward the next point too.
        /// 15: item unlocks and stocks carry the clan and player pools (Unlock Sharing).
        /// </summary>
        public const int ProtocolVersion = 15;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Adapter-filled                     //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Client: true once the server accepted this game's hello for the current session.</summary>
        public static bool Ready { get; set; }

        /// <summary>Client: sends (op, args) to the server.</summary>
        public static Action<string, IList<string>> SendAction { get; set; }

        /// <summary>Server: sends (factionId, payload) to every accepted player.</summary>
        public static Action<string, string> Broadcast { get; set; }

        /// <summary>Client: sends an edit or a report to the server, which answers each one.</summary>
        internal static void Send(string op, IList<string> args)
        {
            var send = SendAction;
            if (send == null)
                return;
            CoopPending.Sent();
            send(op, args);
        }

        /// <summary>Client: asks the server for every faction's troops whole.</summary>
        public static Action RequestSnapshots { get; set; }

        /// <summary>Raised when the session ends, so per-session state elsewhere can reset.</summary>
        public static event Action Ended;

        /// <summary>The session ended: nothing is sent or held any more.</summary>
        public static void SessionEnded()
        {
            Ready = false;
            SendAction = null;
            Broadcast = null;
            RequestSnapshots = null;
            ConfigurationManager.ClearSessionValues();
            _settingsSent = null;
            _settingsChecked = DateTime.MinValue;
            CoopSnapshots.Reset();
            CoopItems.Reset();
            CoopPool.Reset();
            CoopFeats.Reset();
            CoopCaptains.Reset();
            CoopBattles.Reset();
            CoopDoctrines.Reset();
            _settingsNoticeShown = false;
            CoopPending.Reset();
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
        public static void ApplyForcedSettings()
        {
            // The universal editor edits vanilla troops and heroes, which the server keeps; the
            // relay carries only edits to a player's own clan and kingdom troops.
            ConfigurationManager.SetSessionValue(
                nameof(Configuration.EnableUniversalEditor),
                false
            );
        }

        /// <summary>Server: its settings as "key=value" lines, for a joining player.</summary>
        public static List<string> SettingsForJoin()
        {
            var lines = new List<string>();
            foreach (var option in ConfigurationManager.Options)
            {
                if (string.IsNullOrEmpty(option?.Key))
                    continue;

                var value = option.GetObject();
                if (value == null)
                    continue;

                var text = value is IFormattable f
                    ? f.ToString(null, CultureInfo.InvariantCulture)
                    : value.ToString();
                lines.Add(option.Key + "=" + text);
            }
            return lines;
        }

        /// <summary>
        /// Client: the server's settings win for this session. They are not saved: the player's own
        /// settings come back when the session ends.
        /// </summary>
        public static void ApplyServerSettings(IList<string> lines) =>
            ApplyServerSettings(lines, notify: true);

        /// <summary>
        /// The snapshot key the server's settings travel under when they change after a player
        /// joined (no faction has it).
        /// </summary>
        public const string SettingsKey = "retinues:settings";

        private static readonly TimeSpan SettingsCheckEvery = TimeSpan.FromSeconds(1);
        private static string _settingsSent;
        private static DateTime _settingsChecked = DateTime.MinValue;

        /// <summary>Server: sends its settings again when they changed since the last send.</summary>
        private static void SettingsTick()
        {
            var broadcast = Broadcast;
            if (broadcast == null || !CoopState.IsServer)
                return;
            if (DateTime.UtcNow - _settingsChecked < SettingsCheckEvery)
                return;
            _settingsChecked = DateTime.UtcNow;

            var payload = string.Join("\n", SettingsForJoin());
            if (_settingsSent == null)
            {
                _settingsSent = payload; // players get these in the hello reply
                return;
            }
            if (payload == _settingsSent)
                return;

            _settingsSent = payload;
            broadcast(SettingsKey, payload);
        }

        private static void ApplyServerSettings(IList<string> lines, bool notify)
        {
            var applied = 0;
            foreach (var line in lines ?? [])
            {
                var cut = line?.IndexOf('=') ?? -1;
                if (cut <= 0)
                    continue;

                if (
                    ConfigurationManager.SetSessionValue(
                        line.Substring(0, cut),
                        line.Substring(cut + 1)
                    )
                )
                    applied++;
            }

            ApplyForcedSettings();
            Log.Info(
                $"Co-op: using {applied} of the server's {lines?.Count ?? 0} Retinues settings."
            );

            if (notify && applied > 0)
                Notify(
                    L.S(
                        "coop_server_settings",
                        "Retinues in co-op: the server's settings apply, and the universal editor is off."
                    )
                );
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
            if (op == CoopItems.VassalSecretsOp)
                return CoopItems.VassalSecrets(hero, args ?? []);
            if (op == CoopFeats.PrisonBreakOp)
                return CoopFeats.PrisonBreak(hero, args ?? []);
            return CoopActions.Run(hero, op, args ?? []);
        }

        /// <summary>Client: the server refused or failed an edit, or did one that has something to say.</summary>
        public static void ShowResult(bool ok, string message)
        {
            CoopPending.Answered();

            if (!string.IsNullOrEmpty(message))
                Notify(message);

            // The edit ran here but not on the server: get the server's troops back. The
            // server sends only troops that changed, and these did not change there.
            if (!ok)
                CoopSnapshots.RequestResync();
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Snapshots                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Server: every troop-owning faction's troops, for a joining player.</summary>
        public static List<(string FactionId, string Payload)> SnapshotsForJoin()
        {
            // A co-op world loads before anyone joins, so a joining player's clan gets its
            // default retinue here, before its troops are sent.
            try
            {
                Behaviors.Retinues.RetinuesBehavior.Instance?.EnsureDefaultRetinuesForPlayers();
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: default retinues for a joining player failed.");
            }

            var all = CoopSnapshots.ForJoin();
            all.Add((CoopItems.Key, CoopItems.ForJoin()));
            all.Add((CoopPool.Key, CoopPool.ForJoin()));
            all.Add((CoopDoctrines.Key, CoopDoctrines.ForJoin()));
            return all;
        }

        /// <summary>Client: the server sent a faction's troops, the items' unlocks and stocks, the shared skill pool, doctrines, a notice, or the settings.</summary>
        public static void ApplySnapshot(string factionId, string payload)
        {
            if (factionId == SettingsKey)
            {
                if (CoopState.IsClient && Ready)
                    ApplyServerSettings((payload ?? "").Split('\n'), notify: false);
                return;
            }
            if (factionId == CoopNotices.Key)
            {
                CoopNotices.Apply(payload);
                return;
            }

            // Troops, items, the pool and doctrines wait while this game's edits are unanswered.
            if (CoopPending.TryHold(factionId, payload))
                return;
            ApplySnapshotNow(factionId, payload);
        }

        /// <summary>Client: applies a troops, items, pool or doctrines snapshot.</summary>
        internal static void ApplySnapshotNow(string factionId, string payload)
        {

            if (factionId == CoopItems.Key)
                CoopItems.Apply(payload);
            else if (factionId == CoopPool.Key)
                CoopPool.Apply(payload);
            else if (factionId == CoopDoctrines.Key)
                CoopDoctrines.Apply(payload);
            else
                CoopSnapshots.Apply(factionId, payload);
        }

        /// <summary>Every application tick: sends what changed (server).</summary>
        public static void SnapshotTick()
        {
            CoopSnapshots.Tick();
            CoopPending.Tick();
            CoopSnapshots.ClientTick();
            CoopItems.Tick();
            CoopPool.Tick();
            CoopDoctrines.Tick();
            SettingsTick();
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Helpers                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Player's game: the server refused this game's Retinues (here, not in Retinues.Coop.dll,
        /// so the string extractor finds it).
        /// </summary>
        public static string RefusedText =>
            L.S(
                "coop_refused",
                "The server's Retinues does not match this game's; troop edits are off. Install the same Retinues as the server."
            );

        /// <summary>A line in the game's message log (players' games; the server has no screen).</summary>
        private static bool _settingsNoticeShown;

        /// <summary>
        /// A player's game opened the editor's Settings page: says once a session that the server's settings apply,
        /// since a change made there is replaced by the server's value at once.
        /// </summary>
        public static void SettingsPageOpened()
        {
            if (!CoopState.IsClient || _settingsNoticeShown)
                return;
            _settingsNoticeShown = true;
            Notify(
                L.S(
                    "coop_settings_server",
                    "In co-op the server's settings apply, and changes here don't stick. The host changes them in the server's Documents/Retinues/settings.ini, or in ModderLords' Mod settings tab."
                )
            );
        }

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
