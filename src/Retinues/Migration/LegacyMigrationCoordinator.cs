using System;
using System.Collections.Generic;
using System.Linq;
using Retinues.Behaviors.Doctrines;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Models;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions.Base;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Migration.Legacy;
using Retinues.Migration.Shims;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace Retinues.Migration
{
    /// <summary>
    /// Applies v1 → v2 save migration on the first load of a legacy save.
    /// <para/>
    /// Registered before <c>BehaviorManager</c> so every shim gets its
    /// <c>SyncData</c> called before this coordinator's
    /// <c>OnGameLoadFinished</c> runs.
    /// </summary>
    internal sealed class LegacyMigrationCoordinator : CampaignBehaviorBase
    {
        /// <summary>
        /// Set to the v1 save version string when a legacy save is detected.
        /// Read by <see cref="Retinues.Framework.Modules.Versions.VersionBehavior"/>
        /// to show the migration-specific popup instead of the generic upgrade popup.
        /// </summary>
        internal static string DetectedLegacySaveVersion;
        private readonly FactionBehavior _faction;
        private readonly TroopXpBehavior _xp;
        private readonly TroopStatisticsBehavior _stats;
        private readonly VersionBehavior _versionShim;
        private readonly StocksBehavior _stocks;
        private readonly UnlocksBehavior _unlocks;
        private readonly DoctrineServiceBehavior _doctrines;
        private readonly AutoJoinBehavior _autoJoin;
        private readonly CombatAgentBehavior _combatAgent;

        internal LegacyMigrationCoordinator(
            FactionBehavior faction,
            TroopXpBehavior xp,
            TroopStatisticsBehavior stats,
            StocksBehavior stocks,
            UnlocksBehavior unlocks,
            DoctrineServiceBehavior doctrines,
            AutoJoinBehavior autoJoin,
            CombatAgentBehavior combatAgent,
            VersionBehavior versionShim
        )
        {
            _faction = faction;
            _xp = xp;
            _stats = stats;
            _versionShim = versionShim;
            _stocks = stocks;
            _unlocks = unlocks;
            _doctrines = doctrines;
            _autoJoin = autoJoin;
            _combatAgent = combatAgent;
        }

        public override void RegisterEvents()
        {
            CampaignEvents.OnGameLoadFinishedEvent.AddNonSerializedListener(
                this,
                OnGameLoadFinished
            );
        }

        public override void SyncData(
            IDataStore dataStore
        ) { /* coordinator carries no saved state */
        }

        // ─────────────────────────────────────────────────────────────────────

        private void OnGameLoadFinished()
        {
            if (!HasLegacyData())
                return;

            DetectedLegacySaveVersion = _versionShim.SavedVersion ?? "unknown";
            Log.Info("[Migration] Legacy save detected – applying v1 → v2 migration.");

            RunMigration();
        }

        /// <summary>
        /// Runs the migration phases. Each phase is isolated: a failure in one (e.g. a malformed
        /// doctrine record) must not abort the others. The legacy partitions are dropped on the
        /// next save (shims skip writing), so the migration does not re-run on later loads.
        /// Exposed for tests to drive directly without an OnGameLoadFinished event.
        /// </summary>
        internal void RunMigration()
        {
            RunPhase("characters", MigrateCharacterData);
            RunPhase("faction roots", MigrateFactionRoots);
            RunPhase("items", MigrateItemData);
            RunPhase("doctrines", MigrateDoctrines);
            RunPhase("feats", MigrateFeatProgress);
        }

        private static void RunPhase(string name, Action phase)
        {
            try
            {
                phase();
            }
            catch (Exception ex)
            {
                Log.Error($"[Migration] Phase '{name}' failed: {ex}");
            }
        }

        // ─── Detect legacy save ────────────────────────────────────────────

        private bool HasLegacyData() =>
            _faction.ClanTroops != null
            || _faction.KingdomTroops != null
            || (_faction.ClanTroopsByFaction?.Count > 0)
            || (_faction.KingdomTroopsByFaction?.Count > 0)
            || (_faction.CultureTroops?.Count > 0)
            || (_stocks.StocksByItemId?.Count > 0)
            || (_unlocks.UnlockedItemIds?.Count > 0)
            || (_unlocks.ProgressByItemId?.Count > 0)
            || (_doctrines.UnlockedDoctrines?.Count > 0)
            || (_autoJoin.HireCaps?.Count > 0);

        // ─── Troop / character data ────────────────────────────────────────

        private void MigrateCharacterData()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var troopByStringId = new Dictionary<string, TroopSaveData>(StringComparer.Ordinal);
            int migrated = 0,
                skipped = 0;

            foreach (var troop in FlattenAllTroops())
            {
                if (string.IsNullOrEmpty(troop.StringId))
                    continue;

                if (!seen.Add(troop.StringId))
                    continue;

                // Isolate per-troop failures: one malformed record must not abort the rest.
                try
                {
                    var wc = WCharacter.Get(troop.StringId);
                    if (wc == null)
                    {
                        Log.Debug(
                            $"[Migration] Troop '{troop.StringId}' not found in v2 – skipping."
                        );
                        skipped++;
                        continue; // troop does not exist in v2 – skip
                    }

                    troopByStringId[troop.StringId] = troop;

                    // Mark stub as active so it isn't reclaimed by GetFreeStub().
                    if (wc.IsCustom)
                        wc.IsActiveStub = true;

                    LegacyCharacterConverter.Apply(wc, troop);
                    ApplyEquipmentPolicy(wc, troop.StringId);

                    // ── Skill points (from legacy XP pool) ───────────────────
                    if (
                        _xp.XpPools != null
                        && _xp.XpPools.TryGetValue(troop.StringId, out var rawXp)
                        && rawXp > 0
                    )
                    {
                        // v1 XP is unspent raw experience. Convert to skill points
                        // using the v1 default cost formula: cost(n) = 100 + 1 * n.
                        wc.SkillPoints = XpToSkillPoints(rawXp);
                        Log.Debug(
                            $"[Migration] {troop.StringId}: {rawXp} XP → {wc.SkillPoints} skill points."
                        );
                    }

                    // ── Combat history ────────────────────────────────────────
                    if (_stats.Stats != null && _stats.Stats.TryGetValue(troop.StringId, out var s))
                    {
                        wc.ImportLegacyHistory(
                            s.BattlesWon,
                            s.BattlesLost,
                            s.FieldBattles,
                            s.SiegeBattles,
                            s.KillsByTroopId,
                            s.DeathsByTroopId
                        );
                    }

                    migrated++;
                }
                catch (Exception ex)
                {
                    Log.Error($"[Migration] Failed to migrate troop '{troop.StringId}': {ex}");
                    skipped++;
                }
            }

            // ── Second pass: wire captains and upgrade trees ───────────────
            // Captains must not redirect their saved values into their base troop while
            // the first pass is restoring definitions and progression.
            int treeWired = 0;
            foreach (var kvp in troopByStringId)
            {
                var id = kvp.Key;
                var troop = kvp.Value;
                var wc = WCharacter.Get(id);
                if (wc == null)
                    continue;

                LegacyCharacterConverter.LinkCaptain(wc, troop, WCharacter.Get);
                if (troop.UpgradeTargets == null || troop.UpgradeTargets.Count == 0)
                    continue;

                var targets = troop
                    .UpgradeTargets.Where(t => !string.IsNullOrEmpty(t?.StringId))
                    .Select(t => WCharacter.Get(t.StringId))
                    .Where(w => w != null)
                    .ToList();

                if (targets.Count > 0)
                {
                    wc.UpgradeTargets = targets;
                    treeWired++;
                }
            }

            Log.Info(
                $"[Migration] Characters: {migrated} migrated, {skipped} skipped (not in v2); {treeWired} upgrade trees wired."
            );
        }

        /// <summary>
        /// Applies the v1 per-equipment-set usage policy (field / siege / naval) onto the troop's
        /// v2 equipment sets. v2 merged v1's SiegeDefense + SiegeAssault into a single
        /// SiegeBattleSet, and dropped the per-set gender override (gender is character-level in v2).
        /// </summary>
        private void ApplyEquipmentPolicy(WCharacter wc, string troopId)
        {
            if (_combatAgent.ByTroop == null)
                return;
            if (!_combatAgent.ByTroop.TryGetValue(troopId, out var perSet) || perSet == null)
                return;

            var sets = wc.EquipmentRoster?.Equipments;
            if (sets == null)
                return;

            foreach (var kv in perSet)
            {
                int idx = kv.Key;
                var policy = kv.Value;
                if (policy == null || idx < 0 || idx >= sets.Count)
                    continue;

                var set = sets[idx];
                if (set == null)
                    continue;

                set.FieldBattleSet = policy.FieldBattle;
                set.SiegeBattleSet = policy.SiegeDefense || policy.SiegeAssault;
                set.NavalBattleSet = policy.NavalBattle;
            }
        }

        // ─── Item data ─────────────────────────────────────────────────────

        private void MigrateItemData()
        {
            int unlocked = 0,
                partial = 0,
                stocks = 0;

            // Migrate fully-unlocked items first (sets progress to threshold)
            if (_unlocks.UnlockedItemIds != null)
            {
                foreach (var itemId in _unlocks.UnlockedItemIds)
                {
                    if (string.IsNullOrEmpty(itemId))
                        continue;
                    var wi = WItem.Get(itemId);
                    if (wi == null)
                    {
                        Log.Debug(
                            $"[Migration] Item '{itemId}' not found in v2 – skipping unlock."
                        );
                        continue;
                    }
                    wi.UnlockProgress = WItem.UnlockThreshold;
                    unlocked++;
                }
            }

            // Migrate partial progress (do not overwrite already-unlocked)
            if (_unlocks.ProgressByItemId != null)
            {
                foreach (var kvp in _unlocks.ProgressByItemId)
                {
                    if (string.IsNullOrEmpty(kvp.Key))
                        continue;
                    var wi = WItem.Get(kvp.Key);
                    if (wi == null)
                        continue;
                    if (wi.IsUnlocked)
                        continue; // already handled above
                    wi.UnlockProgress = kvp.Value;
                    partial++;
                }
            }

            // Migrate stocks
            if (_stocks.StocksByItemId != null)
            {
                foreach (var kvp in _stocks.StocksByItemId)
                {
                    if (string.IsNullOrEmpty(kvp.Key) || kvp.Value <= 0)
                        continue;
                    var wi = WItem.Get(kvp.Key);
                    if (wi == null)
                        continue;
                    wi.Stock = kvp.Value;
                    stocks++;
                }
            }

            Log.Info(
                $"[Migration] Items: {unlocked} unlocked, {partial} partial, {stocks} stocks."
            );
        }

        // ─── Doctrines ─────────────────────────────────────────────────────

        private void MigrateDoctrines()
        {
            if (_doctrines.UnlockedDoctrines == null)
            {
                Log.Debug("[Migration] No unlocked doctrines in save – skipping.");
                return;
            }

            DoctrinesRegistry.EnsureRegistered();
            int migrated = 0;

            foreach (var v1Key in _doctrines.UnlockedDoctrines)
            {
                var v2Id = DoctrineKeyMap.ToV2Id(v1Key);
                if (v2Id == null)
                {
                    Log.Warning($"[Migration] No v2 mapping for v1 doctrine '{v1Key}' – skipping.");
                    continue;
                }

                var doctrine = DoctrinesRegistry.GetDoctrine(v2Id);
                if (doctrine == null)
                {
                    Log.Warning(
                        $"[Migration] v2 doctrine '{v2Id}' not found in registry – skipping."
                    );
                    continue;
                }

                doctrine.ForceSet(Doctrine.ProgressTarget);
                doctrine.IsAcquired = true;
                Log.Debug($"[Migration] Doctrine '{v1Key}' → '{v2Id}' acquired.");
                migrated++;
            }

            Log.Info(
                $"[Migration] Doctrines: {migrated}/{_doctrines.UnlockedDoctrines.Count} migrated."
            );
        }

        private void MigrateFeatProgress()
        {
            if (_doctrines.FeatProgress == null || _doctrines.FeatProgress.Count == 0)
            {
                Log.Debug("[Migration] No feat progress in save – skipping.");
                return;
            }

            DoctrinesRegistry.EnsureRegistered();
            int migrated = 0,
                noMapping = 0;

            // Build reverse map: v2 feat ID → owning doctrine (to skip acquired ones).
            var featToDoctrine = new Dictionary<string, Doctrine>(StringComparer.Ordinal);
            foreach (var d in DoctrinesRegistry.GetDoctrines())
            foreach (var f in d.Feats)
                featToDoctrine[f.Id] = d;

            foreach (var kvp in _doctrines.FeatProgress)
            {
                if (kvp.Value <= 0)
                    continue;

                var mappings = FeatKeyMap.GetMappings(kvp.Key);
                if (mappings == null)
                {
                    Log.Debug($"[Migration] No v2 feat mapping for '{kvp.Key}' – skipping.");
                    noMapping++;
                    continue;
                }

                foreach (var m in mappings)
                {
                    // Skip feats whose doctrine was already fully acquired by MigrateDoctrines().
                    if (
                        featToDoctrine.TryGetValue(m.V2FeatId, out var owningDoctrine)
                        && owningDoctrine.IsAcquired
                    )
                        continue;

                    var feat = DoctrinesRegistry.GetFeat(m.V2FeatId);
                    if (feat == null)
                    {
                        Log.Warning($"[Migration] v2 feat '{m.V2FeatId}' not found – skipping.");
                        continue;
                    }

                    // Proportionally scale v1 progress into the v2 target range.
                    var v2Progress = Math.Min(kvp.Value, m.V1Target) * m.V2Target / m.V1Target;
                    if (v2Progress <= 0)
                        continue;

                    feat.ForceSet(v2Progress);
                    Log.Debug(
                        $"[Migration] Feat '{kvp.Key}' → '{m.V2FeatId}': {kvp.Value}/{m.V1Target} → {v2Progress}/{m.V2Target}."
                    );
                    migrated++;
                }
            }

            // Recompute doctrine-level progress from newly set feat completions.
            int doctrinesGainedProgress = 0;
            foreach (var doctrine in DoctrinesRegistry.GetDoctrines())
            {
                if (doctrine.IsAcquired)
                    continue;

                var earned = 0;
                foreach (var feat in doctrine.Feats)
                    if (feat.Progress >= feat.Target)
                        earned += feat.Worth;

                if (earned > 0)
                {
                    doctrine.ForceSet(Math.Min(earned, Doctrine.ProgressTarget));
                    Log.Debug(
                        $"[Migration] Doctrine '{doctrine.Id}' progress set to {doctrine.Progress}/{Doctrine.ProgressTarget} from feat completions."
                    );
                    doctrinesGainedProgress++;
                }
            }

            Log.Info(
                $"[Migration] Feats: {migrated} migrated, {noMapping} without v2 mapping; {doctrinesGainedProgress} doctrine(s) gained partial progress."
            );
        }

        // ─── Faction roots (clan / kingdom) ───────────────────────────────────

        /// <summary>
        /// Re-wires clan and kingdom faction root assignments that were stored
        /// only in-memory in v1 (not in BL native saves) and are therefore absent
        /// when loading a legacy save in v2.
        /// <para/>
        /// WCulture and minor-clan roots are read from BL-native CultureObject
        /// properties which ARE persisted by BL – no re-wiring needed for those.
        /// </summary>
        private void MigrateFactionRoots()
        {
            if (_faction.ClanTroops != null && Clan.PlayerClan != null)
                WireFactionRoots(WClan.Get(Clan.PlayerClan.StringId), _faction.ClanTroops, "Clan");

            if (_faction.KingdomTroops != null && Clan.PlayerClan?.Kingdom != null)
                WireFactionRoots(
                    WKingdom.Get(Clan.PlayerClan.Kingdom.StringId),
                    _faction.KingdomTroops,
                    "Kingdom"
                );

            // Saves from the Bannerlord Coop fork of v1 keep troops per clan and kingdom, each
            // entry naming its faction. They win over the single slots above.
            foreach (var data in _faction.ClanTroopsByFaction ?? [])
                if (!string.IsNullOrEmpty(data?.FactionId))
                    WireFactionRoots(WClan.Get(data.FactionId), data, "Clan");

            foreach (var data in _faction.KingdomTroopsByFaction ?? [])
                if (!string.IsNullOrEmpty(data?.FactionId))
                    WireFactionRoots(WKingdom.Get(data.FactionId), data, "Kingdom");
        }

        private static void WireFactionRoots<TWrapper, TFaction>(
            BaseMapFaction<TWrapper, TFaction> faction,
            FactionSaveData data,
            string label
        )
            where TWrapper : BaseMapFaction<TWrapper, TFaction>
            where TFaction : MBObjectBase, IFaction
        {
            if (faction == null || data == null)
                return;

            ApplyRoot(faction.SetRootBasic, data.RootBasic);
            ApplyRoot(faction.SetRootElite, data.RootElite);

            var retinues = new List<WCharacter>();
            var re = ResolveCharacter(data.RetinueElite);
            var rb = ResolveCharacter(data.RetinueBasic);
            if (re != null)
                retinues.Add(re);
            if (rb != null)
                retinues.Add(rb);
            if (retinues.Count > 0)
                faction.SetRetinues(retinues);

            ApplyRoot(faction.SetMeleeMilitiaTroop, data.MilitiaMelee);
            ApplyRoot(faction.SetMeleeEliteMilitiaTroop, data.MilitiaMeleeElite);
            ApplyRoot(faction.SetRangedMilitiaTroop, data.MilitiaRanged);
            ApplyRoot(faction.SetRangedEliteMilitiaTroop, data.MilitiaRangedElite);
            ApplyRoot(faction.SetCaravanGuard, data.CaravanGuard);
            ApplyRoot(faction.SetVeteranCaravanGuard, data.VeteranCaravanGuard);
            ApplyRoot(faction.SetCaravanMaster, data.CaravanMaster);
            ApplyRoot(faction.SetVillager, data.Villager);

            Log.Info($"[Migration] {label} roots wired for '{faction.Name}'.");
        }

        private static void ApplyRoot(Action<WCharacter> setter, TroopSaveData troop)
        {
            var wc = ResolveCharacter(troop);
            if (wc != null)
                setter(wc);
        }

        private static WCharacter ResolveCharacter(TroopSaveData troop) =>
            string.IsNullOrEmpty(troop?.StringId) ? null : WCharacter.Get(troop.StringId);

        // ─── Helpers ───────────────────────────────────────────────────────

        /// <summary>
        /// Converts raw v1 unspent XP to a number of v2 skill points using the
        /// v1 default cost formula: <c>cost(n) = baseCost + perPoint * n</c>
        /// where baseCost = 100 and perPoint = 1.
        /// </summary>
        private static int XpToSkillPoints(int xp)
        {
            const int baseCost = 100; // Config.BaseSkillXpCost default
            const int perPoint = 1; // Config.SkillXpCostPerPoint default
            int points = 0;
            while (xp >= baseCost + perPoint * points)
            {
                xp -= baseCost + perPoint * points;
                points++;
            }
            return points;
        }

        /// <summary>
        /// Lazily yields every <see cref="TroopSaveData"/> from all four
        /// faction save slots, including nested UpgradeTargets and Captains.
        /// </summary>
        private IEnumerable<TroopSaveData> FlattenAllTroops()
        {
            if (_faction.ClanTroops != null)
                foreach (var t in FlattenFaction(_faction.ClanTroops))
                    yield return t;

            if (_faction.KingdomTroops != null)
                foreach (var t in FlattenFaction(_faction.KingdomTroops))
                    yield return t;

            foreach (
                var list in new[] { _faction.ClanTroopsByFaction, _faction.KingdomTroopsByFaction }
            )
                if (list != null)
                    foreach (var f in list)
                        if (f != null)
                            foreach (var t in FlattenFaction(f))
                                yield return t;

            if (_faction.CultureTroops != null)
                foreach (var f in _faction.CultureTroops)
                    if (f != null)
                        foreach (var t in FlattenFaction(f))
                            yield return t;

            if (_faction.MinorClanTroops != null)
                foreach (var f in _faction.MinorClanTroops)
                    if (f != null)
                        foreach (var t in FlattenFaction(f))
                            yield return t;
        }

        private static IEnumerable<TroopSaveData> FlattenFaction(FactionSaveData f)
        {
            foreach (var t in FlattenTroop(f.RetinueElite))
                yield return t;
            foreach (var t in FlattenTroop(f.RetinueBasic))
                yield return t;
            foreach (var t in FlattenTroop(f.RootElite))
                yield return t;
            foreach (var t in FlattenTroop(f.RootBasic))
                yield return t;
            foreach (var t in FlattenTroop(f.MilitiaMelee))
                yield return t;
            foreach (var t in FlattenTroop(f.MilitiaMeleeElite))
                yield return t;
            foreach (var t in FlattenTroop(f.MilitiaRanged))
                yield return t;
            foreach (var t in FlattenTroop(f.MilitiaRangedElite))
                yield return t;
            foreach (var t in FlattenTroop(f.CaravanGuard))
                yield return t;
            foreach (var t in FlattenTroop(f.VeteranCaravanGuard))
                yield return t;
            foreach (var t in FlattenTroop(f.CaravanMaster))
                yield return t;
            foreach (var t in FlattenTroop(f.Villager))
                yield return t;
            foreach (var t in FlattenTroop(f.PrisonGuard))
                yield return t;

            if (f.Civilians != null)
                foreach (var troop in f.Civilians)
                foreach (var t in FlattenTroop(troop))
                    yield return t;

            if (f.Bandits != null)
                foreach (var troop in f.Bandits)
                foreach (var t in FlattenTroop(troop))
                    yield return t;

            if (f.Heroes != null)
                foreach (var troop in f.Heroes)
                foreach (var t in FlattenTroop(troop))
                    yield return t;

            if (f.Mercenaries != null)
                foreach (var troop in f.Mercenaries)
                foreach (var t in FlattenTroop(troop))
                    yield return t;

            if (f.Extras != null)
                foreach (var troop in f.Extras)
                foreach (var t in FlattenTroop(troop))
                    yield return t;
        }

        /// <summary>
        /// Recursively yields <paramref name="troop"/> and all nested
        /// UpgradeTargets and Captain references.
        /// </summary>
        private static IEnumerable<TroopSaveData> FlattenTroop(TroopSaveData troop)
        {
            if (troop == null)
                yield break;
            yield return troop;

            if (troop.Captain != null)
                foreach (var t in FlattenTroop(troop.Captain))
                    yield return t;

            if (troop.UpgradeTargets != null)
                foreach (var up in troop.UpgradeTargets)
                foreach (var t in FlattenTroop(up))
                    yield return t;
        }
    }
}
