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

    /// <summary>All tracked characters, with their houses, garden patches and crops.</summary>
    public List<CharacterEntry> Characters { get; set; } = new();

    // The below exists just to make saving less cumbersome
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
