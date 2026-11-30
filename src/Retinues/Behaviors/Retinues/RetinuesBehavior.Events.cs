using System.Collections.Generic;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Events.Models;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Domain.Settlements.Wrappers;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;

namespace Retinues.Behaviors.Retinues
{
    public partial class RetinuesBehavior
    {
        /// <summary>
        /// Ensures the player has a default retinue and unlocks their culture's retinue on game start.
        /// </summary>
        protected override void OnGameLoadFinished()
        {
            EnsureDefaultRetinuesForPlayers();
            ScrubRetinueUpgradeTargets();
        }

        /// <summary>
        /// Runs the action once for each player (only the main hero in single player), with
        /// <see cref="Player"/> resolving to that player's hero, as troop unlocks do.
        /// </summary>
        private static void ForEachPlayer(System.Action action)
        {
            foreach (var hero in TroopOwners.PlayerHeroes)
            {
                using (Player.ActAs(hero))
                    action();
            }
        }

        /// <summary>
        /// Gives every player's clan, and the kingdom each player rules, its default retinue.
        /// </summary>
        internal void EnsureDefaultRetinuesForPlayers() =>
            ForEachPlayer(() =>
            {
                EnsureDefaultRetinueForPlayerClan();
                EnsureDefaultRetinueForPlayerKingdom();
            });

        /// <summary>
        /// Drops retinue-typed upgrade targets that leaked into persisted troop data. Retinues
        /// are convertible only through the player's party screen (targets are injected for the
        /// screen session and restored on close), so a retinue must never survive as a permanent
        /// upgrade target — the vanilla AI upgrader would convert AI lords' troops into the
        /// player's retinues.
        /// </summary>
        internal static void ScrubRetinueUpgradeTargets()
        {
            foreach (var troop in WCharacter.All)
            {
                if (troop?.Base == null || troop.IsHero || troop.IsRetinue)
                    continue;

                var targets = troop.UpgradeTargets;
                if (targets == null || targets.Count == 0)
                    continue;

                foreach (var target in targets)
                {
                    if (target?.IsRetinue != true)
                        continue;

                    troop.RemoveUpgradeTarget(target);
                    Log.Warning(
                        $"Scrubbed retinue '{target.StringId}' from '{troop.StringId}' upgrade targets (stale data from an older version)."
                    );
                }
            }
        }

        /// <summary>
        /// Ensures the player has a default retinue and unlocks their culture's retinue after character creation.
        /// </summary>
        protected override void OnCharacterCreationIsOver() => EnsureDefaultRetinuesForPlayers();

        /// <summary>
        /// Ensures the player's kingdom gets a default retinue if the player just became a ruler.
        /// </summary>
        protected override void OnKingdomCreated(Kingdom kingdom) =>
            ForEachPlayer(EnsureDefaultRetinueForPlayerKingdom);

        /// <summary>
        /// Adds daily progress for owned fiefs and workshops toward retinue unlocks.
        /// </summary>
        protected override void OnDailyTick() =>
            ForEachPlayer(() =>
            {
                AddDailyOwnedFiefsProgress();
                AddDailyOwnedWorkshopsProgress();
            });

        /// <summary>
        /// Handles tournament wins for retinue unlock progress.
        /// </summary>
        protected override void OnTournamentFinished(
            WCharacter winner,
            List<WCharacter> participants,
            WSettlement settlement,
            WItem prize
        )
        {
            if (!Configuration.EnableRetinues)
                return;

            var hero = winner?.Base?.HeroObject;
            if (hero == null || !TroopOwners.IsPlayerHero(hero))
                return;

            var culture = settlement?.Culture;
            if (culture == null)
                return;

            using (Player.ActAs(hero))
                AddProgress(
                    culture,
                    Progress_TournamentWin,
                    RetinueProgressSource.TournamentWon,
                    showProgressMessage: true
                );
        }

        /// <summary>
        /// Handles quest completions for retinue unlock progress.
        /// </summary>
        protected override void OnQuestCompleted(QuestBase quest, WHero giver, bool success)
        {
            if (!Configuration.EnableRetinues)
                return;

            if (!success)
                return;

            // Co-op: the server does not know which player a quest was for, so quests count only
            // in single player for now.
            if (TroopOwners.IsMultiplayer)
                return;

            var culture = giver?.Culture;
            if (culture == null)
                return;

            AddProgress(
                culture,
                Progress_QuestCompleted,
                RetinueProgressSource.QuestCompleted,
                showProgressMessage: true
            );
        }

