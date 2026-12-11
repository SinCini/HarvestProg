using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarvestProg.Data;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace HarvestProg.Internal;

/// <summary>
/// "Scan Crops" from the parity list, as ActionRunner steps:
///   1. Check the character is standing in the house's ward (the button is hidden otherwise).
///   2. For every garden patch that isn't fully registered:
///        a. walk next to it with vNavmesh, preferring a path that stays on the estate's plot,
///        b. interact with each bed that hasn't been checked yet. On the first bed the crop menu is left
///           open until the patch number has been read from it.
///           CropWatcher does the actual reading (it listens to the menu and chat message every interaction
///           causes), this only targets the bed, interacts, waits, and closes the menu again.
///   3. If something is still unregistered, go round once more; after that, abort with instructions.
/// </summary>
internal static unsafe class ScanCropsAction
{
    private const int   MaxPasses     = 2;
    private const float CloseEnough   = 3.5f; // flat yalms from the patch centre that count as "next to it"
    private const float WalkToRange   = 2.5f; // radius of the circle of standing spots around the patch centre
    private const float SpotSnapRange = 1.5f; // how far a standing spot may be moved to reach walkable floor
    private const float AtSpotRange   = 1.0f; // flat yalms from the chosen spot that count as "arrived"
    private const float AvoidRadius   = 2.0f; // how far paths keep from the placard / a dead end
    private const float StuckDistance = 0.3f; // moving less than this...
    private const uint  PlacardBaseId = 2002736; // EventObj "Placard": the estate sign by the gate (from the debug window)
    private const float PlacardSearchRange = 20f; // how far from the patch / character the placard is looked for
    private const float DetourMargin  = 1.5f; // detour points sit this far outside an area to avoid
    private const int   DetourSpots   = 3;    // how many standing spots are tried by way of detours

    private static readonly TimeSpan StuckTime = TimeSpan.FromSeconds(2.5); // ...for this long while walking = stuck
    private const int   MaxWalkTries  = 3;
    private const int   RebuildAfterStuck = 2; // dead ends in one walk before the navmesh is rebuilt
    private static readonly TimeSpan RebuildMinWait = TimeSpan.FromSeconds(1); // give vNavmesh time to drop the old mesh
    private static readonly TimeSpan RebuildTimeout = TimeSpan.FromMinutes(3);

    // The navmesh is rebuilt at most once per Scan crops click (a rebuild takes a while and won't help twice).
    private static bool navmeshRebuilt;
    private const int   MaxInteractTries = 3;

    private static readonly TimeSpan WalkTimeout      = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan EnterTimeout     = TimeSpan.FromSeconds(30); // walking into the estate
    private static readonly TimeSpan EnterGrace       = TimeSpan.FromMilliseconds(500);

    // A standing spot counts as on the "inner" side of a patch (towards the house, away from the estate's fence)
    // when it's no farther from the plot's map marker than the patch itself, give or take this much.
    private const float InnerSideMargin = 0.5f;

    // With the emergency setting (WalkIntoYardFirst), walking into the estate ends once inside it and half way (in a straight line) from where the walk began to
    // the yard point (the plot's map marker, in front of the house), not as soon as the estate's boundary is
    // crossed. Never further than this close (flat yalms) to the yard point, though.
    private const float YardReach = 3f;
    private const float YardShare = 0.5f; // share of the way to the yard point that is walked
    private static readonly TimeSpan BedsLoadTimeout  = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MenuTimeout      = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ChatWait         = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan CloseTimeout     = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettleTime       = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan RegisterTimeout  = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DialogueClickGap = TimeSpan.FromMilliseconds(250);

    // An interaction with a bed opens one of these.
    private const string CropMenu     = "SelectString";     // crop menu: Tend / Harvest / Remove / Quit ...
    private const string PlantingMenu = "HousingGardening"; // seed / soil picker, for an empty bed

    // "Thavnairian Onion / This crop is ready to be harvested.": the game's dialogue window, the same one
    // NPCs talk in. It has to be clicked on; it's only clicked while a scan is at a bed, never otherwise.
    private const string StatusDialogue = "Talk";

    public static void Enqueue(ActionRunner runner, Configuration config, CharacterEntry character, HouseEntry house, int pass = 1)
    {
        // The walk can rebuild once as a last resort (dead ends / no way found), whether or not the setting is on.
        if (pass == 1)
            navmeshRebuilt = false;

        runner.Enqueue("Checking location", () =>
        {
            if (IsAtHouse(config, character, house))
                return true;

            runner.Abort($"{character.DisplayName()} isn't in the ward of {house.DisplayName()}.",
                $"Log in to {character.DisplayName()}, go to {house.District} Ward {house.Ward} (e.g. with Lifestream), then click Scan crops again.");
            return false;
        });

        if (pass == 1 && config.RebuildNavmeshBeforeScan)
            EnqueueRebuild(runner);

        foreach (var patch in house.Patches.Where(p => p.AutoDetected && !p.IsFullyRegistered()))
        {
            EnqueueWalk(runner, config, house, patch);
            EnqueueBeds(runner, config, patch);
        }

        runner.Enqueue("Checking every patch is registered", () =>
        {
            var left = house.Patches.Count(p => p.AutoDetected && !p.IsFullyRegistered());
            if (left == 0)
            {
                Plugin.TargetManager.Target = null;
                Plugin.ChatGui.Print($"[HarvestProg] Every garden patch at {house.DisplayName()} is registered.");
                return true;
            }

            if (pass < MaxPasses)
            {
                // Queued behind this step, which is removed as soon as it returns true.
                Enqueue(runner, config, character, house, pass + 1);
                return true;
            }

            runner.Abort($"{left} garden patch(es) at {house.DisplayName()} still aren't fully registered.",
                "Walk up to each of those patches and interact with every bed once by hand (choose Quit), "
              + "or check /harvestprog debug to see whether the beds are being found.");
            return false;
        });
    }

