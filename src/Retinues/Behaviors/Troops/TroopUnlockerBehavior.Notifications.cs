using System;
using Retinues.Compatibility.Coop;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using Retinues.Interface.Services;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace Retinues.Behaviors.Troops
{
    /// <summary>
    /// Partial class for troop unlock notification utilities.
    /// </summary>
    public sealed partial class TroopUnlockerBehavior
    {
        /// <summary>
        /// Shows a UI popup announcing unlocked faction troops and offers to open the editor.
        /// </summary>
        private static void ShowUnlockPopup(
            IBaseFaction faction,
            WCharacter select,
            int count,
            bool addBannerHint = false
        )
        {
            // The co-op server has no screen: the pop-up goes to the player who leads the clan or
            // kingdom.
            if (CoopState.IsServerProcess)
            {
                CoopNotices.TroopsUnlocked(
                    LeaderOf(faction),
                    faction is WKingdom,
                    faction.Name,
                    select.StringId,
                    count,
                    addBannerHint
                );
                return;
            }

            // Only where the player sees this game: not for another co-op player.
            if (!Player.HasScreen)
                return;

            ShowUnlockPopup(
                faction is WKingdom,
                faction.Name,
                () => EditorLaunchArgs.Player(faction: faction, character: select),
                count,
                addBannerHint,
                delayUntilOnWorldMap: false
            );
        }

        private static Hero LeaderOf(IBaseFaction faction)
        {
            var leader = faction switch
            {
                WKingdom k => k.Base?.Leader,
                WClan c => c.Base?.Leader,
                _ => null,
            };
            return TroopOwners.IsPlayerHero(leader) ? leader : Player.ActingHero;
        }

        /// <summary>
        /// Co-op player's game: the pop-up the server sent. The troops may arrive after it, so they
        /// are looked up when the player opens the editor.
        /// </summary>
        internal static void ShowUnlockPopupFromServer(
            bool isKingdom,
            string factionName,
            string troopId,
            int count,
            bool addBannerHint
        ) =>
            ShowUnlockPopup(
                isKingdom,
                factionName,
                () =>
                    EditorLaunchArgs.Player(
                        faction: isKingdom && Player.Kingdom != null
                            ? Player.Kingdom
                            : Player.Clan,
                        character: WCharacter.Get(troopId)
                    ),
                count,
                addBannerHint,
                delayUntilOnWorldMap: true // It can arrive during a battle.
            );

        private static void ShowUnlockPopup(
            bool isKingdom,
            string factionName,
            Func<EditorLaunchArgs> editorArgs,
            int count,
            bool addBannerHint,
            bool delayUntilOnWorldMap
        )
        {
            var factionType = isKingdom
                ? L.T("faction_type_kingdom", "kingdom")
                : L.T("faction_type_clan", "clan");

            var title = L.T("faction_troops_unlocked_title", "{FACTION} Troops")
                .SetTextVariable("FACTION", factionName);

            var desc = L.T(
                    "faction_troops_unlocked_desc",
                    "{COUNT} new troops are now available for the {FACTION} {FACTION_TYPE}."
                )
                .SetTextVariable("COUNT", count)
                .SetTextVariable("FACTION", factionName)
                .SetTextVariable("FACTION_TYPE", factionType);

            if (addBannerHint)
            {
                var hint = L.S(
                    "faction_troops_unlocked_banner_hint",
                    "\n\nUse the banner icons at the top of the Troops screen to select which troop trees to edit."
                );
                desc = new TextObject(desc.ToString() + hint);
            }

            var go = L.T("go_to_editor", "Go to editor");
            var ok = GameTexts.FindText("str_ok");

            Inquiries.Popup(
                title,
                onChoice1: () => EditorLauncher.Launch(editorArgs()),
                onChoice2: () => { },
                choice1Text: go,
                choice2Text: ok,
                description: desc,
                pauseGame: true,
                delayUntilOnWorldMap: delayUntilOnWorldMap
            );
        }
    }
}
