using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Retinues.Framework.Runtime;
using Retinues.Utilities;
using TaleWorlds.Localization;

namespace Retinues.Editor.MVC.Shared.Controllers
{
    /// <summary>
    /// A controller action seen without its argument type, so it can be found by name and run
    /// with an argument decoded elsewhere (a multiplayer integration's server runs a player's
    /// action this way).
    /// </summary>
    public interface IControllerAction
    {
        /// <summary>The action's name, unique among controller actions.</summary>
        string Name { get; }

        /// <summary>The type of the action's argument.</summary>
        Type ArgType { get; }

        /// <summary>Why the action is not allowed for the argument, or null if it is.</summary>
        TextObject Reason(object arg);

        /// <summary>Executes the action if allowed; returns true on success.</summary>
        bool Execute(object arg);
    }

    /// <summary>
    /// Every controller action by name, and an optional hook around their execution.
    /// </summary>
    [SafeClass]
    public static class ControllerActions
    {
        /// <summary>
        /// Lets a multiplayer integration watch or refuse controller actions.
        /// </summary>
        public interface IRelay
        {
            /// <summary>
            /// Called when an allowed action is about to execute. Returns false to refuse it.
            /// Otherwise <paramref name="scope"/> (may be null) is disposed once the action's
            /// synchronous part has run.
            /// </summary>
            bool TryBegin(IControllerAction action, object arg, out IDisposable scope);
        }

        /// <summary>The hook, or null (single player).</summary>
        public static IRelay Relay;

        /// <summary>
        /// Optional gate a multiplayer integration sets: a reason an action is not allowed on this
        /// game (it greys the button out with that reason), or null. Null gate: single player.
        /// </summary>
        public static Func<IControllerAction, TextObject> Gate;

        private static readonly Dictionary<string, IControllerAction> ByName = new(
            StringComparer.Ordinal
        );
        private static bool _allLoaded;

        /// <summary>
        /// Registers an action made by a controller. The first action of a name wins.
        /// </summary>
        internal static void Register(IControllerAction action)
        {
            if (action == null || string.IsNullOrEmpty(action.Name))
                return;

            lock (ByName)
            {
                if (!ByName.ContainsKey(action.Name))
                    ByName[action.Name] = action;
            }
        }

        /// <summary>
        /// Finds a controller action by name, or null.
        /// </summary>
        public static IControllerAction Find(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            lock (ByName)
            {
                if (ByName.TryGetValue(name, out var action))
                    return action;
            }

            if (_allLoaded)
                return null;

            // Controllers create their actions in their static initializers, which run when a
            // controller is first used. A game that never opened the editor (the co-op server)
            // has run none, so run them all once.
            LoadAll();

            lock (ByName)
                return ByName.TryGetValue(name, out var action) ? action : null;
        }

        private static void LoadAll()
        {
            _allLoaded = true;

            Type[] types;
            try
            {
                types = typeof(BaseController).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t != null)];
            }

            foreach (var type in types)
            {
                if (
                    !typeof(BaseController).IsAssignableFrom(type) || type.ContainsGenericParameters
                )
                    continue;

                try
                {
                    RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                }
                catch (Exception e)
                {
                    Log.Warning(
                        $"ControllerActions: '{type.Name}' did not initialize: {e.Message}"
                    );
                }
            }
        }
    }
}
