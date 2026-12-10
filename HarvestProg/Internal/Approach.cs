using System;
using System.Numerics;

namespace HarvestProg.Internal;

/// <summary>
/// "Path closer to the interactable": used by any action that walks somewhere and then interacts,
/// when the game answers "Unable to execute action from this location" (see InteractionErrors).
///
/// Each Start() walks with vNavmesh a bit closer than the last one (2 → 1.2 → 0.6 yalms from the target).
/// Use it inside an ActionRunner step:
///   if (InteractionErrors.TooFarSince(interactedAt))
///       if (!approach.Start(target.Position)) runner.Abort(...);   // no closer distance left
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

    /// <summary>Starts walking closer to target. False when it has already tried every distance.</summary>
    public bool Start(Vector3 target)
    {
        if (attempt >= Ranges.Length)
            return false;

        NavmeshIpc.MoveCloseTo(target, Ranges[attempt++]);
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
