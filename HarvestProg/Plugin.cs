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
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/harvestprog";

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("HarvestProg");
    private ConfigWindow ConfigWindow { get; init; }
    private MainWindow MainWindow { get; init; }
    private GardenPatchWindow GardenPatchWindow { get; init; }
    private DebugWindow DebugWindow { get; init; }

    private readonly HousingWatcher housingWatcher;
    private readonly GardenScanner  gardenScanner;
    private readonly CropWatcher    cropWatcher;

    /// <summary>Runs automated actions one at a time; "Abort Actions" stops it.</summary>
    internal ActionRunner Actions { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Actions       = new ActionRunner();

        ConfigWindow      = new ConfigWindow(this);
        MainWindow        = new MainWindow(this);
        GardenPatchWindow = new GardenPatchWindow(this);
        DebugWindow       = new DebugWindow();

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(GardenPatchWindow);
        WindowSystem.AddWindow(DebugWindow);

        // Adds houses automatically when you walk onto one of your estates.
        housingWatcher = new HousingWatcher(this);
        // Adds each house's garden patches when you're in its yard.
        gardenScanner = new GardenScanner(this);
        // Reads a crop's state when you interact with it.
        cropWatcher = new CropWatcher(this);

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
        // Unregister all actions to not leak anything during disposal of plugin
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        MainWindow.Dispose();
        GardenPatchWindow.Dispose();
        DebugWindow.Dispose();
        housingWatcher.Dispose();
        gardenScanner.Dispose();
        cropWatcher.Dispose();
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
    public void StartHarvest()
    {
        var characters = Configuration.Characters.Where(c => c.InRotation).ToList();
        var plots      = characters.SelectMany(c => c.Houses).SelectMany(h => h.Patches).SelectMany(p => p.Plots).ToList();

        ChatGui.Print($"[HarvestProg] Start Harvest isn't implemented yet. It would visit {characters.Count} character(s) "
          + $"and {plots.Count(p => !p.Locked)} plot(s) that aren't harvest locked.");
    }

    // TODO: Switching characters needs an actions/IPC approach; not part of the main menu yet.
    public void LogInto(CharacterEntry character)
        => ChatGui.Print($"[HarvestProg] Logging in to {character.DisplayName()} isn't implemented yet.");

    // TODO: "Actions Performed": walk to each crop in the house (vNavmesh) and interact with it,
    // so CropWatcher reads its state. For now this only reports what it would do.
    public void ScanCrops(CharacterEntry character, HouseEntry house)
        => ChatGui.Print($"[HarvestProg] Scan crops isn't implemented yet. It would check "
          + $"{house.Patches.Sum(p => p.Plots.Count)} crop(s) at {house.DisplayName()}.");
}
