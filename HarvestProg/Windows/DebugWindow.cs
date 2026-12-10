using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.Game;
using HarvestProg.Data;
using Lumina.Excel.Sheets;

namespace HarvestProg.Windows;

// A research tool, opened with "/harvestprog debug".
// Shows what the game exposes around a garden, so the real detection code can be written
// against actual values: plots, yard furniture, garden patches and their crops, the current
// target, the menus that open when you interact with something, and chat messages.
// Only active in housing areas. "Copy all" puts everything on the clipboard.
public unsafe class DebugWindow : Window, IDisposable
{
    private const int MaxLogLines = 40;

    // Yard furniture ids (HousingFurniture.Id). The HousingYardObject sheet row is 0x20000 + id.
    private const uint YardObjectRowOffset = 0x20000;
    private static readonly uint[] GardenPatchYardIds = { 54, 55, 56 }; // Round, Oblong, Deluxe Garden Patch

    // The EventObj base id of a single crop slot (the sprout icon). All of a patch's slots
    // sit at the patch's own position.
    private const uint CropBaseId = 2003757;

    // Chat types worth logging; combat and emotes are skipped unless "All chat types" is ticked.
    private static readonly HashSet<XivChatType> InterestingChat = new()
    {
        XivChatType.SystemMessage, XivChatType.GatheringSystemMessage, XivChatType.ErrorMessage,
        XivChatType.Notice, XivChatType.Urgent, XivChatType.Echo, XivChatType.Debug,
    };

    private readonly List<string> interactionLog = new();
    private readonly List<string> chatLog        = new();

    private float range   = 60f;
    private bool  showAllKinds;
    private bool  capture = true;
    private bool  allChat;

    // Everything drawn this frame, for the "Copy all" button.
    private readonly StringBuilder report     = new();
    private          string        lastReport = string.Empty;
    private          bool          drawing    = true;

