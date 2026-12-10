using System;
using Dalamud.Plugin.Ipc;

namespace HarvestProg.Internal;

/// <summary>
/// Calls into the AutoRetainer plugin (optional, not a dependency) through Dalamud IPC.
///
/// Why: AutoRetainer opens the summoning bell by itself. While it's working, the retainer list keeps
/// the character busy, so the log-out menu can't open; closing the list doesn't help, because
/// AutoRetainer just opens it again.
///
/// Names from ECommons.IPC/Subscribers/AutoRetainer/AutoRetainerIPC.cs in
/// https://github.com/NightmareXIV/ECommons.IPC (prefix "AutoRetainer.").
/// Every call is wrapped: if AutoRetainer isn't installed or a name changes, we just carry on without it.
/// </summary>
internal static class AutoRetainerIpc
{
    private const string Prefix = "AutoRetainer.PluginState.";

    private static ICallGateSubscriber<bool>?   isBusy;
    private static ICallGateSubscriber<bool>?   multiMode;
    private static ICallGateSubscriber<object>? abortAllTasks;

    public static bool IsAvailable
        => Dependencies.IsLoaded("AutoRetainer");

    /// <summary>True while AutoRetainer is doing something (e.g. working through retainers at a bell).</summary>
    public static bool IsBusy()
        => Try(() => (isBusy ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "IsBusy")).InvokeFunc());

    /// <summary>True when AutoRetainer's Multi Mode is on: it then logs characters in and out by itself.</summary>
    public static bool IsMultiModeOn()
        => Try(() => (multiMode ??= Plugin.PluginInterface.GetIpcSubscriber<bool>(Prefix + "GetMultiModeStatus")).InvokeFunc());

    /// <summary>Stops AutoRetainer's current tasks. Doesn't change any of its settings.</summary>
    public static void AbortAllTasks()
        => Try(() =>
        {
            (abortAllTasks ??= Plugin.PluginInterface.GetIpcSubscriber<object>(Prefix + "AbortAllTasks")).InvokeAction();
            return true;
        });

    private static bool Try(Func<bool> call)
    {
        if (!IsAvailable)
            return false;

        try
        {
            return call();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "AutoRetainer IPC call failed.");
            return false;
        }
    }
}
