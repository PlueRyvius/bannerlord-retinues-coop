using System;
using Retinues.Framework.Runtime;
using TaleWorlds.InputSystem;

namespace Retinues.Editor.MVC.Shared.Controllers.Helpers
{
    /// <summary>
    /// Helper methods for input handling in the editor GUI.
    /// </summary>
    [SafeClass]
    public static class InputHelper
    {
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //
        //                       Batch Input                      //
        // ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━ //

        const int DefaultBatchSize = 1;
        const int ShiftBatchSize = 5;
        const int ControlBatchSize = 1000;

        /// <summary>
        /// Determine batch input multiplier based on modifier keys.
        /// </summary>
        public static int BatchInput(int cap = int.MaxValue)
        {
            int batch;

            if (_forced is int forced)
                batch = forced;
            else if (
                Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl)
            )
                batch = ControlBatchSize;
            else if (Input.IsKeyDown(InputKey.LeftShift) || Input.IsKeyDown(InputKey.RightShift))
                batch = ShiftBatchSize;
            else
                batch = DefaultBatchSize;

            return Math.Min(batch, cap);
        }

        [ThreadStatic]
        private static int? _forced;

        /// <summary>
        /// Makes <see cref="BatchInput"/> return the given batch (still capped) inside the
        /// returned scope, whatever keys are down. A multiplayer server uses it to run a player's
        /// action with the modifier keys that player held.
        /// </summary>
        public static IDisposable Force(int batch)
        {
            var previous = _forced;
            _forced = batch;
            return new ForceScope(previous);
        }

        private sealed class ForceScope(int? previous) : IDisposable
        {
            public void Dispose() => _forced = previous;
        }
    }
}
