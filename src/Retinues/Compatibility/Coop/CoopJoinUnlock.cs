using System.Collections.Generic;
using Retinues.Behaviors.Presets;
using Retinues.Behaviors.Retinues;
using Retinues.Behaviors.Troops;
using Retinues.Domain;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Engine;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Server: unlocks clan and kingdom troops, and creates the default retinues, for players who join a running campaign. Single player unlocks at
    /// character creation and game load, but a Coop player's hero appears after the server has loaded, so with
    /// "Always Unlocked" (Freeform) their clan never got its troops until something else (a fief) triggered it.
    /// </summary>
    internal static class CoopJoinUnlock
    {
        private static readonly HashSet<string> _seen = [];
        private static float _next;

        [StaticClearAction]
        internal static void Clear()
        {
            _seen.Clear();
            _next = 0f;
        }

        internal static void Tick()
        {
            if (!CoopState.IsServer || Campaign.Current == null || !PresetSelectionBehavior.IsPresetSelected)
                return;

            var now = Time.ApplicationTime;
            if (now < _next)
                return;
            _next = now + 2f;

            var joined = false;
            foreach (var hero in TroopOwners.PlayerHeroes)
            {
                // Wait for the player's clan: Coop sets it up a moment after the hero.
                if (hero?.Clan == null)
                    continue;
                if (_seen.Add(hero.StringId))
                    joined = true;
            }

            // Unlocking skips any faction that already has its troops, so this is safe for everyone.
            if (!joined)
                return;

            TroopUnlockerBehavior.TryUnlockNow(fromBootstrap: true);

            // The default retinues come at character creation and game load too; both skip any that exist.
            if (RetinuesBehavior.TryGetInstance(out var retinues))
                retinues.EnsureDefaultRetinuesForPlayers();
        }
    }
}
