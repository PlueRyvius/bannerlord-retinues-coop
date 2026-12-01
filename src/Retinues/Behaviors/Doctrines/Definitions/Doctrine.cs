using System;
using System.Collections.Generic;
using Retinues.Settings;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Retinues.Behaviors.Doctrines.Definitions
{
    public sealed class Doctrine(
        string id,
        Category category,
        TextObject name,
        TextObject description,
        string sprite,
        Func<bool> overridden = null,
        TextObject overriddenHint = null,
        Func<string> previewCharacterId = null,
        bool previewCivilian = false
    )
    {
        /// <summary>
        /// Gets a doctrine by its ID.
        /// </summary>
        public static Doctrine Get(string id) => DoctrinesRegistry.GetDoctrine(id);

        /* ━━━━━━━ Identity ━━━━━━━ */

        public string Id { get; } = id ?? string.Empty;
        public TextObject Name { get; } = name;
        public TextObject Description { get; } = description;

        /* ━━━━━━━ Override ━━━━━━━ */

        public Func<bool> OverriddenFunc { get; } = overridden ?? (() => false);
        public TextObject OverriddenHint { get; } = overriddenHint ?? new TextObject(string.Empty);

        /* ━━━━━━━━━ Image ━━━━━━━━ */

        public string Sprite { get; } = sprite;

        /* ━━━━ Preview Character ━━━━ */

        /// <summary>
        /// Optional factory returning the string ID of the character shown in the 3D model
        /// preview while this doctrine is selected. Falls back to the player hero when null
        /// or when the character cannot be resolved.
        /// </summary>
        public Func<string> PreviewCharacterId { get; } = previewCharacterId;
        public bool PreviewCivilian { get; } = previewCivilian;

        /* ━━━━━━━ Category ━━━━━━━ */

        public Category Category { get; } = category;
        public int Index => Category.Doctrines.IndexOf(this);

        /* ━━━━━ Prerequisite ━━━━━ */

        public Doctrine Prerequisite
        {
            get
            {
                for (int i = Index - 1; i >= 0; i--)
                {
                    var doctrine = Category.Doctrines[i];
                    if (!doctrine.IsOverridden)
                        return doctrine;
                }

                return null;
            }
        }

        /* ━━━━━━━━━ Costs ━━━━━━━━ */

        public int MoneyCost =>
            !Configuration.DoctrinesCostMoney
                ? 0
                : (int)(
                    Index switch
                    {
                        0 => 1000,
                        1 => 5000,
                        2 => 25000,
                        3 => 100000,
                        _ => 100000,
                    } * Configuration.DoctrineMoneyCostMultiplier
                );

        public int InfluenceCost =>
            !Configuration.DoctrinesCostInfluence
                ? 0
                : (int)(
                    Index switch
                    {
                        0 => 50,
                        1 => 100,
                        2 => 200,
                        3 => 500,
                        _ => 500,
                    } * Configuration.DoctrineInfluenceCostMultiplier
                );

        /* ━━━━━━━ Progress ━━━━━━━ */

        public const int ProgressTarget = 100;

        // This game's own clan; other player clans live in DoctrineStates (co-op, on the server).
        private int _progress = 0;
        private bool _acquired = false;

        private int RawProgress
        {
            get =>
                DoctrineStates.Acting is { } s
                    ? DoctrineStates.Get(s.DoctrineProgress, Id)
                    : _progress;
            set
            {
                if (DoctrineStates.Acting is { } s)
                    s.DoctrineProgress[Id] = value;
                else
                    _progress = value;
            }
        }

        public int Progress
        {
            get => RawProgress;
            set
            {
                if (!IsInProgress)
                    return;

                if (value < 0)
                    value = 0;

                if (value > ProgressTarget)
                    value = ProgressTarget;

                RawProgress = value;
            }
        }

        /// <summary>
        /// Forcibly sets the progress to a specific value, bypassing state checks.
        /// Used for loading saved data.
        /// </summary>
        public void ForceSet(int value) => RawProgress = value;

        /* ━━━━━━━━━ State ━━━━━━━━ */

        public bool IsAcquired
        {
            get => DoctrineStates.Acting is { } s ? s.Acquired.Contains(Id) : _acquired;
            set
            {
                if (DoctrineStates.Acting is { } s)
                {
                    if (value)
                        s.Acquired.Add(Id);
                    else
                        s.Acquired.Remove(Id);
                }
                else
                    _acquired = value;
            }
        }

        /// <summary>
        /// Whether the player clan over this clan (the clan itself, or the ruling clan of a kingdom
        /// a player rules) acquired this doctrine. For effects that act on a party or settlement
        /// rather than on "the player". With one player (single player) this is
        /// <see cref="IsAcquired"/>.
        /// </summary>
        public bool IsAcquiredBy(TaleWorlds.CampaignSystem.Clan clan)
        {
            if (!Domain.TroopOwners.IsMultiplayer)
                return IsAcquired;

            var leader = Domain.TroopOwners.PlayerClanOver(clan)?.Leader;
            if (leader == null)
                return false;

            using (Domain.Player.ActAs(leader))
                return IsAcquired;
        }

        /// <summary>
        /// Whether the player clan owning a custom troop acquired this doctrine: for effects in a
        /// battle, where one player's game fights for several players' troops. With one player
        /// (single player) this is <see cref="IsAcquired"/>.
        /// </summary>
        public bool IsAcquiredFor(Domain.Characters.Wrappers.WCharacter troop)
        {
            if (!Domain.TroopOwners.IsMultiplayer)
                return IsAcquired;

            foreach (var faction in troop?.Factions ?? [])
            {
                if (faction is Domain.Factions.Wrappers.WClan clan)
                    return IsAcquiredBy(clan.Base);
                if (faction is Domain.Factions.Wrappers.WKingdom kingdom)
                    return IsAcquiredBy(kingdom.Base?.RulingClan);
            }
            return false;
        }

        public bool IsUnlocked => GetState() == State.Unlocked || Progress >= ProgressTarget; // Check both state and progress.
        public bool IsInProgress => GetState() == State.InProgress;
        public bool IsLocked => GetState() == State.Locked;
        public bool IsOverridden => OverriddenFunc();

        public enum State
        {
            Locked,
            InProgress,
            Unlocked,
            Acquired,
            Overridden,
        }

        /// <summary>
        /// Gets the current state of the doctrine.
        /// </summary>
        public State GetState()
        {
            // If this doctrine is overridden, return overridden.
            if (IsOverridden)
                return State.Overridden;

            // If this doctrine is acquired, return acquired.
            if (IsAcquired)
                return State.Acquired;

            // If progress is complete, return unlocked.
            if (Progress >= ProgressTarget)
                return State.Unlocked;

            // If there is a previous doctrine and it is not acquired, this one is locked.
            if (Prerequisite != null && !Prerequisite.IsAcquired)
                return State.Locked;

            // Feats disabled by settings
            if (!Configuration.EnableFeatRequirements)
                return State.Unlocked;

            // Otherwise, return in progress.
            return State.InProgress;
        }

        /* ━━━━━━━━━ Feats ━━━━━━━━ */

        public List<Feat> Feats { get; } = [];

        /// <summary>
        /// Adds a feat to this doctrine.
        /// </summary>
        public Feat Add(
            string id,
            TextObject name,
            TextObject description,
            int target,
            int worth,
            bool repeatable
        )
        {
            var feat = new Feat(
                id: id,
                name: name,
                description: description,
                doctrine: this,
                target: target,
                worth: worth,
                repeatable: repeatable
            );

            Feats.Add(feat);

            return feat;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Cheats                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        [CommandLineFunctionality.CommandLineArgumentFunction("doctrine_unlock", "retinues")]
        public static string DoctrineUnlock(List<string> args)
        {
            if (args.Count < 1)
                return "Usage: doctrine_unlock <doctrine_id>";

            var id = args[0];
            var doctrine = Get(id);

            if (doctrine == null)
                return $"Doctrine '{id}' not found.";

            if (doctrine.IsUnlocked)
                return $"Doctrine '{doctrine.Name}' ({doctrine.Id}) is already unlocked.";

            doctrine.Progress = ProgressTarget;

            return $"Doctrine '{doctrine.Name}' ({doctrine.Id}) unlocked.";
        }
    }
}
