using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;

namespace Retinues.Behaviors.Experience
{
    /// <summary>
    /// Persists the shared skill points pool used when the Shared Skill Points Pool setting is on.
    /// When that setting is active, all custom troops contribute XP to and spend skill points from
    /// this pool instead of per-troop pools.
    ///
    /// Each player clan has its own pool: the pool is always the acting player's
    /// (<see cref="Player.ActAs"/>). This game's own clan keeps the fields it always had, so a
    /// single-player save is unchanged; other clans (co-op players, on the server) are kept apart.
    /// </summary>
    public sealed class SharedSkillPoolBehavior : BaseCampaignBehavior
    {
        private static SharedSkillPoolBehavior _instance;

        private int _sharedSkillPoints;
        private int _sharedSkillPointsExperience;
        private double _sharedSkillPointProgress;

        // Pools of player clans other than this game's own, by clan id.
        private sealed class ClanPool
        {
            public int Points;
            public double Progress;
        }

        private readonly Dictionary<string, ClanPool> _clanPools = new(StringComparer.Ordinal);

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Static Access                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Available skill points in the acting player clan's pool.
        /// </summary>
        public static int SharedSkillPoints
        {
            get => GetPoints(ActingClanId);
            set => SetPoints(ActingClanId, value);
        }

        /// <summary>Available skill points in a player clan's pool.</summary>
        public static int GetPoints(string clanId)
        {
            if (_instance == null)
                return 0;
            if (IsOwnClan(clanId))
                return _instance._sharedSkillPoints;
            return _instance._clanPools.TryGetValue(clanId, out var pool) ? pool.Points : 0;
        }

        /// <summary>Sets the skill points in a player clan's pool.</summary>
        public static void SetPoints(string clanId, int value)
        {
            if (_instance == null)
                return;
            if (IsOwnClan(clanId))
                _instance._sharedSkillPoints = value;
            else
                _instance.PoolOf(clanId).Points = value;
        }

        /// <summary>
        /// The acting player clan's progress toward its next pool point, as a fraction of a point (0 to 1).
        /// </summary>
        public static double SharedSkillPointProgress => GetProgress(ActingClanId);

        /// <summary>A player clan's progress toward its next pool point, as a fraction of a point.</summary>
        public static double GetProgress(string clanId)
        {
            if (_instance == null)
                return 0d;
            if (IsOwnClan(clanId))
                return _instance._sharedSkillPointProgress;
            return _instance._clanPools.TryGetValue(clanId, out var pool) ? pool.Progress : 0d;
        }

        /// <summary>Sets a player clan's progress toward its next pool point (a co-op player's game takes the server's).</summary>
        public static void SetProgress(string clanId, double value)
        {
            if (_instance == null)
                return;
            if (IsOwnClan(clanId))
                _instance._sharedSkillPointProgress = value;
            else
                _instance.PoolOf(clanId).Progress = value;
        }

        private static string ActingClanId => Player.Clan?.StringId;

        private static bool IsOwnClan(string clanId) =>
            string.IsNullOrEmpty(clanId) || clanId == Hero.MainHero?.Clan?.StringId;

        private ClanPool PoolOf(string clanId)
        {
            if (!_clanPools.TryGetValue(clanId, out var pool))
                _clanPools[clanId] = pool = new ClanPool();
            return pool;
        }

        /// <summary>
        /// Legacy raw XP, retained only for migrating old saves.
        /// </summary>
        public static int SharedSkillPointsExperience
        {
            get => _instance?._sharedSkillPointsExperience ?? 0;
            set
            {
                if (_instance != null)
                    _instance._sharedSkillPointsExperience = value;
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Construction                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        public SharedSkillPoolBehavior()
        {
            _instance = this;
        }

        internal static int AddExperience(int experience, int requiredExperience)
        {
            if (_instance == null)
                return 0;

            var clanId = ActingClanId;
            if (!IsOwnClan(clanId))
            {
                var pool = _instance.PoolOf(clanId);
                int earned = SkillPointProgress.Add(
                    ref pool.Progress,
                    experience,
                    requiredExperience
                );
                pool.Points += earned;
                return earned;
            }

            _instance.MigrateLegacyExperience();
            int points = SkillPointProgress.Add(
                ref _instance._sharedSkillPointProgress,
                experience,
                requiredExperience
            );
            _instance._sharedSkillPoints += points;
            return points;
        }

        protected override void OnGameLoadFinished() => MigrateLegacyExperience();

        private void MigrateLegacyExperience()
        {
            if (_sharedSkillPointsExperience <= 0)
                return;

            // Old saves did not record which troop earned the remainder. Preserve its best
            // attainable value using the cheapest eligible troop, independent of XP event order.
            // If no eligible troop exists yet, keep the old XP until one becomes available.
            int cheapest = int.MaxValue;
            foreach (var troop in WCharacter.All)
            {
                if (troop == null || troop.IsHero || troop.IsVanilla || !troop.IsPlayerFactionTroop)
                    continue;
                int cost = SkillPointExperienceGain.GetXpRequiredForSkillPoint(troop.Base);
                if (cost > 0 && cost < 100000000)
                    cheapest = Math.Min(cheapest, cost);
            }

            if (cheapest == int.MaxValue)
                return;

            _sharedSkillPoints += SkillPointProgress.MigrateLegacy(
                ref _sharedSkillPointProgress,
                ref _sharedSkillPointsExperience,
                cheapest
            );
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Sync Data                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private const string SharedSkillPointsKey = "Retinues_SharedSkillPoints";
        private const string SharedSkillPointsExperienceKey =
            "Retinues_SharedSkillPointsExperience";

        public override void SyncData(IDataStore dataStore)
        {
            try
            {
                var clanPools = dataStore.IsSaving ? WriteClanPools() : "";
                dataStore.SyncData("Retinues_ClanSkillPools", ref clanPools);
                if (dataStore.IsLoading)
                    ReadClanPools(clanPools);

                dataStore.SyncData(SharedSkillPointsKey, ref _sharedSkillPoints);
                dataStore.SyncData(
                    SharedSkillPointsExperienceKey,
                    ref _sharedSkillPointsExperience
                );
                dataStore.SyncData("Retinues_SharedSkillPointProgress", ref _sharedSkillPointProgress);
            }
            catch (Exception e)
            {
                Log.Exception(e, "SharedSkillPoolBehavior.SyncData failed.");
            }
        }

        // One "clanId|points|progress" line per clan pool.
        private string WriteClanPools()
        {
            var sb = new StringBuilder();
            foreach (var kv in _clanPools)
                sb.Append(kv.Key)
                    .Append('|')
                    .Append(kv.Value.Points.ToString(CultureInfo.InvariantCulture))
                    .Append('|')
                    .Append(kv.Value.Progress.ToString("R", CultureInfo.InvariantCulture))
                    .Append('\n');
            return sb.ToString();
        }

        private void ReadClanPools(string text)
        {
            _clanPools.Clear();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var f = line.Split('|');
                if (f.Length < 3 || string.IsNullOrEmpty(f[0]))
                    continue;
                var pool = PoolOf(f[0]);
                int.TryParse(
                    f[1],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out pool.Points
                );
                double.TryParse(
                    f[2],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out pool.Progress
                );
            }
        }
    }
}
