using System;
using Dalamud.Plugin.Ipc;

namespace HarvestProg.Internal;

/// <summary>
/// Calls into the YesAlready plugin through Dalamud IPC, to switch off its gardening feature ("Automatically
/// select soil and seed in the gardening window") while Start Harvest runs: it would fill in the planting window
/// with its own seed and soil, fighting the plugin's choice. Switched back on when the run is over.
///
/// YesAlready registers its IPC with ECommons' EzIPC, which names each call gate "YesAlready." + the method name
/// (YesAlready/IPC/YesAlreadyIPC.cs in https://github.com/PunishXIV/YesAlready). Its features ("bothers") are
/// addressed by their class name; the gardening one is "HousingGardening". An unknown name is silently ignored.
///
/// YesAlready isn't required: when it isn't loaded, nothing happens.
/// </summary>
internal static class YesAlreadyIpc
{
    private const string Prefix          = "YesAlready.";
    private const string GardeningBother = "HousingGardening";

    private static ICallGateSubscriber<string, bool>?         isBotherEnabled;
    private static ICallGateSubscriber<string, bool, object>? setBotherEnabled;

    // True while we have switched the gardening feature off and owe YesAlready switching it back on.
    private static bool gardeningSuspended;

    public static bool IsAvailable
        => Dependencies.IsLoaded("YesAlready");

    /// <summary>
    /// Switches YesAlready's seed / soil auto-select off, if it's on. Remembers that it did, so Restore only
    /// switches it back on when it was on to begin with. Safe to call again while already suspended.
    /// </summary>
    public static void SuspendGardening()
    {
        if (gardeningSuspended || !IsAvailable)
            return;

        try
        {
            isBotherEnabled  ??= Plugin.PluginInterface.GetIpcSubscriber<string, bool>(Prefix + "IsBotherEnabled");
            setBotherEnabled ??= Plugin.PluginInterface.GetIpcSubscriber<string, bool, object>(Prefix + "SetBotherEnabled");

            if (!isBotherEnabled.InvokeFunc(GardeningBother))
                return;

            setBotherEnabled.InvokeAction(GardeningBother, false);
            gardeningSuspended = true;
            Plugin.Log.Information("YesAlready: seed / soil auto-select switched off for the harvest.");
            Plugin.ChatGui.Print("[HarvestProg] Switched off YesAlready's seed / soil selection for the harvest; it's switched back on afterwards.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Couldn't switch off YesAlready's seed / soil auto-select.");
        }
    }

    /// <summary>Switches YesAlready's seed / soil auto-select back on, if SuspendGardening switched it off.</summary>
    public static void RestoreGardening()
    {
        if (!gardeningSuspended)
            return;
        gardeningSuspended = false;

        try
        {
            if (!IsAvailable)
                return;

            setBotherEnabled ??= Plugin.PluginInterface.GetIpcSubscriber<string, bool, object>(Prefix + "SetBotherEnabled");
            setBotherEnabled.InvokeAction(GardeningBother, true);
            Plugin.Log.Information("YesAlready: seed / soil auto-select switched back on.");
            Plugin.ChatGui.Print("[HarvestProg] Switched YesAlready's seed / soil selection back on.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Couldn't switch YesAlready's seed / soil auto-select back on.");
            Plugin.ChatGui.PrintError("[HarvestProg] Couldn't switch YesAlready's seed / soil selection back on; turn it on again in YesAlready's settings.");
        }
    }
}
