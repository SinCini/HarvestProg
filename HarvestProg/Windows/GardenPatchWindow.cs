using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using HarvestProg.Data;
using HarvestProg.Internal;

namespace HarvestProg.Windows;

// Opens when a plot on a crop grid is clicked.
// Shows Harvest Locked, the crop's state, the current soil and seed (view only),
// and the next soil and seed. Right-click a "Next" icon to pick one from your inventory.
public class GardenPatchWindow : Window, IDisposable
{
    private readonly Plugin        plugin;
    private readonly Configuration config;

    private CharacterEntry? character;
    private HouseEntry?     house;
    private GardenPatch?    patch;
    private int             plotIndex;

    // "###" keeps the ImGui ID constant while the visible title changes per plot.
    public GardenPatchWindow(Plugin plugin)
        : base("Garden Patch###HarvestProgGardenPatch", ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        config      = plugin.Configuration;
    }

    public void Dispose() { }

    public void Open(CharacterEntry character, HouseEntry house, GardenPatch patch, int plotIndex)
    {
        this.character = character;
        this.house     = house;
        this.patch     = patch;
        this.plotIndex = plotIndex;

        WindowName = $"{patch.Name} - Plot {plotIndex + 1}###HarvestProgGardenPatch";
        IsOpen     = true;
    }

    public override void Draw()
    {
        // The plot may have been removed from the main window while this was open.
        if (character == null || house == null || patch == null
         || !config.Characters.Contains(character)
         || !character.Houses.Contains(house)
         || !house.Patches.Contains(patch)
         || plotIndex >= patch.Plots.Count)
        {
            IsOpen = false;
            return;
        }

        var plot = patch.Plots[plotIndex];
        var now  = DateTime.UtcNow;

        ImGui.TextDisabled(character.DisplayName());
        ImGui.TextDisabled(house.DisplayName());
        ImGui.Separator();

        var locked = plot.Locked;
        if (ImGui.Checkbox("Harvest Locked", ref locked))
        {
            plot.Locked = locked;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A locked plot is never changed automatically, only by hand.");

        ImGui.Separator();

        // Crop state is read from the plant itself, so it is only displayed, never edited here.
        var health = plot.Health(now);
        ImGui.TextUnformatted($"Crop state: {plot.Stage}");
        ImGui.TextUnformatted("Health:");
        ImGui.SameLine();
        ImGui.TextColored(MainWindow.HealthColor(health), health.ToString());
        ImGui.TextUnformatted($"Last watered: {MainWindow.FormatSince(plot.LastWatered, now)}");
        ImGui.TextUnformatted($"Last fertilized: {MainWindow.FormatSince(plot.LastFertilized, now)}");
        ImGui.TextUnformatted($"Last checked: {MainWindow.FormatSince(plot.LastChecked, now)}");
        if (plot.LastStatus.Length > 0)
            ImGui.TextDisabled($"\"{plot.LastStatus}\"");

        ImGui.Separator();

        var iconSize = new Vector2(48 * ImGuiHelpers.GlobalScale);

        // What's in the bed right now: read from the game, so view only.
        DrawCurrentSlot("Current Soil", plot.SoilItemId, iconSize);
        ImGui.SameLine();
        DrawCurrentSlot("Current Seed", plot.SeedItemId, iconSize);

        // What to plant next: picked by hand, becomes "Current" once it's planted.
        DrawNextSlot("Next Soil", "soil", plot.NextSoilItemId, iconSize, Items.IsSoil,
            id => { plot.NextSoilItemId = id; config.Save(); });
        ImGui.SameLine();
        DrawNextSlot("Next Seed", "seeds", plot.NextSeedItemId, iconSize, Items.IsSeed,
            id => { plot.NextSeedItemId = id; config.Save(); });
    }

    // A labelled icon with its name on hover, and nothing else.
    private static void DrawCurrentSlot(string label, uint itemId, Vector2 iconSize)
    {
        using var group = ImRaii.Group();
        ImGui.TextUnformatted(label);
        Items.DrawIcon(itemId, iconSize);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Items.Name(itemId));
    }

    // A labelled icon. Right-clicking it opens the Item Picker above it, unless there's nothing to pick.
    private static void DrawNextSlot(string label, string kind, uint itemId, Vector2 iconSize,
        Func<uint, bool> filter, Action<uint> onPicked)
    {
        using var group = ImRaii.Group();
        // The popup is opened and drawn inside this ID scope, so both use the same popup id.
        using var id    = ImRaii.PushId(label);

        ImGui.TextUnformatted(label);
        Items.DrawIcon(itemId, iconSize);
        var iconTopLeft = ImGui.GetItemRectMin();

        if (ImGui.IsItemHovered())
        {
            // Only look at the inventory while hovering, not every frame.
            var available = Items.FindInInventory(filter).Count > 0;
            ImGui.SetTooltip(available
                ? $"{Items.Name(itemId)}\nUsed for the next planting. Right-click to change."
                : $"{Items.Name(itemId)}\nUsed for the next planting. No {kind} in your inventory.");

            if (available && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                ItemPicker.Open("ItemPicker");
        }

        ItemPicker.Draw("ItemPicker", filter, iconTopLeft, onPicked);
    }
}