    public DebugWindow()
        : base("HarvestProg Debug###HarvestProgDebug")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(500, 300),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        // PostSetup fires once each time any game window (an "addon") opens.
        // Not naming an addon means we hear about all of them, which is what we want while exploring.
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, OnAddonSetup);
        Plugin.ChatGui.ChatMessage += OnChatMessage;
    }

    public void Dispose()
    {
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, OnAddonSetup);
        Plugin.ChatGui.ChatMessage -= OnChatMessage;
    }

    // ---------- Helpers ----------

    private static bool InHousingArea()
        => HousingDistricts.TryGet(Plugin.ClientState.TerritoryType, out _);

    private static string Vec(Vector3 v)
        => $"({v.X:F2}, {v.Y:F2}, {v.Z:F2})";

    private static string Deg(float radians)
        => $"{radians * 180f / MathF.PI:F1} deg";

    private static float FlatDistance(Vector3 a, Vector3 b)
        => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private static void AddCapped(List<string> log, string line)
    {
        log.Add(line);
        if (log.Count > MaxLogLines)
            log.RemoveAt(0);
    }

    private static OutdoorTerritory* Outdoor()
    {
        var housing = HousingManager.Instance();
        return housing == null ? null : housing->OutdoorTerritory;
    }

    /// <summary>
    /// Which plot a position belongs to: the plot whose map marker is closest.
    /// Returns the 0-based plot index, or -1 outside a ward.
    /// </summary>
    private static int PlotAt(OutdoorTerritory* outdoor, Vector3 position)
    {
        if (outdoor == null)
            return -1;

        var markers = outdoor->HousingMapMarkerInfos;
        var best    = -1;
        var bestD   = float.MaxValue;
        for (var i = 0; i < markers.Length; ++i)
        {
            var d = FlatDistance(position, new Vector3(markers[i].X, markers[i].Y, markers[i].Z));
            if (d < bestD)
            {
                bestD = d;
                best  = i;
            }
        }

        return best;
    }

    private static string YardObjectName(uint id)
        => Plugin.DataManager.GetExcelSheet<HousingYardObject>().TryGetRow(YardObjectRowOffset + id, out var yard)
            ? yard.Item.Value.Name.ToString()
            : "?";

    private static bool IsGardenPatch(uint yardId)
        => GardenPatchYardIds.Contains(yardId);

    private static bool IsCrop(IGameObject obj)
        => obj.BaseId == CropBaseId;

    // ---------- Event capture ----------

    private void OnAddonSetup(AddonEvent type, AddonArgs args)
    {
        if (!capture || !InHousingArea())
            return;

        var line = new StringBuilder();
        line.Append($"[{DateTime.Now:HH:mm:ss}] addon {args.AddonName}");

        var target = Plugin.TargetManager.Target;
        if (target != null)
            line.Append($" | target {DescribeObject(target)}");

        // AtkValues are the values the game passed to the window, e.g. the text and options of a menu.
        var i = 0;
        foreach (var value in args.Addon.AtkValues)
        {
            if (i >= 40)
                break;

            string? text;
            try
            {
                text = value.GetValue()?.ToString();
            }
            catch (Exception)
            {
                text = "<unreadable>";
            }

            if (!string.IsNullOrEmpty(text))
                line.Append($"\n      [{i}] {value.ValueType}: {text}");
            ++i;
        }

        AddCapped(interactionLog, line.ToString());
    }

    private void OnChatMessage(IChatMessage message)
    {
        if (!capture || !InHousingArea())
            return;
        if (!allChat && !InterestingChat.Contains(message.LogKind))
            return;

        AddCapped(chatLog, $"[{DateTime.Now:HH:mm:ss}] {message.LogKind} ({(int)message.LogKind}): {message.Message.TextValue}");
    }

    // "name kind base id at (x, y, z)", plus which patch and slot it is if it's a crop.
    private string DescribeObject(IGameObject obj)
    {
        var text = $"\"{obj.Name}\" kind {obj.ObjectKind} base {obj.BaseId} entity {obj.EntityId} object #{obj.ObjectIndex} at {Vec(obj.Position)}";
        if (!IsCrop(obj))
            return text;

        var outdoor = Outdoor();
        var crops   = CropsAt(obj.Position);
        var slot    = crops.FindIndex(c => c.ObjectIndex == obj.ObjectIndex);
        return $"{text} | bed {slot + 1} of {crops.Count} (by entity id) on plot {PlotAt(outdoor, obj.Position) + 1}";
    }

    // All crop slots sharing a patch's position, in bed order: highest entity id is bed 1.
    private static List<IGameObject> CropsAt(Vector3 patchPosition)
        => Plugin.ObjectTable
            .Where(o => IsCrop(o) && Vector3.Distance(o.Position, patchPosition) < 0.5f)
            .OrderByDescending(o => o.EntityId)
            .ToList();

    // ---------- Drawing ----------

    public override void Draw()
    {
        report.Clear();

        if (ImGui.Button("Copy all"))
            ImGui.SetClipboardText(lastReport);
        ImGui.SameLine();
        ImGui.Checkbox("Capture menus and chat", ref capture);
        ImGui.SameLine();
        ImGui.Checkbox("All chat types", ref allChat);
        ImGui.SameLine();
        if (ImGui.Button("Clear logs"))
        {
            interactionLog.Clear();
            chatLog.Clear();
        }

        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Range (yalms)", ref range, 5f, 150f, "%.0f");
        ImGui.SameLine();
        ImGui.Checkbox("Show all object kinds", ref showAllKinds);

        ImGui.Separator();

        using (var child = ImRaii.Child("DebugBody", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar))
        {
            if (child.Success)
            {
                var housing = HousingManager.Instance();
                Section("Location", () => DrawLocation(housing));
                Section("Plots in range", DrawPlots);
                Section("Garden patches", DrawGardenPatches);
                Section("Yard furniture", DrawFurniture);
                Section("Nearby objects", DrawObjects);
                Section("Target", DrawTarget);
                Section($"Menus opened ({interactionLog.Count})", () => interactionLog.ForEach(Line));
                Section($"Chat ({chatLog.Count})", () => chatLog.ForEach(Line));
            }
        }

        lastReport = report.ToString();
    }

    // A collapsible section. Its lines always go into the report, even when collapsed.
    private void Section(string title, System.Action body)
    {
        report.AppendLine($"== {title}");
        drawing = ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen);
        body();
        drawing = true;
        report.AppendLine();
    }

    private void Line(string text)
    {
        report.AppendLine(text);
        if (drawing)
            ImGui.TextUnformatted(text);
    }

    private void DrawLocation(HousingManager* housing)
    {
        var territory = Plugin.ClientState.TerritoryType;
        var district  = HousingDistricts.TryGet(territory, out var d) ? d.Name : "not a housing area";
        Line($"Territory {territory} ({district})");

        var player = Plugin.ObjectTable.LocalPlayer;
        if (player != null)
            Line($"Player at {Vec(player.Position)} facing {Deg(player.Rotation)}, on plot {PlotAt(Outdoor(), player.Position) + 1} by map marker");

        if (housing == null)
        {
            Line("HousingManager: null");
            return;
        }

        Line($"IsOutside {housing->IsOutside()} | IsInside {housing->IsInside()} | HasHousePermissions {housing->HasHousePermissions()}");
        Line($"Current ward index {housing->GetCurrentWard()} | plot index {housing->GetCurrentPlot()} (0-based, -1 = none)");

        var current = housing->GetCurrentHouseId();
        Line($"Current house id {current.Id:X16}: territory {current.TerritoryTypeId}, world {current.WorldId}, ward {current.WardIndex}, plot {current.PlotIndex}");

        foreach (var (estate, index) in new[]
                 {
                     (EstateType.PersonalEstate, 0), (EstateType.FreeCompanyEstate, 0),
                     (EstateType.SharedEstate, 0), (EstateType.SharedEstate, 1),
                 })
        {
            var id = HousingManager.GetOwnedHouseId(estate, index);
            Line($"Owned {estate}[{index}] {id.Id:X16}: territory {id.TerritoryTypeId}, world {id.WorldId}, ward {id.WardIndex}, plot {id.PlotIndex}");
        }
    }

    private void DrawPlots()
    {
        var outdoor = Outdoor();
        if (outdoor == null)
        {
            Line("No outdoor territory (only filled in while outside in a ward).");
            return;
        }

        var markers = outdoor->HousingMapMarkerInfos;
        var plots   = outdoor->Plots;
        var player  = Plugin.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
        Line($"{markers.Length} map markers, {plots.Length} plot details.");

        for (var i = 0; i < markers.Length; ++i)
        {
            var marker   = new Vector3(markers[i].X, markers[i].Y, markers[i].Z);
            var distance = FlatDistance(player, marker);
            if (distance > range)
                continue;

            var detail = i < plots.Length
                ? $"size {plots[i].Size}, owner {plots[i].OwnerType}, state {plots[i].State}, open {plots[i].IsOpen}"
                : "no detail";
            Line($"plot {i + 1,2} | marker {Vec(marker)} | {distance:F1}y | {detail}");
        }
    }

    private void DrawGardenPatches()
    {
        var outdoor = Outdoor();
        if (outdoor == null)
        {
            Line("No outdoor territory.");
            return;
        }

        var player = Plugin.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
        var memory = outdoor->FurnitureManager.FurnitureMemory;
        var shown  = 0;
        for (var i = 0; i < memory.Length; ++i)
        {
            ref var furniture = ref memory[i];
            if (!IsGardenPatch(furniture.Id))
                continue;

            Vector3 position = furniture.Position;
            var     distance = Vector3.Distance(player, position);
            if (distance > range)
                continue;

            ++shown;
            var crops = CropsAt(position);
            Line($"plot {PlotAt(outdoor, position) + 1,2} | {YardObjectName(furniture.Id)} (id {furniture.Id}) | slot {i} | at {Vec(position)} | rot {Deg(furniture.Rotation)} | {distance:F1}y | {crops.Count} crop object(s)");
            if (crops.Count > 0)
                Line($"        beds 1..n: {string.Join(", ", crops.Select(c => $"#{c.ObjectIndex} entity {c.EntityId}"))}");
        }

        Line($"{shown} garden patch(es) within {range:F0} yalms.");
    }

    private void DrawFurniture()
    {
        var outdoor = Outdoor();
        if (outdoor == null)
        {
            Line("No outdoor territory.");
            return;
        }

        var player = Plugin.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
        var memory = outdoor->FurnitureManager.FurnitureMemory;

        // Testing an idea: if the memory is split into one equal block per plot, slot / blockSize is the plot.
        var blockSize = memory.Length / 60;
        Line($"Furniture memory has {memory.Length} slots ({blockSize} per plot if split evenly over 60 plots).");

        var shown = 0;
        for (var i = 0; i < memory.Length; ++i)
        {
            ref var furniture = ref memory[i];
            if (furniture.Id == 0)
                continue;

            Vector3 position = furniture.Position;
            var     distance = Vector3.Distance(player, position);
            if (distance > range)
                continue;

            ++shown;
            var block = blockSize > 0 ? $"{i / blockSize + 1}" : "?";
            Line($"plot {PlotAt(outdoor, position) + 1,2} (by marker) / {block,2} (by slot block) | slot {i,4} | index {furniture.Index,4} | id {furniture.Id,3} | {YardObjectName(furniture.Id)}"
              + $" | at {Vec(position)} | rot {Deg(furniture.Rotation)} | {distance:F1}y");
        }

        Line($"{shown} piece(s) within {range:F0} yalms.");
    }

    private void DrawObjects()
    {
        var player = Plugin.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
        var outdoor = Outdoor();
        var shown  = 0;
        foreach (var obj in Plugin.ObjectTable)
        {
            var kind = obj.ObjectKind.ToString();
            if (!showAllKinds && kind != "EventObj" && kind != "Housing")
                continue;

            // Crops are listed under "Garden patches" already.
            if (IsCrop(obj))
                continue;

            var distance = Vector3.Distance(player, obj.Position);
            if (distance > range)
                continue;

            ++shown;
            Line($"#{obj.ObjectIndex,4} {kind} | base {obj.BaseId} | \"{obj.Name}\" | at {Vec(obj.Position)} | rot {Deg(obj.Rotation)} | {distance:F1}y | plot {PlotAt(outdoor, obj.Position) + 1}");
        }

        Line($"{shown} object(s) within {range:F0} yalms (crops not included).");
    }

    private void DrawTarget()
    {
        var target = Plugin.TargetManager.Target;
        Line(target == null ? "No target." : $"Target {DescribeObject(target)}");

        var outdoor = Outdoor();
        if (outdoor == null)
            return;

        var targeted = outdoor->TargetedHousingObject;
        Line(targeted == null
            ? "Targeted housing object: none"
            : $"Targeted housing object: base {targeted->BaseId}, furniture index {targeted->HousingFurnitureIndex}, at {Vec(targeted->Position)}");
    }
}