    /// <summary>
    /// For other actions that walk to garden patches with EnqueueWalk (Start Harvest): call once per ward, before
    /// the walks. Allows one last-resort navmesh rebuild again, and rebuilds up front if the config window says so.
    /// </summary>
    internal static void BeginWalking(ActionRunner runner, Configuration config)
    {
        runner.Enqueue("Preparing to walk", () =>
        {
            navmeshRebuilt = false;
            return true;
        });

        if (config.RebuildNavmeshBeforeScan)
            EnqueueRebuild(runner);
    }

    /// <summary>Wards ("world/district/ward") whose navmesh was rebuilt since the plugin loaded.</summary>
    private static readonly HashSet<string> RebuiltWards = new();

    /// <summary>The ward the character is standing in, as "world/district/ward", or null outside a ward.</summary>
    private static string? CurrentWardKey()
        => Garden.TryGetCurrentWard(out var district, out var ward)
            ? $"{Plugin.PlayerState.CurrentWorld.RowId}/{district.Name}/{ward + 1}"
            : null;

    /// <summary>
    /// Rebuilds the ward's navmesh before walking anywhere, every time Scan crops is clicked. vNavmesh's saved
    /// mesh for a housing ward can be stale or missing the estates' fences and gates, which sends paths through
    /// fences or into the dead end by the placard; a fresh build from the game's collision data fixes that.
    /// The walk's own "rebuild if dead ends persist" is then skipped (a second rebuild won't help), unless this
    /// one couldn't be started.
    /// Only once per ward per game session (RebuiltWards): later walks in the same ward reuse that build.
    /// </summary>
    private static void EnqueueRebuild(ActionRunner runner)
    {
        var started = DateTime.MinValue;
        string? wardKey = null;

        runner.Enqueue("Rebuilding the navmesh", () =>
        {
            var now = DateTime.UtcNow;
            if (started == DateTime.MinValue)
            {
                started = now;

                // Once per ward per game session: a ward rebuilt earlier this session already has a fresh navmesh.
                wardKey = CurrentWardKey();
                if (wardKey != null && RebuiltWards.Contains(wardKey))
                {
                    navmeshRebuilt = true;
                    Plugin.Log.Information($"Navmesh for {wardKey} was already rebuilt this session; not rebuilding.");
                    return true;
                }

                if (!NavmeshIpc.Rebuild())
                {
                    Plugin.Log.Warning("Couldn't start a navmesh rebuild; walking with the current navmesh.");
                    return true;
                }

                navmeshRebuilt = true;
                Plugin.Log.Information("Scan crops: rebuilding the navmesh.");
                return false;
            }

            if (now - started < RebuildMinWait || !NavmeshIpc.IsReady())
            {
                if (now - started > RebuildTimeout)
                {
                    runner.Abort("vNavmesh didn't finish rebuilding the navmesh.",
                        "Open /vnav and check the build progress (or click Rebuild there), then click Scan crops again.");
                }
                return false;
            }

            if (wardKey != null)
                RebuiltWards.Add(wardKey);
            Plugin.Log.Information("Scan crops: navmesh rebuilt.");
            return true;
        });
    }

    /// <summary>True when logged in to character and standing outside in the house's ward. The main window hides the button otherwise.</summary>
    public static bool IsAtHouse(Configuration config, CharacterEntry character, HouseEntry house)
        => Garden.CurrentCharacter(config) == character
        && Garden.TryGetCurrentWard(out var district, out var ward)
        && house.District == district.Name
        && house.Ward == ward + 1;

    /// <summary>The bed objects of a saved patch (only X and Z are saved, so compare on the ground plane).</summary>
    internal static List<IGameObject> BedsOf(GardenPatch patch)
        => Plugin.ObjectTable
            .Where(o => Garden.IsCrop(o) && Garden.FlatDistance(o.Position, new Vector3(patch.X, 0, patch.Z)) < 0.5f)
            .OrderByDescending(o => o.EntityId) // same bed order as Garden.BedsAt: highest entity id = bed 1
            .ToList();

    private enum WalkState { EnterEstate, Plan, Pathfinding, Walking, Rebuilding }

    /// <summary>One way to try reaching a standing spot: straight there, or first to a detour point and then on.</summary>
    private readonly record struct Route(Vector3 Spot, Vector3? Via);