        /// <summary>
        /// Handles map events ending to add progress for battles won with allies.
        /// </summary>
        protected override void OnMapEventEnded(MMapEvent mapEvent)
        {
            if (!Configuration.EnableRetinues)
                return;

            TryAddBattleAlliesProgress(mapEvent);
        }

        private void TryAddBattleAlliesProgress(MMapEvent mapEvent)
        {
            if (mapEvent == null)
                return;

            if (TroopOwners.IsMultiplayer)
            {
                TryAddBattleAlliesProgressForPlayers(mapEvent);
                return;
            }

            if (!mapEvent.IsPlayerInvolved)
                return;

            if (mapEvent.IsLost)
                return;

            // Distinct cultures among allied parties (excluding main party).
            var cultures = new HashSet<WCulture>();

            foreach (var data in mapEvent.PlayerSide.PartyData)
            {
                var party = WParty.Get(data.PartyId);
                if (party == null)
                    continue;

                if (party.IsMainParty)
                    continue;

                cultures.Add(party.Culture);
            }

            foreach (var culture in cultures)
            {
                AddProgress(
                    culture,
                    Progress_WonBattleWithAllies,
                    RetinueProgressSource.WonBattleWithAllies,
                    showProgressMessage: true
                );
            }
        }

        /// <summary>
        /// Adds daily progress for each owned fief toward retinue unlocks.
        /// Aggregated per culture to avoid spam.
        /// </summary>
        /// <summary>
        /// Co-op: each player whose side won gets progress for the cultures of the non-player
        /// parties that fought with them.
        /// </summary>
        private void TryAddBattleAlliesProgressForPlayers(MMapEvent mapEvent)
        {
            if (!mapEvent.IsResolved)
                return;

            foreach (var side in new[] { mapEvent.AttackerSide, mapEvent.DefenderSide })
            {
                if (side == null || side.Side != mapEvent.WinningSide)
                    continue;

                var players = new List<Hero>();
                var cultures = new HashSet<WCulture>();
                foreach (var data in side.PartyData)
                {
                    var party = WParty.Get(data.PartyId);
                    if (party?.Base == null)
                        continue;

                    var player = TroopOwners.PlayerOf(party.Base);
                    if (player != null)
                        players.Add(player);
                    else if (party.Culture != null)
                        cultures.Add(party.Culture);
                }

                foreach (var player in players)
                {
                    using (Player.ActAs(player))
                    {
                        foreach (var culture in cultures)
                            AddProgress(
                                culture,
                                Progress_WonBattleWithAllies,
                                RetinueProgressSource.WonBattleWithAllies,
                                showProgressMessage: true
                            );
                    }
                }
            }
        }

        private void AddDailyOwnedFiefsProgress()
        {
            if (!Configuration.EnableRetinues)
                return;

            var byCulture = new Dictionary<string, int>();

            foreach (var fief in Player.Clan.Settlements)
            {
                var culture = fief.Culture;
                if (culture == null)
                    continue;

                byCulture.TryGetValue(culture.StringId, out var cur);
                byCulture[culture.StringId] = cur + Progress_DailyPerOwnedFief;
            }

            foreach (var kv in byCulture)
            {
                AddProgress(
                    WCulture.Get(kv.Key),
                    kv.Value,
                    RetinueProgressSource.OwnedFiefsDaily,
                    showProgressMessage: true
                );
            }
        }

        /// <summary>
        /// Adds daily progress for owned workshops toward retinue unlocks.
        /// Aggregated per culture to avoid spam.
        /// </summary>
        private void AddDailyOwnedWorkshopsProgress()
        {
            if (!Configuration.EnableRetinues)
                return;

            var workshops = Player.Hero?.Base?.OwnedWorkshops;
            if (workshops == null || workshops.Count == 0)
                return;

            var byCulture = new Dictionary<string, int>();

            foreach (var workshop in workshops)
            {
                var culture = workshop.Settlement?.Culture;
                if (culture == null)
                    continue;

                var cultureId = culture.StringId;
                byCulture.TryGetValue(cultureId, out var cur);
                byCulture[cultureId] = cur + Progress_DailyPerOwnedWorkshop;
            }

            foreach (var kv in byCulture)
            {
                AddProgress(
                    WCulture.Get(kv.Key),
                    kv.Value,
                    RetinueProgressSource.OwnedWorkshopsDaily,
                    showProgressMessage: true
                );
            }
        }
    }
}
