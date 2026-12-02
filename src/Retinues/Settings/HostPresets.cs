using System;
using Retinues.Utilities;

namespace Retinues.Settings
{
    /// <summary>
    /// The settings presets, for a co-op host's tools: on a dedicated server nobody can open the
    /// editor's Settings page, so the host's launcher applies a preset through here (by name, so a
    /// tool can call it by reflection without referencing Retinues). The settings sync then sends
    /// the new settings to every player. Players' own preset buttons are off in co-op.
    /// </summary>
    public static class HostPresets
    {
        /// <summary>The presets' names, in the order the editor shows them.</summary>
        public static string[] Names => Enum.GetNames(typeof(SettingsPreset));

        /// <summary>
        /// Applies the named preset to every setting and saves, as the editor's preset buttons do.
        /// Returns a one-line result for the host. Call on the game's main thread.
        /// </summary>
        public static string Apply(string name)
        {
            if (!Enum.TryParse(name ?? "", ignoreCase: true, out SettingsPreset preset))
                return $"Unknown preset '{name}'. Presets: {string.Join(", ", Names)}.";

            try
            {
                var changes = ConfigurationManager.GetPresetChangeCount(preset);
                ConfigurationManager.ApplyPreset(preset);
                Log.Info(
                    $"HostPresets: applied the {preset} preset ({changes} setting(s) changed)."
                );
                return $"Applied the {preset} preset: {changes} setting(s) changed.";
            }
            catch (Exception e)
            {
                Log.Exception(e, $"HostPresets: applying the {preset} preset failed.");
                return $"Applying the {preset} preset failed: {e.GetBaseException().Message}";
            }
        }
    }
}