    /// <summary>A pathfound route, with how far it keeps from the areas to avoid.</summary>
    private readonly record struct Candidate(Route Route, List<Vector3> Path, bool OnPlot, bool Inner, float Clearance, float Length);

    // Walking to a patch, keeping to the estate's own plot where possible:
    //   EnterEstate: not inside the estate yet (as the game sees it): walk into it first, towards the plot's map
    //                marker in the yard, and plan only once inside, so the spot can't end up outside the fence,
    //   Plan:        pick standing spots all around the patch, snapped to where the character can really stand
    //                (vNavmesh's nearest point on its navmesh),
    //   Pathfinding: ask vNavmesh for a path to every spot, without moving yet. Every path is checked here against
    //                the areas to keep out of: the estate's placard (a dead end just outside the gate) and every
    //                spot where the character got stuck. vNavmesh's navmesh thinks those are passable, so its own
    //                paths can't be trusted to keep out of them. If every direct path goes through one, the spots
    //                are tried again by way of detour points around it.
    //                Of the paths that keep clear, the shortest one that stays on the plot wins, preferring spots on
    //                the patch's inner side (towards the house, away from the fence),
    //   Walking:     walk to that ONE spot. Arrival means "at that spot", not just "near the patch":
    //                and inside the estate as the game sees it; a spot outside it is dropped and the walk re-enters.
    //                near the patch can also be the other side of the estate's fence.
    //   Rebuilding:  the fence / dead-end problem keeps coming back (RebuildAfterStuck dead ends, or no way found
    //                at all): the navmesh is probably stale, so have vNavmesh rebuild it, wait for that, and start
    //                planning afresh. At most once per Scan crops click.
    // The chosen route is kept for re-tries, so the character can't flip between sides of the fence.
    internal static void EnqueueWalk(ActionRunner runner, Configuration config, HouseEntry house, GardenPatch patch)
    {
        var plotIndex = house.Plot - 1;

        DateTime? started = null;
        var       state   = WalkState.Plan;
        var       plans   = 0;
        var       walks   = 0;

        var routes     = new List<Route>();     // routes still to be pathfound, in order
        var candidates = new List<Candidate>(); // routes pathfound so far this plan
        var badSpots   = new List<Vector3>();   // spots that couldn't be reached; never picked again
        var detoured   = false;                 // this plan already tried the detour routes
        Task<List<Vector3>>? pending  = null;
        List<Vector3>?       firstLeg = null;   // path to the detour point, while the second leg is pathfound
        Route? chosen = null;

        // Areas to keep paths out of (AvoidRadius around each): the estate's placard, then every spot where
        // the character got stuck. They add up; a new one never replaces an old one.
        var avoids           = new List<Vector3>();
        var lookedForPlacard = false;

        // "Stuck" = vNavmesh still says it's walking but the character has barely moved for a while.
        var progressAt  = DateTime.MinValue;
        var progressPos = Vector3.Zero;
        var stuckCount  = 0;
        var rebuildAt   = DateTime.MinValue;

        // Entering the estate before planning (see EnterEstate).
        var enterChecked = false;
        var enterStarted = DateTime.MinValue;
        var enterTarget  = Vector3.Zero;
        var enterReach   = YardReach; // done this close to enterTarget (half the starting distance)
        var enterTries   = 0;

        // Has vNavmesh rebuild the navmesh and forgets everything learnt from the old one.
        // False if it's been done already this scan or couldn't be started.
        bool TryRebuild(string why)
        {
            if (navmeshRebuilt)
                return false;
            navmeshRebuilt = true;

            NavmeshIpc.Stop();
            if (!NavmeshIpc.Rebuild())
                return false;

            Plugin.Log.Information($"Walking to {patch.Name}: {why}; rebuilding the navmesh.");
            Plugin.ChatGui.Print($"[HarvestProg] {why}; rebuilding the navmesh (vNavmesh), this can take a minute.");
            avoids.Clear();
            badSpots.Clear();
            lookedForPlacard = false; // looked for again afterwards
            chosen     = null;
            plans      = 0;
            stuckCount = 0;
            rebuildAt  = DateTime.UtcNow;
            state      = WalkState.Rebuilding;
            return true;
        }

        // Starts pathfinding the next route (its first leg if it has a detour).
        void StartRoute(Vector3 from, Route route)
        {
            firstLeg = null;
            pending  = NavmeshIpc.Pathfind(from, route.Via ?? route.Spot);
        }

        runner.Enqueue($"Walking to {patch.Name}", () =>
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null)
                return false;

            // Nothing while a teleport is still casting or loading; the clock only starts once it's over.
            if (LogInAction.IsTeleporting())
                return false;

            var now = DateTime.UtcNow;
            started ??= now;

            // The beds carry the patch's real height; until they've loaded, use the player's.
            var beds   = BedsOf(patch);
            var height = beds.Count > 0 ? beds[0].Position.Y : player.Position.Y;
            var centre = new Vector3(patch.X, height, patch.Z);

            // Waiting for the rebuilt navmesh. Doesn't count towards the walk timeout.
            if (state == WalkState.Rebuilding)
            {
                if (now - rebuildAt < RebuildMinWait || !NavmeshIpc.IsReady())
                {
                    if (now - rebuildAt > RebuildTimeout)
                    {
                        runner.Abort("vNavmesh didn't finish rebuilding the navmesh.",
                            "Open /vnav and check the build progress (or click Rebuild there), then click Scan crops again.");
                    }
                    return false;
                }

                Plugin.Log.Information($"Walking to {patch.Name}: navmesh rebuilt; planning again.");
                started = now;
                state   = WalkState.Plan;
            }

            // Already standing beside the patch, inside the estate (as the game sees it): no walk needed.
            // Only checked before the first plan; once walking, arrival means reaching the chosen spot.
            if (state == WalkState.Plan && plans == 0
             && Garden.FlatDistance(player.Position, centre) <= CloseEnough
             && Garden.CurrentPlot() == plotIndex)
                return true;

            if (now - started > WalkTimeout)
            {
                runner.Abort($"couldn't reach {patch.Name} within {WalkTimeout.TotalSeconds} seconds.",
                    "Walk next to the garden patch yourself (inside the estate's fence), then click Scan crops again.");
                return false;
            }

            // vNavmesh builds the zone's navmesh after zoning in; wait for it.
            if (!NavmeshIpc.IsReady())
                return false;

            // Not inside the estate yet (on the street, another plot): first walk into it, towards the plot's map
            // marker in front of the house, and only plan the way to the patch once inside. Planning from the street
            // could pick a spot by the patch on the outside of the estate's fence.
            // Emergency setting (WalkIntoYardFirst): also when just inside its edge / gate, and walk on until half
            // way to the marker, not only across the boundary. Off by default: walking forward through the gate
            // after the teleport gets the character far enough in.
            if (!enterChecked)
            {
                enterChecked = true;
                var deep = config.WalkIntoYardFirst;
                if (Garden.MarkerOf(plotIndex) is { } marker
                 && (NavmeshIpc.NearestPoint(marker, SpotSnapRange, 3f) ?? marker) is var yard
                 && (Garden.CurrentPlot() != plotIndex || (deep && Garden.FlatDistance(player.Position, yard) > YardReach)))
                {
                    enterTarget  = yard;
                    enterReach   = deep ? MathF.Max(YardReach, Garden.FlatDistance(player.Position, yard) * (1f - YardShare))
                                        : float.MaxValue; // inside the estate is enough
                    enterStarted = now;
                    NavmeshIpc.MoveCloseTo(enterTarget, 1f);
                    state = WalkState.EnterEstate;
                    Plugin.Log.Information(deep
                        ? $"Walking to {patch.Name}: walking into the estate's yard first (towards {enterTarget})."
                        : $"Walking to {patch.Name}: walking into the estate first (towards {enterTarget}).");
                    return false;
                }
            }

            switch (state)
            {
                case WalkState.EnterEstate:
                {
                    var inside = Garden.CurrentPlot() == plotIndex;

                    // Far enough in: inside the estate (and, with the emergency setting, half way to the marker).
                    if (inside && Garden.FlatDistance(player.Position, enterTarget) <= enterReach)
                    {
                        NavmeshIpc.Stop();
                        Plugin.Log.Information($"Walking to {patch.Name}: inside the estate; planning the way to the patch.");
                        started = now; // the walk to the patch gets its own time
                        state   = WalkState.Plan;
                        return false;
                    }

                    if (now - enterStarted > EnterTimeout)
                    {
                        NavmeshIpc.Stop();
                        Plugin.Log.Warning($"Walking to {patch.Name}: didn't reach the estate's yard ({(inside ? "inside" : "outside")} the estate); planning from here.");
                        started = now;
                        state   = WalkState.Plan;
                        return false;
                    }

                    if (now - enterStarted < EnterGrace || NavmeshIpc.IsMoving())
                        return false;

                    // Stopped short of the yard (blocked, interrupted, the marker is in furniture): already inside the
                    // estate will do; otherwise try once more, then plan from here.
                    if (inside)
                    {
                        Plugin.Log.Information($"Walking to {patch.Name}: stopped {Garden.FlatDistance(player.Position, enterTarget):F1} yalms from the yard point, inside the estate; planning from here.");
                        started = now;
                        state   = WalkState.Plan;
                        return false;
                    }

                    if (++enterTries <= 1)
                    {
                        NavmeshIpc.MoveCloseTo(enterTarget, 1f);
                        enterStarted = now;
                        return false;
                    }

                    Plugin.Log.Warning($"Walking to {patch.Name}: couldn't walk into the estate; planning from here.");
                    state = WalkState.Plan;
                    return false;
                }

                case WalkState.Plan:
                {
                    if (++plans > MaxWalkTries)
                    {
                        if (TryRebuild($"no way to {patch.Name} found"))
                            return false;

                        runner.Abort($"vNavmesh couldn't find a way to {patch.Name}.",
                            "Walk next to the garden patch yourself (inside the estate's fence), then click Scan crops again. "
                          + "If this keeps happening, rebuild the navmesh in /vnav.");
                        return false;
                    }

                    if (!lookedForPlacard)
                    {
                        lookedForPlacard = true;
                        if (PlacardNear(centre, player.Position) is { } placard)
                        {
                            avoids.Add(placard);
                            Plugin.Log.Information($"Walking to {patch.Name}: keeping {AvoidRadius} yalms away from the placard at {placard}.");
                        }
                        else
                        {
                            Plugin.Log.Information($"Walking to {patch.Name}: no placard found within {PlacardSearchRange} yalms.");
                        }
                    }

                    // 8 spots in a circle around the patch, moved to the nearest floor (if vNavmesh knows any nearby;
                    // otherwise the spot is kept as it is and the pathfinding below decides whether it can be reached).
                    var spots = Circle(centre, WalkToRange)
                        .Select(spot => NavmeshIpc.NearestPoint(spot, SpotSnapRange, 3f) is { } floor
                                     && Garden.FlatDistance(floor, centre) <= CloseEnough ? floor : spot)
                        .Where(spot => !badSpots.Any(bad => Garden.FlatDistance(bad, spot) < 0.5f))
                        .ToList();

                    if (spots.Count == 0)
                    {
                        runner.Abort($"every spot next to {patch.Name} turned out to be unreachable.",
                            "Walk next to the garden patch yourself (inside the estate's fence), then click Scan crops again.");
                        return false;
                    }

                    routes     = spots.Select(spot => new Route(spot, null)).ToList();
                    candidates = new List<Candidate>();
                    detoured   = false;
                    StartRoute(player.Position, routes[0]);
                    state = WalkState.Pathfinding;
                    return false;
                }

                case WalkState.Pathfinding:
                {
                    if (pending is not { IsCompleted: true })
                        return false;

                    var route  = routes[candidates.Count];
                    var result = pending.IsCompletedSuccessfully ? pending.Result : null;

                    // First leg of a detour route done: pathfind the second leg from the detour point.
                    if (route.Via is { } via && firstLeg == null)
                    {
                        if (result is { Count: > 0 } && Garden.FlatDistance(result[^1], via) <= AtSpotRange)
                        {
                            firstLeg = result;
                            pending  = NavmeshIpc.Pathfind(result[^1], route.Spot);
                            return false;
                        }

                        result = null; // can't get to the detour point
                    }
                    else if (route.Via != null)
                    {
                        result = result is { Count: > 0 } ? firstLeg!.Concat(result).ToList() : null;
                    }

                    // A path that stops short of its spot means the spot can't really be reached from here.
                    var reaches = result is { Count: > 0 } && Garden.FlatDistance(result[^1], route.Spot) <= AtSpotRange;
                    var path    = reaches ? result! : new List<Vector3>();
                    candidates.Add(new Candidate(route, path,
                        reaches && StaysOnPlot(path, plotIndex),
                        Garden.MarkerOf(plotIndex) is not { } marker || Garden.FlatDistance(route.Spot, marker) <= Garden.FlatDistance(centre, marker) + InnerSideMargin,
                        reaches ? Clearance(player.Position, path, avoids) : 0f,
                        reaches ? PathLength(player.Position, path) : float.MaxValue));

                    if (candidates.Count < routes.Count)
                    {
                        StartRoute(player.Position, routes[candidates.Count]);
                        return false;
                    }

                    var reachable = candidates.Where(c => c.Path.Count > 0).ToList();
                    var clear     = reachable.Where(c => c.Clearance >= AvoidRadius).ToList();

                    // Every direct path goes through an area to avoid: try again by way of detour points around
                    // those areas, to the spots with the shortest direct paths.
                    if (clear.Count == 0 && !detoured && avoids.Count > 0)
                    {
                        detoured = true;
                        var detours = avoids
                            .Where(a => Garden.FlatDistance(a, player.Position) > AvoidRadius) // not where it's standing
                            .SelectMany(a => Circle(a, AvoidRadius + DetourMargin))
                            .Select(p => NavmeshIpc.NearestPoint(p, SpotSnapRange, 3f))
                            .OfType<Vector3>()
                            .Where(p => avoids.All(a => Garden.FlatDistance(a, p) >= AvoidRadius))
                            .ToList();
                        var targets = candidates
                            .OrderBy(c => c.Length)
                            .Take(DetourSpots)
                            .Select(c => c.Route.Spot)
                            .ToList();

                        var extra = detours.SelectMany(d => targets.Select(spot => new Route(spot, d))).ToList();
                        if (extra.Count > 0)
                        {
                            Plugin.Log.Information($"Every path to {patch.Name} passes an area to avoid; trying {extra.Count} detour(s).");
                            routes.AddRange(extra);
                            StartRoute(player.Position, routes[candidates.Count]);
                            return false;
                        }
                    }

                    // Paths that keep clear first; if none do, the one that keeps farthest away.
                    // Then the shortest one that stays on the plot, "if possible" - otherwise the shortest of the rest.
                    var best = (clear.Count > 0 ? clear : reachable)
                        .OrderByDescending(c => clear.Count > 0 ? 0f : c.Clearance)
                        .ThenByDescending(c => c.OnPlot)
                        .ThenByDescending(c => c.Inner)
                        .ThenBy(c => c.Length)
                        .FirstOrDefault();
                    if (best.Path == null || best.Path.Count == 0)
                    {
                        state = WalkState.Plan; // nothing reachable this time round
                        return false;
                    }

                    if (clear.Count == 0)
                        Plugin.Log.Warning($"No path to {patch.Name} keeps clear of the placard / dead ends; using the one that keeps farthest away ({best.Clearance:F1} yalms).");
                    if (!best.OnPlot)
                        Plugin.Log.Information($"No path to {patch.Name} stays on plot {house.Plot}; using the shortest one.");
                    Plugin.Log.Debug($"Walking to {patch.Name}: spot {best.Route.Spot}, detour {best.Route.Via?.ToString() ?? "none"}, "
                                   + $"path {string.Join(" ", best.Path.Select(p => $"({p.X:F1},{p.Z:F1})"))}");

                    // A new route gets its own retry; re-walking the same route keeps counting.
                    if (chosen != best.Route)
                        walks = 0;
                    chosen = best.Route;
                    NavmeshIpc.MoveTo(best.Path);
                    state       = WalkState.Walking;
                    progressAt  = now;
                    progressPos = player.Position;
                    return false;
                }

                case WalkState.Walking:
                {
                    if (NavmeshIpc.IsMoving())
                    {
                        if (Vector3.Distance(player.Position, progressPos) >= StuckDistance)
                        {
                            progressAt  = now;
                            progressPos = player.Position;
                            return false;
                        }

                        if (now - progressAt < StuckTime)
                            return false;

                        // Dead end: walking into something (a fence corner by the placard, say). Stop, and plan again
                        // with paths that keep out of this spot too. Doesn't count against the chosen spot.
                        // The obstacle is ahead, towards the next waypoint. Avoid a circle there rather than
                        // around the character, so the new path can still start from where it stands.
                        var ahead     = NavmeshIpc.RemainingWaypoints() is { Count: > 0 } left ? left[0] : chosen!.Value.Spot;
                        var direction = new Vector3(ahead.X - player.Position.X, 0, ahead.Z - player.Position.Z);
                        direction = direction.LengthSquared() > 0.0001f ? Vector3.Normalize(direction) : Vector3.UnitX;
                        var deadEnd = player.Position + direction * (AvoidRadius + 0.3f);

                        Plugin.Log.Information($"Stuck at {player.Position} walking to {patch.Name}; re-planning around {deadEnd}.");
                        NavmeshIpc.Stop();
                        if (++stuckCount >= RebuildAfterStuck && TryRebuild($"stuck {stuckCount} times walking to {patch.Name}"))
                            return false;

                        avoids.Add(deadEnd);
                        state = WalkState.Plan;
                        return false;
                    }

                    if (Garden.FlatDistance(player.Position, chosen!.Value.Spot) <= AtSpotRange)
                    {
                        // Only a spot inside the estate will do: from outside its fence the game refuses to tend
                        // ("You must be within the estate"). The game knows exactly; the plan could only estimate.
                        if (Garden.CurrentPlot() == plotIndex)
                            return true;

                        Plugin.Log.Information($"Walking to {patch.Name}: spot {chosen.Value.Spot} is outside the estate; trying another.");
                        badSpots.Add(chosen.Value.Spot);
                        enterChecked = false; // walk back into the estate before planning again
                        enterTries   = 0;
                        state = WalkState.Plan;
                        return false;
                    }

                    // Stopped before the spot (blocked, interrupted...): try the same route again once,
                    // then give the spot up and plan again with the other spots.
                    if (++walks <= 1)
                    {
                        routes     = new List<Route> { chosen.Value };
                        candidates = new List<Candidate>();
                        detoured   = false;
                        StartRoute(player.Position, chosen.Value);
                        state = WalkState.Pathfinding;
                        return false;
                    }

                    badSpots.Add(chosen.Value.Spot);
                    state = WalkState.Plan;
                    return false;
                }
            }

            return false;
        });
    }

    /// <summary>8 points in a circle (on the ground plane) around centre.</summary>
    private static IEnumerable<Vector3> Circle(Vector3 centre, float radius)
        => Enumerable.Range(0, 8)
            .Select(i => centre + new Vector3(MathF.Cos(i * MathF.PI / 4), 0, MathF.Sin(i * MathF.PI / 4)) * radius);

    /// <summary>
    /// The estate's placard (the sign by the gate), if it's loaded: the one nearest the patch, within
    /// PlacardSearchRange of the patch or the character. It stands just outside the gate, where paths into the
    /// yard tend to dead-end. It isn't filtered by plot: being outside the fence, it can count as the next plot's.
    /// </summary>
    private static Vector3? PlacardNear(Vector3 patch, Vector3 player)
        => Plugin.ObjectTable
            .Where(o => o.BaseId == PlacardBaseId
                     && (Garden.FlatDistance(o.Position, patch) <= PlacardSearchRange
                      || Garden.FlatDistance(o.Position, player) <= PlacardSearchRange))
            .OrderBy(o => Garden.FlatDistance(o.Position, patch))
            .Select(o => (Vector3?)o.Position)
            .FirstOrDefault();

    /// <summary>
    /// How close (flat yalms) the path from 'from' comes to the nearest area to avoid; float.MaxValue if none.
    /// An area the character is standing in right now is left out: it has to be able to walk out of it.
    /// </summary>
    private static float Clearance(Vector3 from, List<Vector3> path, List<Vector3> avoids)
    {
        var clearance = float.MaxValue;
        foreach (var avoid in avoids)
        {
            if (Garden.FlatDistance(avoid, from) < AvoidRadius)
                continue;

            var previous = from;
            foreach (var point in path)
            {
                clearance = MathF.Min(clearance, FlatDistanceToSegment(avoid, previous, point));
                previous  = point;
            }
        }

        return clearance;
    }

    private static float FlatDistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = new Vector2(b.X - a.X, b.Z - a.Z);
        var ap = new Vector2(p.X - a.X, p.Z - a.Z);
        var lengthSquared = ab.LengthSquared();
        var t = lengthSquared > 0.0001f ? Math.Clamp(Vector2.Dot(ap, ab) / lengthSquared, 0f, 1f) : 0f;
        return Vector2.Distance(ap, ab * t);
    }

    private static float PathLength(Vector3 from, List<Vector3> path)
    {
        var length = 0f;
        foreach (var point in path)
        {
            length += Vector3.Distance(from, point);
            from    = point;
        }

        return length;
    }

    /// <summary>
    /// True if, once the path has stepped onto the plot, it never leaves it again.
    /// The part before that (walking in from the street) doesn't count.
    /// Plots are told apart by their nearest map marker (Garden.PlotAt), so this is a close approximation
    /// of the plot's real boundary.
    /// </summary>
    private static bool StaysOnPlot(List<Vector3> path, int plotIndex)
    {
        var entered = false;
        foreach (var point in path)
        {
            var onPlot = Garden.PlotAt(point) == plotIndex;
            if (onPlot)
                entered = true;
            else if (entered)
                return false;
        }

        return entered;
    }

    private enum BedState { Start, Interact, WaitMenu, ApproachCloser, WaitChat, Close }

    private static void EnqueueBeds(ActionRunner runner, Configuration config, GardenPatch patch)
    {
        var state      = BedState.Start;
        var stateSince = DateTime.MinValue;
        var queue      = new Queue<(int Plot, ulong EntityId)>();
        var tries      = 0;
        (int Plot, ulong EntityId) current = default;
        DateTime? quietSince        = null;
        var       firstBedDone      = false;
        var       lastDialogueClick = DateTime.MinValue;
        var       approach          = new Approach(); // walks closer on "Unable to execute action from this location"

        void SetState(BedState next)
        {
            state      = next;
            stateSince = DateTime.UtcNow;
        }

        // One step that works through all the patch's beds, as a small state machine:
        // Interact -> WaitMenu -> WaitChat -> Close -> Interact (next bed) ...
        //                 \-> ApproachCloser -> Interact   (when the game says it's out of reach)
        runner.Enqueue($"Checking the beds of {patch.Name}", () =>
        {
            var now = DateTime.UtcNow;
            if (stateSince == DateTime.MinValue)
                stateSince = now;

            switch (state)
            {
                case BedState.Start:
                {
                    var beds = BedsOf(patch);
                    if (beds.Count == 0)
                    {
                        if (now - stateSince > BedsLoadTimeout)
                            runner.Abort($"the beds of {patch.Name} can't be found.",
                                "Stand right next to the garden patch, then click Scan crops again.");
                        return false;
                    }

                    patch.EnsurePlotCount();
                    for (var i = 0; i < beds.Count && i < patch.Plots.Count; ++i)
                    {
                        if (patch.Plots[i].LastChecked == null)
                            queue.Enqueue((i, beds[i].EntityId));
                    }

                    // Every bed is known but the patch number isn't: one interaction is enough to learn it.
                    if (queue.Count == 0 && patch.PatchNumber == 0)
                        queue.Enqueue((0, beds[0].EntityId));

                    if (queue.Count == 0)
                        return true;

                    current = queue.Dequeue();
                    SetState(BedState.Interact);
                    return false;
                }

                case BedState.Interact:
                {
                    // Wait until the previous menu / dialogue is really gone.
                    if (LogInAction.IsBusy())
                    {
                        AdvanceDialogue(ref lastDialogueClick);
                        LogInAction.CloseOpenMenus();
                        return false;
                    }

                    var bed = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                    if (bed == null)
                    {
                        runner.Abort($"bed {current.Plot + 1} of {patch.Name} disappeared.",
                            "Stand right next to the garden patch, then click Scan crops again.");
                        return false;
                    }

                    // CropWatcher works out which bed was used from the current target, so target it first.
                    Plugin.TargetManager.Target = bed;
                    TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bed.Address, true);
                    SetState(BedState.WaitMenu);
                    return false;
                }

                case BedState.WaitMenu:
                {
                    // "Unable to execute action from this location": walk closer to this bed and try again.
                    // "Unable to execute action from this location" (too far) or "You must be within the estate"
                    // (standing outside its fence): walk closer to the bed. When outside, approach it from the
                    // estate's side (towards its map marker), not from where the character stands.
                    var outsideEstate = InteractionErrors.OutsideEstateSince(stateSince);
                    if (InteractionErrors.TooFarSince(stateSince) || outsideEstate)
                    {
                        var bed = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                        var standingAt = Plugin.ObjectTable.LocalPlayer?.Position ?? default;
                        if (outsideEstate && bed != null && Garden.MarkerOf(Garden.PlotAt(bed.Position)) is { } inside)
                            standingAt = inside;
                        if (bed == null || !approach.Start(bed.Position, standingAt))
                        {
                            runner.Abort($"bed {current.Plot + 1} of {patch.Name} is still out of reach after walking closer {approach.Attempts} time(s).",
                                "Walk right up to the garden patch (nothing in the way), then click Scan crops again.");
                            return false;
                        }

                        Plugin.Log.Information($"{patch.Name} bed {current.Plot + 1}: out of reach, walking closer (try {approach.Attempts}).");
                        SetState(BedState.ApproachCloser);
                        return false;
                    }

                    // The crop status dialogue can come before the Tend / Harvest menu; either means the bed responded.
                    if (IsVisible(CropMenu) || IsVisible(PlantingMenu) || IsVisible(StatusDialogue))
                    {
                        SetState(BedState.WaitChat);
                        return false;
                    }

                    if (now - stateSince > MenuTimeout)
                    {
                        if (++tries < MaxInteractTries)
                        {
                            SetState(BedState.Interact);
                            return false;
                        }

                        runner.Abort($"bed {current.Plot + 1} of {patch.Name} didn't respond.",
                            "Move closer to the garden patch (or out of the way of furniture), then click Scan crops again.");
                    }
                    return false;
                }

                case BedState.ApproachCloser:
                {
                    // Walking closer doesn't count as a failed try; interact again once there.
                    if (approach.IsMoving())
                        return false;

                    SetState(BedState.Interact);
                    return false;
                }

                case BedState.WaitChat:
                {
                    // The crop's chat message arrives together with the menu; give CropWatcher a moment.
                    if (now - stateSince < ChatWait)
                        return false;

                    // CropWatcher marks the bed as checked from the menu. The planting window (empty bed)
                    // isn't something it listens to, so record that here.
                    var plot = patch.Plots[current.Plot];
                    if (plot.LastChecked == null || IsVisible(PlantingMenu))
                    {
                        plot.LastChecked = now;
                        if (IsVisible(PlantingMenu))
                        {
                            plot.Stage      = PlantStage.Empty;
                            plot.SeedItemId = 0;
                        }
                    }
                    config.Save();

                    SetState(BedState.Close);
                    quietSince = null;
                    return false;
                }

                case BedState.Close:
                {
                    // First bed of the patch: leave the crop menu open until CropWatcher has read the patch number
                    // from it ("8th Bed, 3rd Patch"). The status dialogue in front of it is still clicked away.
                    if (!firstBedDone && patch.PatchNumber == 0)
                    {
                        if (now - stateSince < RegisterTimeout)
                        {
                            AdvanceDialogue(ref lastDialogueClick);
                            return false;
                        }

                        Plugin.Log.Warning($"{patch.Name}: patch number wasn't read from the crop menu; carrying on.");
                        firstBedDone = true; // don't wait again; the final check tries another pass
                    }

                    // Click the status dialogue on, and close the Tend / Harvest menu if it's (still) open.
                    // Non-short-circuiting "|" so both are handled in the same frame.
                    var active = AdvanceDialogue(ref lastDialogueClick) | LogInAction.CloseOpenMenus() | LogInAction.IsBusy();
                    if (active)
                    {
                        quietSince = null;
                        if (now - stateSince > CloseTimeout)
                            runner.Abort($"the menu or dialogue of bed {current.Plot + 1} won't close.",
                                "Close any open menus or dialogue (Esc / click), then click Scan crops again.");
                        return false;
                    }

                    // The menu can open a moment after the dialogue is clicked away, so only move on
                    // once nothing has been open for a short while.
                    quietSince ??= now;
                    if (now - quietSince < SettleTime)
                        return false;

                    firstBedDone = true;
                    if (queue.Count == 0)
                        return true;

                    current = queue.Dequeue();
                    tries   = 0;
                    approach.Reset();
                    SetState(BedState.Interact);
                    return false;
                }
            }

            return false;
        });
    }

    /// <summary>
    /// If the status dialogue is open, clicks it on (at most every DialogueClickGap, so a click isn't sent
    /// every frame). Returns true while it's open.
    ///
    /// A dialogue can't be closed like a menu; it's advanced by clicking it. To click it we hand the window
    /// a fake mouse-click event, like the game does for a real click (and like TextAdvance does).
    /// </summary>
    internal static bool AdvanceDialogue(ref DateTime lastClick)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(StatusDialogue);
        if (addon == null || !addon->IsVisible)
            return false;

        var now = DateTime.UtcNow;
        if (now - lastClick < DialogueClickGap)
            return true;
        lastClick = now;

        var evt = new AtkEvent
        {
            Listener = (AtkEventListener*)addon,
            Target   = &AtkStage.Instance()->AtkEventTarget,
        };
        var data = new AtkEventData();
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        return true;
    }

    internal static bool IsVisible(string addonName)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(addonName);
        return addon != null && addon->IsVisible;
    }
}
