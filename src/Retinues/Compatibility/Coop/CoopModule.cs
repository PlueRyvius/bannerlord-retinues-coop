using System;
using System.IO;
using System.Reflection;
using Retinues.Editor.MVC.Shared.Controllers;
using Retinues.Framework.Runtime;
using Retinues.Utilities;

namespace Retinues.Compatibility.Coop
{
    /// <summary>
    /// Starts Retinues' Bannerlord Coop support. The network part lives in Retinues.Coop.dll next to Retinues.dll:
    /// it references Coop's assemblies, so it is loaded by hand, and only when Coop is in the game. Without Coop
    /// (single player) nothing here does anything.
    /// </summary>
    [SafeClass]
    public static class CoopModule
    {
        private const string AdapterFile = "Retinues.Coop.dll";
        private const string SessionType = "Retinues.Coop.Handlers.Session";

        private static bool _setUp;
        private static bool _adapterTried;
        private static Action _sessionTick; // the adapter's Session.Tick: arms its handler per session

        /// <summary>
        /// Main menu, or the first tick: Coop's dedicated server never sets an initial screen.
        /// </summary>
        public static void Setup()
        {
            if (_setUp)
                return;
            _setUp = true;
            CoopState.ModulesLoaded();
            TryLoadAdapter();

            // Editor actions on a player's game go to the server (nothing happens outside a
            // session or without Coop).
            if (CoopState.Loaded)
            {
                Domain.Equipments.UnlockScopes.Enabled = () => CoopState.IsServer;
                ControllerActions.Relay = new CoopActions.ClientRelay();
                ControllerActions.Gate = CoopActions.Gate;
            }
        }

        /// <summary>Every application tick.</summary>
        public static void Tick()
        {
            if (!_setUp)
                Setup();
            if (!_adapterTried)
                TryLoadAdapter();
            if (!CoopState.Loaded)
                return;

            ControllerActions.Relay ??= new CoopActions.ClientRelay();
            ControllerActions.Gate ??= CoopActions.Gate;

            CoopState.Tick();

            // Server: players hire their own troops from volunteers.
            if (CoopState.IsServer)
            {
                CoopRecruits.EnsurePatched();
                CoopFeats.EnsurePatched();
                CoopBattles.EnsurePatched();
                CoopJoinUnlock.Tick();
            }
            else if (CoopState.IsClient)
                CoopCaptains.EnsurePatched(); // Players' games: captains in battles.

            if (_sessionTick != null)
            {
                try
                {
                    _sessionTick();
                }
                catch (Exception e)
                {
                    _sessionTick = null;
                    Log.Warning(
                        "Co-op adapter stopped; troop edits and troops stay local: "
                            + e.GetBaseException().Message
                    );
                }
            }

            try
            {
                CoopBridge.SnapshotTick();
            }
            catch (Exception e)
            {
                Log.Warning("Co-op: sending troops failed: " + e.GetBaseException().Message);
            }
        }

        private static void TryLoadAdapter()
        {
            if (_adapterTried)
                return;
            if (!CoopState.Loaded)
            {
                if (CoopState.Resolved)
                    _adapterTried = true; // No Coop in this game: nothing to load.
                return;
            }

            _adapterTried = true;
            try
            {
                var path = Path.Combine(
                    Path.GetDirectoryName(typeof(CoopModule).Assembly.Location) ?? ".",
                    AdapterFile
                );
                if (!File.Exists(path))
                {
                    Log.Warning(
                        AdapterFile + " is missing next to Retinues.dll; co-op support is off."
                    );
                    return;
                }

                var adapter = Assembly.LoadFrom(path);
                var types = adapter.GetTypes().Length; // load the types now, inside this try
                var tick = adapter
                    .GetType(SessionType, true)
                    .GetMethod("Tick", BindingFlags.Public | BindingFlags.Static);
                _sessionTick = (Action)Delegate.CreateDelegate(typeof(Action), tick);
                Log.Info(
                    $"Co-op adapter loaded ({types} types, protocol {CoopBridge.ProtocolVersion}); it arms when a session starts."
                );
            }
            catch (Exception e)
            {
                Log.Warning(
                    "Co-op adapter did not load; co-op support is off: "
                        + e.GetBaseException().Message
                );
            }
        }
    }
}
