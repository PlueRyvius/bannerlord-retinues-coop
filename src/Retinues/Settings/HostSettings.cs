using System;
using System.Globalization;
using System.Linq;
using Retinues.Utilities;

namespace Retinues.Settings
{
    /// <summary>
    /// Every setting, for a host's tools (ModderLords' Mod settings tab): on a dedicated server
    /// nobody can open the editor's Settings page. A tool finds this class by name and calls it by
    /// reflection, without referencing Retinues, as it does <see cref="HostPresets"/>. A change made
    /// here is saved to settings.ini and goes to players through Retinues' own settings sync.
    /// Values are text in the invariant culture: "true"/"false", numbers with a dot, enum names.
    /// </summary>
    public static class HostSettings
    {
        /// <summary>Every setting's key, in the order the editor shows them.</summary>
        public static string[] Keys
        {
            get
            {
                ConfigurationManager.DiscoverOptions();
                return ConfigurationManager
                    .Options.Where(o => o != null && !string.IsNullOrEmpty(o.Key) && !o.IsDisabled)
                    .Select(o => o.Key)
                    .ToArray();
            }
        }

        /// <summary>
        /// A setting, for display: section, name, description, kind ("bool", "int", "float",
        /// "choice" or "text"), min, max (empty unless a number), choices ('|'-separated, for
        /// "choice"), and "restart" when the game must restart for it to take effect. Null for an
        /// unknown key.
        /// </summary>
        public static string[] Describe(string key)
        {
            ConfigurationManager.DiscoverOptions();
            if (!ConfigurationManager.TryGetOption(key, out var o) || o == null)
                return null;
            var kind = KindOf(o.Type);
            var number = kind == "int" || kind == "float";
            return
            [
                o.Section ?? "",
                o.Name ?? o.Key,
                o.Description ?? "",
                kind,
                number ? o.MinValue.ToString("R", CultureInfo.InvariantCulture) : "",
                number ? o.MaxValue.ToString("R", CultureInfo.InvariantCulture) : "",
                kind == "choice" ? string.Join("|", Enum.GetNames(Unwrap(o.Type))) : "",
                o.RequiresRestart ? "restart" : "",
            ];
        }

        /// <summary>A setting's value as this game uses it (a co-op player's game: the server's).</summary>
        public static string Get(string key)
        {
            ConfigurationManager.DiscoverOptions();
            if (!ConfigurationManager.TryGetOption(key, out var o) || o == null)
                return null;
            return Format(o.GetObject());
        }

        /// <summary>
        /// Sets a setting and saves, as the editor's Settings page does. Returns null when set,
        /// or a one-line reason when not. Call on the game's main thread.
        /// </summary>
        public static string Set(string key, string value)
        {
            ConfigurationManager.DiscoverOptions();
            if (!ConfigurationManager.TryGetOption(key, out var o) || o == null)
                return $"Unknown setting '{key}'.";
            object parsed;
            try
            {
                var t = Unwrap(o.Type);
                parsed = t.IsEnum
                    ? Enum.Parse(t, value ?? "", ignoreCase: true)
                    : Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
            }
            catch
            {
                return $"'{value}' is not a valid value for {key}.";
            }
            try
            {
                o.SetObject(parsed);
                Log.Info($"HostSettings: {key} = {Format(o.GetObject())}.");
                return null;
            }
            catch (Exception e)
            {
                Log.Exception(e, $"HostSettings: setting {key} failed.");
                return $"Setting {key} failed: {e.GetBaseException().Message}";
            }
        }

        private static Type Unwrap(Type t) => Nullable.GetUnderlyingType(t) ?? t;

        private static string KindOf(Type type)
        {
            var t = Unwrap(type);
            if (t == typeof(bool))
                return "bool";
            if (t == typeof(int) || t == typeof(long) || t == typeof(short))
                return "int";
            if (t == typeof(float) || t == typeof(double))
                return "float";
            if (t.IsEnum)
                return "choice";
            return "text";
        }

        private static string Format(object v) =>
            v switch
            {
                null => "",
                bool b => b ? "true" : "false",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => v.ToString(),
            };
    }
}
