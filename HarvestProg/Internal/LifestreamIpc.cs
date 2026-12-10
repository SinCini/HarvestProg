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

    /// <summary>
    /// Logs out of the current character (if logged in) and logs in to name @ homeWorld.
    /// Lifestream queues the work and returns straight away; watch IsBusy() / the player to see it finish.
    /// </summary>
    public static LifestreamError ChangeCharacter(string name, string homeWorld)
        => (changeCharacter ??= Plugin.PluginInterface.GetIpcSubscriber<string, string, LifestreamError>(Prefix + "ChangeCharacter"))
            .InvokeFunc(name, homeWorld);
}
