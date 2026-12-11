using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using HarvestProg.Data;
using HarvestProg.Enums;
using HarvestProg.Internal;

namespace HarvestProg.Windows;

// Main menu from the parity list:
//   [Start Harvest] [settings]          [Pause / Resume] Running: <step> [Abort Actions]  (right side: only while actions run or are paused)
//   Character list  (rotation toggle | log in | per-character config)
//     House list (personal, FC and shared estates; max 1 / 1 / 2)  [Scan crops]
//       Garden patch list (max 1 / 2 / 3 for small / medium / large houses)
//         Crop grid  -> click a plot to open the Garden Patch window
public class MainWindow : Window, IDisposable
{
    private static readonly Vector4 HealthyColor  = new(0.30f, 0.85f, 0.30f, 1f);
    private static readonly Vector4 WiltingColor  = new(0.95f, 0.85f, 0.20f, 1f);
    private static readonly Vector4 WitheredColor = new(0.90f, 0.25f, 0.25f, 1f);
    private static readonly Vector4 CurrentCharacterColor = new(0.40f, 0.80f, 1.00f, 1f); // logged-in character's name

    private readonly Plugin        plugin;
    private readonly Configuration config;

    // Removing items while looping over a list would break the loop,
    // so removals are remembered here and applied after drawing.
    private CharacterEntry? characterToRemove;

