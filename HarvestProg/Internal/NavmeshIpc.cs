using System.Numerics;
using Dalamud.Plugin.Ipc;

namespace HarvestProg.Internal;

/// <summary>
/// Calls into the vNavmesh plugin through Dalamud IPC, to walk the character somewhere.
/// Names from vnavmesh/IPCProvider.cs in https://github.com/awgil/ffxiv_navmesh (prefix "vnavmesh.").
///
/// "SimpleMove.PathfindAndMoveCloseTo" works out a path in the background and then walks it;
/// "SimpleMove.PathfindInProgress" is true while the path is being worked out and
/// "Path.IsRunning" is true while it's being walked.
/// </summary>
internal static class NavmeshIpc
{
    private const string Prefix = "vnavmesh.";

    private static ICallGateSubscriber<bool>?                      isReady;
    private static ICallGateSubscriber<Vector3, bool, float, bool>? moveCloseTo;
    private static ICallGateSubscriber<bool>?                      pathfindInProgress;
    private static ICallGateSubscriber<bool>?                      pathIsRunning;
    private static ICallGateSubscriber<object>?                    stop;

    public static bool IsAvailable
        => Dependencies.IsLoaded("vnavmesh");

    /// <summary>True once the navmesh for the current zone has been loaded or built.</summary>
    public static bool IsReady()
        => (isReady ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "Nav.IsReady")).InvokeFunc();

    /// <summary>Starts walking (fly = false) to within range yalms of destination. False if it couldn't start.</summary>
    public static bool MoveCloseTo(Vector3 destination, float range)
        => (moveCloseTo ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3, bool, float, bool>(Prefix + "SimpleMove.PathfindAndMoveCloseTo"))
            .InvokeFunc(destination, false, range);

    /// <summary>True while a path is being worked out or walked.</summary>
    public static bool IsMoving()
        => (pathfindInProgress ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "SimpleMove.PathfindInProgress")).InvokeFunc()
        || (pathIsRunning      ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "Path.IsRunning")).InvokeFunc();

    /// <summary>Stops walking.</summary>
    public static void Stop()
        => (stop ??= Plugin.PluginInterface.GetIpcSubscriber<object>(Prefix + "Path.Stop")).InvokeAction();
}
