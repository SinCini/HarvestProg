using System.Linq;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using HarvestProg.Data;
using HarvestProg.Internal;
using HarvestProg.Windows;

namespace HarvestProg;

public sealed class Plugin : IDalamudPlugin
{
    // [PluginService] asks Dalamud to fill these in when the plugin loads.
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IGameInventory GameInventory { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/harvestprog";

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("HarvestProg");
    private ConfigWindow ConfigWindow { get; init; }
    private MainWindow MainWindow { get; init; }
    private GardenPatchWindow GardenPatchWindow { get; init; }
    private DebugWindow DebugWindow { get; init; }
    private HarvestSummaryWindow HarvestSummaryWindow { get; init; }

    private readonly HousingWatcher housingWatcher;
    private readonly GardenScanner  gardenScanner;
    private readonly CropWatcher    cropWatcher;
    private readonly InteractionErrors interactionErrors;

    /// <summary>Runs automated actions one at a time; "Abort Actions" stops it.</summary>
    internal ActionRunner Actions { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.ApplyDefaults())
            Configuration.Save();
        Actions       = new ActionRunner();
        Actions.Aborted += OnActionsAborted;
        Actions.Paused  += StopHelperPlugins;

        ConfigWindow      = new ConfigWindow(this);
        MainWindow        = new MainWindow(this);
        GardenPatchWindow = new GardenPatchWindow(this);
        DebugWindow       = new DebugWindow();
        HarvestSummaryWindow = new HarvestSummaryWindow();

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(GardenPatchWindow);
        WindowSystem.AddWindow(DebugWindow);
        WindowSystem.AddWindow(HarvestSummaryWindow);

        // Adds houses automatically when you walk onto one of your estates.
        housingWatcher = new HousingWatcher(this);
        // Adds each house's garden patches when you're in its yard.
        gardenScanner = new GardenScanner(this);
        // Reads a crop's state when you interact with it.
        cropWatcher = new CropWatcher(this);
        // Notices "Unable to execute action from this location", so walking actions can move closer.
        interactionErrors = new InteractionErrors();

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the Harvest Prog main window. \"/harvestprog debug\" opens the debug window."
        });

        // Tell the UI system that we want our windows to be drawn through the window system
        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;

        // Buttons in the plugin installer that open the config / main windows
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        Log.Information($"{PluginInterface.Manifest.Name} loaded.");
    }

    public void Dispose()
    {
        // Unloaded mid-harvest: give YesAlready its seed / soil selection back.
        YesAlreadyIpc.RestoreGardening();

        // Unregister all actions to not leak anything during disposal of plugin
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        MainWindow.Dispose();
        GardenPatchWindow.Dispose();
        DebugWindow.Dispose();
        HarvestSummaryWindow.Dispose();
        housingWatcher.Dispose();
        gardenScanner.Dispose();
        cropWatcher.Dispose();
        interactionErrors.Dispose();
        Actions.Aborted -= OnActionsAborted;
        Actions.Paused  -= StopHelperPlugins;
        Actions.Dispose();

        CommandManager.RemoveHandler(CommandName);
    }

    private void OnCommand(string command, string args)
    {
        // "/harvestprog debug" opens the debug window; anything else toggles the main window.
        if (args.Trim().Equals("debug", System.StringComparison.OrdinalIgnoreCase))
            DebugWindow.Toggle();
        else
            MainWindow.Toggle();
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();
    public void ToggleMainUi() => MainWindow.Toggle();

    public void OpenGardenPatchWindow(CharacterEntry character, HouseEntry house, GardenPatch patch, int plotIndex)
        => GardenPatchWindow.Open(character, house, patch, plotIndex);

    // TODO: "Actions Performed" in the parity list. For now this only reports what it would do.
    /// <summary>The Start Harvest run in progress (or the last one), for the summary window and aborts.</summary>
    private HarvestSummary? harvestSummary;

    /// <summary>Visits every character in the rotation and tends their registered garden patches.</summary>
    public void StartHarvest()
    {
        if (WhyActionsCantStart() is { } reason)
        {
            ChatGui.PrintError($"[HarvestProg] {reason}");
            return;
        }

        if (!Configuration.Characters.Any(c => c.InRotation))
        {
            ChatGui.PrintError("[HarvestProg] No character is in the rotation (tick the box next to a character).");
            return;
        }

        harvestSummary = new HarvestSummary();
        HarvestSummaryWindow.Summary = harvestSummary;

        // YesAlready's seed / soil auto-select would fight the planting; off until the run is over
        // (finished or aborted; it stays off while paused).
        YesAlreadyIpc.SuspendGardening();
        HarvestAction.Enqueue(this, harvestSummary);
        Actions.ResumeWith = ResumeHarvest;
    }

    /// <summary>
    /// Carries on a paused Start Harvest: the same run again, with the same summary. Beds already done count as
    /// "done recently" and are skipped, so it picks up at the bed it was paused on.
    /// </summary>
    private void ResumeHarvest()
    {
        if (harvestSummary is not { Finished: null } summary)
            return;

        HarvestAction.Enqueue(this, summary, resuming: true);
        Actions.ResumeWith = ResumeHarvest;
    }

    /// <summary>Opens the Harvest Summary window on the given run.</summary>
    internal void ShowHarvestSummary(HarvestSummary summary)
    {
        HarvestSummaryWindow.Summary = summary;
        HarvestSummaryWindow.IsOpen  = true;
    }

    /// <summary>Why actions can't start right now, or null if they can.</summary>
    public string? WhyActionsCantStart()
    {
        if (Actions.IsRunning)
            return "Other actions are still running.";
        if (Actions.IsPaused)
            return "Actions are paused; click Resume or Abort Actions first.";

        var missing = Dependencies.Missing();
        return missing.Count > 0 ? $"Requires {string.Join(" and ", missing)} to be installed and enabled." : null;
    }

    public void LogInto(CharacterEntry character)
    {
        if (WhyActionsCantStart() is { } reason)
        {
            ChatGui.PrintError($"[HarvestProg] {reason}");
            return;
        }

        if (PlayerState.IsLoaded && PlayerState.ContentId == character.ContentId)
        {
            ChatGui.Print($"[HarvestProg] Already logged in to {character.DisplayName()}.");
            return;
        }

        LogInAction.Enqueue(Actions, character);
        Actions.ResumeWith = () => LogInto(character);
    }

    // "Abort Actions" also stops Lifestream (logging in) and vNavmesh (walking) if they're working for us.
    private void OnActionsAborted()
    {
        StopHelperPlugins();
        YesAlreadyIpc.RestoreGardening();

        // A Start Harvest run that was stopped still gets its recap, marked as stopped early.
        if (harvestSummary is { Finished: null } summary)
        {
            summary.Finish("aborted (see the red chat lines for why).");
            ChatGui.Print($"[HarvestProg] {summary.ChatLine()}");
            ShowHarvestSummary(summary);
        }
    }

    // Pause and Abort stop Lifestream (travelling, logging in) and vNavmesh (walking) if they're working for us.
    private void StopHelperPlugins()
    {
        try
        {
            if (LifestreamIpc.IsAvailable && LifestreamIpc.IsBusy())
                LifestreamIpc.Abort();
            if (NavmeshIpc.IsAvailable && NavmeshIpc.IsMoving())
                NavmeshIpc.Stop();
        }
        catch (System.Exception ex)
        {
            Log.Warning(ex, "Couldn't stop Lifestream / vNavmesh.");
        }
    }

    /// <summary>Walks to every garden patch of the house that isn't registered yet and checks each bed.</summary>
    public void ScanCrops(CharacterEntry character, HouseEntry house)
    {
        if (WhyActionsCantStart() is { } reason)
        {
            ChatGui.PrintError($"[HarvestProg] {reason}");
            return;
        }

        ScanCropsAction.Enqueue(Actions, Configuration, character, house);
        Actions.ResumeWith = () => ScanCrops(character, house); // registered patches are skipped
    }
}
