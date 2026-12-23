using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Retinues.Behaviors.Doctrines.Catalogs;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Settings;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Co-op player's game: captains in battles. Single player swaps 1 in N troops for the captain
    /// where the game's own troop supplier hands them out (CaptainPatch). Coop replaces that supplier
    /// with its own, so no captain ever spawned. Here Coop's origins carry the captain instead.
    ///
    /// Only the character the agent is made from becomes the captain. Everything that is counted
    /// stays on the base troop, which is the one in the party's roster, as in single player:
    /// - the origin keeps the base troop inside, so XP for hits goes to it;
    /// - Coop reports a casualty by character id, and the server drops one whose character is not in
    ///   the party, so a captain's casualty is recorded under the base troop's id.
    /// Coop sends the spawned character to the other players, so they see the captain too.
    ///
    /// Coop's types are found by name; if a Coop update renames one, nothing is patched, this logs
    /// it, and co-op battles have no captains, as before.
    /// </summary>
    [SafeClass]
    public static class CoopCaptains
    {
        private const string SupplierType =
            "GameInterface.Services.MapEvents.TroopSupply.CoopTroopSupplier";
        private const string OriginType =
            "GameInterface.Services.MapEvents.TroopSupply.CoopAgentOrigin";
        private const string CasualtiesType = "Missions.Battles.CasualtyAttributionMap";

        private static bool _patched;
        private static bool _warned;
        private static DateTime _nextTry = DateTime.MinValue;

        /// <summary>Filled by the adapter: Coop's id for a troop, or null.</summary>
        public static Func<CharacterObject, string> IdOf { get; set; }

        /// <summary>Filled by the adapter: the troop with a Coop id, or null.</summary>
        public static Func<string, CharacterObject> TroopOf { get; set; }

        /// <summary>The captain an origin's agent is made from, for the origins that have one.</summary>
        private static readonly ConditionalWeakTable<object, CharacterObject> CaptainOf = new();

        /// <summary>
        /// One side's picks. Coop makes an origin for the same troop many times (previews, counts,
        /// the spawn itself), so a troop, known by its seed, is counted once and keeps its answer.
        /// </summary>
        private sealed class Picks
        {
            public readonly HashSet<int> Seen = [];
            public readonly Dictionary<int, CharacterObject> Captains = [];
            public readonly Dictionary<string, int> Counts = [];
        }

        private static readonly ConditionalWeakTable<object, Picks> PicksOf = new();

        // Coop's object ids (casualties are recorded by them): captain id -> base troop id.
        private static readonly Dictionary<string, string> BaseIds = [];

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Hooks                          //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Player's game: hooks Coop's battle troop supply once. Part of it is in an assembly Coop
        /// may load late, so a miss is tried again.
        /// </summary>
        public static void EnsurePatched()
        {
            if (_patched || DateTime.UtcNow < _nextTry)
                return;
            _nextTry = DateTime.UtcNow.AddSeconds(10);

            var harmony = new Harmony("Retinues.CoopCaptains");
            try
            {
                var origin = AccessTools.TypeByName(OriginType);
                var supply = AccessTools.Method(
                    AccessTools.TypeByName(SupplierType),
                    "CreateOrigin"
                );
                var troop = origin == null ? null : AccessTools.PropertyGetter(origin, "Troop");
                var constructor = origin
                    ?.GetConstructors()
                    .FirstOrDefault(c =>
                        c.GetParameters().FirstOrDefault()?.ParameterType == typeof(CharacterObject)
                    );
                var record = AccessTools.Method(AccessTools.TypeByName(CasualtiesType), "Record");

                // All or nothing: a captain whose casualty is not put on its base troop would never
                // leave the party.
                if (
                    supply == null
                    || troop == null
                    || constructor == null
                    || record == null
                    || record.GetParameters().Length != 4
                    || record.GetParameters()[3].ParameterType != typeof(string)
                )
                {
                    if (_warned)
                        return;
                    _warned = true;
                    Log.Warning(
                        $"Co-op: Coop's battle troop supply was not found (supplier: {supply != null}, origin: {troop != null && constructor != null}, casualties: {record != null}); battles have no captains."
                    );
                    return;
                }

                _patched = true; // Not tried again even if patching throws.
                harmony.Patch(
                    record,
                    prefix: new HarmonyMethod(typeof(CoopCaptains), nameof(BeforeRecord))
                );
                harmony.Patch(
                    troop,
                    postfix: new HarmonyMethod(typeof(CoopCaptains), nameof(AfterGetTroop))
                );
                harmony.Patch(
                    constructor,
                    prefix: new HarmonyMethod(typeof(CoopCaptains), nameof(BeforeOrigin)),
                    postfix: new HarmonyMethod(typeof(CoopCaptains), nameof(AfterOrigin))
                );
                harmony.Patch(
                    supply,
                    postfix: new HarmonyMethod(typeof(CoopCaptains), nameof(AfterCreateOrigin))
                );
                Log.Info("Co-op: captains follow Coop's battle troop supply.");
            }
            catch (Exception e)
            {
                harmony.UnpatchAll(harmony.Id);
                Log.Exception(e, "Co-op: hooking captains failed; battles have no captains.");
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Origins                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>This game's own troop: 1 in N of a base troop gets its captain.</summary>
        private static void AfterCreateOrigin(object __instance, object __result)
        {
            try
            {
                if (__result is not IAgentOriginBase origin)
                    return;
                if (origin.Troop is not CharacterObject troop || troop.IsHero)
                    return;

                var captain = Pick(__instance, origin.UniqueSeed, troop);
                if (captain != null && RememberIds(captain, troop))
                    Mark(origin, captain);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: picking a captain failed.");
            }
        }

        private static CharacterObject Pick(object supplier, int seed, CharacterObject troop)
        {
            var picks = PicksOf.GetOrCreateValue(supplier);
            lock (picks)
            {
                if (!picks.Seen.Add(seed))
                    return picks.Captains.TryGetValue(seed, out var known) ? known : null;

                var wc = WCharacter.Get(troop);
                var captain = wc?.Captain;
                if (captain?.Base == null || !captain.IsCaptainEnabled)
                    return null;
                if (DoctrineCatalog.Captains?.IsAcquiredFor(wc) != true)
                    return null; // That troop's clan doesn't have Captains.

                int rate = Configuration.CaptainSpawnRate;
                picks.Counts.TryGetValue(wc.StringId, out var count);
                picks.Counts[wc.StringId] = ++count;
                if (rate <= 0 || count % rate != 0)
                    return null;

                return picks.Captains[seed] = captain.Base;
            }
        }

        /// <summary>
        /// Another player's captain arrives as a spawned character: the origin made for it keeps
        /// the base troop, so its hits count for a troop the party has.
        /// </summary>
        private static void BeforeOrigin(ref CharacterObject __0, out CharacterObject __state)
        {
            __state = null;
            try
            {
                if (__0 == null || __0.IsHero)
                    return;
                var baseTroop = WCharacter.Get(__0)?.NonVariantBase()?.Base;
                if (baseTroop == null || baseTroop == __0)
                    return;
                __state = __0;
                __0 = baseTroop;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: reading a captain's base troop failed.");
            }
        }

        private static void AfterOrigin(object __instance, CharacterObject __state)
        {
            if (__state != null)
                Mark(__instance, __state);
        }

        private static void Mark(object origin, CharacterObject captain)
        {
            CaptainOf.Remove(origin);
            CaptainOf.Add(origin, captain);
        }

        private static void AfterGetTroop(object __instance, ref BasicCharacterObject __result)
        {
            if (CaptainOf.TryGetValue(__instance, out var captain))
                __result = captain;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Casualties                       //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>Every agent, here and from other players: a captain falls as its base troop.</summary>
        private static void BeforeRecord(ref string __3)
        {
            try
            {
                if (__3 == null)
                    return;
                lock (BaseIds)
                    if (BaseIds.TryGetValue(__3, out var known))
                    {
                        __3 = known;
                        return;
                    }

                // Another player's captain, not picked by this game's own supply.
                if (TroopOf?.Invoke(__3) is not { IsHero: false } character)
                    return;
                var baseTroop = WCharacter.Get(character)?.NonVariantBase()?.Base;
                if (baseTroop == null || baseTroop == character)
                    return;
                if (IdOf?.Invoke(baseTroop) is not { } baseId)
                {
                    Log.Warning(
                        $"Co-op: '{baseTroop.StringId}' has no Coop id; its captain's casualty is lost."
                    );
                    return;
                }
                lock (BaseIds)
                    BaseIds[__3] = baseId;
                __3 = baseId;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: recording a captain's casualty failed.");
            }
        }

        /// <summary>
        /// Notes the captain's and the base troop's Coop ids, before the captain can be fielded.
        /// False when either has none: the captain could not be replicated or its loss counted.
        /// </summary>
        private static bool RememberIds(CharacterObject captain, CharacterObject baseTroop)
        {
            if (
                IdOf?.Invoke(captain) is not { } id
                || IdOf?.Invoke(baseTroop) is not { } baseId
            )
                return false;
            lock (BaseIds)
                BaseIds[id] = baseId;
            return true;
        }

        /// <summary>The session ended: Coop's ids start over in the next.</summary>
        internal static void Reset()
        {
            IdOf = null;
            TroopOf = null;
            lock (BaseIds)
                BaseIds.Clear();
        }
    }
}
