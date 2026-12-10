using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using HarvestProg.Internal;

namespace HarvestProg.Windows;

// The Item Picker, used to pick the active seed or soil.
// It's an ImGui popup rather than a separate Window, which gives the parity list's behaviour for free:
//   - no title bar,
//   - it belongs to the Garden Patch window (it's drawn inside it, stays on top of it and
//     closes when you click anywhere else),
// and we place it just above the icon that opened it.
// Shows every matching item in the inventory; hover for the name, click to pick it.
internal static class ItemPicker
{
    private const int IconsPerRow = 6;

    /// <summary>Open the picker on the next draw. Must be called from the same ID scope as Draw.</summary>
    public static void Open(string popupId)
        => ImGui.OpenPopup(popupId);

    /// <summary>
    /// Draws the picker if it's open. anchor is the top-left corner of the icon it belongs to;
    /// the picker's bottom-left corner is placed there, so it sits just above the icon.
    /// </summary>
    public static void Draw(string popupId, Func<uint, bool> filter, Vector2 anchor, Action<uint> onPicked)
    {
        if (!ImGui.IsPopupOpen(popupId))
            return;

        // Pivot (0, 1) means "this position is the window's bottom-left corner".
        ImGui.SetNextWindowPos(anchor - new Vector2(0, ImGui.GetStyle().ItemSpacing.Y), ImGuiCond.Always, new Vector2(0, 1));
        using var popup = ImRaii.Popup(popupId);
        if (!popup.Success)
            return;

        var items    = Items.FindInInventory(filter);
        var iconSize = new Vector2(40 * ImGuiHelpers.GlobalScale);
        for (var i = 0; i < items.Count; ++i)
        {
            var (itemId, quantity) = items[i];
            if (i % IconsPerRow != 0)
                ImGui.SameLine();

            using var id   = ImRaii.PushId((int)itemId);
            var       icon = Items.Icon(itemId);
            var clicked = icon != null
                ? ImGui.ImageButton(icon.Handle, iconSize)
                : ImGui.Button("?", iconSize + ImGui.GetStyle().FramePadding * 2);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{Items.Name(itemId)} x{quantity}");

            if (clicked)
            {
                onPicked(itemId);
                ImGui.CloseCurrentPopup();
            }
        }

        // The items can run out while it's open (e.g. after planting).
        if (items.Count == 0)
            ImGui.CloseCurrentPopup();
    }
}
