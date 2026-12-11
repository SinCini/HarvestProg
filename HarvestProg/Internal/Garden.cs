using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using HarvestProg.Enums;
using Lumina.Excel.Sheets;

namespace HarvestProg.Internal;

/// <summary>A garden patch placed in a yard, as the game has it in memory.</summary>
internal readonly record struct YardPatch(uint YardId, Vector3 Position, float Rotation);

/// <summary>
/// Lookups for gardens in residential wards, worked out with the debug window:
///   - Yard furniture ids map to the HousingYardObject sheet at row 0x20000 + id.
///   - Furniture belongs to the plot whose map marker is closest.
///   - Each bed of a garden patch is an EventObj with base id 2003757, all sitting at the patch's
///     own position. Sorting them by entity id, highest first, gives beds 1, 2, 3...
/// </summary>
internal static unsafe class Garden
{
    public const uint YardObjectRowOffset = 0x20000;
    public const uint CropBaseId          = 2003757;

    public static GardenPatchSize? PatchSizeForYardId(uint yardId)
        => yardId switch
        {
            54 => GardenPatchSize.FourPlot,  // Round Garden Patch (bed count not confirmed in-game yet)
            55 => GardenPatchSize.SixPlot,   // Oblong Garden Patch (bed count not confirmed in-game yet)
            56 => GardenPatchSize.EightPlot, // Deluxe Garden Patch
            _  => null,
        };

    public static bool IsGardenPatch(uint yardId)
        => PatchSizeForYardId(yardId) != null;

    public static bool IsCrop(IGameObject obj)
        => obj.BaseId == CropBaseId;

    /// <summary>The ward's outdoor data, or null when not outside in a ward.</summary>
    public static OutdoorTerritory* Outdoor()
    {
        var housing = HousingManager.Instance();
        return housing == null ? null : housing->OutdoorTerritory;
    }

    public static float FlatDistance(Vector3 a, Vector3 b)
        => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The 0-based plot the character is standing inside, as the game sees it (within the estate's boundary),
    /// or -1 when on the street / not in a ward. Unlike PlotAt this is exact, but only for the character itself.
    /// </summary>
    public static int CurrentPlot()
    {
        var housing = HousingManager.Instance();
        return housing == null ? -1 : housing->GetCurrentPlot();
    }

    /// <summary>The map marker of a plot (0-based): in the estate's yard, in front of the house. Null outside a ward.</summary>
    public static Vector3? MarkerOf(int plotIndex)
    {
        var outdoor = Outdoor();
        if (outdoor == null || plotIndex < 0 || plotIndex >= outdoor->HousingMapMarkerInfos.Length)
            return null;

        var marker = outdoor->HousingMapMarkerInfos[plotIndex];
        return new Vector3(marker.X, marker.Y, marker.Z);
    }

    /// <summary>The 0-based plot whose map marker is closest to a position, or -1 outside a ward.</summary>
    public static int PlotAt(Vector3 position)
    {
        var outdoor = Outdoor();
        if (outdoor == null)
            return -1;

        var markers = outdoor->HousingMapMarkerInfos;
        var best    = -1;
        var bestD   = float.MaxValue;
        for (var i = 0; i < markers.Length; ++i)
        {
            var d = FlatDistance(position, new Vector3(markers[i].X, markers[i].Y, markers[i].Z));
            if (d < bestD)
            {
                bestD = d;
                best  = i;
            }
        }

        return best;
    }

    /// <summary>Every garden patch in the loaded yard furniture that belongs to a plot (0-based).</summary>
    public static List<YardPatch> PatchesOnPlot(int plotIndex)
    {
        var result  = new List<YardPatch>();
        var outdoor = Outdoor();
        if (outdoor == null)
            return result;

        var memory = outdoor->FurnitureManager.FurnitureMemory;
        for (var i = 0; i < memory.Length; ++i)
        {
            if (!IsGardenPatch(memory[i].Id))
                continue;

            Vector3 position = memory[i].Position;
            if (PlotAt(position) == plotIndex)
                result.Add(new YardPatch(memory[i].Id, position, memory[i].Rotation));
        }

        return result;
    }

    /// <summary>
    /// The bed objects of the patch at a position, in bed order (bed 1 first).
    /// They only exist while you're within about 40 yalms, so this can be empty for a far-away patch.
    /// </summary>
    public static List<IGameObject> BedsAt(Vector3 patchPosition)
        => Plugin.ObjectTable
            .Where(o => IsCrop(o) && Vector3.Distance(o.Position, patchPosition) < 0.5f)
            .OrderByDescending(o => o.EntityId)
            .ToList();

    /// <summary>The district and 0-based ward you're standing outside in, if any.</summary>
    public static bool TryGetCurrentWard(out Data.HousingDistrict district, out int wardIndex)
    {
        wardIndex = -1;
        var territory = Plugin.ClientState.TerritoryType;
        if (!Data.HousingDistricts.TryGet(territory, out district) || district.OutdoorTerritory != territory)
            return false;

        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsOutside())
            return false;

        wardIndex = housing->GetCurrentWard();
        return wardIndex >= 0;
    }

    /// <summary>The logged-in character's entry, if it's in the list.</summary>
    public static Data.CharacterEntry? CurrentCharacter(Configuration config)
        => Plugin.PlayerState.IsLoaded
            ? config.Characters.FirstOrDefault(c => c.ContentId == Plugin.PlayerState.ContentId)
            : null;

    public static string YardObjectName(uint yardId)
        => Plugin.DataManager.GetExcelSheet<HousingYardObject>().TryGetRow(YardObjectRowOffset + yardId, out var yard)
            ? yard.Item.Value.Name.ToString()
            : "?";
}