    public MainWindow(Plugin plugin)
        : base("Harvest Prog##HarvestProgMain")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 330),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        this.plugin = plugin;
        config      = plugin.Configuration;
    }

    public void Dispose() { }

    public static Vector4 HealthColor(PlotHealth health)
        => health switch
        {
            PlotHealth.Healthy  => HealthyColor,
            PlotHealth.Wilting  => WiltingColor,
            PlotHealth.Withered => WitheredColor,
            _                   => ImGui.GetStyle().Colors[(int)ImGuiCol.Border],
        };

    /// <summary>"3h 05m ago", "2d 4h ago" or "never".</summary>
    public static string FormatSince(DateTime? utc, DateTime nowUtc)
    {
        if (utc == null)
            return "never";

        var span = nowUtc - utc.Value;
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays}d {span.Hours}h ago";
        return $"{(int)span.TotalHours}h {span.Minutes:D2}m ago";
    }

    public override void Draw()
    {
        DrawToolbar();

        // Automated actions need these plugins; say so instead of failing silently.
        var missing = Dependencies.Missing();
        if (missing.Count > 0)
            ImGui.TextColored(WiltingColor, $"Install and enable {string.Join(" and ", missing)} to use automated actions.");

        ImGui.Separator();

        // ImRaii closes the child for us when the using block ends.
        using (var child = ImRaii.Child("CharacterList", Vector2.Zero, false))
        {
            if (child.Success)
            {
                if (config.Characters.Count == 0)
                    ImGui.TextDisabled("No characters yet. Walk onto one of your estates that has garden patches to add the current character.");

                for (var i = 0; i < config.Characters.Count; ++i)
                    DrawCharacter(config.Characters[i], i);
            }
        }

        if (characterToRemove != null)
        {
            config.Characters.Remove(characterToRemove);
            characterToRemove = null;
            config.Save();
        }
    }

    private void DrawToolbar()
    {
        // Characters aren't added by hand: HousingWatcher adds the current character the first time
        // they walk onto one of their estates that has garden patches.
        var actions = plugin.Actions;
        var busy    = actions.IsRunning || actions.IsPaused;
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button("Start Harvest"))
                plugin.StartHarvest();
        }

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog))
            plugin.ToggleConfigUi();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Plugin settings");

        if (busy)
            DrawActionControls();
    }

    // Right-aligned on the toolbar's line, while actions run or are paused:
    //   [Pause / Resume]  Running: <step>  [Abort Actions]
    // Pause only shows for actions that can carry on afterwards (ActionRunner.ResumeWith).
    private void DrawActionControls()
    {
        var actions = plugin.Actions;
        var style   = ImGui.GetStyle();
        var spacing = style.ItemSpacing.X;

        float ButtonWidth(string label)
            => ImGui.CalcTextSize(label).X + style.FramePadding.X * 2;

        var pauseLabel = actions.IsPaused ? "Resume" : "Pause";
        var showPause  = actions.IsPaused || actions.CanPause;
        var status     = actions.IsPaused ? $"Paused at: {actions.PausedStep}" : $"Running: {actions.CurrentStep}";
        const string abortLabel = "Abort Actions";

        // Long step names are cut short so the buttons stay on screen; the full name is in the tooltip.
        var fixedWidth = ButtonWidth(abortLabel) + spacing + (showPause ? ButtonWidth(pauseLabel) + spacing : 0);
        var maxStatus  = MathF.Max(80f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X * 0.6f - fixedWidth);
        var shown      = status;
        while (shown.Length > 4 && ImGui.CalcTextSize(shown).X > maxStatus)
            shown = shown[..^4] + "...";
        var total = fixedWidth + ImGui.CalcTextSize(shown).X + spacing;

        // Right-align on the same line as Start Harvest, or on a line of its own if it doesn't fit there.
        ImGui.SameLine();
        var right = ImGui.GetWindowContentRegionMax().X;
        var x     = right - total;
        if (x < ImGui.GetCursorPosX())
            ImGui.NewLine();
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), right - total));

        if (showPause)
        {
            if (ImGui.Button(pauseLabel))
            {
                if (actions.IsPaused)
                    actions.Resume();
                else
                    actions.Pause();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(actions.IsPaused
                    ? "Carry on where it was paused. Beds already done are skipped."
                    : "Stop here and remember where. Resume carries on from the bed it was at\n"
                    + "(that bed is looked at again from the start).");
            ImGui.SameLine();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(actions.IsPaused ? WiltingColor : HealthyColor, shown);
        if (shown != status && ImGui.IsItemHovered())
            ImGui.SetTooltip(status);

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Button, WitheredColor with { W = 0.6f }))
        {
            if (ImGui.Button(abortLabel))
                actions.Abort("stopped by the user.");
        }
    }

    private void DrawCharacter(CharacterEntry character, int index)
    {
        // PushId gives every character its own ID scope, so identical labels
        // ("##rotation", buttons, popups) don't collide between rows.
        using var id = ImRaii.PushId(index);

        // Buttons next to the character: rotation toggle | log in | configuration.
        var inRotation = character.InRotation;
        if (ImGui.Checkbox("##rotation", ref inRotation))
        {
            character.InRotation = inRotation;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Include this character in the harvest rotation");

        ImGui.SameLine();
        var cantLogIn = plugin.WhyActionsCantStart();
        using (ImRaii.Disabled(cantLogIn != null))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.SignInAlt))
                plugin.LogInto(character);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(cantLogIn == null ? "Log in to this character" : $"Log in to this character\n{cantLogIn}");

        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Wrench))
            ImGui.OpenPopup("CharacterConfig");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Configure this character");

        DrawCharacterConfigPopup(character);

        ImGui.SameLine();
        var label     = character.DisplayName();
        var isCurrent = Garden.CurrentCharacter(config) == character;

        // Panel behind the name, in the colour of the most urgent watering state of any of the character's crops,
        // at 50% opacity. Drawn before the tree node so it ends up underneath the name.
        // Size: the tree arrow + the name, one frame (button row) high.
        var urgent = MostUrgentHealth(character, DateTime.UtcNow);
        if (urgent != PlotHealth.Unknown)
        {
            var min = ImGui.GetCursorScreenPos();
            var max = min + new Vector2(
                ImGui.GetTreeNodeToLabelSpacing() + ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X,
                ImGui.GetFrameHeight());
            ImGui.GetWindowDrawList().AddRectFilled(min, max,
                ImGui.GetColorU32(HealthColor(urgent) with { W = 0.5f }), ImGui.GetStyle().FrameRounding);
        }

        // The character that's logged in right now: its name in the highlight colour.
        // The colour is popped again right after the name, so what's inside the node keeps the normal colour.
        var color = ImRaii.PushColor(ImGuiCol.Text, CurrentCharacterColor, isCurrent);
        using var node = ImRaii.TreeNode(label);
        color.Dispose();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip((isCurrent ? "Logged in right now\n" : string.Empty)
                           + (urgent == PlotHealth.Unknown ? "No watering data yet" : $"Most urgent crop: {urgent}"));

        // Shorthand inventory counts after the name: FM = Fish Meal, G3T = Grade 3 Thanalan Topsoil.
        if (isCurrent)
            UpdateInventoryCounts(character);
        // Right-aligned: pushed over to the right edge of the window (unless the name already reaches past it).
        var counts = $"FM {Count(character.FishmealCount)}  G3T {Count(character.G3TopsoilCount)}";
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(counts).X));
        ImGui.TextDisabled(counts);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("FM = Fish Meal, G3T = Grade 3 Thanalan Topsoil (main inventory)\n"
                           + (isCurrent ? "Live count"
                              : character.InventorySeen is { } seen ? $"Last seen {FormatSince(seen, DateTime.UtcNow)}, while logged in"
                              : "Not seen yet: log in to this character once"));

        if (!node.Success)
            return;

        if (character.Houses.Count == 0)
            ImGui.TextDisabled("No houses yet. Walk onto one of your estates that has garden patches.");

        for (var h = 0; h < character.Houses.Count; ++h)
            DrawHouse(character, character.Houses[h], h);
    }

    private DateTime     inventoryCheckedAt = DateTime.MinValue;

    private static string Count(int? count)
        => count?.ToString() ?? "?";

    /// <summary>
    /// Reads the logged-in character's Fish Meal / G3 Thanalan Topsoil counts (at most twice a second) and saves
    /// them on the character, so they can still be shown after logging over to someone else.
    /// The config file is only saved when a count actually changed.
    /// </summary>
    private void UpdateInventoryCounts(CharacterEntry character)
    {
        var now = DateTime.UtcNow;
        if (now - inventoryCheckedAt < TimeSpan.FromMilliseconds(500))
            return;
        inventoryCheckedAt = now;

        var fishmeal = Items.CountInInventory(Items.FishMealId);
        var topsoil  = Items.CountInInventory(Items.G3ThanalanTopsoilId);
        // Also save every few minutes, so "last seen" for this character stays roughly right after logging out.
        var changed  = character.FishmealCount != fishmeal || character.G3TopsoilCount != topsoil
                    || character.InventorySeen == null || now - character.InventorySeen > TimeSpan.FromMinutes(5);

        if (!changed)
            return;

        character.FishmealCount  = fishmeal;
        character.G3TopsoilCount = topsoil;
        character.InventorySeen  = now;
        config.Save();
    }

    /// <summary>
    /// The worst watering state of any crop of the character (Withered > Wilting > Healthy);
    /// Unknown if none of its crops has a seed and a watering time yet.
    /// </summary>
    private static PlotHealth MostUrgentHealth(CharacterEntry character, DateTime nowUtc)
    {
        var worst = PlotHealth.Unknown;
        foreach (var house in character.Houses)
            foreach (var patch in house.Patches)
                foreach (var plot in patch.Plots)
                {
                    var health = plot.Health(nowUtc);
                    if (health > worst)
                        worst = health;
                }

        return worst;
    }

    private void DrawCharacterConfigPopup(CharacterEntry character)
    {
        using var popup = ImRaii.Popup("CharacterConfig");
        if (!popup.Success)
            return;

        ImGui.TextUnformatted($"Settings for {character.DisplayName()}");
        ImGui.Separator();

        var inRotation = character.InRotation;
        if (ImGui.Checkbox("Include in harvest rotation", ref inRotation))
        {
            character.InRotation = inRotation;
            config.Save();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Houses (max 1 personal, 1 Free Company, 2 shared)");

        HouseEntry? houseToRemove = null;
        for (var h = 0; h < character.Houses.Count; ++h)
        {
            var house = character.Houses[h];
            using var houseId = ImRaii.PushId(h);
            ImGui.Separator();
            DrawHouseEditor(character, house);

            if (ImGui.Button("Remove house"))
                houseToRemove = house;

            ImGui.SameLine();
            using (ImRaii.Disabled(!house.PatchesDetected))
            {
                if (ImGui.Button("Detect garden patches again"))
                {
                    house.PatchesDetected = false;
                    config.Save();
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Looks for garden patches the next time you're in this yard.\nPatches already in the list are kept;\nright-click a patch in the list to remove it.");
        }

        if (houseToRemove != null)
        {
            character.Houses.Remove(houseToRemove);
            config.Save();
        }

        // Houses aren't added by hand: HousingWatcher adds them when you walk onto the estate.
        if (character.Houses.Count == 0)
            ImGui.TextDisabled("Houses are added when you walk onto one of your estates.");

        ImGui.Separator();
        // Ctrl is required so the character isn't removed by a stray click.
        using (ImRaii.Disabled(!ImGui.GetIO().KeyCtrl))
        {
            if (ImGui.Button("Remove character"))
            {
                characterToRemove = character;
                ImGui.CloseCurrentPopup();
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Hold Ctrl and click to remove this character.");
    }

    private void DrawHouseEditor(CharacterEntry character, HouseEntry house)
    {
        var width = 200 * ImGuiHelpers.GlobalScale;

        ImGui.SetNextItemWidth(width);
        var name = house.Name;
        if (ImGui.InputText("Name", ref name, 64))
            house.Name = name;
        // Save once the user leaves the field instead of on every keystroke.
        if (ImGui.IsItemDeactivatedAfterEdit())
            config.Save();

        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("Type", house.Type.Label()))
        {
            if (combo.Success)
            {
                foreach (var type in Enum.GetValues<HouseType>())
                {
                    // A type that is already full can't be picked (unless it's this house's own type).
                    var allowed = type == house.Type || character.CanAddHouse(type);
                    if (ImGui.Selectable(type.Label(), type == house.Type, allowed ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled))
                    {
                        house.Type = type;
                        config.Save();
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("District", house.District))
        {
            if (combo.Success)
            {
                foreach (var district in HousingDistricts.All)
                {
                    if (ImGui.Selectable(district.Name, district.Name == house.District))
                    {
                        house.District = district.Name;
                        config.Save();
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("House size", house.Size.Label()))
        {
            if (combo.Success)
            {
                foreach (var size in Enum.GetValues<PlotSize>())
                {
                    if (ImGui.Selectable(size.Label(), size == house.Size))
                    {
                        house.Size = size;
                        config.Save();
                    }
                }
            }
        }

        ImGui.SetNextItemWidth(95 * ImGuiHelpers.GlobalScale);
        var ward = house.Ward;
        if (ImGui.InputInt("Ward", ref ward))
        {
            house.Ward = Math.Clamp(ward, 1, 30);
            config.Save();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(95 * ImGuiHelpers.GlobalScale);
        var plot = house.Plot;
        if (ImGui.InputInt("Plot", ref plot))
        {
            house.Plot = Math.Clamp(plot, 1, 60);
            config.Save();
        }
    }

    private void DrawHouse(CharacterEntry character, HouseEntry house, int index)
    {
        using var id = ImRaii.PushId($"house{index}");

        // "Scan crops" sits in front of the house's tree node, like the character row's buttons.
        // It only appears while some garden patch isn't registered yet (patch number or a bed's crop unknown)
        // and you're logged in to this character, standing in the house's ward.
        if (house.NeedsCropScan() && ScanCropsAction.IsAtHouse(config, character, house))
        {
            var cantScan = plugin.WhyActionsCantStart();
            using (ImRaii.Disabled(cantScan != null))
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Search))
                    plugin.ScanCrops(character, house);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Scan crops: walk to each unregistered garden patch and check every bed."
                  + (cantScan != null ? $"\n{cantScan}" : string.Empty));

            ImGui.SameLine();
        }
        using var node = ImRaii.TreeNode(house.DisplayName());
        if (!node.Success)
            return;

        if (!house.PatchesDetected)
            ImGui.TextDisabled("Garden patches are detected the next time you walk into this yard.");

        GardenPatch? patchToRemove = null;
        for (var p = 0; p < house.Patches.Count; ++p)
        {
            var patch = house.Patches[p];
            using var patchId   = ImRaii.PushId(p);
            using var patchNode = ImRaii.TreeNode($"{patch.Name} - {patch.Size.Label()}");

            // Right-click the patch's tree node for more options.
            using (var context = ImRaii.ContextPopupItem("PatchContext"))
            {
                if (context.Success)
                {
                    if (ImGui.Selectable("Remove garden patch"))
                        patchToRemove = patch;
                }
            }

            if (patchNode.Success)
                DrawPatch(character, house, patch);
        }

        if (patchToRemove != null)
        {
            house.Patches.Remove(patchToRemove);
            config.Save();
        }

        // Garden patches are only ever added by the yard scan (GardenScanner), never by hand.
        if (house.PatchesDetected && house.Patches.Count == 0)
            ImGui.TextDisabled("No garden patches found in this yard.");
    }

    private void DrawPatch(CharacterEntry character, HouseEntry house, GardenPatch patch)
    {
        // Older saves may not have the right number of plots.
        patch.EnsurePlotCount();
        DrawCropGrid(character, house, patch);
        ImGui.Spacing();
    }

    private void DrawCropGrid(CharacterEntry character, HouseEntry house, GardenPatch patch)
    {
        // Hard-coded pixel sizes are multiplied by GlobalScale so they follow the user's UI scale.
        var cellSize = new Vector2(96, 72) * ImGuiHelpers.GlobalScale;
        var layout   = patch.Size.Layout();
        var now      = DateTime.UtcNow;

        for (var row = 0; row < layout.GetLength(0); ++row)
        {
            for (var col = 0; col < layout.GetLength(1); ++col)
            {
                if (col > 0)
                    ImGui.SameLine();

                var plotIndex = layout[row, col];
                if (plotIndex < 0)
                {
                    // Empty centre cell: take up the space so the grid stays aligned.
                    ImGui.Dummy(cellSize);
                    continue;
                }

                DrawPlotCell(character, house, patch, plotIndex, cellSize, now);
            }
        }
    }

    // One grid cell, drawn by hand with the window's draw list:
    //   [seed icon][soil icon]   #n  (lock)
    //   watered 3h 05m ago
    // with an outer ring coloured by health (green / yellow / red).
    private void DrawPlotCell(CharacterEntry character, HouseEntry house, GardenPatch patch, int plotIndex, Vector2 cellSize, DateTime now)
    {
        var plot  = patch.Plots[plotIndex];
        var scale = ImGuiHelpers.GlobalScale;
        using var id = ImRaii.PushId(plotIndex);

        // An invisible button takes the space and handles clicks; we draw on top of it ourselves.
        var min = ImGui.GetCursorScreenPos();
        var max = min + cellSize;
        if (ImGui.InvisibleButton("cell", cellSize))
            plugin.OpenGardenPatchWindow(character, house, patch, plotIndex);
        var hovered = ImGui.IsItemHovered();

        var drawList = ImGui.GetWindowDrawList();
        var rounding = 6 * scale;
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(hovered ? ImGuiCol.ButtonHovered : ImGuiCol.FrameBg), rounding);

        var health = plot.Health(now);
        drawList.AddRect(min, max, ImGui.GetColorU32(HealthColor(health)), rounding, ImDrawFlags.None, 3 * scale);

        // Seed and soil icons.
        var pad      = 6 * scale;
        var seedSize = new Vector2(32 * scale);
        var soilSize = new Vector2(22 * scale);
        DrawIconAt(drawList, plot.SeedItemId, min + new Vector2(pad), seedSize);
        DrawIconAt(drawList, plot.SoilItemId, min + new Vector2(pad + seedSize.X + 4 * scale, pad), soilSize);

        // Plot number, and a padlock if it's harvest locked.
        var textColor = ImGui.GetColorU32(ImGuiCol.Text);
        var number    = $"#{plotIndex + 1}";
        drawList.AddText(new Vector2(max.X - pad - ImGui.CalcTextSize(number).X, min.Y + pad), textColor, number);
        if (plot.Locked)
        {
            // FontAwesome icons are drawn with the icon font, as a special character.
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var lockText = FontAwesomeIcon.Lock.ToIconString();
                drawList.AddText(new Vector2(max.X - pad - ImGui.CalcTextSize(lockText).X, min.Y + pad + ImGui.GetTextLineHeight()),
                    textColor, lockText);
            }
        }

        // Time since last watered.
        var since = FormatSince(plot.LastWatered, now);
        drawList.AddText(new Vector2(min.X + pad, max.Y - pad - ImGui.GetTextLineHeight()), textColor, since);

        if (hovered)
        {
            ImGui.SetTooltip(
                $"Seed: {Items.Name(plot.SeedItemId)}\n"
              + $"Soil: {Items.Name(plot.SoilItemId)}\n"
              + $"Health: {health}\n"
              + $"Last watered: {since}\n"
              + (plot.LastStatus.Length > 0 ? $"Status: {plot.LastStatus}\n" : string.Empty)
              + $"Harvest locked: {(plot.Locked ? "yes" : "no")}\n"
              + "Click to open, right-click to toggle the lock.");
        }

        // Right-click a plot to toggle Harvest Locked.
        using var context = ImRaii.ContextPopupItem("PlotContext");
        if (!context.Success)
            return;

        var locked = plot.Locked;
        if (ImGui.Checkbox("Harvest Locked", ref locked))
        {
            plot.Locked = locked;
            config.Save();
        }
    }

    private static void DrawIconAt(ImDrawListPtr drawList, uint itemId, Vector2 pos, Vector2 size)
    {
        var icon = Items.Icon(itemId);
        if (icon != null)
            drawList.AddImage(icon.Handle, pos, pos + size);
        else
            drawList.AddRect(pos, pos + size, ImGui.GetColorU32(ImGuiCol.Border), 2);
    }
}
