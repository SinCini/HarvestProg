using System;
using HarvestProg.Enums;

namespace HarvestProg.Data;

/// <summary>A residential district, its outdoor territory id and its row in the HousingLandSet sheet.</summary>
public readonly record struct HousingDistrict(string Name, uint OutdoorTerritory, uint LandSetRow);

public static class HousingDistricts
{
    public static readonly HousingDistrict[] All =
    {
        new("Mist",              (uint)HousingZone.Mist,         0),
        new("The Lavender Beds", (uint)HousingZone.LavenderBeds, 1),
        new("The Goblet",        (uint)HousingZone.Goblet,       2),
        new("Shirogane",         (uint)HousingZone.Shirogane,    3),
        new("Empyreum",          (uint)HousingZone.Empyreum,     4),
    };

    /// <summary>The district a territory belongs to: the ward itself, or a house, chamber or apartment in it.</summary>
    public static bool TryGet(uint territoryId, out HousingDistrict district)
    {
        district = default;
        if (territoryId > ushort.MaxValue || !Enum.IsDefined(typeof(HousingZone), (ushort)territoryId))
            return false;

        // Every HousingZone name ends with its district, e.g. "HouseMist" or "ApartmentGoblet".
        var zoneName = ((HousingZone)territoryId).ToString();
        foreach (var candidate in All)
        {
            if (zoneName.EndsWith(candidate.Name.Replace("The ", string.Empty).Replace(" ", string.Empty), StringComparison.Ordinal))
            {
                district = candidate;
                return true;
            }
        }

        return false;
    }
}
