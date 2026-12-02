using System;
using System.Collections.Generic;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Domain.Parties.Wrappers;
using Retinues.Domain.Settlements.Wrappers;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace Retinues.Domain
{
    /// <summary>
    /// Static helpers for accessing player-related game state and attributes.
    /// </summary>
    [SafeClass]
    public static class Player
    {
        /// <summary>
        /// The hero every member resolves to: the main hero, unless a multiplayer integration runs
        /// an action on behalf of another player's hero (see <see cref="ActAs"/>).
        /// </summary>
        private static Hero MainHero => _acting ?? TaleWorlds.CampaignSystem.Hero.MainHero;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Acting Hero                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        [ThreadStatic]
        private static Hero _acting;

        /// <summary>
        /// The hero "the player" refers to right now.
        /// </summary>
        public static Hero ActingHero => MainHero;

        /// <summary>
        /// True while an action runs on behalf of a hero other than the main hero.
        /// </summary>
        public static bool IsActingForOther =>
            _acting != null && _acting != TaleWorlds.CampaignSystem.Hero.MainHero;

        /// <summary>
        /// True when this game may show the acting player a pop-up: not while acting for another
        /// player, and never on a Bannerlord Coop dedicated server, which has no screen.
        /// </summary>
        public static bool HasScreen =>
            !IsActingForOther && !Compatibility.Coop.CoopState.IsServerProcess;

        /// <summary>
        /// Runs the code inside the returned scope as the given hero: every Player member (clan,
        /// kingdom, party, gold, influence...) resolves to that hero until disposed.
        /// </summary>
        public static IDisposable ActAs(Hero hero)
        {
            var previous = _acting;
            _acting = hero;
            return new ActingScope(previous);
        }

        private sealed class ActingScope(Hero previous) : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                _acting = previous;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Attributes                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static string Name => MainHero.Name.ToString();
        public static bool IsFemale => MainHero.IsFemale;
        public static bool IsRuler => MainHero.IsKingdomLeader;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Components                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static WCulture Culture => WCulture.Get(MainHero.Culture);
        public static WClan Clan => WClan.Get(MainHero.Clan);
        public static WKingdom Kingdom => WKingdom.Get(MainHero.Clan?.Kingdom);
        public static WHero Hero => WHero.Get(MainHero);
        public static WParty Party
        {
            get
            {
                var party = IsActingForOther ? MainHero.PartyBelongedTo : MobileParty.MainParty;
                return party != null ? new(party) : null;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Location                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static WSettlement CurrentSettlement =>
            WSettlement.Get(Party?.Base?.CurrentSettlement);

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Map Faction                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static IBaseFaction MapFaction
        {
            get
            {
                var faction = MainHero.MapFaction;
                if (faction is Kingdom kingdom)
                    return WKingdom.Get(kingdom);
                if (faction is Clan clan)
                    return WClan.Get(clan);
                return null;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Renown                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static float Renown => MainHero.Clan.Renown;

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                          Gold                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static int Gold => MainHero.Gold;

        /// <summary>
        /// Changes the player's gold by the given amount.
        /// </summary>
        public static void ChangeGold(int amount)
        {
            // A co-op player's game runs edits ahead of the server, but gold is the server's:
            // it charges the same edit and Coop brings the result here. Changing it here too
            // would leave it wrong after an edit the server refuses (Coop sends gold only when
            // the server's changes).
            if (Compatibility.Coop.CoopState.IsClient)
                return;
            MainHero.ChangeHeroGold(amount);
        }

        /// <summary>
        /// Adds the given amount of gold to the player.
        /// </summary>
        public static void AddGold(int amount)
        {
            if (amount <= 0)
                return;
            ChangeGold(amount);
        }

        /// <summary>
        /// Tries to spend the given amount of gold from the player.
        /// </summary>
        public static bool TrySpendGold(int amount)
        {
            if (amount <= 0)
                return true;
            if (Gold < amount)
                return false;
            ChangeGold(-amount);
            return true;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Influence                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Gets the player's current influence.
        /// </summary>
        public static int Influence
        {
            get
            {
                var clan = MainHero?.Clan;
                if (clan == null)
                    return 0;
                return (int)clan.Influence;
            }
        }

        /// <summary>
        /// Changes the player's influence by the given amount.
        /// </summary>
        public static void ChangeInfluence(int amount)
        {
            // As with gold: the server's to change in co-op.
            if (Compatibility.Coop.CoopState.IsClient)
                return;
            var clan = MainHero?.Clan;
            if (clan == null)
                return;
            clan.Influence = Math.Max(0f, Influence + amount);
        }

        /// <summary>
        /// Adds the given amount of influence to the player.
        /// </summary>
        public static void AddInfluence(int amount)
        {
            if (amount <= 0)
                return;
            ChangeInfluence(amount);
        }

        /// <summary>
        /// Tries to spend the given amount of influence from the player.
        /// </summary>
        public static bool TrySpendInfluence(int amount)
        {
            if (amount <= 0)
                return true;
            if (Influence < amount)
                return false;
            ChangeInfluence(-amount);
            return true;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Troops                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public static IEnumerable<WCharacter> Troops
        {
            get
            {
                if (Clan != null)
                    foreach (var troop in Clan.Troops)
                        if (!troop.IsHero)
                            yield return troop;

                if (Kingdom != null)
                    foreach (var troop in Kingdom.Troops)
                        if (!troop.IsHero)
                            yield return troop;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Cheats                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        [CommandLineFunctionality.CommandLineArgumentFunction("list_custom_troops", "retinues")]
        public static string ListTroops(List<string> args)
        {
            string result = string.Empty;

            result += $"Clan '{Clan?.Name}' (ID: {Clan?.StringId}):\n";

            foreach (var troop in Clan.Troops)
                if (!troop.IsHero)
                    result += $"  - {troop.Name} (ID: {troop.StringId})\n";

            if (Kingdom == null)
                return result;
            else
                result += "\n";

            result += $"Kingdom '{Kingdom?.Name}' (ID: {Kingdom?.StringId}):\n";

            foreach (var troop in Kingdom.Troops)
                if (!troop.IsHero)
                    result += $"  - {troop.Name} (ID: {troop.StringId})\n";

            return result;
        }
    }
}
