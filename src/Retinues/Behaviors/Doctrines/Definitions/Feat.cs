using System.Collections.Generic;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Retinues.Behaviors.Doctrines.Definitions
{
    /// <summary>
    /// A feat that can be achieved to progress in a doctrine.
    /// </summary>
    public sealed class Feat(
        string id,
        TextObject name,
        TextObject description,
        Doctrine doctrine,
        int target,
        int worth,
        bool repeatable
    )
    {
        /// <summary>
        /// Gets a feat by its ID.
        /// </summary>
        public static Feat Get(string id) => DoctrinesRegistry.GetFeat(id);

        /* ━━━━━━━ Identity ━━━━━━━ */

        public string Id { get; } = id ?? string.Empty;
        public TextObject Name { get; } = name;
        public TextObject Description { get; } = description.SetTextVariable("TARGET", target);

        /* ━━━━━━━ Doctrine ━━━━━━━ */

        public Doctrine Doctrine { get; } = doctrine!;

        /* ━━━━━━━ Progress ━━━━━━━ */

        public int Worth { get; } = worth;
        public bool Repeatable { get; } = repeatable;
        public int Target { get; } = target;

        // This game's own clan; other player clans live in DoctrineStates (co-op, on the server).
        int _ownProgress = 0;

        int RawProgress
        {
            get =>
                DoctrineStates.Acting is { } s
                    ? DoctrineStates.Get(s.FeatProgress, Id)
                    : _ownProgress;
            set
            {
                if (DoctrineStates.Acting is { } s)
                    s.FeatProgress[Id] = value;
                else
                    _ownProgress = value;
            }
        }
        public int Progress
        {
            get => RawProgress;
            set
            {
                // Only accept progress while the doctrine is actively being worked toward.
                if (!Doctrine.IsInProgress)
                    return;

                // Non-repeatable feats stop once completed. Repeatable feats keep cycling — this also
                // lets a feat that an older build parked at >= Target (without crediting worth) recover
                // on its next completion instead of being permanently stuck as "Completed".
                if (!Repeatable && RawProgress >= Target)
                    return;

                if (value < 0)
                    value = 0;

                RawProgress = value;

                if (RawProgress >= Target)
                {
                    int completions = 0;
                    if (Repeatable)
                    {
                        // ">=" so reaching exactly Target counts as one completion. With ">" a
                        // Target=1 repeatable feat would reach 1 but never count (1 > 1 is false),
                        // awarding 0 doctrine progress.
                        while (RawProgress >= Target)
                        {
                            RawProgress -= Target;
                            completions++;
                        }
                    }
                    else
                    {
                        completions = 1;
                        RawProgress = Target;
                    }

                    // First input: signal behavior.
                    DoctrinesBehavior.Instance?.OnFeatCompleted(this, completions);

                    // Then: apply worth to doctrine progress.
                    Doctrine.Progress += Worth * completions;
                }
            }
        }

        public void Set(int value, bool bestOnly = false) =>
            Progress = bestOnly && value < Progress ? Progress : value;

        public void Add(int amount = 1) => Progress += amount;

        public void Reset() => Progress = 0;

        public void Complete() => Progress = Target;

        /// <summary>
        /// Forcibly sets the progress to a specific value, bypassing state checks.
        /// Used for loading saved data.
        /// </summary>
        public void ForceSet(int value) => RawProgress = value;

        /* ━━━━━━━━━ State ━━━━━━━━ */

        public bool IsLocked => GetState() == State.Locked;
        public bool IsInProgress => GetState() == State.InProgress;
        public bool IsCompleted => GetState() == State.Completed;

        public enum State
        {
            Locked,
            InProgress,
            Completed,
        }

        /// <summary>
        /// Gets the current state of the feat.
        /// </summary>
        public State GetState()
        {
            // Older saves can park repeatable feats at the target. Keep their handlers
            // active so the next event can credit and wrap that saved completion.
            if ((!Repeatable || Target <= 0) && Progress >= Target)
                return State.Completed;

            // If the doctrine is in progress, return in progress.
            if (Doctrine.IsInProgress)
                return State.InProgress;

            // Otherwise, return locked.
            return State.Locked;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                         Cheats                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        [CommandLineFunctionality.CommandLineArgumentFunction("feat_complete", "retinues")]
        public static string FeatComplete(List<string> args)
        {
            if (args.Count < 1)
                return "Usage: feat_complete <feat_id> [times]";

            var id = args[0];
            var feat = Get(id);

            if (feat == null)
                return $"Feat '{id}' not found.";

            if (feat.IsCompleted)
                return $"Feat '{feat.Name}' ({feat.Id}) is already completed.";

            feat.Progress = feat.Target;

            return $"Feat '{feat.Name}' ({feat.Id}) completed.";
        }
    }
}
