using System.Collections.Generic;
using System.Linq;

namespace HarvestProg.Internal;

/// <summary>
/// The other plugins HarvestProg needs for its automated actions.
///
/// Dalamud's plugin manifest has no way to declare "this plugin needs plugin X", so the check is done
/// at runtime: IDalamudPluginInterface.InstalledPlugins lists every installed plugin, and IsLoaded
/// says whether it's actually running. The main window shows a warning and actions refuse to start
/// while one is missing.
/// </summary>
internal static class Dependencies
{
    /// <summary>InternalName from each plugin's manifest, and the name shown to the user.</summary>
    public static readonly (string InternalName, string DisplayName, string Url)[] Required =
    {
        ("vnavmesh",   "vNavmesh",   "https://github.com/awgil/ffxiv_navmesh"),
        ("Lifestream", "Lifestream", "https://github.com/NightmareXIV/Lifestream"),
    };

    public static bool IsLoaded(string internalName)
        => Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    /// <summary>Display names of the required plugins that aren't installed and enabled.</summary>
    public static List<string> Missing()
        => Required.Where(d => !IsLoaded(d.InternalName)).Select(d => d.DisplayName).ToList();

    public static bool AllLoaded
        => Required.All(d => IsLoaded(d.InternalName));
}
