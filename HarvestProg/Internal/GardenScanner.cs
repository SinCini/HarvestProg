using System;
using System.Linq;
using Dalamud.Plugin.Services;
using HarvestProg.Data;
using HarvestProg.Enums;

namespace HarvestProg.Internal;

/// <summary>
/// Fills in each house's garden patches from the yard furniture, once per house.
/// Patches are only added once their bed objects are loaded (within about 40 yalms),
/// so a house is marked as scanned only after every patch on its plot has been seen.
/// </summary>
internal sealed class GardenScanner : IDisposable
{
    private readonly Configuration config;
    private          DateTime      nextCheck = DateTime.MinValue;

    public GardenScanner(Plugin plugin)
    {
        config = plugin.Configuration;
        Plugin.Framework.Update += OnUpdate;
    }

    public void Dispose()
        => Plugin.Framework.Update -= OnUpdate;

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (now < nextCheck)
            return;
        nextCheck = now.AddSeconds(2);

        var character = Garden.CurrentCharacter(config);
        if (character == null || !Garden.TryGetCurrentWard(out var district, out var ward))
            return;

        foreach (var house in character.Houses)
        {
            if (!house.PatchesDetected && house.District == district.Name && house.Ward == ward + 1)
                Scan(house);
        }
    }

    private void Scan(HouseEntry house)
    {
        var yardPatches = Garden.PatchesOnPlot(house.Plot - 1);

        // No patches at all: only trust that while standing on the plot itself,
        // since the yard furniture may not have loaded yet from further away.
        if (yardPatches.Count == 0)
        {
            if (Garden.PlotAt(Plugin.ObjectTable.LocalPlayer?.Position ?? default) == house.Plot - 1)
            {
                house.PatchesDetected = true;
                config.Save();
            }
            return;
        }

        var added   = 0;
        var allSeen = true;
        foreach (var yardPatch in yardPatches)
        {
            if (house.Patches.Any(p => p.IsAt(yardPatch.Position)))
                continue;

            if (!house.CanAddPatch())
                break;

            var beds = Garden.BedsAt(yardPatch.Position);
            if (beds.Count == 0)
            {
                // Too far away for its beds to have loaded; try again when closer.
                allSeen = false;
                continue;
            }

            // The number of beds decides the layout; the furniture type is the fallback.
            var size = beds.Count switch
            {
                4 => GardenPatchSize.FourPlot,
                6 => GardenPatchSize.SixPlot,
                8 => GardenPatchSize.EightPlot,
                _ => Garden.PatchSizeForYardId(yardPatch.YardId) ?? GardenPatchSize.EightPlot,
            };

            var patch = new GardenPatch
            {
                Name         = Garden.YardObjectName(yardPatch.YardId),
                Size         = size,
                AutoDetected = true,
                X            = yardPatch.Position.X,
                Z            = yardPatch.Position.Z,
            };
            patch.EnsurePlotCount();
            house.Patches.Add(patch);
            ++added;
        }

        if (allSeen)
            house.PatchesDetected = true;

        if (added > 0 || allSeen)
            config.Save();

        if (added > 0)
            Plugin.ChatGui.Print($"[HarvestProg] Found {added} garden patch(es) at {house.DisplayName()}. "
              + "Interact with a crop on each one to learn its patch number.");
    }
}
