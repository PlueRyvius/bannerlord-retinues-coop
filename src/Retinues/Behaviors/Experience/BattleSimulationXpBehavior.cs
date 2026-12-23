using System;
using System.Collections.Generic;
using Retinues.Compatibility.Coop;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Events.Models;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Framework.Behaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace Retinues.Behaviors.Experience
{
    /// <summary>
    /// Awards skill-point XP to player-side custom troops after auto-resolved (simulated) battles.
    ///
    /// Vanilla only routes non-hero troop XP through TroopRoster.AddXpToTroopAtIndex for *manual*
    /// (mission) combat. Simulated kills go through DefaultSkillLevelingManager.OnSimulationCombatKill,
    /// which rewards heroes only and never touches the troop roster, so the AddXpToTroopAtIndex hook
    /// in ExperiencePatches cannot see auto-resolve XP. This behavior synthesizes it: snapshot the
    /// player/enemy line-up at MapEvent start, then pay custom troops an enemy-tier budget on end.
    /// </summary>
    public sealed class BattleSimulationXpBehavior : BaseCampaignBehavior
    {
        // XP weight per enemy "tier unit" (count * (tier + 1)).
        private const float XpPerTier = 2.5f;

        // Snapshots keyed by the live MapEvent and the player whose troops they hold (null in
        // single player), taken at start (before casualties).
        private readonly Dictionary<(MapEvent, Hero), Snapshot> _snapshots = [];

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Lifecycle                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        // Drop any stale battle window from a save taken mid-encounter.
        protected override void OnGameLoadFinished() => BattleXpWindow.Reset();

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                          Start                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        protected override void OnMapEventStarted(MMapEvent mapEvent)
        {
            // With several players (a co-op server) each player's battles are theirs: "the
            // player" is nobody until the handler acts as one, so it runs once as each.
            // Without this a co-op player's battle never opened the battle window, and the XP
            // their troops earned in it counted as daily training (off by default): none.
            if (!TroopOwners.IsMultiplayer)
            {
                StartFor(mapEvent, null);
                return;
            }
            foreach (var hero in TroopOwners.PlayerHeroes)
                using (Player.ActAs(hero))
                    StartFor(mapEvent, hero);
        }

        /// <summary>
        /// Co-op server: Coop starts the event with the player's party alone and adds the other
        /// side afterwards, so the line-up is taken again as parties join, until the rounds start.
        /// Single player's event starts with both sides in, and nothing changes there.
        /// </summary>
        protected override void OnPartyAddedToMapEvent(WParty party)
        {
            var me = party?.Base?.MapEvent;
            if (!TroopOwners.IsMultiplayer || me == null || CoopBattles.IsSimulated(me))
                return;
            var mapEvent = new MMapEvent(me);
            foreach (var hero in TroopOwners.PlayerHeroes)
                using (Player.ActAs(hero))
                    StartFor(mapEvent, hero);
        }

        private void StartFor(MMapEvent mapEvent, Hero owner)
        {
            var me = mapEvent?.Base;
            if (me == null || !mapEvent.IsPlayerInvolved)
                return;

            // Raids are not battles. Their periodic simulation rounds commit troop XP through the
            // same roster hook as combat, so with the battle window open every raid tick minted
            // skill points (hundreds per razed village). Skipping here keeps the window closed
            // (raid XP classifies as Training, off by default) and pays no auto-resolve budget
            // for razing a village.
            if (mapEvent.IsRaid)
                return;

            // Open the battle window for the whole event (mission ticks + aftermath) so the
            // manual-combat XP hook can distinguish battle XP from campaign-map training XP.
            BattleXpWindow.Open(me);

            var playerSide = mapEvent.PlayerSide;
            var enemySide = mapEvent.EnemySide;
            if (playerSide == null || enemySide == null)
                return;

            // Player side: collect custom troops (to credit) and total head-count (to split the budget).
            var customElements = new List<(string TroopId, int Count)>();
            int playerTotalCount = 0;
            bool mainPartyInvolved = false;

            foreach (var party in playerSide.Parties)
            {
                if (party == null)
                    continue;
                if (IsActingPlayersParty(party))
                    mainPartyInvolved = true;

                foreach (var e in party.MemberRoster.Elements)
                {
                    if (e.Number <= 0)
                        continue;
                    var troop = e.Troop;
                    if (troop == null)
                        continue;

                    playerTotalCount += e.Number;
                    if (troop.IsPlayerFactionTroop)
                        customElements.Add((troop.StringId, e.Number));
                }
            }

            if (customElements.Count == 0 || playerTotalCount <= 0)
                return; // No custom troops on the player side, nothing to credit.

            // Enemy side: budget = sum(count * (tier + 1)).
            int enemyBudgetUnits = 0;
            foreach (var party in enemySide.Parties)
            {
                if (party == null)
                    continue;
                foreach (var e in party.MemberRoster.Elements)
                {
                    if (e.Number <= 0)
                        continue;
                    var troop = e.Troop;
                    if (troop == null)
                        continue;
                    int tier = Math.Max(0, troop.Tier);
                    enemyBudgetUnits += e.Number * (tier + 1);
                }
            }

            if (enemyBudgetUnits <= 0)
                return;

            _snapshots[(me, owner)] = new Snapshot
            {
                MainPartyInvolved = mainPartyInvolved,
                PlayerTotalCount = playerTotalCount,
                EnemyBudgetUnits = enemyBudgetUnits,
                CustomElements = customElements,
            };
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                           End                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        protected override void OnMapEventEnded(MMapEvent mapEvent)
        {
            var me = mapEvent?.Base;
            if (me == null)
                return;

            // Close the battle window first, whether or not this event was snapshotted.
            BattleXpWindow.Close(me);

            if (!TroopOwners.IsMultiplayer)
            {
                EndFor(mapEvent, null);
                return;
            }
            foreach (var hero in TroopOwners.PlayerHeroes)
                using (Player.ActAs(hero))
                    EndFor(mapEvent, hero);
        }

        private void EndFor(MMapEvent mapEvent, Hero owner)
        {
            var me = mapEvent.Base;
            if (!_snapshots.TryGetValue((me, owner), out var snap))
                return;
            _snapshots.Remove((me, owner));

            // Manual player battles award XP through the mission AddXpToTroopAtIndex hook; only handle
            // simulated (auto-resolve) outcomes here so we never double-count.
            if (snap.MainPartyInvolved && !CoopBattles.IsSimulated(me))
                return;

            float budget = snap.EnemyBudgetUnits * XpPerTier;
            if (budget <= 0f || snap.PlayerTotalCount <= 0)
                return;

            var party = Player.Party?.PartyBase;

            foreach (var (troopId, count) in snap.CustomElements)
            {
                int share = (int)Math.Round(budget * (double)count / snap.PlayerTotalCount);
                if (share <= 0)
                    continue;

                var wc = WCharacter.Get(troopId);
                if (wc == null)
                    continue;

                // Feeds the same skill-point conversion the manual-combat XP hook uses; tagged as
                // auto-resolve so its own settings toggle governs it.
                SkillPointExperienceGain.ApplyXpToSkillPointProgress(
                    wc,
                    party,
                    share,
                    SkillXpSource.AutoResolve
                );
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Internals                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Whether the party is the acting player's own: the main party in single player, the
        /// acting player's party on a co-op server (whose main party is the server's hero).
        /// </summary>
        private static bool IsActingPlayersParty(WParty party) =>
            party.IsMainParty
            || (TroopOwners.IsMultiplayer && party.Base != null && party.Base == Player.Party?.Base);

        private sealed class Snapshot
        {
            public bool MainPartyInvolved;
            public int PlayerTotalCount;
            public int EnemyBudgetUnits;
            public List<(string TroopId, int Count)> CustomElements;
        }
    }
}
