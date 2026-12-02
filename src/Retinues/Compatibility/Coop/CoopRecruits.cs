using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Retinues.Behaviors.Volunteers;
using Retinues.Domain;
using Retinues.Domain.Settlements.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Co-op server: hiring volunteers. A player's game shows the settlement's volunteers swapped
    /// for that player's troops (<see cref="PlayerVolunteerSwapState"/>), and the player hires from
    /// that view. Coop then hires on the server, where it accepts a recruit only if the notable's
    /// slot holds the same troop; nothing is swapped there, so every custom recruit was refused.
    /// Around Coop's hire, the server now applies the same swap for the hiring player (the swap is
    /// deterministic per day, settlement, notable and slot) and restores the slots afterwards, keeping
    /// the ones the hire emptied. Coop's hire handler is internal, so it is found by name; if a Coop
    /// update renames it, this logs that and players' custom recruits stay refused.
    /// </summary>
    [SafeClass]
    public static class CoopRecruits
    {
        private const string HandlerType =
            "GameInterface.Services.TroopRosters.Interfaces.TroopRosterInterface";
        private const string HandlerMethod = "HandleOnRecruitmentDone";

        private static bool _tried;

        /// <summary>Server: hooks Coop's hire handler once.</summary>
        public static void EnsurePatched()
        {
            if (_tried)
                return;
            _tried = true;
            try
            {
                var method = AccessTools.Method(AccessTools.TypeByName(HandlerType), HandlerMethod);
                if (method == null)
                {
                    Log.Warning(
                        $"Co-op: Coop's recruitment handler ({HandlerType}.{HandlerMethod}) was not found; players can't hire their own troops from volunteers."
                    );
                    return;
                }

                new Harmony("Retinues.CoopRecruits").Patch(
                    method,
                    prefix: new HarmonyMethod(typeof(CoopRecruits), nameof(Before)),
                    finalizer: new HarmonyMethod(typeof(CoopRecruits), nameof(After))
                );
                Log.Info("Co-op: hooked into Coop's recruitment.");
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: hooking Coop's recruitment failed.");
            }
        }

        /// <summary>The hiring party and its roster before the hire, for recruit feats.</summary>
        private sealed class Hire
        {
            public Hero Hero;
            public MobileParty Party;
            public Dictionary<CharacterObject, int> Before;
        }

        private static void Before(object __instance, string mobilePartyId, out Hire __state)
        {
            __state = null;
            try
            {
                var party = Find(__instance, mobilePartyId);
                var hero = TroopOwners.PlayerOf(party);
                if (hero != null && party != null && CoopFeats.Active)
                    __state = new Hire
                    {
                        Hero = hero,
                        Party = party,
                        Before = Counts(party),
                    };
                var settlement = WSettlement.Get(party?.CurrentSettlement);
                if (hero == null || settlement == null)
                {
                    Log.Debug(
                        $"Co-op: recruitment for '{mobilePartyId}' not swapped (player: {hero?.Name}, in: {settlement?.Name})."
                    );
                    return;
                }

                using (Player.ActAs(hero))
                    PlayerVolunteerSwapState.TryBeginSwap(settlement);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: swapping volunteers before recruitment failed.");
            }
        }

        private static Exception After(Exception __exception, Hire __state)
        {
            PlayerVolunteerSwapState.RestoreIfActive();
            try
            {
                if (__exception == null && __state != null)
                    foreach (var kv in Counts(__state.Party))
                    {
                        __state.Before.TryGetValue(kv.Key, out var had);
                        if (kv.Value > had)
                            CoopFeats.Recruited(__state.Hero, kv.Key, kv.Value - had);
                    }
            }
            catch (Exception e)
            {
                Log.Exception(e, "Co-op: recruit feats failed.");
            }
            return __exception;
        }

        private static Dictionary<CharacterObject, int> Counts(MobileParty party)
        {
            var counts = new Dictionary<CharacterObject, int>();
            var roster = party?.MemberRoster;
            if (roster == null)
                return counts;
            for (int i = 0; i < roster.Count; i++)
            {
                var e = roster.GetElementCopyAtIndex(i);
                if (e.Character != null && !e.Character.IsHero)
                    counts[e.Character] =
                        (counts.TryGetValue(e.Character, out var n) ? n : 0) + e.Number;
            }
            return counts;
        }

        // Coop names parties by its own ids (the player's party is "MobileParty_Player"), so the
        // handler's own object manager resolves them, as Coop does.
        private static MobileParty Find(object handler, string id)
        {
            if (id == null)
                return null;

            var objects =
                handler == null
                    ? null
                    : AccessTools.Field(handler.GetType(), "objectManager")?.GetValue(handler);
            var lookup = objects
                ?.GetType()
                .GetInterfaces()
                .Concat([objects.GetType()])
                .SelectMany(t => t.GetMethods())
                .FirstOrDefault(m =>
                    m.Name == "TryGetObject"
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[0].ParameterType == typeof(string)
                );
            if (lookup != null)
            {
                var args = new object[] { id, null };
                if ((bool)lookup.MakeGenericMethod(typeof(MobileParty)).Invoke(objects, args))
                    return args[1] as MobileParty;
            }

            return MobileParty.All.FirstOrDefault(p => p.StringId == id);
        }
    }
}
