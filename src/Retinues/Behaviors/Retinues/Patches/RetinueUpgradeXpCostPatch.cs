using System;
using HarmonyLib;
using Retinues.Behaviors.Experience.Patches;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;

namespace Retinues.Behaviors.Retinues.Patches
{
    /// <summary>
    /// Prices an upgrade into a retinue by its tiers even when the retinue is not among the source's
    /// upgrade targets. Retinues adds it there only while the party screen is open, so a call made at
    /// any other time got the game's "invalid" cost (100,000,000). In Coop the server replays the
    /// player's upgrade through SkillLevelingManager.OnUpgradeTroops, which grants Leadership XP of
    /// 2.5% of that cost per troop: 2,500,000 XP each, sending Leadership into the hundreds.
    /// </summary>
    [HarmonyPatch(
        typeof(DefaultPartyTroopUpgradeModel),
        nameof(DefaultPartyTroopUpgradeModel.GetXpCostForUpgrade)
    )]
    internal static class RetinueUpgradeXpCostPatch
    {
        private const int VanillaInvalidXpCost = 100000000;

        [HarmonyPostfix]
        private static void Postfix(
            PartyBase party,
            CharacterObject characterObject,
            CharacterObject upgradeTarget,
            ref int __result
        )
        {
            try
            {
                if (__result < VanillaInvalidXpCost || characterObject == null || upgradeTarget == null)
                    return;
                if (WCharacter.Get(upgradeTarget)?.IsRetinue != true)
                    return;
                if (WCharacter.Get(characterObject)?.IsRetinue == true)
                    return;

                int cost = SkillPointExperiencePatches.SumTierUpgradeCost(
                    characterObject.Tier,
                    upgradeTarget
                );
                if (cost > 0)
                    __result = cost;
            }
            catch (Exception ex)
            {
                Log.Exception(ex, "Retinue upgrade XP cost failed.");
            }
        }
    }
}
