using Retinues.Migration.Shims;
using TaleWorlds.CampaignSystem;

namespace Retinues.Migration
{
    /// <summary>
    /// Registers all migration shims and the coordinator with a
    /// <see cref="CampaignGameStarter"/>.  Call this <strong>before</strong>
    /// <c>BehaviorManager.RegisterCampaignBehaviors</c> so that shim
    /// <c>SyncData</c> is called before the coordinator's
    /// <c>OnGameLoadFinished</c> listener fires.
    /// </summary>
    internal static class LegacyMigrationRegistrar
    {
        /// <summary>
        /// Adds the shims and the coordinator. Campaign events call the listener added last first, so
        /// a coordinator added here runs after every other behavior's <c>OnGameLoadFinished</c>.
        /// With <paramref name="deferCoordinator"/> it is not added; the caller adds the returned
        /// coordinator after the other behaviors, and it runs before them.
        /// </summary>
        internal static LegacyMigrationCoordinator Register(
            CampaignGameStarter starter,
            bool deferCoordinator = false
        )
        {
            var faction = new FactionBehavior();
            var xp = new TroopXpBehavior();
            var stats = new TroopStatisticsBehavior();
            var stocks = new StocksBehavior();
            var unlocks = new UnlocksBehavior();
            var doctrines = new DoctrineServiceBehavior();
            var autoJoin = new AutoJoinBehavior();
            var combatAgent = new CombatAgentBehavior();
            var version = new VersionBehavior();

            var coordinator = new LegacyMigrationCoordinator(
                faction,
                xp,
                stats,
                stocks,
                unlocks,
                doctrines,
                autoJoin,
                combatAgent,
                version
            );

            // Shims first so they receive SyncData before the coordinator acts.
            starter.AddBehavior(faction);
            starter.AddBehavior(xp);
            starter.AddBehavior(stats);
            starter.AddBehavior(stocks);
            starter.AddBehavior(unlocks);
            starter.AddBehavior(doctrines);
            starter.AddBehavior(autoJoin);
            starter.AddBehavior(combatAgent);
            starter.AddBehavior(version);
            if (!deferCoordinator)
                starter.AddBehavior(coordinator);
            return coordinator;
        }
    }
}
