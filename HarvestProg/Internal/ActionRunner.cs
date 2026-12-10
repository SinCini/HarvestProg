using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;

namespace HarvestProg.Internal;

/// <summary>
/// Runs the plugin's automated actions one after another ("Actions Performed" in the parity list).
///
/// Most things the plugin does take more than one frame (walking somewhere, waiting for a menu to open),
/// so each step is a function that is called once per frame until it returns true ("I'm done").
/// The next step only starts when the previous one has finished. Abort() throws away every remaining step.
/// </summary>
internal sealed class ActionRunner : IDisposable
{
    private readonly Queue<(string Name, Func<bool> Step)> steps = new();

    public ActionRunner()
    {
        // Framework.Update runs once per game frame, on the game's main thread,
        // which is where game state may safely be read and changed.
        Plugin.Framework.Update += OnUpdate;
    }

    public void Dispose()
        => Plugin.Framework.Update -= OnUpdate;

    /// <summary>True while there are steps left to run. The main window shows "Abort Actions" while this is true.</summary>
    public bool IsRunning
        => steps.Count > 0;

    /// <summary>Name of the step running right now, for the UI.</summary>
    public string? CurrentStep
        => steps.TryPeek(out var step) ? step.Name : null;

    /// <summary>Adds a step to the end of the queue. step is called every frame until it returns true.</summary>
    public void Enqueue(string name, Func<bool> step)
        => steps.Enqueue((name, step));

    /// <summary>Raised after Abort(), so work handed to other plugins (e.g. Lifestream) can be stopped too.</summary>
    public event Action? Aborted;

    /// <summary>
    /// Stops everything that's queued. reason is printed to chat as an error;
    /// howToFix, if given, is printed on its own line after it so the user can't miss it.
    /// </summary>
    public void Abort(string reason, string? howToFix = null)
    {
        if (!IsRunning)
            return;

        steps.Clear();
        Plugin.ChatGui.PrintError($"[HarvestProg] Actions aborted: {reason}");
        if (howToFix != null)
            Plugin.ChatGui.PrintError($"[HarvestProg] HOW TO FIX: {howToFix}");
        Aborted?.Invoke();
    }

    private void OnUpdate(IFramework framework)
    {
        if (!steps.TryPeek(out var current))
            return;

        bool finished;
        try
        {
            finished = current.Step();
        }
        catch (Exception ex)
        {
            // A broken step must not keep running (and failing) every frame.
            Plugin.Log.Error(ex, $"Action \"{current.Name}\" failed.");
            Abort($"\"{current.Name}\" failed ({ex.Message}).");
            return;
        }

        // The step may have called Abort() itself, which already emptied the queue.
        if (finished && steps.Count > 0)
            steps.Dequeue();
    }
}
