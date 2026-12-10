using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using HarvestProg.Data;

namespace HarvestProg;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public bool IsConfigWindowMovable { get; set; } = true;
    public bool SomePropertyToBeSavedAndWithADefault { get; set; } = true;

    /// <summary>
    /// Scan crops rebuilds vNavmesh's navmesh every time before walking. Off by default: the walk then only
    /// rebuilds it as a last resort, when it keeps hitting dead ends or finds no way at all.
    /// (Named "...BeforeScan" rather than the earlier "RebuildNavmeshOnScan", whose saved "true" would otherwise
    /// override this default in existing config files.)
    /// </summary>
    public bool RebuildNavmeshBeforeScan { get; set; } = false;

    /// <summary>All tracked characters, with their houses, garden patches and crops.</summary>
    public List<CharacterEntry> Characters { get; set; } = new();

    // The below exists just to make saving less cumbersome
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
