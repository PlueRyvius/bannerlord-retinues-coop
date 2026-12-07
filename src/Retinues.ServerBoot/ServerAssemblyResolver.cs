using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Retinues.ServerBoot
{
    /// <summary>
    /// First SubModule of Retinues. It does nothing in the game client. On a Coop dedicated server it installs
    /// <see cref="ServerAssemblyResolver"/> before the engine loads Retinues.dll.
    /// </summary>
    public class BootSubModule : MBSubModuleBase
    {
        static BootSubModule() => ServerAssemblyResolver.Install();

        public BootSubModule() => ServerAssemblyResolver.Install();
    }

    /// <summary>
    /// Lets Retinues load on a Coop dedicated server started without a launcher that resolves assemblies for it
    /// (the dedicated server download's own launcher, for one).
    /// Retinues.dll references client-side assemblies: TaleWorlds' UI DLLs, UIExtenderEx, ButterLib, MCM. The game
    /// client has them all. The server's engine folder has none of them, and the server loads only each module's
    /// bin/Win64_Shipping_Server, which Harmony, UIExtenderEx, ButterLib and MCM do not ship. The engine reads every
    /// type of Retinues.dll as it loads it; when a type's assembly is missing it reports "Retinues could not be
    /// loaded correctly" and the server exits.
    /// On the server, this looks for a missing assembly in every module's Win64_Shipping_Server folder (Coop's
    /// carries the TaleWorlds UI DLLs), then in every module's Win64_Shipping_Client folder.
    /// </summary>
    public static class ServerAssemblyResolver
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<string, Assembly> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static List<string> _searchDirs;
        private static bool _installed;

        public static void Install()
        {
            try
            {
                if (_installed || !IsDedicatedServer())
                    return;
                _installed = true;
                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
                Debug.Print("[Retinues] server assembly resolver installed");
            }
            catch (Exception e)
            {
                Debug.Print("[Retinues] server assembly resolver not installed: " + e.Message);
            }
        }

        /// <summary>True in the Coop dedicated server, which runs from its own Win64_Shipping_Server folder.</summary>
        public static bool IsDedicatedServer()
        {
            try
            {
                return Directory
                    .GetCurrentDirectory()
                    .EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string name;
            try
            {
                name = new AssemblyName(args.Name).Name;
            }
            catch
            {
                return null;
            }
            if (string.IsNullOrEmpty(name) || name.EndsWith(".resources", StringComparison.Ordinal))
                return null;

            lock (Gate)
            {
                if (Cache.TryGetValue(name, out var cached))
                    return cached;
                Cache[name] = null; // a nested request for the same name must not recurse

                foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                        return Cache[name] = loaded;
                }

                foreach (var dir in SearchDirs())
                {
                    var path = Path.Combine(dir, name + ".dll");
                    if (!File.Exists(path))
                        continue;
                    try
                    {
                        var assembly = Assembly.LoadFrom(path);
                        Debug.Print("[Retinues] resolved " + name + " from " + path);
                        return Cache[name] = assembly;
                    }
                    catch (Exception e)
                    {
                        Debug.Print("[Retinues] could not load " + path + ": " + e.Message);
                    }
                }
                return null;
            }
        }

        private static List<string> SearchDirs()
        {
            if (_searchDirs != null)
                return _searchDirs;
            _searchDirs = [];
            try
            {
                // This DLL sits in <Modules>\Retinues\bin\Win64_Shipping_Server.
                var own = Path.GetDirectoryName(typeof(ServerAssemblyResolver).Assembly.Location);
                if (string.IsNullOrEmpty(own))
                    return _searchDirs;
                _searchDirs.Add(own);
                var modules = Path.GetFullPath(Path.Combine(own, "..", "..", ".."));
                if (!Directory.Exists(modules))
                    return _searchDirs;
                var folders = Directory.GetDirectories(modules);
                Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
                foreach (var bin in new[] { "Win64_Shipping_Server", "Win64_Shipping_Client" })
                {
                    foreach (var folder in folders)
                    {
                        var dir = Path.Combine(folder, "bin", bin);
                        if (Directory.Exists(dir) && !_searchDirs.Contains(dir))
                            _searchDirs.Add(dir);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Print("[Retinues] could not list module folders: " + e.Message);
            }
            return _searchDirs;
        }
    }
}
