using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Co-op server: two facts about a player's battle that single player reads from the map event
    /// and the server's map event does not hold.
    /// - Whether it was auto-resolved. The game marks that when the player's scoreboard opens, on
    ///   the player's game; the server runs the rounds itself and its event stays unmarked.
    /// - Which troops a party fielded. The game allocates them as the battle spawns them; in co-op
    ///   the players' games spawn, and tell the server each troop to track for upgrades.
    /// </summary>
    [SafeClass]
    public static class CoopBattles
    {
        private sealed class Facts
        {
            public bool Simulated;
            public readonly Dictionary<(PartyBase, CharacterObject), int> Fielded = [];
        }

        private static ConditionalWeakTable<MapEvent, Facts> _facts = new();
        private static bool _patched;

        /// <summary>The session ended.</summary>
        internal static void Reset() => _facts = new();

        /// <summary>Server: hooks the game's calls that Coop makes for these, once.</summary>
        public static void EnsurePatched()
        {
            if (_patched)
                return;
            _patched = true;
            try
            {
                var harmony = new Harmony("Retinues.CoopBattles");
                // Only a player's auto-resolve runs its rounds through this one.
                harmony.Patch(
                    AccessTools.Method(typeof(MapEvent), "SimulatePlayerEncounterBattle"),
                    prefix: new HarmonyMethod(typeof(CoopBattles), nameof(BeforeSimulatedRound))
                );
                harmony.Patch(
                    AccessTools.Method(
                        typeof(TroopUpgradeTracker),
                        nameof(TroopUpgradeTracker.AddTrackedTroop)
                    ),
                    postfix: new HarmonyMethod(typeof(CoopBattles), nameof(AfterTrackedTroop))
                );
                Log.Info("Co-op: battle XP follows auto-resolve and hideouts on the server.");
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: hooking battle XP failed.");
            }
        }

        private static void BeforeSimulatedRound(MapEvent __instance) =>
            _facts.GetOrCreateValue(__instance).Simulated = true;

        private static void AfterTrackedTroop(PartyBase party, CharacterObject character)
        {
            var mapEvent = party?.MapEvent;
            if (mapEvent?.IsHideoutBattle != true || character == null || character.IsHero)
                return;
            var key = (party, WCharacter.Get(character)?.NonVariantBase()?.Base ?? character);
            var fielded = _facts.GetOrCreateValue(mapEvent).Fielded;
            fielded.TryGetValue(key, out var count);
            fielded[key] = count + 1;
        }

        /// <summary>Whether a player's battle was auto-resolved.</summary>
        internal static bool IsSimulated(MapEvent mapEvent) =>
            mapEvent.IsPlayerSimulation
            || (
                CoopState.IsServer
                && _facts.TryGetValue(mapEvent, out var facts)
                && facts.Simulated
            );

        /// <summary>
        /// Server: how many of a troop a party has fielded in its battle and not lost. Null when
        /// this is not a co-op server.
        /// </summary>
        internal static int? Fielded(MapEventParty party, CharacterObject troop)
        {
            if (!CoopState.IsServer)
                return null;
            var mapEvent = party.Party.MapEvent;
            if (
                mapEvent == null
                || !_facts.TryGetValue(mapEvent, out var facts)
                || !facts.Fielded.TryGetValue((party.Party, troop), out var count)
            )
                return 0;
            return Math.Max(0, count - (party.DiedInBattle?.GetTroopCount(troop) ?? 0));
        }
    }
}
