using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace HarvestProg.Internal;

/// <summary>
/// Recognises the game's own chat messages by their row in the LogMessage sheet, in whatever
/// language the client uses, instead of matching hard-coded English text.
/// </summary>
internal static class GameText
{
    // LogMessage rows used for gardening.
    public const uint PlantedSeeds   = 4015; // You plant seeds in the <n> bed, <n> patch.
    public const uint Fertilized     = 4016; // You fertilize the crop.
    public const uint CropDoingWell  = 4017; // This crop is doing well.
    public const uint RemovedWither  = 4018; // You remove the withered crop and till the soil.
    public const uint RemovedCrop    = 4025; // You remove the crop and till the soil.

    // Each message split into the fixed pieces between its placeholders, e.g. 4015 becomes
    // "You plant seeds in the", "bed,", "patch.".
    private static readonly Dictionary<uint, string[]> Fragments = new();

    public static bool Matches(string text, uint logMessageRow)
    {
        if (!Fragments.TryGetValue(logMessageRow, out var parts))
        {
            parts = Plugin.DataManager.GetExcelSheet<LogMessage>().TryGetRow(logMessageRow, out var row)
                ? row.Text.ExtractText().Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>();
            Fragments[logMessageRow] = parts;
        }

        if (parts.Length == 0)
            return false;

        // Every fixed piece has to appear, in order.
        var position = 0;
        foreach (var part in parts)
        {
            var found = text.IndexOf(part, position, StringComparison.Ordinal);
            if (found < 0)
                return false;
            position = found + part.Length;
        }

        return true;
    }
}
