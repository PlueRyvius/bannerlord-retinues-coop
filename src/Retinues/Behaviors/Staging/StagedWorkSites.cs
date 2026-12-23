using System.Collections.Generic;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;

namespace Retinues.Behaviors.Staging
{
    /// <summary>
    /// Decides, for one hourly tick, which troops' timed work (equipping, training) advances.
    /// In single player one answer holds for every troop: work goes on while travelling, or only
    /// while the player is in a settlement. With several players (the co-op server, whose own hero
    /// is nobody's player) each troop follows the player who owns its clan or kingdom, and a troop
    /// no player owns always advances: it has no player to wait for.
    /// </summary>
    [SafeClass]
    internal sealed class StagedWorkSites(bool whileTravelling)
    {
        private readonly Dictionary<Hero, bool> _byOwner = [];
        private readonly bool _single =
            whileTravelling || (!TroopOwners.IsMultiplayer && Player.CurrentSettlement != null);

        /// <summary>True when nothing can advance this hour.</summary>
        public bool AllIdle => !_single && !TroopOwners.IsMultiplayer;

        /// <summary>Whether the work of a troop with this owner (null: no player's) advances.</summary>
        public bool Advances(Hero owner)
        {
            if (_single)
                return true;
            if (!TroopOwners.IsMultiplayer)
                return false;
            if (owner == null)
                return true;

            if (!_byOwner.TryGetValue(owner, out var inSettlement))
            {
                using (Player.ActAs(owner))
                    inSettlement = Player.CurrentSettlement != null;
                _byOwner[owner] = inSettlement;
            }
            return inSettlement;
        }

        /// <summary>
        /// With several players, the player whose clan or kingdom the troop belongs to (a captain
        /// belongs where its base troop does), or null. Always null in single player.
        /// </summary>
        public static Hero OwnerOf(WCharacter troop)
        {
            if (!TroopOwners.IsMultiplayer || troop == null)
                return null;

            foreach (var faction in troop.NonVariantBase().Factions)
            {
                if (faction is WClan c && TroopOwners.IsOwnerClan(c.Base))
                    return c.Base.Leader;
                if (faction is WKingdom k && TroopOwners.IsOwnerKingdom(k.Base))
                    return k.Base.Leader;
            }
            return null;
        }
    }
}
