using System;
using System.Collections.Generic;
using System.Linq;
using Retinues.Framework.Runtime;
using Retinues.Interface.Services.Popups;
using Retinues.Utilities;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Retinues.Interface.Services
{
    /// <summary>
    /// Helpers for popups and selection inquiries.
    /// All player-facing texts are TextObjects.
    /// </summary>
    [SafeClass]
    public static class Inquiries
    {
        private sealed class ListenerOwner { }

        private static readonly ListenerOwner Owner = new();

        private static bool _hooked;
        private static readonly List<Action> Pending = new(16);

        [StaticClearAction]
        public static void ClearPending()
        {
            Pending.Clear();
            // CampaignEvents belongs to the new campaign after an in-session restart.
            _hooked = false;
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                          Popup                         //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Popup with title, description and an OK-style button.
        /// </summary>
        public static void Popup(
            TextObject title,
            TextObject description,
            TextObject buttonText = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false,
            SoundHandle sound = null
        )
        {
            if (_replay != null)
                return;

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        buttonText ??= GameTexts.FindText("str_ok");

                        var inquiry = new InquiryData(
                            title?.ToString() ?? string.Empty,
                            description?.ToString() ?? string.Empty,
                            isAffirmativeOptionShown: false,
                            isNegativeOptionShown: true, // "OK" uses negative slot in vanilla
                            affirmativeText: null,
                            negativeText: buttonText.ToString(),
                            affirmativeAction: null,
                            negativeAction: null
                        );

                        sound?.Play();
                        InformationManager.ShowInquiry(inquiry, pauseGame);
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.Popup failed.");
                    }
                }
            );
        }

        /// <summary>
        /// Confirmation popup with default Confirm / Cancel.
        /// </summary>
        public static void Popup(
            TextObject title,
            Action onConfirm,
            TextObject description = null,
            TextObject confirmText = null,
            TextObject cancelText = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false,
            SoundHandle sound = null
        )
        {
            if (TryReplay(out var answer))
            {
                if (answer == "y")
                    onConfirm?.Invoke();
                return;
            }

            var tracked = Track();
            if (tracked != null)
                onConfirm = tracked.Wrap("y", onConfirm);
            var onCancel = tracked?.Wrap("n", null);

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        confirmText ??= GameTexts.FindText("str_accept");
                        cancelText ??= GameTexts.FindText("str_cancel");

                        var inquiry = new InquiryData(
                            title?.ToString() ?? string.Empty,
                            description?.ToString() ?? string.Empty,
                            isAffirmativeOptionShown: true,
                            isNegativeOptionShown: true,
                            affirmativeText: confirmText.ToString(),
                            negativeText: cancelText.ToString(),
                            affirmativeAction: () =>
                            {
                                try
                                {
                                    onConfirm?.Invoke();
                                }
                                catch (Exception e)
                                {
                                    Log.Exception(
                                        e,
                                        "Notifications.Popup confirm callback failed."
                                    );
                                }
                            },
                            negativeAction: onCancel
                        );

                        sound?.Play();
                        InformationManager.ShowInquiry(inquiry, pauseGame);
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.Popup (confirm) failed.");
                    }
                }
            );
        }

        /// <summary>
        /// Confirmation popup with two choices.
        /// </summary>
        public static void Popup(
            TextObject title,
            Action onChoice1,
            Action onChoice2,
            TextObject choice1Text,
            TextObject choice2Text,
            TextObject description = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false,
            SoundHandle sound = null
        )
        {
            if (TryReplay(out var answer))
            {
                if (answer == "1")
                    onChoice1?.Invoke();
                else if (answer == "2")
                    onChoice2?.Invoke();
                return;
            }

            var tracked = Track();
            if (tracked != null)
            {
                onChoice1 = tracked.Wrap("1", onChoice1);
                onChoice2 = tracked.Wrap("2", onChoice2);
            }

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        var inquiry = new InquiryData(
                            title?.ToString() ?? string.Empty,
                            description?.ToString() ?? string.Empty,
                            isAffirmativeOptionShown: true,
                            isNegativeOptionShown: true,
                            affirmativeText: choice1Text.ToString(),
                            negativeText: choice2Text.ToString(),
                            affirmativeAction: () =>
                            {
                                try
                                {
                                    onChoice1?.Invoke();
                                }
                                catch (Exception e)
                                {
                                    Log.Exception(
                                        e,
                                        "Notifications.Popup choice1 callback failed."
                                    );
                                }
                            },
                            negativeAction: () =>
                            {
                                try
                                {
                                    onChoice2?.Invoke();
                                }
                                catch (Exception e)
                                {
                                    Log.Exception(
                                        e,
                                        "Notifications.Popup choice2 callback failed."
                                    );
                                }
                            }
                        );

                        sound?.Play();
                        InformationManager.ShowInquiry(inquiry, pauseGame);
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.Popup (choice) failed.");
                    }
                }
            );
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                   Single-Select Popup                  //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Shows a single-select popup and invokes the selection callback.
        /// </summary>
        public static void SelectPopup(
            TextObject title,
            List<InquiryElement> elements,
            Action<InquiryElement> onSelect,
            TextObject description = null,
            TextObject confirmText = null,
            TextObject cancelText = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false
        )
        {
            if (elements == null || elements.Count == 0)
                return;

            if (TryReplay(out var answer))
            {
                var index = FirstIndex(answer, "s:");
                if (index >= 0 && index < elements.Count)
                    onSelect?.Invoke(elements[index]);
                return;
            }

            var tracked = Track();
            if (tracked != null)
                onSelect = tracked.Wrap<InquiryElement>(e => "s:" + elements.IndexOf(e), onSelect);
            var onCancel = tracked?.Wrap("n", null);

            confirmText ??= GameTexts.FindText("str_accept");
            cancelText ??= GameTexts.FindText("str_cancel");

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        MBInformationManager.ShowMultiSelectionInquiry(
                            new MultiSelectionInquiryData(
                                titleText: title?.ToString() ?? string.Empty,
                                descriptionText: description?.ToString() ?? string.Empty,
                                inquiryElements: elements,
                                isExitShown: true,
                                minSelectableOptionCount: 1,
                                maxSelectableOptionCount: 1,
                                affirmativeText: confirmText.ToString(),
                                negativeText: cancelText.ToString(),
                                affirmativeAction: selected =>
                                {
                                    try
                                    {
                                        if (selected == null || selected.Count == 0)
                                            return;

                                        onSelect?.Invoke(selected[0]);
                                    }
                                    catch (Exception e)
                                    {
                                        Log.Exception(
                                            e,
                                            "Notifications.SelectPopup affirmative callback failed."
                                        );
                                    }
                                },
                                negativeAction: _ => onCancel?.Invoke()
                            ),
                            pauseGame
                        );
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.SelectPopup failed.");
                    }
                }
            );
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                   Multi-Select Popup                   //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Shows a multi-select popup and invokes the selection callback.
        /// </summary>
        public static void MultiSelectPopup(
            TextObject title,
            List<InquiryElement> elements,
            Action<List<InquiryElement>> onSelect,
            int minSelectable = 0,
            int maxSelectable = int.MaxValue,
            TextObject description = null,
            TextObject confirmText = null,
            TextObject cancelText = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false
        )
        {
            if (elements == null || elements.Count == 0)
                return;

            if (minSelectable < 0)
                minSelectable = 0;

            if (maxSelectable < 1)
                maxSelectable = 1;

            if (maxSelectable < minSelectable)
                maxSelectable = minSelectable;

            if (TryReplay(out var answer))
            {
                if (answer.StartsWith("m:"))
                    onSelect?.Invoke(
                        [
                            .. AnswerIndices(answer, "m:")
                                .Where(i => i >= 0 && i < elements.Count)
                                .Select(i => elements[i]),
                        ]
                    );
                return;
            }

            var tracked = Track();
            if (tracked != null)
                onSelect = tracked.Wrap<List<InquiryElement>>(
                    picked =>
                        "m:" + string.Join(",", (picked ?? []).Select(e => elements.IndexOf(e))),
                    onSelect
                );
            var onCancel = tracked?.Wrap("n", null);

            confirmText ??= GameTexts.FindText("str_done");
            cancelText ??= GameTexts.FindText("str_cancel");

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        MBInformationManager.ShowMultiSelectionInquiry(
                            new MultiSelectionInquiryData(
                                titleText: title?.ToString() ?? string.Empty,
                                descriptionText: description?.ToString() ?? string.Empty,
                                inquiryElements: elements,
                                isExitShown: true,
                                minSelectableOptionCount: minSelectable,
                                maxSelectableOptionCount: maxSelectable,
                                affirmativeText: confirmText.ToString(),
                                negativeText: cancelText.ToString(),
                                affirmativeAction: selected =>
                                {
                                    try
                                    {
                                        onSelect?.Invoke(selected ?? []);
                                    }
                                    catch (Exception e)
                                    {
                                        Log.Exception(
                                            e,
                                            "Notifications.MultiSelectPopup affirmative callback failed."
                                        );
                                    }
                                },
                                negativeAction: _ => onCancel?.Invoke()
                            ),
                            pauseGame
                        );
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.MultiSelectPopup failed.");
                    }
                }
            );
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                    Text Input Popup                    //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Shows a text input popup and invokes the confirm callback with input.
        /// </summary>
        public static void TextInputPopup(
            TextObject title,
            string defaultInput,
            Action<string> onConfirm,
            TextObject description = null,
            TextObject confirmText = null,
            TextObject cancelText = null,
            bool pauseGame = true,
            bool delayUntilOnWorldMap = false
        )
        {
            if (TryReplay(out var answer))
            {
                if (answer.StartsWith("t:"))
                    onConfirm?.Invoke(answer.Substring(2));
                return;
            }

            var tracked = Track();
            if (tracked != null)
                onConfirm = tracked.Wrap<string>(input => "t:" + input, onConfirm);
            var onCancel = tracked?.Wrap("n", null);

            ShowOrDelay(
                delayUntilOnWorldMap,
                () =>
                {
                    try
                    {
                        confirmText ??= GameTexts.FindText("str_accept");
                        cancelText ??= GameTexts.FindText("str_cancel");

                        var inquiry = new TextInquiryData(
                            title?.ToString() ?? string.Empty,
                            description?.ToString() ?? string.Empty,
                            isAffirmativeOptionShown: true,
                            isNegativeOptionShown: true,
                            affirmativeText: confirmText.ToString(),
                            negativeText: cancelText.ToString(),
                            affirmativeAction: input =>
                            {
                                try
                                {
                                    onConfirm?.Invoke(input);
                                }
                                catch (Exception e)
                                {
                                    Log.Exception(
                                        e,
                                        "Notifications.TextInputPopup confirm callback failed."
                                    );
                                }
                            },
                            negativeAction: () => onCancel?.Invoke(),
                            defaultInputText: defaultInput ?? string.Empty
                        );

                        InformationManager.ShowTextInquiry(inquiry, pauseGame);
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Notifications.TextInputPopup failed.");
                    }
                }
            );
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                   Multi-Choice Popup                   //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Shows a custom Gauntlet popup with 3 or more labeled buttons.
        /// Each choice is a (localized label, callback) pair.
        /// Clicking any button dismisses the popup and invokes that choice's callback.
        /// </summary>
        public static void MultiChoicePopup(
            TextObject title,
            IReadOnlyList<(TextObject Label, Action Callback)> choices,
            TextObject description = null,
            bool delayUntilOnWorldMap = false
        )
        {
            if (TryReplay(out var answer))
            {
                var index = FirstIndex(answer, "c:");
                if (choices != null && index >= 0 && index < choices.Count)
                    choices[index].Callback?.Invoke();
                return;
            }

            var tracked = Track();
            if (tracked != null && choices != null)
            {
                var wrapped = new List<(TextObject Label, Action Callback)>(choices.Count);
                for (int i = 0; i < choices.Count; i++)
                    wrapped.Add((choices[i].Label, tracked.Wrap("c:" + i, choices[i].Callback)));
                choices = wrapped;
            }

            ShowOrDelay(delayUntilOnWorldMap, () =>
            {
                try
                {
                    var vm = new MultiChoicePopupVM(
                        title,
                        description,
                        choices,
                        MultiChoicePopupLayer.Close
                    );
                    MultiChoicePopupLayer.Show(vm);
                }
                catch (Exception e)
                {
                    Log.Exception(e, "Inquiries.MultiChoicePopup failed.");
                }
            });
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                  Recording and Replay                  //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        // A multiplayer integration records the answers a player gives to the pop-ups an action
        // opens, and replays them where the action runs again (the co-op server). Answers, in the
        // order given: "y"/"n" (confirm), "1"/"2" (two choices), "s:<index>" (select),
        // "m:<i,j,...>" (multi-select), "t:<text>" (text input), "c:<index>" (multi-choice).
        // Pop-ups that only inform take no answer and are not shown while replaying.

        [ThreadStatic]
        private static Recording _recording;

        [ThreadStatic]
        private static Queue<string> _replay;

        /// <summary>
        /// While replaying: a pop-up asked something the recording has no answer for, so the action
        /// went another way here than where it was recorded.
        /// </summary>
        public static bool ReplayMissedAnswer => _replayMissed;

        [ThreadStatic]
        private static bool _replayMissed;

        /// <summary>
        /// While replaying, whether to go on past a question that is asked only sometimes, such as a
        /// once-per-page warning: the recording decides, not what this game remembers. No answer
        /// means the question was not asked there. Null when not replaying.
        /// </summary>
        public static bool? ReplayOptionalConfirm() =>
            _replay == null ? null : _replay.Count == 0 || _replay.Dequeue() == "y";

        /// <summary>
        /// Whether recorded answers end in a cancelled pop-up, after which an action does nothing.
        /// </summary>
        public static bool IsCancelled(IReadOnlyList<string> answers) =>
            answers != null && answers.Count > 0 && answers[answers.Count - 1] == "n";

        /// <summary>
        /// Records the answers to the pop-ups opened inside the returned scope, and to pop-ups
        /// those answers open in turn. <paramref name="onDone"/> runs once the scope is disposed
        /// and every recorded pop-up has been answered; a pop-up closed without any answer leaves
        /// it pending.
        /// </summary>
        public static IDisposable Record(Action<IReadOnlyList<string>> onDone)
        {
            var recording = new Recording(onDone);
            var previous = _recording;
            _recording = recording;
            return new Scope(() =>
            {
                _recording = previous;
                recording.EndSynchronousPart();
            });
        }

        /// <summary>
        /// Inside the returned scope, pop-ups are not shown: each one takes the next of
        /// <paramref name="answers"/> and runs its callback at once. Missing answers cancel.
        /// </summary>
        public static IDisposable Replay(IEnumerable<string> answers)
        {
            var previous = _replay;
            _replay = new Queue<string>(answers ?? []);
            _replayMissed = false;
            return new Scope(() => _replay = previous);
        }

        private static bool TryReplay(out string answer)
        {
            answer = null;
            if (_replay == null)
                return false;

            if (_replay.Count == 0)
                _replayMissed = true;
            answer = _replay.Count > 0 ? _replay.Dequeue() ?? "n" : "n";
            return true;
        }

        private static IEnumerable<int> AnswerIndices(string answer, string prefix)
        {
            if (answer == null || !answer.StartsWith(prefix))
                yield break;

            foreach (var part in answer.Substring(prefix.Length).Split(','))
                if (int.TryParse(part, out var i))
                    yield return i;
        }

        private static int FirstIndex(string answer, string prefix)
        {
            foreach (var i in AnswerIndices(answer, prefix))
                return i;
            return -1;
        }

        private static Tracked Track() => _recording == null ? null : new Tracked(_recording);

        private sealed class Recording(Action<IReadOnlyList<string>> onDone)
        {
            public readonly List<string> Answers = [];
            public int Open;
            private bool _ended;
            private bool _finished;

            public void EndSynchronousPart()
            {
                _ended = true;
                CheckDone();
            }

            public void CheckDone()
            {
                if (!_ended || Open > 0 || _finished)
                    return;

                _finished = true;
                try
                {
                    onDone?.Invoke(Answers);
                }
                catch (Exception e)
                {
                    Log.Exception(e, "Inquiries: recording callback failed.");
                }
            }
        }

        /// <summary>One recorded pop-up: the first of its callbacks to run gives its answer.</summary>
        private sealed class Tracked
        {
            private readonly Recording _owner;
            private bool _answered;

            public Tracked(Recording owner)
            {
                _owner = owner;
                owner.Open++;
            }

            public Action Wrap(string answer, Action callback) => () => Answer(answer, callback);

            public Action<T> Wrap<T>(Func<T, string> answer, Action<T> callback) =>
                value => Answer(answer(value), () => callback?.Invoke(value));

            private void Answer(string answer, Action callback)
            {
                if (_answered)
                {
                    callback?.Invoke();
                    return;
                }

                _answered = true;
                _owner.Answers.Add(answer);

                // Pop-ups the answer opens belong to the same recording.
                var outer = _recording;
                _recording = _owner;
                try
                {
                    callback?.Invoke();
                }
                finally
                {
                    _recording = outer;
                    _owner.Open--;
                    _owner.CheckDone();
                }
            }
        }

        private sealed class Scope(Action onDispose) : IDisposable
        {
            private Action _onDispose = onDispose;

            public void Dispose()
            {
                var action = _onDispose;
                _onDispose = null;
                action?.Invoke();
            }
        }

        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                        Delaying                        //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        /// <summary>
        /// Ensure the tick listener is hooked to flush pending actions.
        /// </summary>
        private static void EnsureHooked()
        {
            if (_hooked)
                return;

            try
            {
                // Safe to call multiple times; we guard with _hooked.
                CampaignEvents.TickEvent.AddNonSerializedListener(Owner, OnTick);
                _hooked = true;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Inquiries.EnsureHooked failed.");
            }
        }

        /// <summary>
        /// Tick handler that processes one pending action when appropriate.
        /// </summary>
        private static void OnTick(float dt)
        {
            if (Pending.Count == 0)
                return;

            if (!IsOnWorldMap())
                return;

            // Flush one at a time to avoid inquiry stacking spam.
            var action = Pending[0];
            Pending.RemoveAt(0);

            try
            {
                action?.Invoke();
            }
            catch (Exception e)
            {
                Log.Exception(e, "Inquiries delayed action failed.");
            }
        }

        /// <summary>
        /// Returns whether the current active game state is the world map.
        /// </summary>
        private static bool IsOnWorldMap()
        {
            var game = Game.Current;
            var gsm = game?.GameStateManager;
            if (gsm == null)
                return false;

            return gsm.ActiveState is MapState;
        }

        /// <summary>
        /// Shows the given action immediately or queues it for the world map.
        /// </summary>
        private static void ShowOrDelay(bool delayUntilOnWorldMap, Action show)
        {
            if (show == null)
                return;

            if (!delayUntilOnWorldMap)
            {
                show();
                return;
            }

            EnsureHooked();

            if (IsOnWorldMap())
            {
                show();
                return;
            }

            Pending.Add(show);

            if (Pending.Count > 64)
                Pending.RemoveAt(0);
        }
    }
}
