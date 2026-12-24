using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Retinues.Domain;
using Retinues.Domain.Characters.Helpers;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using Retinues.Editor.Events;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// A faction's troops as the server has them, in the same XML Retinues saves
    /// (<c>SerializeAll</c> of the faction and of each of its troops). The server sends one after
    /// an edit, when a player joins, and when its periodic check sees a faction change (daily
    /// skill points, troops unlocked by a new fief...). A player's game applies it with
    /// <c>Deserialize</c>, as the library import does, and frees stubs the faction stopped using.
    ///
    /// A joining player gets every faction whole. After that the server sends only what changed
    /// since its last send of that faction: the faction if it changed, the troops that changed, and
    /// the ids of every troop the faction has. A player's game keeps the server's latest XML of
    /// each troop, so it can still put back a troop it changed by itself that the server did not
    /// send again.
    /// </summary>
    [SafeClass]
    public static class CoopSnapshots
    {
        private const string RootName = "RetinuesCoopTroops";

        /// <summary>How often the server looks for factions that changed outside an edit.</summary>
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

        // Server: factions to send on the next tick, and what was last sent per faction.
        private static readonly HashSet<string> Changed = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Captured> LastSent = new(StringComparer.Ordinal);

        /// <summary>A faction as captured: its XML, and each troop's XML in order.</summary>
        private sealed class Captured
        {
            public string Faction;
            public readonly List<(string Id, string Xml)> Troops = [];
        }

        private static DateTime _lastCheck = DateTime.MinValue;

        // Server: owner factions the periodic check still has to look at, one per tick.
        private static readonly Queue<string> ToCheck = new();

        // Player's game: the troop ids each faction had in the last snapshot applied.
        private static readonly Dictionary<string, HashSet<string>> KnownIds = new(
            StringComparer.Ordinal
        );

        // Player's game: the server's latest XML per troop id and per faction key.
        private static readonly Dictionary<string, string> ServerXml = new(StringComparer.Ordinal);

        // Player's game: when it last asked for every faction whole, and whether it should again.
        private static DateTime _lastResync = DateTime.MinValue;
        private static bool _resyncWanted;
        private static readonly TimeSpan ResyncEvery = TimeSpan.FromSeconds(2);

        /// <summary>The session ended: forget what was sent and applied.</summary>
        internal static void Reset()
        {
            Changed.Clear();
            LastSent.Clear();
            ToCheck.Clear();
            KnownIds.Clear();
            ServerXml.Clear();
            _lastCheck = DateTime.MinValue;
            _lastResync = DateTime.MinValue;
            _resyncWanted = false;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Server                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Server: send this faction's troops on the next tick.</summary>
        public static void MarkChanged(IBaseFaction faction)
        {
            var key = KeyOf(faction);
            if (key != null)
                Changed.Add(key);
        }

        /// <summary>Server, every application tick: sends the factions that changed.</summary>
        public static void Tick()
        {
            var broadcast = CoopBridge.Broadcast;
            if (broadcast == null || !CoopState.IsServer || Campaign.Current == null)
                return;

            // The periodic check looks at one faction per tick, so its cost (a full capture,
            // ~5 to 20 ms a faction) never adds up in one frame however many players there are.
            if (ToCheck.Count == 0 && DateTime.UtcNow - _lastCheck > CheckEvery)
            {
                _lastCheck = DateTime.UtcNow;
                foreach (var faction in SyncedFactions())
                {
                    var key = KeyOf(faction);
                    if (key != null)
                        ToCheck.Enqueue(key);
                }
            }

            if (ToCheck.Count > 0)
                Changed.Add(ToCheck.Dequeue());

            if (Changed.Count == 0)
                return;

            var keys = Changed.ToList();
            Changed.Clear();
            foreach (var key in keys)
            {
                var faction = FactionOf(key);
                if (faction == null)
                    continue;

                var now = Capture(faction);
                LastSent.TryGetValue(key, out var last);
                var payload = last == null ? Whole(now) : Delta(last, now);
                if (payload == null)
                    continue;

                LastSent[key] = now;
                broadcast(key, payload);
            }
        }

        /// <summary>Server: every synced faction's troops, for a joining player.</summary>
        public static List<(string FactionId, string Payload)> ForJoin()
        {
            var list = new List<(string, string)>();
            foreach (var faction in SyncedFactions())
            {
                var key = KeyOf(faction);
                if (key != null)
                    list.Add((key, Whole(Capture(faction))));
            }
            return list;
        }

        /// <summary>
        /// Every faction whose troops players' games need from the server: player-owned clans and
        /// kingdoms, and any other clan, kingdom or culture that holds custom troops (AI clans'
        /// House Guard / House Champion / King's Guard retinues, culture troops changed on the
        /// server, vanilla culture troops edited with Retinues). A faction sent before stays in, so
        /// a player's game also learns when it drops its last custom troop.
        /// </summary>
        private static IEnumerable<IBaseFaction> SyncedFactions()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var clan in TroopOwners.Clans)
                if (WClan.Get(clan) is { } w && seen.Add(KeyOf(w)))
                    yield return w;

            foreach (var kingdom in TroopOwners.Kingdoms)
                if (WKingdom.Get(kingdom) is { } w && seen.Add(KeyOf(w)))
                    yield return w;

            foreach (var w in WClan.All)
                if (w != null && Wanted(w, seen))
                    yield return w;

            foreach (var w in WKingdom.All)
                if (w != null && Wanted(w, seen))
                    yield return w;

            foreach (var w in WCulture.All)
                if (w != null && Wanted(w, seen))
                    yield return w;
        }

        private static bool Wanted(IBaseFaction faction, HashSet<string> seen)
        {
            var key = KeyOf(faction);
            if (key == null || seen.Contains(key))
                return false;
            if (!LastSent.ContainsKey(key) && !HasSyncedTroops(faction))
                return false;
            seen.Add(key);
            return true;
        }

        private static bool HasSyncedTroops(IBaseFaction faction)
        {
            try
            {
                foreach (var troop in faction.Troops)
                    if (Synced(troop))
                        return true;
            }
            catch (Exception e)
            {
                Log.Debug($"Co-op: troops of '{faction.StringId}' unreadable: {e.Message}");
            }
            return false;
        }

        private static Captured Capture(IBaseFaction faction)
        {
            var troops = TroopsOf(faction).ToList();
            foreach (var troop in troops)
                RefreshMountRequirement(troop);

            var captured = new Captured { Faction = faction.SerializeAll() };
            foreach (var troop in troops)
                captured.Troops.Add((troop.StringId, troop.SerializeAll()));
            return captured;
        }

        /// <summary>
        /// The horse a mounted retinue's upgrade needs depends on the troops that convert into it,
        /// and is worked out only when those are looked up (the party screen, the editor), which a
        /// server rarely does. It would send the answer from before the faction had its own trees.
        /// Players' games never work it out themselves (WCharacter.UpdateItemRequirementsFromSources).
        /// </summary>
        private static void RefreshMountRequirement(WCharacter troop)
        {
            try
            {
                if (
                    troop.IsRetinue
                    && UpgradeRequirementHelper.GetBestBattleMountKey(troop)
                        != UpgradeItemRequirementKey.None
                )
                    troop.RefreshConversionLinks();
            }
            catch (Exception e)
            {
                Log.Debug($"Co-op: horse requirement of '{troop.StringId}' not refreshed: {e.Message}");
            }
        }

        /// <summary>The whole faction, as a joining player gets it.</summary>
        private static string Whole(Captured c)
        {
            var root = new XElement(RootName);
            Add(root, "Faction", c.Faction);
            foreach (var (_, xml) in c.Troops)
                Add(root, "Troop", xml);
            return root.ToString(SaveOptions.DisableFormatting);
        }

        /// <summary>What changed since <paramref name="last"/>, or null when nothing did.</summary>
        private static string Delta(Captured last, Captured now)
        {
            var before = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, xml) in last.Troops)
                before[id] = xml;

            var root = new XElement(RootName, new XAttribute("delta", "1"));
            var changed = false;
            var sameIds = last.Troops.Count == now.Troops.Count;

            if (now.Faction != last.Faction)
            {
                Add(root, "Faction", now.Faction);
                changed = true;
            }

            foreach (var (id, xml) in now.Troops)
            {
                if (before.TryGetValue(id, out var was) && was == xml)
                    continue;
                if (!before.ContainsKey(id))
                    sameIds = false;
                Add(root, "Troop", xml);
                changed = true;
            }

            if (!changed && sameIds)
                return null;

            root.Add(new XElement("Ids", string.Join(",", now.Troops.Select(t => t.Id))));
            return root.ToString(SaveOptions.DisableFormatting);
        }

        private static void Add(XElement root, string name, string xml)
        {
            if (string.IsNullOrEmpty(xml))
                return;
            root.Add(new XElement(name, new XCData(xml)));
        }

        /// <summary>
        /// Whether a troop goes in snapshots: every custom troop, and every vanilla troop changed by
        /// Retinues (a culture tree edited with the universal editor, often in single player before
        /// the save was hosted). Heroes are left out: Coop syncs them. A vanilla troop's edits are
        /// in the save, but nothing else puts them back on a player's game that loses them.
        /// </summary>
        private static bool Synced(WCharacter troop) =>
            troop != null && !troop.IsHero && (troop.IsCustom || troop.IsEdited);

        /// <summary>The faction's synced troops (see <see cref="Synced"/>), with captains.</summary>
        private static IEnumerable<WCharacter> TroopsOf(IBaseFaction faction)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var troop in faction.Troops)
            {
                if (!Synced(troop))
                    continue;

                if (seen.Add(troop.StringId))
                    yield return troop;

                var captain = troop.Captain;
                if (captain != null && seen.Add(captain.StringId))
                    yield return captain;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Player's game                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Player's game: applies a faction's troops from the server.</summary>
        public static void Apply(string key, string payload)
        {
            if (!CoopState.IsClient)
                return;

            var faction = FactionOf(key);
            if (faction == null)
            {
                Log.Warning($"Co-op: troops for unknown faction '{key}'.");
                return;
            }

            XElement root;
            try
            {
                root = XElement.Parse(payload ?? "");
            }
            catch (Exception e)
            {
                Log.Warning($"Co-op: unreadable troops for '{key}': {e.Message}");
                return;
            }

            // Troops the faction used before this snapshot: those last applied, and any this game
            // added by itself while an edit went to the server.
            var before = new HashSet<string>(StringComparer.Ordinal);
            if (KnownIds.TryGetValue(key, out var known))
                before.UnionWith(known);
            foreach (var troop in TroopsOf(faction))
                before.Add(troop.StringId);

            // The server's latest XML: what this snapshot sent, else what an earlier one did.
            var delta = (string)root.Attribute("delta") == "1";
            var ids = new List<string>();
            foreach (var el in root.Elements("Troop"))
            {
                var xml = el.Value;
                var id = StringIdOf(xml);
                if (string.IsNullOrEmpty(id))
                    continue;
                ServerXml[id] = xml;
                if (!delta)
                    ids.Add(id);
            }
            if (delta)
                foreach (var id in (root.Element("Ids")?.Value ?? "").Split(','))
                    if (!string.IsNullOrEmpty(id))
                        ids.Add(id);

            var factionXml = root.Element("Faction")?.Value;
            if (!string.IsNullOrEmpty(factionXml))
                ServerXml[key] = factionXml;

            // A troop that shares its skills or equipment with another (see CoopSkillContainers) would take
            // that troop's skills or gear when it is applied after this one: separate them first.
            var separated = CoopSkillContainers.Separate(ids.Select(WCharacter.Get));

            var changed = separated > 0;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                var troop = WCharacter.Get(id);
                if (troop == null)
                {
                    Log.Warning($"Co-op: troop '{id}' from the server does not exist here.");
                    continue;
                }
                used.Add(id);

                // Never sent here whole (cannot happen after a join): ask for every faction.
                if (!ServerXml.TryGetValue(id, out var xml))
                {
                    RequestResync();
                    continue;
                }

                // A troop already as the server has it is not applied again: applying is the
                // costly part (about 20 ms a troop). Comparing with the troop as it is here
                // also puts back anything this game changed by itself (an edit the server
                // refused, or an option change here), whether or not the server sent it again.
                if (SameState(troop.SerializeAll(), xml))
                    continue;

                troop.Deserialize(xml);
                changed = true;
            }

            if (
                ServerXml.TryGetValue(key, out var serverFaction)
                && !SameState(faction.SerializeAll(), serverFaction)
            )
            {
                faction.Deserialize(serverFaction);
                changed = true;
            }

            // Troops the faction no longer uses go back to the stub pool, as on the server.
            foreach (var id in before)
            {
                if (used.Contains(id) || UsedElsewhere(key, id))
                    continue;

                ServerXml.Remove(id);
                var troop = WCharacter.Get(id);
                if (troop != null && troop.IsCustom && troop.IsActiveStub)
                {
                    troop.IsActiveStub = false;
                    troop.HiddenInEncyclopedia = true;
                    changed = true;
                }
            }
            KnownIds[key] = used;

            if (!changed)
                return;

            WCharacter.InvalidateTroopSourceCaches();
            RefreshEditor(faction);
        }

        /// <summary>
        /// Player's game: asks the server for every faction whole, at most every two seconds (a
        /// request inside that time goes out when it ends).
        /// </summary>
        internal static void RequestResync()
        {
            if (!CoopState.IsClient)
                return;
            _resyncWanted = true;
            ClientTick();
        }

        /// <summary>Player's game, every application tick: sends a resync that had to wait.</summary>
        internal static void ClientTick()
        {
            if (!_resyncWanted || DateTime.UtcNow - _lastResync < ResyncEvery)
                return;
            var request = CoopBridge.RequestSnapshots;
            if (request == null)
                return;

            _resyncWanted = false;
            _lastResync = DateTime.UtcNow;
            request();
        }

        private static bool UsedElsewhere(string key, string id)
        {
            foreach (var kv in KnownIds)
                if (kv.Key != key && kv.Value.Contains(id))
                    return true;
            return false;
        }

        /// <summary>
        /// Whether two serialized wrappers hold the same state. The server (.NET) and a
        /// player's game (.NET Framework) write the same state differently: attributes in another
        /// order, doubles with another number of digits, and another name for the same enum
        /// value. So this compares values, not text.
        /// </summary>
        internal static bool SameState(string a, string b)
        {
            if (a == b)
                return true;
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            try
            {
                return Canonical(a) == Canonical(b);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>One "path=value" line per element and XML attribute, sorted.</summary>
        private static string Canonical(string xml)
        {
            var lines = new List<string>();
            Walk(XElement.Parse(xml), "", lines);
            lines.Sort(StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        private static void Walk(XElement el, string path, List<string> lines)
        {
            foreach (var attr in el.Attributes())
                lines.Add(path + "/@" + attr.Name.LocalName + "=" + Value(attr.Value));

            if (!el.HasElements)
            {
                lines.Add(path + "=" + Value(el.Value));
                return;
            }

            // Children keep their place among siblings of the same name (lists stay ordered).
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var child in el.Elements())
            {
                var name = child.Name.LocalName;
                seen.TryGetValue(name, out var n);
                seen[name] = ++n;
                Walk(child, path + "/" + name + "[" + n + "]", lines);
            }
        }

        // FormationClass.Unset == NumberOfAllFormations; each runtime prints a different one.
        private static readonly Dictionary<string, string> EnumAliases = new(StringComparer.Ordinal)
        {
            ["NumberOfAllFormations"] = "Unset",
        };

        private static string Value(string v)
        {
            v = v?.Trim() ?? "";
            if (EnumAliases.TryGetValue(v, out var alias))
                return alias;
            if (
                v.Length > 0
                && v.IndexOf('.') >= 0
                && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            )
                return d.ToString("R", CultureInfo.InvariantCulture);
            return v;
        }

        private static string StringIdOf(string xml)
        {
            // The root element's stringId attribute, without parsing the whole troop.
            const string Attr = " stringId=\"";
            var end = xml?.IndexOf('>') ?? -1;
            var at = end < 0 ? -1 : xml.IndexOf(Attr, 0, end, StringComparison.Ordinal);
            if (at >= 0)
            {
                var from = at + Attr.Length;
                var to = xml.IndexOf('"', from);
                if (to > from)
                    return xml.Substring(from, to - from);
            }

            try
            {
                return (string)XElement.Parse(xml).Attribute("stringId");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Redraws the editor when it shows the faction that changed.</summary>
        private static void RefreshEditor(IBaseFaction faction)
        {
            try
            {
                var state = EditorState.Instance;
                if (state?.Faction == null || state.Faction.StringId != faction.StringId)
                    return;

                // A captain made here may have taken another stub than the server's: move the
                // selection to the server's one, or every edit of it would be refused.
                var selected = state.Character;
                if (
                    selected?.IsCaptain == true
                    && selected.CaptainBase is { } owner
                    && owner.Captain?.StringId != selected.StringId
                )
                    state.Character = owner.Captain ?? owner;

                EventManager.Fire(UIEvent.Faction);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: editor refresh failed.");
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                          Keys                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private static string KeyOf(IBaseFaction faction) =>
            faction switch
            {
                WClan c => "clan:" + c.StringId,
                WKingdom k => "kingdom:" + k.StringId,
                WCulture u => "culture:" + u.StringId,
                _ => null,
            };

        private static IBaseFaction FactionOf(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;

            var cut = key.IndexOf(':');
            if (cut <= 0)
                return null;

            var id = key.Substring(cut + 1);
            return key.Substring(0, cut) switch
            {
                "clan" => WClan.Get(id),
                "kingdom" => WKingdom.Get(id),
                "culture" => WCulture.Get(id),
                _ => null,
            };
        }
    }
}
