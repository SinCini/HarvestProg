namespace HarvestProg.Enums;

/// <summary>What kind of estate a house is. Each character can have at most 1 FC, 1 personal and 2 shared.</summary>
public enum HouseType : byte
{
    Personal,
    FreeCompany,
    SharedEstate,
}

public static class HouseTypeExtensions
{
    public static int MaxCount(this HouseType type)
        => type switch
        {
            HouseType.Personal     => 1,
            HouseType.FreeCompany  => 1,
            HouseType.SharedEstate => 2,
            _                      => 0,
        };

    public static string Label(this HouseType type)
        => type switch
        {
            HouseType.Personal     => "Personal",
            HouseType.FreeCompany  => "Free Company",
            HouseType.SharedEstate => "Shared Estate",
            _                      => "Unknown",
        };
}
