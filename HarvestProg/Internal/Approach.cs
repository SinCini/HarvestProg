using System;
using System.Numerics;

namespace HarvestProg.Internal;

/// <summary>
/// "Path closer to the interactable": used by any action that walks somewhere and then interacts,
/// when the game answers "Unable to execute action from this location" (see InteractionErrors).
///
/// Each Start() walks with vNavmesh a bit closer than the last one (2 → 1.2 → 0.6 yalms from the target),
/// always from the side the character is already on.
/// Use it inside an ActionRunner step:
///   if (InteractionErrors.TooFarSince(interactedAt))
///       if (!approach.Start(target.Position, player.Position)) runner.Abort(...);   // no closer distance left
///   ... then each frame: if (approach.IsMoving()) return false;     // and interact again once it's false
/// </summary>
internal sealed class Approach
{
    private static readonly float[]  Ranges  = { 2.0f, 1.2f, 0.6f };
    private static readonly TimeSpan Grace   = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private int      attempt;
    private DateTime startedAt;

    /// <summary>How many times it has walked closer since the last Reset().</summary>
    public int Attempts
        => attempt;

    /// <summary>
    /// Starts walking closer to target, staying on the side of it the character is standing on (standingAt).
    /// Just asking vNavmesh to get "close to the target" lets it pick any side, e.g. the other side of a fence,
    /// so instead we walk to a point on the straight line from where we stand to the target.
    /// False when it has already tried every distance.
    /// </summary>
    public bool Start(Vector3 target, Vector3 standingAt)
    {
        if (attempt >= Ranges.Length)
            return false;

        var away = new Vector2(standingAt.X - target.X, standingAt.Z - target.Z);
        away = away.LengthSquared() > 0.0001f ? Vector2.Normalize(away) : Vector2.UnitX;

        var range = Ranges[attempt++];
        var point = new Vector3(target.X + away.X * range, standingAt.Y, target.Z + away.Y * range);
        // Snap to walkable floor (the point itself may be inside the furniture), within a small distance.
        var floor = NavmeshIpc.NearestReachable(point, 1.0f, 3f) ?? point;

        NavmeshIpc.MoveCloseTo(floor, 0.3f);
        startedAt = DateTime.UtcNow;
        return true;
    }

    /// <summary>
    /// True while still walking closer. vNavmesh needs a moment to start, so the first fraction of a second
    /// counts as moving; it also gives up after a while so a blocked path can't hang the action.
    /// </summary>
    public bool IsMoving()
    {
        var elapsed = DateTime.UtcNow - startedAt;
        if (elapsed < Grace)
            return true;
        if (elapsed > Timeout)
        {
            NavmeshIpc.Stop();
            return false;
        }

        return NavmeshIpc.IsMoving();
    }

    /// <summary>Start again from the furthest distance (e.g. for the next target).</summary>
    public void Reset()
        => attempt = 0;
}
