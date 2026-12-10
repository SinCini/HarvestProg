using System;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using HarvestProg.Data;
using HarvestProg.Enums;
using Lumina.Excel.Sheets;
// FFXIVClientStructs also has a PlotSize; we mean ours.
using PlotSize = HarvestProg.Enums.PlotSize;

namespace HarvestProg.Internal;

/// <summary>
/// Adds a house to the current character when they walk onto the plot of an estate they own
/// (personal), belong to (FC), or are a tenant of (shared) - the estates whose housing menu they can use -
/// and it has at least one garden patch. Each house is only added once.
/// A character not in the list yet is added at the same moment; there's no "add character" button.
/// </summary>
// "unsafe" because FFXIVClientStructs gives us raw pointers into game memory (HousingManager*).
internal sealed unsafe class HousingWatcher : IDisposable
{
    // Which owned-estate slots to check, and what type each one is.
    private static readonly (EstateType Estate, int Index, HouseType Type)[] OwnedEstates =
    {
        (EstateType.PersonalEstate,    0, HouseType.Personal),
        (EstateType.FreeCompanyEstate, 0, HouseType.FreeCompany),
        (EstateType.SharedEstate,      0, HouseType.SharedEstate),
        (EstateType.SharedEstate,      1, HouseType.SharedEstate),
    };

    private readonly Configuration config;
    private          DateTime      nextCheck = DateTime.MinValue;

    public HousingWatcher(Plugin plugin)
    {
        config = plugin.Configuration;

        // Framework.Update runs once per game frame, on the game's main thread.
        Plugin.Framework.Update += OnUpdate;
    }

    public void Dispose()
        => Plugin.Framework.Update -= OnUpdate;

    private void OnUpdate(IFramework framework)
    {
        // No need to check 60 times a second.
        var now = DateTime.UtcNow;
        if (now < nextCheck)
            return;
        nextCheck = now.AddSeconds(1);

        var player = Plugin.PlayerState;
        if (!player.IsLoaded)
            return;

        // Must be standing outside, in a residential ward.
        var territory = Plugin.ClientState.TerritoryType;
        if (!HousingDistricts.TryGet(territory, out var district) || district.OutdoorTerritory != territory)
            return;

        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsOutside())
            return;

        // Both are 0-based, and -1 when not on a plot.
        int ward = housing->GetCurrentWard();
        int plot = housing->GetCurrentPlot();
        if (ward < 0 || plot < 0)
            return;

        // Already added: this only happens once per house.
        var character = config.Characters.FirstOrDefault(c => c.ContentId == player.ContentId);
        if (character != null && character.Houses.Any(h => h.IsAt(district.Name, ward + 1, plot + 1)))
            return;

        // Only estates this character owns, belongs to (FC) or shares.
        var type = FindOwnedEstateType(player.CurrentWorld.RowId, territory, ward, plot);
        if (type == null)
            return;

        // Only estates with garden patches are worth tracking. Standing on the plot means its
        // yard furniture is loaded; if the patches haven't appeared yet, the next check tries again.
        if (Garden.PatchesOnPlot(plot).Count == 0)
            return;

        // A character that isn't in the list yet is added the first time they reach one of their estates.
        if (character == null)
        {
            character = new CharacterEntry
            {
                ContentId = player.ContentId,
                Name      = player.CharacterName,
                World     = player.HomeWorld.Value.Name.ToString(),
            };
            config.Characters.Add(character);
            Plugin.ChatGui.Print($"[HarvestProg] Added character {character.DisplayName()}.");
        }

        if (!character.CanAddHouse(type.Value))
        {
            config.Save();
            return;
        }

        character.Houses.Add(new HouseEntry
        {
            Name     = $"{type.Value.Label()} House",
            Type     = type.Value,
            District = district.Name,
            Ward     = ward + 1,
            Plot     = plot + 1,
            WorldId  = player.CurrentWorld.RowId,
            Size     = GetPlotSize(district, plot),
        });
        config.Save();

        Plugin.ChatGui.Print($"[HarvestProg] Added {type.Value.Label()} house: {district.Name} Ward {ward + 1} Plot {plot + 1}.");
    }

    /// <summary>
    /// Fills in HouseEntry.WorldId for the logged-in character's houses, from the game's list of estates they
    /// own / belong to / share (each id carries its world). Houses saved before WorldId existed get it this way.
    /// Returns how many houses changed.
    /// </summary>
    public static int FillWorldIds(CharacterEntry character)
    {
        var changed = 0;
        foreach (var (estate, index, _) in OwnedEstates)
        {
            var id = HousingManager.GetOwnedHouseId(estate, index);
            if (id.Id == 0 || id.Id == ulong.MaxValue || id.IsApartment
             || !HousingDistricts.TryGet(id.TerritoryTypeId, out var district))
                continue;

            var house = character.Houses.FirstOrDefault(h => h.IsAt(district.Name, id.WardIndex + 1, id.PlotIndex + 1));
            if (house != null && house.WorldId != id.WorldId)
            {
                house.WorldId = id.WorldId;
                ++changed;
            }
        }

        return changed;
    }

    /// <summary>If the plot is one of this character's estates, returns which kind.</summary>
    private static HouseType? FindOwnedEstateType(uint worldId, uint territory, int ward, int plot)
    {
        foreach (var (estate, index, type) in OwnedEstates)
        {
            var id = HousingManager.GetOwnedHouseId(estate, index);
            if (id.Id == 0 || id.Id == ulong.MaxValue || id.IsApartment)
                continue;

            // The owned id may name the ward or the house interior, so compare districts, not territory ids.
            if (!HousingDistricts.TryGet(id.TerritoryTypeId, out var ownedDistrict)
             || !HousingDistricts.TryGet(territory, out var currentDistrict)
             || ownedDistrict != currentDistrict)
                continue;

            if (id.WorldId == worldId && id.WardIndex == ward && id.PlotIndex == plot)
                return type;
        }

        return null;
    }

    /// <summary>House size for a plot, from the game's HousingLandSet sheet.</summary>
    private static PlotSize GetPlotSize(HousingDistrict district, int plot)
    {
        if (!Plugin.DataManager.GetExcelSheet<HousingLandSet>().TryGetRow(district.LandSetRow, out var landSet)
         || plot >= landSet.LandSet.Count)
            return PlotSize.Cottage;

        return (PlotSize)landSet.LandSet[plot].PlotSize;
    }
}
