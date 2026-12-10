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

    private static ICallGateSubscriber<List<Vector3>>? listWaypoints;

    /// <summary>The waypoints still ahead on the path being walked (the first one is where it's heading next).</summary>
    public static List<Vector3> RemainingWaypoints()
        => (listWaypoints ??= Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>>(Prefix + "Path.ListWaypoints")).InvokeFunc();

    private static ICallGateSubscriber<Vector3, Vector3, bool, Vector3, float, Task<List<Vector3>>>? pathfindAvoid;

    /// <summary>Like Pathfind, but the path keeps out of a circle (avoidCentre, avoidRadius), e.g. a known dead end.</summary>
    public static Task<List<Vector3>> PathfindAvoid(Vector3 from, Vector3 to, Vector3 avoidCentre, float avoidRadius)
        => (pathfindAvoid ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3, Vector3, bool, Vector3, float, Task<List<Vector3>>>(Prefix + "Nav.PathfindAvoid"))
            .InvokeFunc(from, to, false, avoidCentre, avoidRadius);

    /// <summary>Walks along waypoints we've already chosen (e.g. one of the paths from Pathfind).</summary>
    public static void MoveTo(List<Vector3> waypoints)
        => (moveTo ??= Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>(Prefix + "Path.MoveTo"))
            .InvokeAction(waypoints, false);

    private static ICallGateSubscriber<Vector3, float, float, Vector3?>? nearestPoint;

    /// <summary>
    /// The closest point to p on the navmesh, i.e. walkable floor (searching halfXZ sideways and halfY up/down),
    /// or null if there's none. A point inside furniture or a fence snaps to its edge.
    ///
    /// Uses "Query.Mesh.NearestPoint", not "...NearestPointReachable": the reachable version skips floor
    /// vNavmesh hasn't marked as reachable, which turned out to include whole estate yards. Whether a spot
    /// can really be walked to is checked afterwards anyway, by pathfinding to it.
    /// </summary>
    public static Vector3? NearestPoint(Vector3 p, float halfXZ, float halfY)
        => (nearestPoint ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>(Prefix + "Query.Mesh.NearestPoint"))
            .InvokeFunc(p, halfXZ, halfY);

    private static ICallGateSubscriber<bool>? rebuild;

    /// <summary>
    /// Throws away the current zone's navmesh and builds it again from the game's collision data (what the
    /// "Rebuild" button in /vnav does). Fixes paths through fences and other leftovers of a stale mesh.
    /// IsReady() is false until the build has finished, which can take a while.
    ///
    /// "Nav.Rebuild" is a function returning bool in current vNavmesh builds; older ones registered it as an
    /// action. If neither works, the "/vnav rebuild" chat command is used. False if nothing worked.
    /// </summary>
    public static bool Rebuild()
    {
        rebuild ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "Nav.Rebuild");
        try
        {
            rebuild.InvokeFunc();
            return true;
        }
        catch (System.Exception funcError)
        {
            try
            {
                rebuild.InvokeAction();
                return true;
            }
            catch (System.Exception actionError)
            {
                Plugin.Log.Warning($"vnavmesh.Nav.Rebuild failed ({funcError.Message} / {actionError.Message}); trying /vnav rebuild.");
                return Plugin.CommandManager.ProcessCommand("/vnav rebuild");
            }
        }
    }

    /// <summary>Stops walking.</summary>
    public static void Stop()
        => (stop ??= Plugin.PluginInterface.GetIpcSubscriber<object>(Prefix + "Path.Stop")).InvokeAction();
}
