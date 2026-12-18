using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HarvestProg.Internal;

namespace HarvestProg.Windows;

public class ConfigWindow : Window, IDisposable
{
    private readonly Configuration configuration;

    // We give this window a constant ID using ###.
    // This allows for labels to be dynamic, like "{FPS Counter}fps###XYZ counter window",
    // and the window ID will always be "###XYZ counter window" for ImGui
    public ConfigWindow(Plugin plugin) : base("A Wonderful Configuration Window###With a constant ID")
    {
        Flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse;

        Size = new Vector2(460, 285);
        SizeCondition = ImGuiCond.Always;

        configuration = plugin.Configuration;
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        // Flags must be added or removed before Draw() is being called, or they won't apply
        if (configuration.IsConfigWindowMovable)
        {
            Flags &= ~ImGuiWindowFlags.NoMove;
        }
        else
        {
            Flags |= ImGuiWindowFlags.NoMove;
        }
    }

    public override void Draw()
    {

        ImGui.Separator();
        ImGui.TextDisabled("Walking (Scan crops and Start Harvest)");
        var rebuild = configuration.RebuildNavmeshInYard;
        if (ImGui.Checkbox("Rebuild the navmesh after walking into the yard", ref rebuild))
        {
            configuration.RebuildNavmeshInYard = rebuild;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("vNavmesh's saved navmesh for a housing ward can be stale and send paths through fences.\n"
                           + "On (default): at every house (Scan crops and Start Harvest), once the character has walked\n"
                           + "into the estate, rebuilds the navmesh (can take a minute) before pathing to the garden patches.\n"
                           + "Off: walks with the navmesh vNavmesh already has.\n"
                           + "Either way, a walk that finds no way to its patch rebuilds it once more before giving up.");

        ImGui.Separator();
        ImGui.TextDisabled("Start Harvest");
        var teleportFirst = configuration.TeleportToHouseFirst;
        if (ImGui.Checkbox("Always teleport to the house first", ref teleportFirst))
        {
            configuration.TeleportToHouseFirst = teleportFirst;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On (default): teleports to each house before walking to its garden patches, even when the\n"
                           + "character is already in the house's ward, so every house starts from the estate's entrance.\n"
                           + "Each teleport costs gil as usual.\n"
                           + "Off: a character already in the house's ward walks from where it stands.");

        var stepForward = configuration.StepForwardAfterTeleport;
        if (ImGui.SliderFloat("Walk forward after teleporting (seconds)", ref stepForward, 0f, 5f, "%.1f"))
        {
            configuration.StepForwardAfterTeleport = Math.Clamp(stepForward, 0f, 5f);
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("After teleporting to a house the character stands at the estate's entrance, facing the house.\n"
                           + "It first walks straight forward this long, ignoring vNavmesh's navmesh, so it gets through the\n"
                           + "gate even where the navmesh wrongly blocks it. Then vNavmesh takes over. 0 = off.");

        var yardFirst = configuration.WalkIntoYardFirst;
        if (ImGui.Checkbox("Emergency: Only if character keeps walking outside house boundaries", ref yardFirst))
        {
            configuration.WalkIntoYardFirst = yardFirst;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off (default): a character outside the estate only walks until it's inside, then paths to the patch.\n"
                           + "On: it also walks half way into the yard (towards the front of the house) with vNavmesh first.\n"
                           + "Used by Start Harvest and Scan crops.");

        // Which build is loaded: compare "Latest change" with the newest commit (git log -1) after rebuilding.
        ImGui.Separator();
        ImGui.TextDisabled("Build");
        ImGui.TextWrapped($"Latest change: {BuildInfo.Commit}");
        if (BuildInfo.Uncommitted)
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1f, 0.75f, 0.3f, 1f), "(+ uncommitted changes)");
        }
        ImGui.TextUnformatted($"Built: {BuildInfo.BuildTime}   Version: {BuildInfo.Version}");
    }
}
