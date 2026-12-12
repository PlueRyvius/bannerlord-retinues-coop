using System;
using HarmonyLib;
using Retinues.Behaviors.Doctrines.Catalogs;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Behaviors.Doctrines.Feats.Loot;
using Retinues.Safety.Uninstall;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;

namespace Retinues.Behaviors.Doctrines.Patches
{
    [HarmonyPatch(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnPrisonBreakEnd))]
    internal static class PrisonBreakFeatPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hero prisonerHero, bool isSucceeded)
        {
            try
            {
                // The dedicated prison-break result excludes ransoms and random escapes.
                if (!isSucceeded || UninstallBehavior.IsPrepared)
                    return;

                // Co-op: the prison break runs on the player's game, whose feat progress the
                // server's doctrines overwrite. Send it to the server, which counts it for that
                // player (CoopFeats.PrisonBreak). The server itself never counts one here.
                if (Compatibility.Coop.CoopState.IsClient)
                {
                    Compatibility.Coop.CoopFeats.ReportPrisonBreak(prisonerHero);
                    return;
                }
                if (Compatibility.Coop.CoopState.IsServer)
                    return;

                Count(prisonerHero);
            }
            catch (Exception ex)
            {
                Log.Exception(ex, "Could not record Rescue Mission prison-break progress.");
            }
        }

        /// <summary>Counts a successful prison break of <paramref name="prisonerHero"/> for the current player.</summary>
        internal static void Count(Hero prisonerHero)
        {
            try
            {
                var feat = Feat.Get(FeatCatalog.PR_RescueMission.Id);
                if (feat?.IsInProgress == true && Feat_PragmaticScavengers_RescueMission.IsAlliedLord(prisonerHero))
                    feat.Add();
            }
            catch (Exception ex)
            {
                Log.Exception(ex, "Could not record Rescue Mission prison-break progress.");
            }
        }
    }
}
