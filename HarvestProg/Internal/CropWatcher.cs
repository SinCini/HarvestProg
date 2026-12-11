using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using HarvestProg.Data;

namespace HarvestProg.Internal;

/// <summary>
/// Reads a crop's state when you interact with it in one of your tracked houses' yards.
///
/// What the game does (from the debug window):
///   1. Interacting opens a "SelectString" menu. Its value [2] names the bed, e.g. "8th Bed, 3rd Patch",
///      and the options say what you can do (Fertilize Crop, Tend Crop, Harvest Crop, Remove Crop, Quit).
///   2. At the same moment a system message prints the crop and its state: "Old World Fig\nThis crop is doing well."
///      This message can arrive before the menu, so it can't rely on the menu having been seen.
///   3. Choosing "Tend Crop" prints the state line again on its own; that's when it was watered.
///
/// Both handlers therefore work out the bed from the current target: its patch from its position,
/// and its bed number from its place among the patch's bed objects (highest entity id = bed 1).
/// </summary>
internal sealed class CropWatcher : IDisposable
{
    // After the target is cleared, chat messages still count for the last bed for this long
    // (planting can take a while in the seed/soil window).
    private static readonly TimeSpan MessageWindow = TimeSpan.FromSeconds(60);

    // TODO: English only. Find this option's text in the game sheets so it works in every language.
    private const string HarvestOption = "Harvest Crop";

    private readonly Configuration config;

    private CropPlot? lastPlot;
    private DateTime  lastInteraction = DateTime.MinValue;

    public CropWatcher(Plugin plugin)
    {
        config = plugin.Configuration;
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectString", OnSelectString);
        Plugin.ChatGui.ChatMessage += OnChatMessage;
    }

    public void Dispose()
    {
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "SelectString", OnSelectString);
        Plugin.ChatGui.ChatMessage -= OnChatMessage;
    }

    /// <summary>The house, patch and bed (1-based) of the targeted crop, if it's in one of our yards.</summary>
    private bool TryResolveTarget(out HouseEntry house, out GardenPatch patch, out int bed, out IGameObject target)
    {
        house  = null!;
        patch  = null!;
        bed    = 0;
        target = Plugin.TargetManager.Target!;
        if (target == null || !Garden.IsCrop(target))
            return false;

        var character = Garden.CurrentCharacter(config);
        if (character == null || !Garden.TryGetCurrentWard(out var district, out var ward))
            return false;

        var position  = target.Position;
        var plotIndex = Garden.PlotAt(position);
        var found     = character.Houses.FirstOrDefault(h => h.IsAt(district.Name, ward + 1, plotIndex + 1));
        var foundPatch = found?.Patches.FirstOrDefault(p => p.IsAt(position));
        if (found == null || foundPatch == null)
            return false; // Not one of ours, or the patch hasn't been detected yet.

        var entityId = target.EntityId;
        house = found;
        patch = foundPatch;
        bed   = Garden.BedsAt(position).FindIndex(o => o.EntityId == entityId) + 1;
        patch.EnsurePlotCount();
        return bed >= 1 && bed <= patch.Plots.Count;
    }

    private void Remember(CropPlot plot)
    {
        lastPlot        = plot;
        lastInteraction = DateTime.UtcNow;
    }

    private void OnSelectString(AddonEvent type, AddonArgs args)
    {
        if (!TryResolveTarget(out var house, out var patch, out var bed, out _))
            return;

        var strings = ReadStrings(args);

        // "8th Bed, 3rd Patch": the game's own bed and patch numbers. These win over the object order.
        var numbers = strings.TryGetValue(2, out var label) ? Regex.Matches(label, @"\d+") : null;
        if (numbers is { Count: >= 2 })
        {
            var labelBed = int.Parse(numbers[0].Value);
            if (labelBed != bed)
                Plugin.Log.Warning($"Bed order mismatch: menu says bed {labelBed}, object order says bed {bed}.");
            if (labelBed >= 1 && labelBed <= patch.Plots.Count)
                bed = labelBed;

            var patchNumber = int.Parse(numbers[1].Value);
            if (patch.PatchNumber != patchNumber)
            {
                patch.PatchNumber = patchNumber;
                patch.Name        = $"Patch {patchNumber}";
                house.SortPatches();
            }
        }

        var plot = patch.Plots[bed - 1];
        plot.LastChecked = DateTime.UtcNow;
        if (strings.Values.Any(s => s == HarvestOption))
            plot.Stage = PlantStage.Ripe;

        Remember(plot);
        config.Save();
    }

    // The string values the game passed to the menu, by index.
    private static Dictionary<int, string> ReadStrings(AddonArgs args)
    {
        var result = new Dictionary<int, string>();
        var i      = 0;
        foreach (var value in args.Addon.AtkValues)
        {
            try
            {
                if (value.GetValue() is { } v && v is not int and not uint and not bool && v.ToString() is { Length: > 0 } text)
                    result[i] = text;
            }
            catch (Exception)
            {
                // Unreadable value types are skipped.
            }
            ++i;
        }

        return result;
    }

    private void OnChatMessage(IChatMessage message)
    {
        if (message.LogKind != XivChatType.SystemMessage)
            return;

        // Prefer the crop being targeted right now; otherwise the last one interacted with, if recent.
        CropPlot? plot;
        if (TryResolveTarget(out _, out var patch, out var bed, out _))
        {
            plot = patch.Plots[bed - 1];
            Remember(plot);
        }
        else if (lastPlot != null && DateTime.UtcNow - lastInteraction <= MessageWindow)
        {
            plot = lastPlot;
        }
        else
        {
            return;
        }

        var text  = message.Message.TextValue;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var now   = DateTime.UtcNow;

        if (lines.Length >= 2)
        {
            // Interaction: "<crop name>\n<state>". Only trust it if the first line is a known crop.
            var seed = Items.SeedForCropName(lines[0]);
            if (seed == 0)
                return;

            plot.SeedItemId  = seed;
            plot.LastStatus  = lines[^1];
            plot.LastChecked = now;
            if (plot.Stage is PlantStage.Empty or PlantStage.Withered && GameText.Matches(lines[^1], GameText.CropDoingWell))
                plot.Stage = PlantStage.Growing;
        }
        else if (GameText.Matches(text, GameText.CropDoingWell))
        {
            // The state line on its own comes right after choosing "Tend Crop".
            plot.LastStatus  = text;
            plot.LastWatered = now;
            plot.LastTended  = now;
        }
        else if (GameText.Matches(text, GameText.Fertilized))
        {
            plot.LastFertilized = now;
        }
        else if (GameText.Matches(text, GameText.RemovedCrop) || GameText.Matches(text, GameText.RemovedWither))
        {
            plot.SeedItemId     = 0;
            plot.Stage          = PlantStage.Empty;
            plot.LastStatus     = text;
            plot.LastWatered    = null;
            plot.LastTended     = null;
            plot.LastFertilized = null;
        }
        else if (GameText.Matches(text, GameText.PlantedSeeds))
        {
            // The bed was harvested (or cleared) and replanted: the picked "Next" seed/soil is now "Current".
            // TODO: the parity list wants this on harvest itself; needs the harvest message's LogMessage row.
            plot.PromoteNext();

            // A freshly planted crop counts as tended.
            plot.Stage       = PlantStage.Growing;
            plot.LastStatus  = text;
            plot.LastWatered = now;
        }
        else
        {
            return;
        }

        config.Save();
    }
}
