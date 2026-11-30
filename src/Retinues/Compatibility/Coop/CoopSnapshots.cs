using System;
using System.Collections.Generic;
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

        // Player's game: the XML last applied per troop id and per faction key. A troop or
        // faction whose XML has not changed since is not applied again: applying is the costly
        // part (about 20 ms a troop), and a snapshot holds the whole faction.
        private static readonly Dictionary<string, string> Applied = new(StringComparer.Ordinal);

        /// <summary>The session ended: forget what was sent and applied.</summary>
        internal static void Reset()
        {
            Changed.Clear();
            LastSent.Clear();
            ToCheck.Clear();
            KnownIds.Clear();
            Applied.Clear();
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
                if (Applied.TryGetValue(id, out var last) && last == xml)
                    continue;

                troop.Deserialize(xml);
                Applied[id] = xml;
                changed = true;
            }

            var factionXml = root.Element("Faction")?.Value;
            if (
                !string.IsNullOrEmpty(factionXml)
                && !(Applied.TryGetValue(key, out var lastFaction) && lastFaction == factionXml)
            )
            {
                faction.Deserialize(factionXml);
                Applied[key] = factionXml;
                changed = true;
            }

            // Troops the faction no longer uses go back to the stub pool, as on the server.
            foreach (var id in before)
            {
                if (ids.Contains(id) || UsedElsewhere(key, id))
                    continue;

                Applied.Remove(id);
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

        /// <summary>
        /// Player's game, before an edit it relays runs here: the faction's troops as they are
        /// now. Pass the result to <see cref="ForgetLocalChanges"/> once the edit has run.
        /// </summary>
        internal static Dictionary<string, string> LocalState(IBaseFaction faction)
        {
            var state = new Dictionary<string, string>(StringComparer.Ordinal);
            if (faction == null || !CoopState.IsClient)
                return state;

            foreach (var troop in TroopsOf(faction))
                state[troop.StringId] = troop.SerializeAll();
            state[KeyOf(faction) ?? ""] = faction.SerializeAll();
            return state;
        }

        /// <summary>
        /// Player's game, after an edit ran here ahead of the server: forgets what was applied
        /// for every troop the edit changed here (and the faction, if it changed), so the
        /// server's next snapshot applies them again, whether the server made the same edit or
        /// refused it.
        /// </summary>
        internal static void ForgetLocalChanges(
            IBaseFaction faction,
            Dictionary<string, string> before
        )
        {
            if (faction == null || before == null)
                return;

            var after = LocalState(faction);
            foreach (var kv in after)
                if (!before.TryGetValue(kv.Key, out var was) || was != kv.Value)
                    Applied.Remove(kv.Key);
            foreach (var id in before.Keys)
                if (!after.ContainsKey(id))
                    Applied.Remove(id);
        }

        private static bool UsedElsewhere(string key, string id)
        {
            foreach (var kv in KnownIds)
                if (kv.Key != key && kv.Value.Contains(id))
                    return true;
            return false;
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
