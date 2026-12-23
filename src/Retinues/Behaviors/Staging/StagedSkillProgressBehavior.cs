using Retinues.Domain.Characters.Wrappers;
using Retinues.Framework.Behaviors;
using Retinues.Interface.Services;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace Retinues.Behaviors.Staging
{
    /// <summary>
    /// Advances staged skill training progress for NPC troops and applies skill points when ready.
    /// </summary>
    public sealed class StagedSkillProgressBehavior : BaseCampaignBehavior
    {
        /// <summary>
        /// Returns true when staged training is enabled via settings.
        /// </summary>
        public override bool IsActive => Configuration.TrainingTakesTime;

        /// <summary>
        /// Hourly tick handler that progresses staged skill points and finalizes them when thresholds are met.
        /// </summary>
        protected override void OnHourlyTick()
        {
            var sites = new StagedWorkSites(Configuration.TrainingProgressesWhileTravelling);
            if (sites.AllIdle)
                return;

            float pointsPerDay = Configuration.SkillProgressPerDay;
            if (pointsPerDay <= 0.01f)
                pointsPerDay = 0.01f;

            float progressDelta = pointsPerDay / 24f;

            bool changed = false;

            foreach (var wc in WCharacter.All)
            {
                if (wc == null || wc.IsHero)
                    continue;

                if (!wc.HasAnyStagedSkillPoints())
                    continue;

                var owner = StagedWorkSites.OwnerOf(wc);
                if (!sites.Advances(owner))
                    continue;

                wc.SkillStagingProgress = MathF.Max(0f, wc.SkillStagingProgress + progressDelta);

                // Allow faster-than-1.0 multipliers to convert multiple points per hour.
                int safety = 0;
                while (
                    wc.SkillStagingProgress >= 1f && wc.HasAnyStagedSkillPoints() && safety < 128
                )
                {
                    if (!wc.TryApplyOneStagedSkillPointRandom(out var skill, out var newValue))
                        break;

                    wc.SkillStagingProgress -= 1f;
                    changed = true;
                    safety++;

                    Announce(owner, wc.Name?.ToString() ?? wc.StringId, skill, newValue);
                }
                if (!wc.HasAnyStagedSkillPoints())
                    wc.SkillStagingProgress = 0f;
            }

            if (changed)
                Log.Debug("SkillStagingBehavior: applied staged skill points.");
        }

        /// <summary>
        /// Tells the player a troop finished training a skill point. The co-op server has no screen:
        /// the message goes to the game of the player who owns the troop, if one does.
        /// </summary>
        private static void Announce(Hero owner, string troopName, SkillObject skill, int value)
        {
            if (Compatibility.Coop.CoopState.IsServerProcess)
                Compatibility.Coop.CoopNotices.SkillTrained(owner, troopName, skill, value);
            else
                ShowTrained(troopName, skill, value);
        }

        /// <summary>Shows the skill improved message: troop name, skill name, new skill value.</summary>
        internal static void ShowTrained(string troopName, SkillObject skill, int value) =>
            Notifications.Message(
                L.T("staged_skill_unlock", "{TROOP} improved {SKILL} to {VALUE}.")
                    .SetTextVariable("TROOP", troopName)
                    .SetTextVariable(
                        "SKILL",
                        skill?.Name?.ToString() ?? skill?.StringId ?? "unknown"
                    )
                    .SetTextVariable("VALUE", value)
            );
    }
}
