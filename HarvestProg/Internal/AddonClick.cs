using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HarvestProg.Internal;

/// <summary>
/// Clicks a button in a game window by its label, the way a mouse click would: the button's own registered
/// click event is sent to the window (AtkUnitBase.ReceiveEvent with ButtonClick and the event's param).
/// Used where a window has no simple callback to fire, like the Gardening window's "Confirm".
/// </summary>
internal static unsafe class AddonClick
{
    /// <summary>
    /// Clicks the enabled button labelled label (case-insensitive) in the window addonName.
    /// Returns false (and logs the labels it did find) if there's no such button.
    /// </summary>
    public static bool Button(string addonName, string label)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(addonName);
        if (addon == null || !addon->IsVisible)
            return false;

        var found = new List<string>();
        for (var i = 0; i < addon->UldManager.NodeListCount; ++i)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000)
                continue;

            var component = node->GetComponent();
            if (component == null || component->GetComponentType() != ComponentType.Button)
                continue;

            var button = (AtkComponentButton*)component;
            var text   = button->ButtonTextNode == null ? string.Empty : button->ButtonTextNode->NodeText.ToString();
            found.Add(text);
            if (!text.Equals(label, StringComparison.OrdinalIgnoreCase))
                continue;

            // The click event the window registered on this button.
            for (var evt = node->AtkEventManager.Event; evt != null; evt = evt->NextEvent)
            {
                if (evt->Listener != (AtkEventListener*)addon)
                    continue;

                var data = new AtkEventData();
                addon->ReceiveEvent(AtkEventType.ButtonClick, (int)evt->Param, evt, &data);
                Plugin.Log.Information($"Clicked \"{text}\" in {addonName} (event param {evt->Param}).");
                return true;
            }

            Plugin.Log.Warning($"\"{text}\" in {addonName} has no click event.");
            return false;
        }

        Plugin.Log.Warning($"No \"{label}\" button in {addonName}; buttons found: [{string.Join(", ", found)}].");
        return false;
    }
}
