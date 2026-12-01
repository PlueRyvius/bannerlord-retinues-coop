using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Retinues.Domain;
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
    /// A player-owned faction's troops as the server has them, in the same XML Retinues saves
    /// (<c>SerializeAll</c> of the faction and of each of its troops). The server sends one after
    /// an edit, when a player joins, and when its periodic check sees a faction change (daily
    /// skill points, troops unlocked by a new fief...). A player's game applies it with
    /// <c>Deserialize</c>, as the library import does, and frees stubs the faction stopped using.
    /// </summary>
    [SafeClass]
    public static class CoopSnapshots
    {
        private const string RootName = "RetinuesCoopTroops";

        /// <summary>How often the server looks for factions that changed outside an edit.</summary>
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

        // Server: factions to send on the next tick, and the payload last sent per faction.
        private static readonly HashSet<string> Changed = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> LastSent = new(StringComparer.Ordinal);
        private static DateTime _lastCheck = DateTime.MinValue;

        // Server: owner factions the periodic check still has to look at, one per tick.
        private static readonly Queue<string> ToCheck = new();

        // Player's game: the troop ids each faction had in the last snapshot applied.
        private static readonly Dictionary<string, HashSet<string>> KnownIds = new(
            StringComparer.Ordinal
        );

        /// <summary>The session ended: forget what was sent and applied.</summary>
        internal static void Reset()
        {
            Changed.Clear();
            LastSent.Clear();
            ToCheck.Clear();
            KnownIds.Clear();
            _lastCheck = DateTime.MinValue;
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
                foreach (var faction in OwnerFactions())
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

                var payload = Capture(faction);
                if (LastSent.TryGetValue(key, out var last) && last == payload)
                    continue;

                LastSent[key] = payload;
                broadcast(key, payload);
            }
        }

        /// <summary>Server: every player-owned faction's troops, for a joining player.</summary>
        public static List<(string FactionId, string Payload)> ForJoin()
        {
            var list = new List<(string, string)>();
            foreach (var faction in OwnerFactions())
            {
                var key = KeyOf(faction);
                if (key != null)
                    list.Add((key, Capture(faction)));
            }
            return list;
        }

        private static IEnumerable<IBaseFaction> OwnerFactions()
        {
            foreach (var clan in TroopOwners.Clans)
                if (WClan.Get(clan) is { } w)
                    yield return w;

            foreach (var kingdom in TroopOwners.Kingdoms)
                if (WKingdom.Get(kingdom) is { } w)
                    yield return w;
        }

        private static string Capture(IBaseFaction faction)
        {
            var root = new XElement(RootName);
            Add(root, "Faction", faction.SerializeAll());

            foreach (var troop in TroopsOf(faction))
                Add(root, "Troop", troop.SerializeAll());

            return root.ToString(SaveOptions.DisableFormatting);
        }

        private static void Add(XElement root, string name, string xml)
        {
            if (string.IsNullOrEmpty(xml))
                return;
            root.Add(new XElement(name, new XCData(xml)));
        }

        /// <summary>The faction's custom troops (not heroes, whom Coop syncs), with captains.</summary>
        private static IEnumerable<WCharacter> TroopsOf(IBaseFaction faction)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var troop in faction.Troops)
            {
                if (troop == null || troop.IsHero || !troop.IsCustom)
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

            var changed = false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var el in root.Elements("Troop"))
            {
                var xml = el.Value;
                var id = StringIdOf(xml);
                var troop = string.IsNullOrEmpty(id) ? null : WCharacter.Get(id);
                if (troop == null)
                {
                    Log.Warning($"Co-op: troop '{id}' from the server does not exist here.");
                    continue;
                }

                ids.Add(id);

                // A troop already as the server has it is not applied again: applying is the
                // costly part (about 20 ms a troop), and a snapshot holds the whole faction.
                // Comparing with the troop as it is here, not with what was last applied, also
                // undoes anything this game changed by itself (an edit the server refused, or
                // an option change here).
                if (SameState(troop.SerializeAll(), xml))
                    continue;

                troop.Deserialize(xml);
                changed = true;
            }

            var factionXml = root.Element("Faction")?.Value;
            if (!string.IsNullOrEmpty(factionXml) && !SameState(faction.SerializeAll(), factionXml))
            {
                faction.Deserialize(factionXml);
                changed = true;
            }

            // Troops the faction no longer uses go back to the stub pool, as on the server.
            foreach (var id in before)
            {
                if (ids.Contains(id) || UsedElsewhere(key, id))
                    continue;

                var troop = WCharacter.Get(id);
                if (troop != null && troop.IsCustom && troop.IsActiveStub)
                {
                    troop.IsActiveStub = false;
                    troop.HiddenInEncyclopedia = true;
                    changed = true;
                }
            }
            KnownIds[key] = ids;

            if (!changed)
                return;

            WCharacter.InvalidateTroopSourceCaches();
            RefreshEditor(faction);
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
                _ => null,
            };
        }
    }
}
