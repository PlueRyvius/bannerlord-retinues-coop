using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Retinues.Domain.Characters.Services.Cloning;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Player's game: gives a custom troop its own skill container when it shares one with
    /// another troop. Retinues detaches a clone's skills from its source when it clones, but on a
    /// co-op player's game a custom troop can still hold its vanilla source's container, shared
    /// with other custom troops cloned from the same source. Applying the server's troops one
    /// after the other then writes each troop's skills over the one before it (the last troop
    /// applied wins), and changes the vanilla troop's skills too. Seen in game on 2026-12-02: a
    /// retinue maxed to 230 on the server read 90 on the player's game, its sibling's values.
    /// The vanilla troop keeps the shared container; each custom troop gets a fresh one, which
    /// the server's XML then fills.
    /// </summary>
    [SafeClass]
    public static class CoopSkillContainers
    {
        private static readonly FieldInfo SkillsField = typeof(BasicCharacterObject).GetField(
            "DefaultCharacterSkills",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        );

        private static readonly FieldInfo RosterField = typeof(BasicCharacterObject).GetField(
            "_equipmentRoster",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        );

        /// <summary>
        /// Separates the given troops' shared skill containers and equipment rosters; returns how
        /// many it separated. Equipment rosters are shared the same way (report
        /// tp1g-x47q-b3qz-d1zq, reproduced by the harness suite retinues/clan-tree on 2026-12-22):
        /// on a player's game each of a clan's troops still held its vanilla source's roster, so
        /// applying the clan's troops dressed the vanilla tree in the clan's gear, and two clan
        /// troops sharing a roster never matched the server, so every snapshot applied them again.
        /// Separating before the first snapshot is applied leaves the vanilla troop's gear as it
        /// was; a player's game rebuilt by a rejoin starts clean.
        /// </summary>
        public static int Separate(IEnumerable<WCharacter> troops)
        {
            if (!CoopState.IsClient)
                return 0;

            var custom = troops.Where(t => t != null && t.IsCustom).ToList();
            if (custom.Count == 0)
                return 0;

            var characters = MBObjectManager.Instance?.GetObjectTypeList<CharacterObject>();
            if (characters == null)
                return 0;

            var separated = 0;
            if (SkillsField != null)
                separated += Separate(
                    custom,
                    characters,
                    SkillsField,
                    "skills",
                    CharacterCloner.DetachSkillsContainer
                );
            if (RosterField != null)
                separated += Separate(
                    custom,
                    characters,
                    RosterField,
                    "equipment",
                    CharacterCloner.DetachEquipmentRoster
                );
            return separated;
        }

        private static int Separate(
            List<WCharacter> custom,
            IEnumerable<CharacterObject> characters,
            FieldInfo field,
            string what,
            Action<WCharacter> detach
        )
        {
            // How many characters hold each container (by identity).
            var holders = new Dictionary<object, int>(ReferenceComparer.Instance);
            foreach (var character in characters)
            {
                var container = field.GetValue(character);
                if (container == null)
                    continue;
                holders.TryGetValue(container, out var n);
                holders[container] = n + 1;
            }

            var separated = 0;
            foreach (var troop in custom)
            {
                var container = field.GetValue(troop.Base);
                if (container == null || !holders.TryGetValue(container, out var n) || n < 2)
                    continue;

                detach(troop);
                holders[container] = n - 1;
                separated++;
                Log.Info(
                    $"Co-op: {troop.StringId} shared its {what} with {n - 1} other troop(s); separated."
                );
            }
            return separated;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new();

            public new bool Equals(object x, object y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
