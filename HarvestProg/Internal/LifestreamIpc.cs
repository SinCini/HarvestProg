using Dalamud.Plugin.Ipc;

namespace HarvestProg.Internal;

/// <summary>
/// Mirror of Lifestream's ErrorCode (ECommons.ErrorCode). The values must stay in the same order:
/// Dalamud converts the other plugin's enum to ours by its number.
/// </summary>
internal enum LifestreamError
{
    Success,
    PlayerIsNotLoggedIn,
    InvalidWorldSpecified,
    PluginIsBusy,
}

/// <summary>
/// Calls into the Lifestream plugin through Dalamud IPC.
///
/// IPC ("inter-plugin communication") works through named "call gates": Lifestream registers a function
/// under a name like "Lifestream.ChangeCharacter", and any plugin can get a subscriber for that name
/// and call it. The generic arguments are the parameter types followed by the return type.
/// Calling a gate whose provider isn't loaded throws IpcNotReadyError, so check Dependencies first.
///
/// Source of the names: Lifestream/IPC/IPCProvider.cs in https://github.com/NightmareXIV/Lifestream
/// </summary>
internal static class LifestreamIpc
{
    private const string Prefix = "Lifestream.";

    // Subscribers are cheap to get, but there's no reason to look them up every call.
    private static ICallGateSubscriber<bool>? isBusy;
    private static ICallGateSubscriber<object>? abort;
    private static ICallGateSubscriber<string, string, LifestreamError>? changeCharacter;

    public static bool IsAvailable
        => Dependencies.IsLoaded("Lifestream");

    /// <summary>True while Lifestream is in the middle of something (travelling, logging in...).</summary>
    public static bool IsBusy()
        => (isBusy ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "IsBusy")).InvokeFunc();

    /// <summary>Stops whatever Lifestream is doing.</summary>
    public static void Abort()
        => (abort ??= Plugin.PluginInterface.GetIpcSubscriber<object>(Prefix + "Abort")).InvokeAction();

    // Lifestream's AddressBookEntryTuple (Lifestream/Data/AddressBookEntry.cs), element by element:
    // Name, World, City (ResidentialAetheryteKind), Ward, PropertyType (0 = House, 1 = Apartment), Plot,
    // Apartment, ApartmentSubdivision, AliasEnabled, Alias. Wards and plots are 1-based.
    private static ICallGateSubscriber<(string, int, int, int, int, int, int, bool, bool, string), object>? goToHousingAddress;

    /// <summary>
    /// Travels to a house: to its world first if needed, then the district, the ward and the plot
    /// (Lifestream's address book "go to"). Queues the work and returns straight away; watch IsBusy().
    /// </summary>
    public static void GoToHousingAddress(uint worldId, Data.HousingDistrict district, int ward, int plot)
        => (goToHousingAddress ??= Plugin.PluginInterface
                .GetIpcSubscriber<(string, int, int, int, int, int, int, bool, bool, string), object>(Prefix + "GoToHousingAddress"))
            .InvokeAction((string.Empty, (int)worldId, ResidentialAetheryte(district), ward, 0, plot, 1, false, false, string.Empty));

    /// <summary>Lifestream's ResidentialAetheryteKind for a district: the city aetheryte it's reached from.</summary>
    private static int ResidentialAetheryte(Data.HousingDistrict district)
        => district.Name switch
        {
            "Mist"              => 8,   // Limsa
            "The Lavender Beds" => 2,   // Gridania
            "The Goblet"        => 9,   // Ul'dah
            "Shirogane"         => 111, // Kugane
            "Empyreum"          => 70,  // Foundation
            _                   => 0,
        };

    /// <summary>
    /// Logs out of the current character (if logged in) and logs in to name @ homeWorld.
    /// Lifestream queues the work and returns straight away; watch IsBusy() / the player to see it finish.
    /// </summary>
    public static LifestreamError ChangeCharacter(string name, string homeWorld)
        => (changeCharacter ??= Plugin.PluginInterface.GetIpcSubscriber<string, string, LifestreamError>(Prefix + "ChangeCharacter"))
            .InvokeFunc(name, homeWorld);
}
