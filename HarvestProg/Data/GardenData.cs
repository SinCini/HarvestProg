using System;
using System.Collections.Generic;
using System.Linq;
using HarvestProg.Enums;

namespace HarvestProg.Data;

// Everything here is saved inside the plugin's configuration file
// (%APPDATA%\XIVLauncher\pluginConfigs\HarvestProg.json).
// Dalamud serializes it with Newtonsoft.Json, so every public property with a getter and setter is stored.
//
// Nesting, matching the parity list:
//   CharacterEntry -> HouseEntry -> GardenPatch -> CropPlot

public enum PlantStage : byte
{
    Empty,
    Growing,
    Ripe,
    Withered,
}

public class CharacterEntry
{
    /// <summary>Unique id of the character, from IPlayerState.ContentId.</summary>
    public ulong ContentId { get; set; }

    public string Name  { get; set; } = string.Empty;
    public string World { get; set; } = string.Empty;

    /// <summary>Whether "Start Harvest" should visit this character.</summary>
    public bool InRotation { get; set; } = true;

    public List<HouseEntry> Houses { get; set; } = new();

    // Inventory counts shown in the character list. Only the logged-in character's inventory can be read,
    // so these are saved while the character is logged in and shown as "last seen" for the others.
    // Null = never seen yet.
    public int?      FishmealCount     { get; set; }
    public int?      G3TopsoilCount    { get; set; }
    public DateTime? InventorySeen     { get; set; }

    public string DisplayName()
        => $"{Name} @ {World}";

    /// <summary>At most 1 FC house, 1 personal house and 2 shared estates.</summary>
    public bool CanAddHouse(HouseType type)
        => Houses.Count(h => h.Type == type) < type.MaxCount();
}

public class HouseEntry
{
    public string    Name     { get; set; } = "New House";
    public HouseType Type     { get; set; } = HouseType.Personal;
    public string    District { get; set; } = HousingDistricts.All[0].Name;
    public int       Ward     { get; set; } = 1;
    public int       Plot     { get; set; } = 1;
    public PlotSize  Size     { get; set; } = PlotSize.Cottage;

    /// <summary>The world the house is on (row in the World sheet); 0 = not known yet (saved before this existed).
    /// Start Harvest needs it to travel there, and fills it in from the game's estate list.</summary>
    public uint      WorldId  { get; set; }

    public List<GardenPatch> Patches { get; set; } = new();

    /// <summary>Set once the yard has been scanned for garden patches, so it only happens once.</summary>
    public bool PatchesDetected { get; set; }

    /// <summary>Detected patches first by their in-game number, then any without one.</summary>
    public void SortPatches()
        => Patches.Sort((a, b) => (a.PatchNumber == 0 ? int.MaxValue : a.PatchNumber)
            .CompareTo(b.PatchNumber == 0 ? int.MaxValue : b.PatchNumber));

    public bool CanAddPatch()
        => Patches.Count < Size.MaxGardenPatches();

    /// <summary>True when some detected patch still needs "Scan crops".</summary>
    public bool NeedsCropScan()
        => Patches.Any(p => p.AutoDetected && !p.IsFullyRegistered());

    public bool IsAt(string district, int ward, int plot)
        => District == district && Ward == ward && Plot == plot;

    public string DisplayName()
        => $"{Name} ({Type.Label()}) - {District} W{Ward} P{Plot}, {Size.Label()}";
}

public class GardenPatch
{
    public string          Name { get; set; } = "Garden Patch";
    public GardenPatchSize Size { get; set; } = GardenPatchSize.EightPlot;

    /// <summary>The game's own number for this patch ("3rd Patch" is 3), learned on interaction. 0 = not known yet.</summary>
    public int PatchNumber { get; set; }

    /// <summary>True when found in the yard automatically; X and Z are then its position in the ward.</summary>
    public bool  AutoDetected { get; set; }
    public float X            { get; set; }
    public float Z            { get; set; }

    public bool IsAt(System.Numerics.Vector3 position)
        => AutoDetected && MathF.Abs(position.X - X) < 0.5f && MathF.Abs(position.Z - Z) < 0.5f;

    /// <summary>
    /// "Registered": the game's patch number is known and every bed has been interacted with at least once,
    /// so each plot knows what's planted in it (or that it's empty).
    /// </summary>
    public bool IsFullyRegistered()
        => PatchNumber != 0 && Plots.Count == Size.PlotCount() && Plots.All(p => p.LastChecked != null);

    // Left empty on purpose: if this started with items, Newtonsoft would add the saved
    // plots on top of them when loading. EnsurePlotCount() fills it in instead.
    public List<CropPlot> Plots { get; set; } = new();

    /// <summary>Grow or shrink Plots so it matches Size.</summary>
    public void EnsurePlotCount()
    {
        var count = Size.PlotCount();
        while (Plots.Count < count)
            Plots.Add(new CropPlot());
        if (Plots.Count > count)
            Plots.RemoveRange(count, Plots.Count - count);
    }
}

public class CropPlot
{
    // "Current" is what is in the bed right now. It's only ever set by the plugin itself
    // (from the game, or by promoting "Next"), so the Garden Patch window shows it read-only.

    /// <summary>Item id of the seed currently in the bed, 0 for none.</summary>
    public uint SeedItemId { get; set; }

    /// <summary>
    /// Item id of the soil currently in the bed. The game never says which soil a bed has, so it starts as
    /// Grade 3 Thanalan Topsoil (DefaultSoilItemId), the usual one; planting with another soil replaces it.
    /// </summary>
    public uint SoilItemId { get; set; } = DefaultSoilItemId;

    public const uint DefaultSoilItemId = Internal.Items.G3ThanalanTopsoilId;

    // "Next" is picked by hand in the Garden Patch window and used for the next planting.

    /// <summary>Item id of the seed to plant next, 0 for none picked.</summary>
    public uint NextSeedItemId { get; set; }

    /// <summary>Item id of the soil to use next, 0 for none picked.</summary>
    public uint NextSoilItemId { get; set; }

    /// <summary>
    /// Called when a new crop goes into the bed: the picked "Next" seed and soil become "Current".
    /// Next is kept, so the same crop is planted again next time unless it's changed.
    /// </summary>
    public void PromoteNext()
    {
        if (NextSeedItemId != 0)
            SeedItemId = NextSeedItemId;
        if (NextSoilItemId != 0)
            SoilItemId = NextSoilItemId;
    }

    /// <summary>Read from the plant itself when you interact with it, never picked by hand.</summary>
    public PlantStage Stage { get; set; } = PlantStage.Empty;

    /// <summary>The status line the game printed the last time this crop was checked, e.g. "This crop is doing well."</summary>
    public string    LastStatus     { get; set; } = string.Empty;
    public DateTime? LastChecked    { get; set; }
    public DateTime? LastWatered    { get; set; }

    /// <summary>Last time "Tend Crop" was used on it (LastWatered also counts planting). Start Harvest skips
    /// watering within 10 minutes of this.</summary>
    public DateTime? LastTended     { get; set; }

    /// <summary>When Start Harvest last finished this bed without problems. Within 2 hours, a restarted run
    /// (after a crash or an interruption) skips it.</summary>
    public DateTime? LastHarvestRun { get; set; }
    public DateTime? LastFertilized { get; set; }

    /// <summary>"Harvest Locked": a locked plot is never changed automatically, only by hand.</summary>
    public bool Locked { get; set; }

    public PlotHealth Health(DateTime nowUtc)
        => Crops.GetHealth(SeedItemId, LastWatered, nowUtc);
}
