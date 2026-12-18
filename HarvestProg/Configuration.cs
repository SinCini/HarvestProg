using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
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
    public bool RebuildNavmeshBeforeScan { get; set; } = false; // no longer used; replaced by RebuildNavmeshInYard

    /// <summary>
    /// Scan crops and Start Harvest rebuild vNavmesh's navmesh once per house visit, after walking into the estate
    /// and before planning the way to the garden patches. On by default. (A new name, so the old setting's saved
    /// "false" doesn't turn this off.)
    /// </summary>
    public bool RebuildNavmeshInYard { get; set; } = true;

    /// <summary>
    /// Start Harvest teleports to each house before walking to its garden patches, even when the character is
    /// already in the house's ward, so every house starts from the same place (the estate's entrance). On by
    /// default. Off: a character already in the ward walks from where it stands.
    /// </summary>
    public bool TeleportToHouseFirst { get; set; } = true;

    /// <summary>
    /// After teleporting to a house, the character stands at the estate's entrance facing the house. Start Harvest
    /// walks it straight forward for this many seconds, without vNavmesh's navmesh, so it gets through the gate
    /// even where the navmesh wrongly blocks it. 0 = off.
    /// </summary>
    public float StepForwardAfterTeleport { get; set; } = 1f;

    /// <summary>
    /// Emergency: before pathing to a garden patch, walk half way into the yard (towards the plot's map marker in
    /// front of the house) with vNavmesh, not just across the estate's boundary. Off by default, now that the
    /// character walks forward through the gate after teleporting. Turn on only if the character keeps ending up
    /// outside the estate's fence.
    /// </summary>
    public bool WalkIntoYardFirst { get; set; } = false;

    /// <summary>All tracked characters, with their houses, garden patches and crops.</summary>
    public List<CharacterEntry> Characters { get; set; } = new();

    /// <summary>
    /// Fills in defaults that older config files don't have: a saved "no soil" (0) becomes Grade 3 Thanalan
    /// Topsoil. Called once after loading. Returns true if anything changed.
    /// </summary>
    public bool ApplyDefaults()
    {
        var changed = false;
        foreach (var plot in Characters.SelectMany(c => c.Houses).SelectMany(h => h.Patches).SelectMany(p => p.Plots))
        {
            if (plot.SoilItemId == 0)
            {
                plot.SoilItemId = CropPlot.DefaultSoilItemId;
                changed = true;
            }
        }

        return changed;
    }

    // The below exists just to make saving less cumbersome
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
