using System;
using System.Collections.Generic;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Behaviors.Missions;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Models;
using Retinues.Domain.Events.Models;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace Retinues.Behaviors.Doctrines.Feats
{
    /// <summary>
    /// Base class for concrete feat behaviors that listen to campaign events and award feat progress.
    /// Also dispatches custom "battle over" events with kill snapshots.
    /// </summary>
    [SafeClass(IncludeDerived = true)]
    public abstract class BaseFeatBehavior : BaseCampaignBehavior
    {
        public override bool IsActive => Feat?.IsInProgress == true;

        // Each player clan has its own feats: a daily feat checks each player's own party,
        // clan and troops (and IsActive, read inside, that player's own feat state).
        protected override bool DailyTickPerPlayer => true;

        protected abstract string FeatId { get; }
        protected Feat Feat => Feat.Get(FeatId);

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                      Custom Events                     //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Custom hook fired when a player-involved map battle starts and both MMission.Current and
        /// MMapEvent.Current are available.
        /// </summary>
        protected virtual void OnBattleStart(MMapEvent battle) { }

        protected override void OnMapEventStarted(MMapEvent mapEvent)
        {
            // Co-op server: battles are fought on players' games; CoopFeats drives these.
            if (Compatibility.Coop.CoopState.IsServer)
                return;

            if (mapEvent == null)
                return;

            if (!mapEvent.IsPlayerInvolved)
                return;

            OnBattleStart(mapEvent);
        }

        protected override void OnPartyAddedToMapEvent(WParty party)
        {
            if (Compatibility.Coop.CoopState.IsServer)
                return;

            var mapEvent = party?.Base.MapEvent;
            if (mapEvent?.State != MapEventState.Wait || !mapEvent.IsPlayerMapEvent)
                return;

            // path for joining an existing ai battle does not include MapEventStarted. this will leave feats relying on OnBattleStart in a state from before the player joined.
            // run the start checks again as parties are attached, allowing the feat progress to reflect the current player battle
            OnBattleStart(new MMapEvent(mapEvent));
        }

        /// <summary>
        /// Custom hook fired when a player-involved map battle ends and both MMission.Current and
        /// MMapEvent.Current are available.
        /// </summary>
        protected virtual void OnBattleOver(
            IReadOnlyList<CombatBehavior.Kill> kills,
            MMapEvent.Snapshot start,
            MMapEvent end
        ) { }

        protected override void OnMapEventEnded(MMapEvent mapEvent)
        {
            if (Compatibility.Coop.CoopState.IsServer)
                return;

            if (mapEvent?.IsPlayerInvolved != true)
                return;

            // CombatBehavior retains the previous player battle information after mission end and this isn't replaced for simulated battles
            // without matching the map event every next autoresolve battle will count the previous battle progress again for feat progress until a new mission is opened.
            // if autoresolve is meant to contribute to feats, add MMapEvent snapshot for a MapEvent and feats progress by kills can use SkillLevelingManager.OnSimulationCombatKill
            // By reference: a MapEvent has no StringId, so MBase equality never matches.
            if (!ReferenceEquals(CombatBehavior.MapEvent?.Base, mapEvent.Base))
                return;

            var start = CombatBehavior.Snapshot;
            if (start == null)
            {
                Log.Warning("Skipping OnBattleOver: missing battle snapshots.");
                return;
            }

            var kills = CombatBehavior.GetKills() ?? [];
            OnBattleOver(kills, start, mapEvent);
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Co-op (server)                     //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        // With several players the server sees these events through Coop rather than through the
        // game's own player events and missions. CoopFeats calls them as the player concerned
        // (Player.ActAs), so IsActive and every "player" check inside are that player's.

        internal void CoopBattleStart(MMapEvent battle) => CoopRun(() => OnBattleStart(battle));

        internal void CoopBattleOver(
            IReadOnlyList<CombatBehavior.Kill> kills,
            MMapEvent.Snapshot start,
            MMapEvent end
        ) => CoopRun(() => OnBattleOver(kills, start, end));

        internal void CoopRecruited(WCharacter troop, int amount) =>
            CoopRun(() => OnPlayerRecruitedTroops(troop, amount));

        internal void CoopUpgraded(WCharacter source, WCharacter target, int number) =>
            CoopRun(() => OnPlayerUpgradedTroops(source, target, number));

        internal void CoopTournament(
            WCharacter winner,
            List<WCharacter> participants,
            Domain.Settlements.Wrappers.WSettlement settlement,
            Domain.Equipments.Wrappers.WItem prize
        ) => CoopRun(() => OnTournamentFinished(winner, participants, settlement, prize));

        internal void CoopHideout(
            BattleSideEnum winnerSide,
            MMapEvent battle,
            HideoutEventComponent component
        ) => CoopRun(() => OnHideoutBattleCompleted(winnerSide, battle, component));

        private void CoopRun(Action action)
        {
            if (!IsEnabled || !IsActive)
                return;
            try
            {
                action();
            }
            catch (Exception e)
            {
                Log.Exception(e, $"Co-op: feat '{FeatId}' failed.");
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Battle Helpers                     //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        protected static bool IsValidForBattle(MEquipment eq, MMapEvent battle)
        {
            if (eq.IsCivilian)
                return false;

            if (battle.IsFieldBattle && !eq.FieldBattleSet)
                return false;

            if (battle.IsSiegeBattle && !eq.SiegeBattleSet)
                return false;

            if (battle.IsNavalBattle && !eq.NavalBattleSet)
                return false;

            return true;
        }
    }
}
