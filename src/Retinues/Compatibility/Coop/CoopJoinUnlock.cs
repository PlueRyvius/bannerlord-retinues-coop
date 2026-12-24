using System.Collections.Generic;
using Retinues.Behaviors.Presets;
using Retinues.Behaviors.Retinues;
using Retinues.Behaviors.Troops;
using Retinues.Behaviors.Unlocks;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Domain;
using Retinues.Framework.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Engine;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Server: unlocks clan and kingdom troops, creates the default retinues and unlocks starter items, for players who join a running campaign. Single player unlocks at
    /// character creation and game load, but a Coop player's hero appears after the server has loaded, so with
    /// "Always Unlocked" (Freeform) their clan never got its troops until something else (a fief) triggered it.
    /// </summary>
    internal static class CoopJoinUnlock
    {
        private static readonly HashSet<string> _seen = [];
        private static readonly Dictionary<string, float> _mismatchSince = [];
        private static float _next;

        [StaticClearAction]
        internal static void Clear()
        {
            _seen.Clear();
            _mismatchSince.Clear();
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

            var joined = new List<Hero>();
            foreach (var hero in TroopOwners.PlayerHeroes)
            {
                // Wait for the player's clan: Coop sets it up a moment after the hero.
                if (hero?.Clan == null)
                    continue;
                // And for its culture: the new clan can show another culture than the one the player chose for a
                // moment, and troops unlocked then would be built from it (unlocking skips a clan that has troops).
                // A clan that keeps another culture (an imported hero's) goes ahead after 20 s.
                if (hero.Culture != null && hero.Clan.Culture != hero.Culture)
                {
                    if (!_mismatchSince.TryGetValue(hero.StringId, out var since))
                        _mismatchSince[hero.StringId] = since = now;
                    if (now - since < 20f)
                        continue;
                }
                // Keyed by clan and culture too, so a later change runs the setup again (each part skips what exists).
                if (_seen.Add($"{hero.StringId}|{hero.Clan.StringId}|{hero.Clan.Culture?.StringId}"))
                    joined.Add(hero);
            }

            // Unlocking skips any faction that already has its troops, so this is safe for everyone.
            if (joined.Count == 0)
                return;

            TroopUnlockerBehavior.TryUnlockNow(fromBootstrap: true);

            // The default retinues come at character creation and game load too; both skip any that exist.
            if (RetinuesBehavior.TryGetInstance(out var retinues))
                retinues.EnsureDefaultRetinuesForPlayers();

            // Starter items: the bootstrap gave the server's own culture's, once.
            foreach (var hero in joined)
            {
                var culture = WClan.Get(hero.Clan)?.Culture;
                if (culture?.Base == null)
                    continue;
                using (Player.ActAs(hero))
                    UnlocksBootstrapBehavior.EnsureStarterUnlocksForJoinedPlayer(culture);
            }
        }
    }
}
