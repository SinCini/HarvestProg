using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using HarvestProg.Internal;

namespace HarvestProg.Windows;

/// <summary>
/// The recap of the last Start Harvest run: per character and house, what was harvested / watered / removed,
/// and every plot that was skipped and why. Opens by itself when a run ends; updates live while one runs.
/// </summary>
public class HarvestSummaryWindow : Window, IDisposable
{
    private static readonly Vector4 WarningColor = new(0.95f, 0.85f, 0.20f, 1f);

    internal HarvestSummary? Summary { get; set; }

    public HarvestSummaryWindow()
        : base("Harvest Summary###HarvestProgSummary")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(380, 200),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    public override void Draw()
    {
        if (Summary == null)
        {
            ImGui.TextDisabled("No harvest has run yet.");
            return;
        }

        var s = Summary;
        ImGui.TextUnformatted(s.Finished is { } finished
            ? $"Run from {s.Started:HH:mm} to {finished:HH:mm}"
            : $"Running since {s.Started:HH:mm}...");
        if (s.StoppedEarly != null)
            ImGui.TextColored(WarningColor, $"Stopped early: {s.StoppedEarly}");

        ImGui.TextUnformatted($"Totals: {s.Houses.Sum(h => h.Harvested)} harvested, {s.Houses.Sum(h => h.Planted)} planted, "
                            + $"{s.Houses.Sum(h => h.Fertilized)} fertilized, {s.Houses.Sum(h => h.Watered)} watered, "
                            + $"{s.Houses.Sum(h => h.Removed)} withered removed");

        foreach (var note in s.Notes)
            ImGui.TextColored(WarningColor, note);

        ImGui.Separator();

        foreach (var group in s.Houses.GroupBy(h => h.Character))
        {
            using var id = ImRaii.PushId(group.Key);
            if (!ImGui.CollapsingHeader(group.Key, ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            foreach (var house in group)
            {
                using var node = ImRaii.TreeNode($"{house.House}##{house.House}", ImGuiTreeNodeFlags.DefaultOpen);
                if (!node.Success)
                    continue;

                ImGui.TextUnformatted($"Harvested {house.Harvested}, planted {house.Planted}, fertilized {house.Fertilized}, watered {house.Watered}, "
                                   + $"withered removed {house.Removed}, nothing to do {house.Untouched}");
                if (house.Skipped.Count == 0)
                    continue;

                ImGui.TextColored(WarningColor, $"Needs attention ({house.Skipped.Count}):");
                foreach (var line in house.Skipped)
                    ImGui.BulletText(line);
            }
        }
    }
}
