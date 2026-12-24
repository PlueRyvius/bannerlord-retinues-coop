using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Retinues.Behaviors.Doctrines;
using Retinues.Behaviors.Experience;
using Retinues.Behaviors.Retinues;
using Retinues.Behaviors.Staging;
using Retinues.Behaviors.Troops;
using Retinues.Behaviors.Unlocks;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Messages and pop-ups the server raises for one player. The server has no screen, so it
    /// sends them to every player's game under the snapshot key <see cref="Key"/>, addressed to a
    /// hero, and only that hero's game shows them, in its own language. Each line is: hero id, kind,
    /// then the kind's fields, separated by tabs.
    /// </summary>
    [SafeClass]
    public static class CoopNotices
    {
        /// <summary>The snapshot key notices travel under (no faction has it).</summary>
        public const string Key = "retinues:notice";

        private const string WorkshopsKind = "workshopsStarted";
        private const string ItemsKind = "itemsUnlocked";
        private const string ProgressKind = "retinueProgress";
        private const string UnlockedKind = "retinueUnlocked";
        private const string TroopsKind = "troopsUnlocked";
        private const string SkillPointsKind = "skillPoints";
        private const string FeatKind = "featCompleted";
        private const string EquippedKind = "itemEquipped";
        private const string TrainedKind = "skillTrained";

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Server                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Server: the player's workshops that started work on an item, for the workshops notice
        /// (fields: workshop type id, settlement id and item id, for each).
        /// </summary>
        public static void WorkshopsStarted(
            Hero hero,
            IEnumerable<ItemUnlockNotifier.WorkshopStartInfo> starts
        ) =>
            Send(
                hero,
                WorkshopsKind,
                [
                    .. starts.SelectMany(s =>
                        new[] { s.WorkshopTypeId, s.SettlementId, s.Item?.StringId }
                    ),
                ]
            );

        /// <summary>
        /// Server: how items were unlocked for the player (fields: the method, then item ids). The
        /// items themselves, and their announcement, come with <see cref="CoopItems"/>.
        /// </summary>
        public static void ItemsUnlocked(
            Hero hero,
            ItemUnlockNotifier.UnlockMethod method,
            IEnumerable<WItem> items
        ) => Send(hero, ItemsKind, [method.ToString(), .. items.Select(i => i.StringId)]);

        /// <summary>Server: progress toward a culture's retinue, for the player's message log.</summary>
        public static void RetinueProgress(
            Hero hero,
            string cultureId,
            int source,
            int deltaPoints,
            int totalPoints
        ) => Send(hero, ProgressKind, cultureId, Int(source), Int(deltaPoints), Int(totalPoints));

        /// <summary>Server: a retinue the player's clan unlocked, for the new retinue pop-up.</summary>
        public static void RetinueUnlocked(Hero hero, string retinueId, string retinueName) =>
            Send(hero, UnlockedKind, retinueId, retinueName);

        /// <summary>Server: clan or kingdom troops the player unlocked, for the new troops pop-up.</summary>
        public static void TroopsUnlocked(
            Hero hero,
            bool isKingdom,
            string factionName,
            string troopId,
            int count,
            bool bannerHint
        ) =>
            Send(
                hero,
                TroopsKind,
                isKingdom ? "1" : "0",
                factionName,
                troopId,
                Int(count),
                bannerHint ? "1" : "0"
            );

        /// <summary>Server: skill points a troop (or, with no troop, the clan's pool) earned.</summary>
        public static void SkillPoints(Hero hero, string troopName, int points) =>
            Send(hero, SkillPointsKind, troopName ?? "", Int(points));

        /// <summary>Server: a feat the player's clan completed, for the feat notice.</summary>
        public static void FeatCompleted(Hero hero, string featId) => Send(hero, FeatKind, featId);

        /// <summary>Server: a troop finished equipping an item (timed equipping).</summary>
        public static void ItemEquipped(Hero hero, string troopName, WItem item) =>
            Send(hero, EquippedKind, troopName, item.StringId, item.Name);

        /// <summary>Server: a troop finished training a skill point (timed training).</summary>
        public static void SkillTrained(
            Hero hero,
            string troopName,
            SkillObject skill,
            int value
        ) => Send(hero, TrainedKind, troopName, skill?.StringId, Int(value));

        private static void Send(Hero hero, string kind, params string[] fields)
        {
            var broadcast = CoopBridge.Broadcast;
            if (broadcast == null || !CoopState.IsServer || hero?.StringId == null)
                return;

            var parts = new string[fields.Length + 2];
            parts[0] = hero.StringId;
            parts[1] = kind;
            for (int i = 0; i < fields.Length; i++)
                parts[i + 2] = Clean(fields[i]);

            broadcast(Key, string.Join("\t", parts));
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                     Player's game                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Player's game: shows a notice addressed to this game's hero.</summary>
        internal static void Apply(string payload)
        {
            if (!CoopState.IsClient || string.IsNullOrEmpty(payload))
                return;

            var f = payload.Split('\t');
            if (f.Length < 2 || f[0] != Hero.MainHero?.StringId)
                return;

            switch (f[1])
            {
                case WorkshopsKind when f.Length >= 5:
                    ShowWorkshopsStarted(f);
                    break;
                case ItemsKind when f.Length >= 4:
                    if (Enum.TryParse(f[2], out ItemUnlockNotifier.UnlockMethod method))
                        CoopItems.Expect(method, f.Skip(3));
                    break;
                case ProgressKind when f.Length >= 6:
                    RetinuesBehavior.ShowProgress(
                        WCulture.Get(f[2]),
                        (RetinuesBehavior.RetinueProgressSource)ParseInt(f[3]),
                        ParseInt(f[4]),
                        ParseInt(f[5])
                    );
                    break;
                case UnlockedKind when f.Length >= 4:
                    RetinuesBehavior.ShowUnlockedPopup(f[2], f[3]);
                    break;
                case TroopsKind when f.Length >= 7:
                    TroopUnlockerBehavior.ShowUnlockPopupFromServer(
                        f[2] == "1",
                        f[3],
                        f[4],
                        ParseInt(f[5]),
                        f[6] == "1"
                    );
                    break;
                case SkillPointsKind when f.Length >= 4:
                    SkillPointExperienceGain.ShowPoints(f[2], ParseInt(f[3]));
                    break;
                case FeatKind when f.Length >= 3:
                    DoctrinesBehavior.ShowFeatCompleted(f[2]);
                    break;
                case EquippedKind when f.Length >= 5:
                    StagedItemProgressBehavior.ShowEquipped(f[2], WItem.Get(f[3])?.Name ?? f[4]);
                    break;
                case TrainedKind when f.Length >= 5:
                    StagedSkillProgressBehavior.ShowTrained(
                        f[2],
                        MBObjectManager.Instance?.GetObject<SkillObject>(f[3]),
                        ParseInt(f[4])
                    );
                    break;
                default:
                    Log.Debug($"Co-op: ignored notice '{f[1]}'.");
                    break;
            }
        }

        private static void ShowWorkshopsStarted(string[] f)
        {
            var starts = new List<ItemUnlockNotifier.WorkshopStartInfo>();
            for (int i = 2; i + 2 < f.Length; i += 3)
                starts.Add(
                    new ItemUnlockNotifier.WorkshopStartInfo
                    {
                        WorkshopTypeName = WorkshopType.Find(f[i])?.Name?.ToString(),
                        SettlementName = Settlement.Find(f[i + 1])?.Name?.ToString(),
                        Item = WItem.Get(f[i + 2]),
                    }
                );
            ItemUnlockNotifier.WorkshopsStarted(starts);
        }

        private static string Clean(string text) =>
            (text ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static int ParseInt(string text) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
                ? v
                : 0;
    }
}
