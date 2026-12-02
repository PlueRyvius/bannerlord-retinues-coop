using System;
using System.Collections.Generic;
using System.Linq;
using Retinues.Behaviors.Experience;
using Retinues.Domain;
using Retinues.Domain.Characters.Services.Skills;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Helpers;
using Retinues.Domain.Equipments.Models;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Editor.MVC.Pages.Equipment.Services;
using Retinues.Interface.Services;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace Retinues.Editor.MVC.Pages.Library.Services
{
    /// <summary>
    /// Library imports with several players (co-op): an import must keep to the editor's rules
    /// and pay what the editor would have charged. Each troop the import changed is checked
    /// against the editor's limits (skill caps and totals, item unlocks, tiers, skills and
    /// weight and value limits), and costs the skill points and gold the editor charges for the
    /// difference from the troop it replaced (items come from stock first). If a troop breaks a
    /// limit or the player cannot pay, the import is undone. In single player an import still
    /// bypasses the rules, as its confirmation says.
    /// </summary>
    internal static class ImportRules
    {
        /// <summary>Whether imports are checked and charged: with several players only.</summary>
        public static bool Enforced => TroopOwners.IsMultiplayer;

        // The last refusal, for the co-op server to send back to the player.
        private static TextObject _lastRefusal;

        /// <summary>Takes the reason of the last refused import, if any (and forgets it).</summary>
        public static TextObject TakeRefusal()
        {
            var r = _lastRefusal;
            _lastRefusal = null;
            return r;
        }

        /// <summary>
        /// Runs an import on a faction. With several players, checks and charges it afterwards,
        /// undoes it when it breaks a rule, and returns false with the reason.
        /// </summary>
        public static bool Run(IBaseFaction faction, Func<bool> import, out TextObject reason)
        {
            reason = null;
            var before = Enforced ? Capture(faction) : null;
            if (!import())
                return false;
            if (before == null || CheckAndCharge(before, out reason))
                return true;
            _lastRefusal = reason;
            return false;
        }

        /// <summary>The faction and its troops as they were before an import.</summary>
        internal sealed class Before
        {
            public IBaseFaction Faction;
            public string FactionXml;
            public readonly Dictionary<string, TroopState> Troops = new(StringComparer.Ordinal);
        }

        internal sealed class TroopState
        {
            public string Xml;
            public int SkillPoints;
            public int SkillPointsExperience;
            public readonly Dictionary<string, int> Skills = new(StringComparer.Ordinal);
            public int SkillTotal;
            public Dictionary<string, int> Required = [];
            public readonly HashSet<string> Items = new(StringComparer.Ordinal);
            public readonly List<Func<EquipmentIndex, WItem>> Sets = [];
        }

        /// <summary>Captures the faction before an import changes it.</summary>
        public static Before Capture(IBaseFaction faction)
        {
            var before = new Before { Faction = faction, FactionXml = faction?.SerializeAll() };
            if (faction == null)
                return before;

            foreach (var troop in TroopsOf(faction))
                before.Troops[troop.StringId] = StateOf(troop);
            return before;
        }

        /// <summary>
        /// After an import: checks every changed troop and charges for them, or undoes the import
        /// and returns false with the reason.
        /// </summary>
        public static bool CheckAndCharge(Before before, out TextObject reason)
        {
            reason = null;
            var faction = before?.Faction;
            if (faction == null)
                return true;

            int points = 0; // shared pool: net points the import needs
            int gold = 0;
            var stockUse = new Dictionary<string, int>(StringComparer.Ordinal);
            var stockBack = new Dictionary<string, int>(StringComparer.Ordinal);
            var troopPoints = new Dictionary<WCharacter, int>();

            foreach (var troop in TroopsOf(faction))
            {
                before.Troops.TryGetValue(troop.StringId, out var was);
                if (was != null && was.Xml == troop.SerializeAll())
                    continue; // unchanged

                if (!WithinLimits(troop, was, out reason))
                {
                    Undo(before);
                    return false;
                }

                // Skill points: a raise costs one, a lowering gives one back, as in the editor.
                int net = 0;
                foreach (var (skill, value) in troop.Skills)
                {
                    int old = 0;
                    if (was != null)
                        was.Skills.TryGetValue(skill.StringId, out old);
                    net += value - old;
                }

                // The import replaced the troop's own points with the file's: keep its own.
                troop.SkillPoints = was?.SkillPoints ?? 0;
                troop.SkillPointsExperience = was?.SkillPointsExperience ?? 0;

                if (Configuration.SkillPointsMustBeEarned && !troop.IsHero)
                {
                    if (Configuration.SharedSkillPointsPool)
                        points += net;
                    else
                        troopPoints[troop] = net;
                }

                // Items: what the roster needs beyond before comes from stock, then gold.
                if (Configuration.EquipmentCostsMoney)
                {
                    var after = StocksHelper.SnapshotRequiredCounts(troop.EquipmentRoster);
                    var old = was?.Required ?? [];
                    foreach (var kv in after)
                    {
                        old.TryGetValue(kv.Key, out var had);
                        int more = kv.Value - had;
                        if (more <= 0)
                            continue;
                        var item = WItem.Get(kv.Key);
                        if (item == null)
                            continue;
                        stockUse.TryGetValue(kv.Key, out var taken);
                        int fromStock = Math.Max(0, Math.Min(item.Stock - taken, more));
                        if (fromStock > 0)
                            stockUse[kv.Key] = taken + fromStock;
                        gold += EquipEconomy.ComputeEquipCost(item) * (more - fromStock);
                    }
                    foreach (var kv in old)
                    {
                        after.TryGetValue(kv.Key, out var now);
                        if (kv.Value > now)
                        {
                            stockBack.TryGetValue(kv.Key, out var back);
                            stockBack[kv.Key] = back + kv.Value - now;
                        }
                    }
                }
            }

            // Can the player pay?
            if (points > 0 && SharedSkillPoolBehavior.SharedSkillPoints < points)
                return Refuse(before, NotEnoughPoints(points), out reason);
            foreach (var kv in troopPoints)
                if (kv.Value > 0 && kv.Key.SkillPoints < kv.Value)
                    return Refuse(before, NotEnoughPoints(kv.Value), out reason);
            if (gold > 0 && Player.Gold < gold)
                return Refuse(
                    before,
                    L.T(
                            "import_not_enough_gold",
                            "The import needs {GOLD} denars for equipment; you have {HAVE}."
                        )
                        .SetTextVariable("GOLD", gold)
                        .SetTextVariable("HAVE", Player.Gold),
                    out reason
                );

            // Charge.
            if (points != 0)
                SharedSkillPoolBehavior.SharedSkillPoints = Math.Max(
                    0,
                    SharedSkillPoolBehavior.SharedSkillPoints - points
                );
            foreach (var kv in troopPoints)
                kv.Key.SkillPoints = Math.Max(0, kv.Key.SkillPoints - kv.Value);
            if (gold > 0)
                Player.TrySpendGold(gold);
            foreach (var kv in stockUse)
                WItem.Get(kv.Key)?.DecreaseStock(kv.Value);
            StocksHelper.StockItems(stockBack);
            return true;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Limits                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private static bool WithinLimits(WCharacter troop, TroopState was, out TextObject reason)
        {
            reason = null;
            if (troop.IsHero)
                return true;

            // Skills: a raised skill may not pass the cap; a larger total may not pass the limit.
            int cap = SkillRules.GetSkillCap(troop);
            foreach (var (skill, value) in troop.Skills)
            {
                int old = 0;
                if (was != null)
                    was.Skills.TryGetValue(skill.StringId, out old);
                if (value > old && value > cap)
                {
                    reason = L.T(
                            "import_over_skill_cap",
                            "{TROOP}: {SKILL} {VALUE} is over the cap of {CAP}."
                        )
                        .SetTextVariable("TROOP", troop.Name)
                        .SetTextVariable("SKILL", skill.Name)
                        .SetTextVariable("VALUE", value)
                        .SetTextVariable("CAP", cap);
                    return false;
                }
            }

            int used = troop.SkillTotalUsed;
            if (used > (was?.SkillTotal ?? 0) && used > troop.SkillTotal)
            {
                reason = L.T(
                        "import_over_skill_total",
                        "{TROOP}: {USED} skill points in total is over the limit of {LIMIT}."
                    )
                    .SetTextVariable("TROOP", troop.Name)
                    .SetTextVariable("USED", used)
                    .SetTextVariable("LIMIT", troop.SkillTotal);
                return false;
            }

            // Items: each item the troop didn't have must pass the editor's equip check, and each
            // set must keep to the weight and value limits (or not grow, if already over).
            var sets = troop.EquipmentRoster?.Equipments ?? [];
            for (int i = 0; i < sets.Count; i++)
            {
                var set = sets[i];
                if (set == null)
                    continue;

                var ctx = new EquipContext(EditorMode.Player, false, troop, set);
                Func<EquipmentIndex, WItem> planned = set.Get;

                for (int s = 0; s < (int)EquipmentIndex.NumEquipmentSetSlots; s++)
                {
                    var slot = (EquipmentIndex)s;
                    var item = set.Get(slot);
                    if (item == null || (was != null && was.Items.Contains(item.StringId)))
                        continue;

                    var decision = EquipRules.CanSetItem(ctx, planned, slot, item);
                    if (!decision.Allowed)
                    {
                        reason = L.T("import_item_not_allowed", "{TROOP}: {ITEM} ({REASON}).")
                            .SetTextVariable("TROOP", troop.Name)
                            .SetTextVariable("ITEM", item.Name)
                            .SetTextVariable("REASON", decision.Tooltip);
                        return false;
                    }
                }

                if (!ctx.WeightLimitActive && !ctx.ValueLimitActive)
                    continue;

                var current =
                    was != null && i < was.Sets.Count
                        ? EquipmentLimitsHelper.GetTotals(was.Sets[i])
                        : default;
                var next = EquipmentLimitsHelper.GetTotals(planned);
                int tier = troop.Tier;
                if (
                    ctx.WeightLimitActive
                    && !EquipmentLimitsHelper.FitsWeight(
                        current,
                        next,
                        EquipmentLimitsHelper.GetWeightLimit(
                            tier,
                            Configuration.EquipmentWeightLimitMultiplier
                        ),
                        allowNonIncreasingWhenOver: true
                    )
                )
                {
                    reason = L.T("import_too_heavy", "{TROOP}: equipment too heavy.")
                        .SetTextVariable("TROOP", troop.Name);
                    return false;
                }
                if (
                    ctx.ValueLimitActive
                    && !EquipmentLimitsHelper.FitsValue(
                        current,
                        next,
                        EquipmentLimitsHelper.GetValueLimit(
                            tier,
                            Configuration.EquipmentValueLimitMultiplier
                        ),
                        allowNonIncreasingWhenOver: true
                    )
                )
                {
                    reason = L.T("import_too_valuable", "{TROOP}: equipment too valuable.")
                        .SetTextVariable("TROOP", troop.Name);
                    return false;
                }
            }

            return true;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Helpers                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        private static TextObject NotEnoughPoints(int needed) =>
            L.T("import_not_enough_points", "The import needs {POINTS} skill points.")
                .SetTextVariable("POINTS", needed);

        private static bool Refuse(Before before, TextObject why, out TextObject reason)
        {
            Undo(before);
            reason = why;
            return false;
        }

        /// <summary>Puts the faction and its troops back as they were; frees troops the import added.</summary>
        private static void Undo(Before before)
        {
            var faction = before.Faction;
            foreach (var troop in TroopsOf(faction).ToList())
            {
                if (before.Troops.TryGetValue(troop.StringId, out var was))
                    continue;
                if (troop.IsCustom && troop.IsActiveStub)
                {
                    troop.IsActiveStub = false;
                    troop.HiddenInEncyclopedia = true;
                }
            }

            foreach (var kv in before.Troops)
                WCharacter.Get(kv.Key)?.Deserialize(kv.Value.Xml);

            if (!string.IsNullOrEmpty(before.FactionXml))
                faction.Deserialize(before.FactionXml);

            WCharacter.InvalidateTroopSourceCaches();
        }

        private static TroopState StateOf(WCharacter troop)
        {
            var state = new TroopState
            {
                Xml = troop.SerializeAll(),
                SkillPoints = troop.SkillPoints,
                SkillPointsExperience = troop.SkillPointsExperience,
                SkillTotal = troop.SkillTotalUsed,
                Required = StocksHelper.SnapshotRequiredCounts(troop.EquipmentRoster),
            };
            foreach (var (skill, value) in troop.Skills)
                state.Skills[skill.StringId] = value;
            foreach (var set in troop.EquipmentRoster?.Equipments ?? [])
            {
                var items = new WItem[(int)EquipmentIndex.NumEquipmentSetSlots];
                for (int s = 0; s < items.Length; s++)
                {
                    items[s] = set?.Get((EquipmentIndex)s);
                    if (items[s] != null)
                        state.Items.Add(items[s].StringId);
                }
                state.Sets.Add(slot => items[(int)slot]);
            }
            return state;
        }

        /// <summary>The faction's custom troops, with captains.</summary>
        private static IEnumerable<WCharacter> TroopsOf(IBaseFaction faction)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var troop in faction?.Troops ?? [])
            {
                if (troop == null || troop.IsHero || !troop.IsCustom)
                    continue;
                if (seen.Add(troop.StringId))
                    yield return troop;
                var captain = troop.Captain;
                if (captain != null && seen.Add(captain.StringId))
                    yield return captain;
            }
        }
    }
}
