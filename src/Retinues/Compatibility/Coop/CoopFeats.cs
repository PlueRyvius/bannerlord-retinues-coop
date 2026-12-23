using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Retinues.Behaviors.Doctrines.Catalogs;
using Retinues.Behaviors.Doctrines.Feats;
using Retinues.Behaviors.Missions;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Events.Models;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Domain.Settlements.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Framework.Runtime;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Feats and battle-time doctrines on the co-op server. Single player never comes here: its
    /// feats run from the game's own player events and the battle mission, as upstream.
    ///
    /// In co-op a battle is fought on one player's game, but the server keeps the map event: the
    /// battle host reports every casualty and every hit (with attacker, victim, weapon and
    /// whether it was fatal), and the server finishes the battle with real casualties. So the
    /// server takes each player's start-of-battle snapshot itself, records fatal hits, and at the
    /// end hands each player's feats the same kills list and snapshots the mission would have.
    /// Recruits (Coop hires on the server), upgrades (Coop's party screen sends them),
    /// tournaments and hideouts reach the server too, and go to the player concerned.
    /// Auto-resolved battles don't count, as in single player. Quests are off in Coop, and the
    /// arena (Brawler) is fought only on the player's game, so neither progresses in co-op.
    /// </summary>
    [SafeClass]
    public static class CoopFeats
    {
        /// <summary>The co-op server, with doctrines on.</summary>
        internal static bool Active =>
            CoopState.IsServer && TroopOwners.IsMultiplayer && Configuration.EnableDoctrines;

        private sealed class Battle
        {
            public readonly Dictionary<Hero, MMapEvent.Snapshot> Starts = [];
            public readonly List<Hit> Hits = [];
        }

        private sealed class Hit
        {
            public CharacterObject Killer;
            public CharacterObject Victim;
            public Hero Commander;
            public BattleSideEnum KillerSide;
            public bool Missile;
            public int WeaponClass;
        }

        private static readonly Dictionary<MapEvent, Battle> Battles = [];

        /// <summary>The session ended.</summary>
        internal static void Reset() => Battles.Clear();

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Hooks                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private static bool _patched;

        /// <summary>Server: hooks the game's hit and upgrade calls that Coop makes, once.</summary>
        public static void EnsurePatched()
        {
            if (_patched)
                return;
            _patched = true;
            try
            {
                var harmony = new Harmony("Retinues.CoopFeats");
                harmony.Patch(
                    AccessTools.Method(
                        typeof(SkillLevelingManager),
                        nameof(SkillLevelingManager.OnCombatHit)
                    ),
                    postfix: new HarmonyMethod(typeof(CoopFeats), nameof(AfterCombatHit))
                );
                harmony.Patch(
                    AccessTools.Method(
                        typeof(SkillLevelingManager),
                        nameof(SkillLevelingManager.OnUpgradeTroops)
                    ),
                    postfix: new HarmonyMethod(typeof(CoopFeats), nameof(AfterUpgradeTroops))
                );
                Log.Info("Co-op: feats follow battles, upgrades and recruits on the server.");
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: hooking feats failed.");
            }
        }

        private static void AfterCombatHit(
            CharacterObject affectorCharacter,
            CharacterObject affectedCharacter,
            Hero commander,
            WeaponComponentData affectorWeapon,
            bool isTeamKill,
            bool isFatal
        )
        {
            try
            {
                if (!Active || !isFatal || isTeamKill || affectorCharacter == null)
                    return;
                if (affectedCharacter == null)
                    return;

                foreach (var kv in Battles)
                {
                    var side = SideOf(kv.Key, affectorCharacter, commander);
                    if (side == BattleSideEnum.None)
                        continue;
                    kv.Value.Hits.Add(
                        new Hit
                        {
                            Killer = affectorCharacter,
                            Victim = affectedCharacter,
                            Commander = commander,
                            KillerSide = side,
                            Missile = affectorWeapon?.IsRangedWeapon == true,
                            WeaponClass = (int)(affectorWeapon?.WeaponClass ?? 0),
                        }
                    );
                    return;
                }
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: recording a hit for feats failed.");
            }
        }

        private static void AfterUpgradeTroops(
            PartyBase party,
            CharacterObject troop,
            CharacterObject upgrade,
            int numberOfTroops
        )
        {
            try
            {
                if (!Active || numberOfTroops <= 0)
                    return;
                var hero = TroopOwners.PlayerOf(party?.MobileParty);
                if (hero == null)
                    return;
                using (Player.ActAs(hero))
                    ForEachFeat(f =>
                        f.CoopUpgraded(
                            WCharacter.Get(troop),
                            WCharacter.Get(upgrade),
                            numberOfTroops
                        )
                    );
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: upgrade feats failed.");
            }
        }

        /// <summary>Server: troops a player hired (Coop hires on the server).</summary>
        internal static void Recruited(Hero hero, CharacterObject troop, int amount)
        {
            try
            {
                if (!Active || hero == null || troop == null || amount <= 0)
                    return;
                using (Player.ActAs(hero))
                    ForEachFeat(f => f.CoopRecruited(WCharacter.Get(troop), amount));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: recruit feats failed.");
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Battles                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Server: a battle started, or a party joined one. Snapshots each new player.</summary>
        internal static void Track(MapEvent mapEvent)
        {
            if (!Active || mapEvent == null)
                return;

            if (!Battles.TryGetValue(mapEvent, out var battle))
                battle = null;

            // Coop starts the server's map event with the player's party alone and adds the other
            // side afterwards, so each join retakes the start until the fighting begins (single
            // player likewise reruns the start checks as parties join, and takes its snapshot when
            // the mission starts, with everyone in).
            foreach (var party in PartiesOf(mapEvent).ToList())
            {
                var hero = TroopOwners.PlayerOf(party?.MobileParty);
                if (hero == null)
                    continue;
                if (battle != null && battle.Starts.ContainsKey(hero) && battle.Hits.Count > 0)
                    continue;

                battle ??= Battles[mapEvent] = new Battle();
                using (Player.ActAs(hero))
                {
                    var me = new MMapEvent(mapEvent);
                    battle.Starts[hero] = me.TakeSnapshot();
                    ForEachFeat(f => f.CoopBattleStart(me));
                }
            }
        }

        /// <summary>
        /// Server: a battle ended. If it was fought (hits came in) rather than auto-resolved, each
        /// player in it gets their battle feats, and Immortals.
        /// </summary>
        internal static void End(MapEvent mapEvent)
        {
            if (!Active || mapEvent == null || !Battles.TryGetValue(mapEvent, out var battle))
                return;
            Battles.Remove(mapEvent);

            if (battle.Hits.Count == 0)
                return; // Auto-resolved: no mission, so no feats (as in single player).

            foreach (var kv in battle.Starts)
            {
                using (Player.ActAs(kv.Key))
                {
                    var end = new MMapEvent(mapEvent);
                    var kills = KillsFor(mapEvent, battle, kv.Key);
                    ForEachFeat(f => f.CoopBattleOver(kills, kv.Value, end));
                    Immortals(mapEvent);
                }
            }
        }

        /// <summary>Server: a tournament ended; its winner's feats, if a player won.</summary>
        internal static void Tournament(
            WCharacter winner,
            List<WCharacter> participants,
            WSettlement settlement,
            WItem prize
        )
        {
            var hero = winner?.Base?.HeroObject;
            if (!Active || hero == null || !TroopOwners.IsPlayerHero(hero))
                return;
            using (Player.ActAs(hero))
                ForEachFeat(f => f.CoopTournament(winner, participants, settlement, prize));
        }

        /// <summary>Relayed op: a player's game reports a successful prison break (args: the prisoner's id).</summary>
        public const string PrisonBreakOp = "coop.prisonBreak";

        /// <summary>Player's game: sends a successful prison break to the server.</summary>
        internal static void ReportPrisonBreak(Hero prisoner)
        {
            if (prisoner == null || string.IsNullOrEmpty(prisoner.StringId))
                return;
            if (CoopBridge.SendAction == null)
            {
                Log.Debug("Co-op: prison break not sent; the server has not accepted this game.");
                return;
            }
            CoopBridge.Send(PrisonBreakOp, new List<string> { prisoner.StringId });
        }

        /// <summary>Server: counts a player's reported prison break for that player's feats.</summary>
        internal static (bool Ok, string Message) PrisonBreak(Hero hero, IList<string> args)
        {
            if (!Active || hero == null || args.Count < 1)
                return (true, "");
            var prisoner = Hero.FindFirst(h => h.StringId == args[0]);
            if (prisoner == null)
                return (true, "");
            using (Player.ActAs(hero))
                Behaviors.Doctrines.Patches.PrisonBreakFeatPatch.Count(prisoner);
            return (true, "");
        }

        /// <summary>Server: a hideout battle ended; each player in it.</summary>
        internal static void Hideout(
            BattleSideEnum winnerSide,
            MapEvent mapEvent,
            HideoutEventComponent component
        )
        {
            if (!Active || mapEvent == null)
                return;
            foreach (var party in PartiesOf(mapEvent))
            {
                var hero = TroopOwners.PlayerOf(party?.MobileParty);
                if (hero == null)
                    continue;
                using (Player.ActAs(hero))
                {
                    var me = new MMapEvent(mapEvent);
                    ForEachFeat(f => f.CoopHideout(winnerSide, me, component));
                }
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Kills                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>The battle's kills as the acting player's mission would have seen them.</summary>
        private static List<CombatBehavior.Kill> KillsFor(
            MapEvent mapEvent,
            Battle battle,
            Hero hero
        )
        {
            var own = hero?.PartyBelongedTo?.Party;
            var ownSide = own?.MapEvent == mapEvent ? own.Side : BattleSideEnum.None;

            // Killed troops per (party, troop) from the server's casualties: hits on them are
            // deaths, the rest knock-outs, as the battle host reported them.
            var dead = new Dictionary<(PartyBase, CharacterObject), int>();
            foreach (var p in MapEventParties(mapEvent))
            {
                var roster = p.DiedInBattle;
                if (roster == null)
                    continue;
                for (int i = 0; i < roster.Count; i++)
                {
                    var e = roster.GetElementCopyAtIndex(i);
                    if (e.Character != null)
                        dead[(p.Party, e.Character)] = e.Number;
                }
            }

            var kills = new List<CombatBehavior.Kill>(battle.Hits.Count);
            foreach (var hit in battle.Hits)
            {
                var victimSide =
                    hit.KillerSide == BattleSideEnum.Attacker
                        ? BattleSideEnum.Defender
                        : BattleSideEnum.Attacker;
                var killerParty = PartyOf(mapEvent, hit.KillerSide, hit.Killer, hit.Commander);
                var victimParty = PartyOf(mapEvent, victimSide, hit.Victim, null);

                var state = AgentState.Unconscious;
                var key = (victimParty, InRoster(hit.Victim));
                if (victimParty != null && dead.TryGetValue(key, out var left) && left > 0)
                {
                    dead[key] = left - 1;
                    state = AgentState.Killed;
                }
                else if (hit.Victim.IsHero && hit.Victim.HeroObject?.IsDead == true)
                    state = AgentState.Killed;

                kills.Add(
                    new CombatBehavior.Kill(
                        Agent(hit.Victim, victimParty, victimSide, hero, own, ownSide),
                        Agent(hit.Killer, killerParty, hit.KillerSide, hero, own, ownSide),
                        state,
                        hit.Missile,
                        hit.WeaponClass
                    )
                );
            }
            return kills;
        }

        private static MAgent.Snapshot Agent(
            CharacterObject character,
            PartyBase party,
            BattleSideEnum side,
            Hero player,
            PartyBase own,
            BattleSideEnum ownSide
        )
        {
            bool ownSideTroop = ownSide != BattleSideEnum.None && side == ownSide;
            bool ownTroop = ownSideTroop && party != null && party == own;
            return new MAgent.Snapshot(null)
            {
                CharacterId = character?.StringId,
                PartyId = party?.MobileParty?.StringId,
                // The battle host sends no agent's gear: the troop's first battle set stands in.
                EquipmentCode = FirstBattleSet(character),
                IsPlayer = player != null && character == player.CharacterObject,
                IsPlayerTroop = ownTroop,
                IsAllyTroop = ownSideTroop && !ownTroop,
                IsEnemyTroop = ownSide != BattleSideEnum.None && !ownSideTroop,
            };
        }

        private static string FirstBattleSet(CharacterObject character)
        {
            var sets = WCharacter.Get(character)?.EquipmentRoster?.Equipments;
            return sets?.FirstOrDefault(e => e != null && !e.IsCivilian)?.Code;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Immortals                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private const float ImmortalsSurvivalChance = 0.2f;

        /// <summary>
        /// Immortals for the acting player, on the server: as single player does at the end of the
        /// mission, each of the player's retinues killed in the battle has a chance to be kept as
        /// wounded. The server's roster is the one Coop sends to the player's game.
        /// </summary>
        private static void Immortals(MapEvent mapEvent)
        {
            if (!Configuration.EnableRetinues || DoctrineCatalog.Immortals?.IsAcquired != true)
                return;

            var own = Player.Party?.Base?.Party;
            var mep = MapEventParties(mapEvent).FirstOrDefault(p => p.Party == own);
            var dead = mep?.DiedInBattle;
            if (dead == null || own?.MemberRoster == null)
                return;

            for (int i = 0; i < dead.Count; i++)
            {
                var e = dead.GetElementCopyAtIndex(i);
                var troop = WCharacter.Get(e.Character);
                if (troop == null || !troop.IsRetinue || e.Number <= 0)
                    continue;

                int revived = 0;
                for (int n = 0; n < e.Number; n++)
                    if (TaleWorlds.Core.MBRandom.RandomFloat < ImmortalsSurvivalChance)
                        revived++;

                if (revived > 0)
                    own.MemberRoster.AddToCounts(e.Character, revived, woundedCount: revived);
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Helpers                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private static void ForEachFeat(Action<BaseFeatBehavior> action)
        {
            var manager = Campaign.Current?.CampaignBehaviorManager;
            if (manager == null)
                return;
            foreach (
                var feat in manager.GetBehaviors<CampaignBehaviorBase>().OfType<BaseFeatBehavior>()
            )
                action(feat);
        }

        private static IEnumerable<MapEventParty> MapEventParties(MapEvent mapEvent)
        {
            foreach (var side in new[] { BattleSideEnum.Attacker, BattleSideEnum.Defender })
            {
                var parties = mapEvent.GetMapEventSide(side)?.Parties;
                if (parties == null)
                    continue;
                foreach (var p in parties)
                    if (p?.Party != null)
                        yield return p;
            }
        }

        private static IEnumerable<PartyBase> PartiesOf(MapEvent mapEvent) =>
            MapEventParties(mapEvent).Select(p => p.Party);

        /// <summary>The troop a party's roster holds for a fighter: a captain is there as its base troop.</summary>
        private static CharacterObject InRoster(CharacterObject character) =>
            character == null || character.IsHero
                ? character
                : WCharacter.Get(character)?.NonVariantBase()?.Base ?? character;

        private static bool Has(MapEventParty p, CharacterObject character) =>
            p.Party.MemberRoster?.Contains(character) == true
            || p.DiedInBattle?.Contains(character) == true
            || p.WoundedInBattle?.Contains(character) == true;

        /// <summary>The side a character fights on in a battle (its commander's, else its party's).</summary>
        private static BattleSideEnum SideOf(
            MapEvent mapEvent,
            CharacterObject character,
            Hero commander
        )
        {
            character = InRoster(character);
            var commanderParty = commander?.PartyBelongedTo?.Party;
            if (commanderParty != null && commanderParty.MapEvent == mapEvent)
                return commanderParty.Side;

            foreach (var side in new[] { BattleSideEnum.Attacker, BattleSideEnum.Defender })
            {
                var parties = mapEvent.GetMapEventSide(side)?.Parties;
                if (parties != null && parties.Any(p => p?.Party != null && Has(p, character)))
                    return side;
            }
            return BattleSideEnum.None;
        }

        /// <summary>The party on a side that holds a character (the commander's first, then players').</summary>
        private static PartyBase PartyOf(
            MapEvent mapEvent,
            BattleSideEnum side,
            CharacterObject character,
            Hero commander
        )
        {
            var parties = mapEvent.GetMapEventSide(side)?.Parties;
            if (parties == null)
                return null;

            character = InRoster(character);
            var commanderParty = commander?.PartyBelongedTo?.Party;
            MapEventParty found = null;
            foreach (var p in parties)
            {
                if (p?.Party == null || !Has(p, character))
                    continue;
                if (p.Party == commanderParty)
                    return p.Party;
                if (found == null || TroopOwners.PlayerOf(p.Party.MobileParty) != null)
                    found ??= p;
            }
            return found?.Party;
        }
    }

    /// <summary>
    /// Feeds the co-op server's battles, tournaments and hideouts to <see cref="CoopFeats"/>.
    /// Inactive in single player.
    /// </summary>
    public sealed class CoopFeatsBehavior : BaseCampaignBehavior
    {
        public override bool IsActive => CoopFeats.Active;

        protected override void OnMapEventStarted(MMapEvent mapEvent) =>
            CoopFeats.Track(mapEvent?.Base);

        protected override void OnPartyAddedToMapEvent(WParty party) =>
            CoopFeats.Track(party?.Base?.MapEvent);

        protected override void OnMapEventEnded(MMapEvent mapEvent) =>
            CoopFeats.End(mapEvent?.Base);

        protected override void OnTournamentFinished(
            WCharacter winner,
            List<WCharacter> participants,
            WSettlement settlement,
            WItem prize
        ) => CoopFeats.Tournament(winner, participants, settlement, prize);

        protected override void OnHideoutBattleCompleted(
            BattleSideEnum winnerSide,
            MMapEvent battle,
            HideoutEventComponent hideoutEventComponent
        ) => CoopFeats.Hideout(winnerSide, battle?.Base, hideoutEventComponent);
    }
}
