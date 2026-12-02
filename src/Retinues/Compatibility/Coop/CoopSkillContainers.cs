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

        /// <summary>Separates the given troops' shared containers; returns how many it separated.</summary>
        public static int Separate(IEnumerable<WCharacter> troops)
        {
            if (!CoopState.IsClient || SkillsField == null)
                return 0;

            var custom = troops.Where(t => t != null && t.IsCustom).ToList();
            if (custom.Count == 0)
                return 0;

            // How many characters hold each container (by identity).
            var holders = new Dictionary<object, int>(ReferenceComparer.Instance);
            var characters = MBObjectManager.Instance?.GetObjectTypeList<CharacterObject>();
            if (characters == null)
                return 0;
            foreach (var character in characters)
            {
                var container = SkillsField.GetValue(character);
                if (container == null)
                    continue;
                holders.TryGetValue(container, out var n);
                holders[container] = n + 1;
            }

            var separated = 0;
            foreach (var troop in custom)
            {
                var container = SkillsField.GetValue(troop.Base);
                if (container == null || !holders.TryGetValue(container, out var n) || n < 2)
                    continue;

                CharacterCloner.DetachSkillsContainer(troop);
                holders[container] = n - 1;
                separated++;
                Log.Info(
                    $"Co-op: {troop.StringId} shared its skills with {n - 1} other troop(s); separated."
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
