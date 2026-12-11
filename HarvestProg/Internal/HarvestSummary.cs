using System;
using System.Collections.Generic;
using System.Linq;

namespace HarvestProg.Internal;

/// <summary>
/// What a Start Harvest run did, per character and house, for the Harvest Summary window and the chat recap.
/// Filled in step by step while the run goes; the window shows it live and after the run.
/// </summary>
internal sealed class HarvestSummary
{
    internal sealed class HouseResult
    {
        public required string Character { get; init; }
        public required string House     { get; init; }

        public int Harvested;
        public int Planted;
        public int Fertilized;
        public int Watered;
        public int Removed;   // withered crops cleared
        public int Untouched; // checked, nothing to do (e.g. locked and fully grown)

        /// <summary>Plots that need something done by hand, and why ("Patch 1 bed 3: ...").</summary>
        public readonly List<string> Skipped = new();
    }

    public DateTime  Started  { get; } = DateTime.Now;
    public DateTime? Finished { get; private set; }

    /// <summary>Why the run stopped early, if it did.</summary>
    public string? StoppedEarly { get; private set; }

    public List<HouseResult> Houses { get; } = new();

    /// <summary>Notes that aren't about one house (a character without registered patches, say).</summary>
    public List<string> Notes { get; } = new();

    /// <summary>Beds this run has finished with (done, or listed as needing attention). Resume skips them.</summary>
    public HashSet<Data.CropPlot> Handled { get; } = new();

    public HouseResult For(string character, string house)
    {
        var result = Houses.FirstOrDefault(h => h.Character == character && h.House == house);
        if (result == null)
        {
            result = new HouseResult { Character = character, House = house };
            Houses.Add(result);
        }

        return result;
    }

    public void Finish(string? stoppedEarly = null)
    {
        Finished    ??= DateTime.Now;
        StoppedEarly ??= stoppedEarly;
    }

    /// <summary>The short version for chat.</summary>
    public string ChatLine()
    {
        var skipped = Houses.Sum(h => h.Skipped.Count);
        var line = $"Harvest {(StoppedEarly != null ? "stopped early" : "finished")}: "
                 + $"{Houses.Sum(h => h.Harvested)} harvested, {Houses.Sum(h => h.Planted)} planted, "
                 + $"{Houses.Sum(h => h.Fertilized)} fertilized, {Houses.Sum(h => h.Watered)} watered, "
                 + $"{Houses.Sum(h => h.Removed)} withered removed across {Houses.Count} house(s)";
        return skipped > 0 ? $"{line}; {skipped} plot(s) need attention (see the Harvest Summary window)." : $"{line}.";
    }
}
