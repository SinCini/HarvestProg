using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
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

    private static ICallGateSubscriber<Vector3, Vector3, bool, Task<List<Vector3>>>? pathfind;
    private static ICallGateSubscriber<List<Vector3>, bool, object>?                 moveTo;

    /// <summary>
    /// Works out a walking path (fly = false) without moving. The Task finishes in the background;
    /// check IsCompleted each frame. The result is the list of waypoints, empty if there's no way there.
    /// </summary>
    public static Task<List<Vector3>> Pathfind(Vector3 from, Vector3 to)
        => (pathfind ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3, Vector3, bool, Task<List<Vector3>>>(Prefix + "Nav.Pathfind"))
            .InvokeFunc(from, to, false);

    /// <summary>Walks along waypoints we've already chosen (e.g. one of the paths from Pathfind).</summary>
    public static void MoveTo(List<Vector3> waypoints)
        => (moveTo ??= Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>(Prefix + "Path.MoveTo"))
            .InvokeAction(waypoints, false);

    private static ICallGateSubscriber<Vector3, float, float, Vector3?>? nearestReachable;

    /// <summary>
    /// The closest point to p that the character can actually walk to (searching halfXZ sideways and
    /// halfY up/down), or null if there's none. A point inside furniture or a fence snaps to its edge.
    /// </summary>
    public static Vector3? NearestReachable(Vector3 p, float halfXZ, float halfY)
        => (nearestReachable ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>(Prefix + "Query.Mesh.NearestPointReachable"))
            .InvokeFunc(p, halfXZ, halfY);

    /// <summary>Stops walking.</summary>
    public static void Stop()
        => (stop ??= Plugin.PluginInterface.GetIpcSubscriber<object>(Prefix + "Path.Stop")).InvokeAction();
}
