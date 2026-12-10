using System;
using System.Collections.Generic;

namespace HarvestProg.Data;

public enum PlotHealth : byte
{
    Unknown,  // no seed, or never watered
    Healthy,
    Wilting,
    Withered,
}

// The other half of this partial class (CropTimes.cs) holds the raw growth/wilt table.
// This half adds lookups by seed item id.
public partial class Crops
{
    // Built the first time it's needed, so we don't depend on the order static fields
    // are initialised in across the two partial files.
    private static Dictionary<uint, (int GrowthHours, int WiltHours)>? bySeed;

    private static Dictionary<uint, (int GrowthHours, int WiltHours)> BySeed
        => bySeed ??= BuildBySeed();

    private static Dictionary<uint, (int GrowthHours, int WiltHours)> BuildBySeed()
    {
        var result = new Dictionary<uint, (int, int)>();
        foreach (var (growth, wilt, _, seed) in Data)
        {
            if (seed != 0)
                result.TryAdd((uint)seed, (growth, wilt));
        }
        return result;
    }

    public static bool IsSeed(uint itemId)
        => BySeed.ContainsKey(itemId);

    /// <summary>Every (crop item, seed item) pair in the table.</summary>
    public static IEnumerable<(uint CropItemId, uint SeedId)> CropSeedPairs()
    {
        foreach (var (_, _, item, seed) in Data)
        {
            if (item != 0 && seed != 0)
                yield return ((uint)item, (uint)seed);
        }
    }

    /// <summary>
    /// A crop wilts once WiltHours have passed since it was last watered (tended),
    /// and withers 24 hours after that.
    /// </summary>
    public static PlotHealth GetHealth(uint seedItemId, DateTime? lastWateredUtc, DateTime nowUtc)
    {
        if (lastWateredUtc == null || !BySeed.TryGetValue(seedItemId, out var times))
            return PlotHealth.Unknown;

        var hours = (nowUtc - lastWateredUtc.Value).TotalHours;
        if (hours < times.WiltHours)
            return PlotHealth.Healthy;
        if (hours < times.WiltHours + 24)
            return PlotHealth.Wilting;
        return PlotHealth.Withered;
    }
}
