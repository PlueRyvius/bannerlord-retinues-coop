using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using Retinues.Editor.MVC.Pages.Equipment.Controllers;
using Retinues.Editor.MVC.Pages.Library.Services;
using Retinues.Editor.MVC.Shared.Controllers;
using Retinues.Editor.MVC.Shared.Controllers.Helpers;
using Retinues.Framework.Runtime;
using Retinues.Interface.Services;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Editor actions in co-op. A player's game runs an edit as usual, recording the answers given
    /// to its pop-ups, and sends the action's name, its argument, the editor's selection and those
    /// answers to the server. The server checks the player may edit that faction, selects the same
    /// faction, troop, equipment set and slot in a Player-mode editor state, and runs the same
    /// action as that player, with the action's own conditions deciding and the pop-ups answered
    /// from the recording. Its snapshot then replaces what the player's game did by itself.
    ///
    /// Wire format of an action's arguments (part of <see cref="CoopBridge.ProtocolVersion"/>):
    /// faction kind ("clan" | "kingdom"), faction id, troop id, equipment set index (-1 = none),
    /// slot, batch size, the action's argument, then the pop-up answers.
    /// </summary>
    [SafeClass]
    public static class CoopActions
    {
        private const int AnswersStart = 7;

        /// <summary>
        /// Pastes this game's clipboard, which the server doesn't have: the clipboard goes in the
        /// argument's place (the action's own argument is unused).
        /// </summary>
        private const string PasteAction = "PasteEquipment";

        /// <summary>
        /// Imports a file from this game's troop library, which the server doesn't have: the
        /// file's contents go in the argument's place, and the server imports them as that player,
        /// then checks and charges them (<see cref="ImportRules"/>).
        /// </summary>
        private const string ImportAction = "ImportLibraryItem";

        /// <summary>
        /// Off in co-op: presets are the host's (applied on the server), and a purge would wipe
        /// every player's troops.
        /// (Acquiring a doctrine and a library import are relayed: each player clan has its own
        /// doctrines, and an import is checked and charged on the server.)
        /// </summary>
        private static readonly HashSet<string> Off = new(StringComparer.Ordinal)
        {
            "ApplyDefaultPreset",
            "ApplyFreeformPreset",
            "ApplyRealisticPreset",
            "CustomPreset",
            "PurgeAll",
        };

        /// <summary>The settings presets: in co-op the host applies them on the server.</summary>
        private static readonly HashSet<string> Presets = new(StringComparer.Ordinal)
        {
            "ApplyDefaultPreset",
            "ApplyFreeformPreset",
            "ApplyRealisticPreset",
            "CustomPreset",
        };

        /// <summary>
        /// Change only what this game shows or keeps on its own disk (selection, preview, clipboard,
        /// exports, the troop library, bug reports): run here and never sent.
        /// </summary>
        private static readonly HashSet<string> Local = new(StringComparer.Ordinal)
        {
            "SelectNextSet",
            "SelectPrevSet",
            "SetPreviewMode",
            "ShowStatistics",
            "CopyEquipment",
            "SelectLeftBannerPopup",
            "SelectRightBannerPopup",
            "Export",
            "CreateBugReport",
            "DeleteLibraryItem",
            "EditLibraryItem",
            "ExportNpcCharactersMod",
            "OpenManual",
            "SetShowCrafted",
        };

        /// <summary>
        /// Edits that in preview mode change only the previewed copy of the equipment.
        /// </summary>
        private static readonly HashSet<string> Previewed = new(StringComparer.Ordinal)
        {
            "EquipItem",
            "UnequipItem",
            PasteAction,
        };

        private const string CaptainModeAction = "ToggleCaptainMode";

        /// <summary>
        /// Player's game: whether the action, as the editor stands now, changes only what this game
        /// shows. Captain mode makes a captain when the troop has none; otherwise it only switches
        /// between the troop and its captain.
        /// </summary>
        private static bool StaysHere(IControllerAction action)
        {
            if (Local.Contains(action.Name))
                return true;

            if (Previewed.Contains(action.Name))
                return PreviewController.IsPreviewing;

            return action.Name == CaptainModeAction
                && EditorState.Instance?.Character is { } troop
                && (troop.IsCaptain || troop.HasCaptain);
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Player's game                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Player's game: greys out every edit the server would refuse because this player does
        /// not lead the clan (or rule the kingdom) whose troops the editor shows. Players can
        /// share a clan in co-op; only its leader changes its troops and doctrines.
        /// </summary>
        internal static TextObject Gate(IControllerAction action)
        {
            if (!CoopState.IsClient || action == null || StaysHere(action))
                return null;

            var hero = Hero.MainHero;
            switch (EditorState.Instance?.Faction)
            {
                // A ruler can look at a vassal clan's troops, but not change them.
                case WClan c when c.Base != null && hero != null && c.Base != hero.Clan:
                    return L.T(
                        "coop_own_troops_only",
                        "In co-op you can edit only the troops of the clan you lead, and your kingdom's as its ruler."
                    );
                case WClan c when c.Base != null && hero != null && c.Base.Leader != hero:
                    return L.T(
                        "coop_clan_leader_only",
                        "Only your clan's leader can change its troops and doctrines."
                    );
                case WKingdom k when k.Base != null && hero != null && k.Base.Leader != hero:
                    return L.T(
                        "coop_kingdom_ruler_only",
                        "Only the kingdom's ruler can change its troops."
                    );
                default:
                    return null;
            }
        }

        /// <summary>The editor hook on a player's game; does nothing outside a session.</summary>
        internal sealed class ClientRelay : ControllerActions.IRelay
        {
            public bool TryBegin(IControllerAction action, object arg, out IDisposable scope)
            {
                scope = null;
                if (!CoopState.IsClient || StaysHere(action))
                    return true;

                if (Off.Contains(action.Name))
                {
                    CoopBridge.Notify(
                        Presets.Contains(action.Name)
                            ? L.S(
                                "coop_presets_host",
                                "In co-op the host sets the rules: presets are applied on the server, from the host's launcher."
                            )
                            : L.S(
                                "coop_action_off",
                                "This is off in co-op; the server's settings apply."
                            )
                    );
                    return false;
                }

                // The editor skips an action's reasons while no troop is selected, the gate too.
                var gated = Gate(action);
                if (gated != null)
                {
                    CoopBridge.Notify(gated.ToString());
                    return false;
                }

                if (!CoopBridge.Ready || CoopBridge.SendAction == null)
                {
                    CoopBridge.Notify(
                        L.S(
                            "coop_not_ready",
                            "The server has not accepted Retinues on this game yet; troop edits are off."
                        )
                    );
                    return false;
                }

                var state = EditorState.Instance;
                if (state.Mode != EditorMode.Player || !TryContext(state, out var context))
                {
                    CoopBridge.Notify(
                        L.S(
                            "coop_own_troops_only",
                            "In co-op you can edit only the troops of the clan you lead, and your kingdom's as its ruler."
                        )
                    );
                    return false;
                }

                string encoded;
                if (action.Name == ImportAction)
                {
                    if (!TryReadImport(arg as ExportLibrary.Entry, out encoded))
                        return false;
                }
                else if (!TryEncode(arg, out encoded))
                {
                    Log.Warning($"Co-op: cannot send '{action.Name}' ({arg?.GetType().Name}).");
                    return false;
                }

                if (action.Name == PasteAction)
                    encoded = ClipboardController.ExportClipboard();

                context.Add(encoded);
                var name = action.Name;
                scope = Inquiries.Record(answers =>
                {
                    // A cancelled pop-up changed nothing here, so nothing goes to the server, which
                    // might not ask (an item now in stock needs no purchase) and go ahead.
                    if (!Inquiries.IsCancelled(answers))
                        CoopBridge.Send(name, [.. context, .. answers]);
                });
                return true;
            }
        }

        private static bool TryContext(EditorState state, out List<string> context)
        {
            context = null;

            string kind;
            switch (state.Faction)
            {
                case WClan:
                    kind = "clan";
                    break;
                case WKingdom:
                    kind = "kingdom";
                    break;
                default:
                    return false;
            }

            var character = state.Character;
            var equipments = character?.Equipments;
            var setIndex =
                equipments == null || state.Equipment == null
                    ? -1
                    : equipments.IndexOf(state.Equipment);

            context =
            [
                kind,
                state.Faction.StringId ?? "",
                character?.StringId ?? "",
                Int(setIndex),
                Int((int)state.Slot),
                Int(InputHelper.BatchInput()),
            ];
            return true;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Server                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Server: runs a player's action as their hero. Returns whether it ran, with a line for
        /// the player when it did not.
        /// </summary>
        public static (bool Ok, string Message) Run(Hero hero, string name, IList<string> a)
        {
            if (Off.Contains(name) || Local.Contains(name))
                return (false, L.S("coop_not_on_server", "That is not done on the server."));

            var action = ControllerActions.Find(name);
            if (action == null)
                return (
                    false,
                    L.T("coop_action_unknown", "The server's Retinues has no '{NAME}' action.")
                        .SetTextVariable("NAME", name)
                        .ToString()
                );

            if (a == null || a.Count < AnswersStart)
                return (false, L.S("coop_edit_incomplete", "The edit arrived incomplete."));

            IBaseFaction faction = a[0] switch
            {
                "clan" => WClan.Get(a[1]),
                "kingdom" => WKingdom.Get(a[1]),
                _ => null,
            };
            var raw = faction switch
            {
                WClan c => (IFaction)c.Base,
                WKingdom k => k.Base,
                _ => null,
            };
            if (raw == null)
                return (
                    false,
                    L.S("coop_faction_missing", "That clan or kingdom was not found on the server.")
                );

            if (!TroopOwners.CanEdit(hero, raw))
                return (
                    false,
                    L.S(
                        "coop_own_troops_only",
                        "In co-op you can edit only the troops of the clan you lead, and your kingdom's as its ruler."
                    )
                );

            WCharacter character = null;
            if (!string.IsNullOrEmpty(a[2]))
            {
                character = WCharacter.Get(a[2]);
                if (!IsTroopOf(faction, character))
                    return (
                        false,
                        L.S("coop_troop_not_yours", "That troop is not one of yours on the server.")
                    );
            }

            using (Player.ActAs(hero))
            {
                // The editor's selection, as on the player's screen.
                EditorState.Reset(EditorLaunchArgs.Player(faction, character));
                var state = EditorState.Instance;
                var equipments = character?.Equipments;
                var setIndex = ParseInt(a[3], -1);
                if (equipments != null && setIndex >= 0 && setIndex < equipments.Count)
                    state.Equipment = equipments[setIndex];
                state.Slot = (EquipmentIndex)ParseInt(a[4], (int)EquipmentIndex.Weapon0);

                var isPaste = name == PasteAction;
                using var clipboard = isPaste ? ClipboardController.UseClipboard(a[6]) : null;

                var isImport = name == ImportAction;
                using var import = isImport ? ImportFile.From(a[6]) : null;

                object arg = isImport ? import.Entry : true;
                if (isImport && arg == null)
                    return (
                        false,
                        L.S("coop_import_unreadable", "The server could not read that import.")
                    );
                if (!isPaste && !isImport && !TryDecode(action.ArgType, a[6], out arg))
                    return (
                        false,
                        L.S("coop_edit_unreadable", "The server could not read that edit.")
                    );

                var reason = action.Reason(arg);
                if (reason != null)
                    return (false, reason.ToString());

                bool ok;
                bool missed;
                using (InputHelper.Force(Math.Max(1, ParseInt(a[5], 1))))
                using (Inquiries.Replay(a.Skip(AnswersStart)))
                {
                    ok = action.Execute(arg);
                    missed = Inquiries.ReplayMissedAnswer;
                }

                var refused = isImport ? ImportRules.TakeRefusal() : null;
                if (refused != null)
                    return (false, refused.ToString());

                // A question the player's game did not ask counts as cancelled: the edit it made is not
                // made here, so its game must take the server's troops back.
                if (!ok || missed)
                    return (false, L.S("coop_edit_not_made", "The server did not make that edit."));
            }

            CoopSnapshots.MarkChanged(faction);
            return (true, null);
        }

        /// <summary>
        /// Whether a troop is one of the faction's. A captain variant is in no roster, so it
        /// counts when it is the captain of a troop that is.
        /// </summary>
        private static bool IsTroopOf(IBaseFaction faction, WCharacter troop)
        {
            if (troop == null)
                return false;

            var id = troop.StringId;
            if (troop.IsCaptain)
            {
                var owner = troop.CaptainBase;
                if (owner == null || owner.Captain?.StringId != id)
                    return false;
                id = owner.StringId;
            }

            return faction.Troops.Any(t => t?.StringId == id);
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Arguments                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Player's game: the contents of the library file an import uses.</summary>
        private static bool TryReadImport(ExportLibrary.Entry entry, out string text)
        {
            text = null;
            try
            {
                if (entry == null || !File.Exists(entry.FilePath))
                    return false;
                text = File.ReadAllText(entry.FilePath);
                return true;
            }
            catch (Exception e)
            {
                Log.Warning("Co-op: cannot read the import file: " + e.Message);
                return false;
            }
        }

        /// <summary>Server: a player's import file, written to a temporary file while it runs.</summary>
        private sealed class ImportFile : IDisposable
        {
            public ExportLibrary.Entry Entry { get; private set; }
            private string _path;

            public static ImportFile From(string contents)
            {
                var file = new ImportFile();
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "RetinuesCoopImports");
                    Directory.CreateDirectory(dir);
                    file._path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".xml");
                    File.WriteAllText(file._path, contents ?? "");
                    if (ExportLibrary.TryRead(file._path, out var entry))
                        file.Entry = entry;
                }
                catch (Exception e)
                {
                    Log.Warning("Co-op: cannot stage a player's import: " + e.Message);
                }
                return file;
            }

            public void Dispose()
            {
                try
                {
                    if (_path != null && File.Exists(_path))
                        File.Delete(_path);
                }
                catch (Exception) { }
            }
        }

        private static bool TryEncode(object arg, out string text)
        {
            switch (arg)
            {
                case null:
                    text = "";
                    return true;
                case bool b:
                    text = b ? "1" : "0";
                    return true;
                case int i:
                    text = Int(i);
                    return true;
                case Enum e:
                    text = Int(Convert.ToInt32(e, CultureInfo.InvariantCulture));
                    return true;
                case string s:
                    text = s;
                    return true;
                case WCharacter c:
                    text = c.StringId ?? "";
                    return true;
                case WItem item:
                    text = item.StringId ?? "";
                    return true;
                case Doctrine doctrine:
                    text = doctrine.Id;
                    return true;
                case MBObjectBase mbo:
                    text = mbo.StringId ?? "";
                    return true;
                default:
                    text = null;
                    return false;
            }
        }

        private static bool TryDecode(Type type, string text, out object value)
        {
            value = null;
            if (type == typeof(object))
                return string.IsNullOrEmpty(text);
            if (type == typeof(bool))
            {
                value = text == "1";
                return true;
            }
            if (type == typeof(int))
            {
                value = ParseInt(text, 0);
                return true;
            }
            if (type.IsEnum)
            {
                value = Enum.ToObject(type, ParseInt(text, 0));
                return true;
            }
            if (type == typeof(string))
            {
                value = text;
                return true;
            }
            if (string.IsNullOrEmpty(text))
                return !type.IsValueType;
            if (type == typeof(WCharacter))
            {
                value = WCharacter.Get(text);
                return value != null;
            }
            if (type == typeof(WItem))
            {
                value = WItem.Get(text);
                return value != null;
            }
            if (type == typeof(Doctrine))
            {
                value = Doctrine.Get(text);
                return value != null;
            }
            if (typeof(MBObjectBase).IsAssignableFrom(type))
            {
                value = GetObject(type, text);
                return value != null;
            }
            return false;
        }

        private static MethodInfo _getObject;

        private static object GetObject(Type type, string id)
        {
            var manager = MBObjectManager.Instance;
            if (manager == null)
                return null;

            _getObject ??= typeof(MBObjectManager)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                    m.Name == "GetObject"
                    && m.IsGenericMethodDefinition
                    && m.GetParameters() is var p
                    && p.Length == 1
                    && p[0].ParameterType == typeof(string)
                );

            return _getObject?.MakeGenericMethod(type).Invoke(manager, [id]);
        }

        private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static int ParseInt(string text, int fallback) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
                ? v
                : fallback;
    }
}
