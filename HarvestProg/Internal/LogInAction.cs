using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarvestProg.Data;

namespace HarvestProg.Internal;

/// <summary>
/// "Log in to character" from the parity list, as ActionRunner steps:
///   1. Close any open menus (including the summoning bell's retainer windows), so the log-out menu can come up.
///      AutoRetainer's current task is stopped first, and Multi Mode being on aborts straight away.
///      If the character is still busy after a while, everything is aborted with a "HOW TO FIX" line in chat.
///   2. Ask Lifestream to log out and log in to the selected character.
///   3. Wait until that character is logged in.
/// </summary>
internal static unsafe class LogInAction
{
    private static readonly TimeSpan CloseMenusTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StartTimeout      = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LogInTimeout      = TimeSpan.FromMinutes(3);

    // Menus the plugin is allowed to close. These are the game's addon (UI window) names;
    // the debug window, or /xldata ai in game, shows which ones are open.
    private static readonly string[] MenusToClose =
    {
        "SelectString",     // "What will you do?" lists, e.g. a crop's Tend / Harvest menu
        "SelectIconString", // the same, with icons
        "SelectYesno",      // yes / no confirmations
        "ContextMenu",      // right-click menus
        "HousingGardening", // the seed / soil picker when planting
        "HousingHarvest",   // the "obtained <crop>" window after harvesting
    };

    // Extra windows closed only while at a summoning bell (ConditionFlag.OccupiedSummoningBell).
    // Inner windows are listed first; RetainerList last, since closing it is what ends the bell.
    private static readonly string[] SummoningBellMenus =
    {
        "RetainerSellList",       // a retainer's market listings
        "RetainerSell",           // price-setting window
        "InventoryRetainer",      // a retainer's inventory
        "InventoryRetainerLarge",
        "RetainerTaskAsk",        // venture confirmation
        "RetainerTaskList",       // venture list
        "RetainerTaskResult",     // venture result
        "Bank",                   // retainer gil
        "Talk",                   // a retainer's speech bubble when dismissed (only closed here, never in quests)
        "RetainerList",           // the bell's retainer list
    };

    // ⚠ SUMMONING BELL / AUTORETAINER - shown in chat when the log-in gets stuck at a bell.
    private const string SummoningBellFix =
        "Press Esc until the retainer list is closed, step away from the summoning bell, then click log in again. "
      + "If AutoRetainer is enabled, turn off its Multi Mode / auto-open of the bell first (/autoretainer), "
      + "otherwise it re-opens the bell straight away.";

    private const string AutoRetainerMultiModeFix =
        "Turn off AutoRetainer's Multi Mode (/autoretainer), then click log in again. "
      + "Multi Mode logs characters in and out by itself and would fight with HarvestProg.";

    // While any of these is set the game won't open the log-out menu.
    private static readonly ConditionFlag[] BusyConditions =
    {
        ConditionFlag.Occupied,
        ConditionFlag.OccupiedInEvent,
        ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.OccupiedSummoningBell,
        ConditionFlag.Occupied30,
        ConditionFlag.Occupied33,
        ConditionFlag.Occupied38,
        ConditionFlag.Occupied39,
        ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51,
        ConditionFlag.Casting,
    };

    public static void Enqueue(ActionRunner runner, CharacterEntry character)
    {
        var name = character.DisplayName();

        // Each step keeps its own start time in a local variable the lambda captures,
        // so it can tell how long it has been waiting.
        DateTime? closeStarted = null;
        runner.Enqueue("Closing open menus", () =>
        {
            // First frame only: AutoRetainer would re-open the summoning bell as fast as we close it.
            if (closeStarted == null)
            {
                closeStarted = DateTime.UtcNow;

                if (AutoRetainerIpc.IsMultiModeOn())
                {
                    runner.Abort("AutoRetainer's Multi Mode is on.", AutoRetainerMultiModeFix);
                    return false;
                }

                if (AutoRetainerIpc.IsBusy())
                {
                    // Only stops what it's doing right now; none of its settings are changed.
                    AutoRetainerIpc.AbortAllTasks();
                    Plugin.ChatGui.Print("[HarvestProg] Stopped AutoRetainer's current task so the character can log out.");
                }
            }

            var anyOpen = CloseOpenMenus();
            if (!anyOpen && !IsBusy())
                return true;

            if (DateTime.UtcNow - closeStarted > CloseMenusTimeout)
            {
                if (Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
                    runner.Abort("the character is stuck at a summoning bell, so the log-out menu can't be opened.", SummoningBellFix);
                else
                    runner.Abort("the character is stuck in a menu, so the log-out menu can't be opened.",
                        "Close any open menus or conversations (Esc), then click log in again.");
            }
            return false;
        });

        DateTime? startStarted = null;
        runner.Enqueue($"Asking Lifestream to log in to {name}", () =>
        {
            startStarted ??= DateTime.UtcNow;

            var result = LifestreamIpc.ChangeCharacter(character.Name, character.World);
            switch (result)
            {
                case LifestreamError.Success:
                    return true;
                case LifestreamError.PluginIsBusy when DateTime.UtcNow - startStarted < StartTimeout:
                    return false; // Lifestream is finishing something else; try again next frame.
                default:
                    runner.Abort($"Lifestream couldn't log in to {name} ({result}).");
                    return false;
            }
        });

        DateTime? loginStarted = null;
        runner.Enqueue($"Waiting for {name} to log in", () =>
        {
            loginStarted ??= DateTime.UtcNow;

            var player = Plugin.PlayerState;
            if (player.IsLoaded && player.ContentId == character.ContentId && !LifestreamIpc.IsBusy())
            {
                Plugin.ChatGui.Print($"[HarvestProg] Logged in to {name}.");
                return true;
            }

            if (DateTime.UtcNow - loginStarted > LogInTimeout)
                runner.Abort($"{name} still wasn't logged in after {LogInTimeout.TotalMinutes} minutes.");
            return false;
        });
    }

    /// <summary>True while the game won't let the character do anything else (menu, event, cast, zoning...).</summary>
    internal static bool IsBusy()
        => BusyConditions.Any(flag => Plugin.Condition[flag]);

    /// <summary>Closes every visible menu from MenusToClose. Returns true if any was open.</summary>
    internal static bool CloseOpenMenus()
    {
        var menus = Plugin.Condition[ConditionFlag.OccupiedSummoningBell]
            ? MenusToClose.Concat(SummoningBellMenus)
            : MenusToClose;

        var anyOpen = false;
        foreach (var addonName in menus)
        {
            // The generic GetAddonByName<T> gives the game's own struct pointer (null if it doesn't exist).
            var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(addonName);
            if (addon == null || !addon->IsVisible)
                continue;

            anyOpen = true;
            // Close(true) closes it the same way pressing Escape would, so the game cleans up properly.
            addon->Close(true);
        }

        return anyOpen;
    }
}
