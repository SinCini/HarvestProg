using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarvestProg.Data;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace HarvestProg.Internal;

/// <summary>
/// "Scan Crops" from the parity list, as ActionRunner steps:
///   1. Check the character is standing in the house's ward.
///   2. For every garden patch that isn't fully registered:
///        a. walk next to it with vNavmesh,
///        b. interact with each bed that hasn't been checked yet.
///           CropWatcher does the actual reading (it listens to the menu and chat message every interaction
///           causes), this only targets the bed, interacts, waits, and closes the menu again.
///   3. If something is still unregistered, go round once more; after that, abort with instructions.
/// </summary>
internal static unsafe class ScanCropsAction
{
    private const int   MaxPasses     = 2;
    private const float CloseEnough   = 3.5f; // flat yalms from the patch centre that count as "next to it"
    private const float WalkToRange   = 2.5f; // how close vNavmesh is asked to get
    private const int   MaxWalkTries  = 3;
    private const int   MaxInteractTries = 3;

    private static readonly TimeSpan WalkTimeout      = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan BedsLoadTimeout  = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MenuTimeout      = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ChatWait         = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan CloseTimeout     = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettleTime       = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan DialogueClickGap = TimeSpan.FromMilliseconds(250);

    // An interaction with a bed opens one of these.
    private const string CropMenu     = "SelectString";     // crop menu: Tend / Harvest / Remove / Quit ...
    private const string PlantingMenu = "HousingGardening"; // seed / soil picker, for an empty bed

    // "Thavnairian Onion / This crop is ready to be harvested.": the game's dialogue window, the same one
    // NPCs talk in. It has to be clicked on; it's only clicked while a scan is at a bed, never otherwise.
    private const string StatusDialogue = "Talk";

    public static void Enqueue(ActionRunner runner, Configuration config, CharacterEntry character, HouseEntry house, int pass = 1)
    {
        runner.Enqueue("Checking location", () =>
        {
            if (IsAtHouse(config, character, house))
                return true;

            runner.Abort($"{character.DisplayName()} isn't in the ward of {house.DisplayName()}.",
                $"Log in to {character.DisplayName()}, go to {house.District} Ward {house.Ward} (e.g. with Lifestream), then click Scan crops again.");
            return false;
        });

        foreach (var patch in house.Patches.Where(p => p.AutoDetected && !p.IsFullyRegistered()))
        {
            EnqueueWalk(runner, patch);
            EnqueueBeds(runner, config, patch);
        }

        runner.Enqueue("Checking every patch is registered", () =>
        {
            var left = house.Patches.Count(p => p.AutoDetected && !p.IsFullyRegistered());
            if (left == 0)
            {
                Plugin.TargetManager.Target = null;
                Plugin.ChatGui.Print($"[HarvestProg] Every garden patch at {house.DisplayName()} is registered.");
                return true;
            }

            if (pass < MaxPasses)
            {
                // Queued behind this step, which is removed as soon as it returns true.
                Enqueue(runner, config, character, house, pass + 1);
                return true;
            }

            runner.Abort($"{left} garden patch(es) at {house.DisplayName()} still aren't fully registered.",
                "Walk up to each of those patches and interact with every bed once by hand (choose Quit), "
              + "or check /harvestprog debug to see whether the beds are being found.");
            return false;
        });
    }

    private static bool IsAtHouse(Configuration config, CharacterEntry character, HouseEntry house)
        => Garden.CurrentCharacter(config) == character
        && Garden.TryGetCurrentWard(out var district, out var ward)
        && house.District == district.Name
        && house.Ward == ward + 1;

    /// <summary>The bed objects of a saved patch (only X and Z are saved, so compare on the ground plane).</summary>
    private static List<IGameObject> BedsOf(GardenPatch patch)
        => Plugin.ObjectTable
            .Where(o => Garden.IsCrop(o) && Garden.FlatDistance(o.Position, new Vector3(patch.X, 0, patch.Z)) < 0.5f)
            .OrderByDescending(o => o.EntityId) // same bed order as Garden.BedsAt: highest entity id = bed 1
            .ToList();

    private static void EnqueueWalk(ActionRunner runner, GardenPatch patch)
    {
        DateTime? started     = null;
        DateTime  lastRequest = DateTime.MinValue;
        var       tries       = 0;

        runner.Enqueue($"Walking to {patch.Name}", () =>
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null)
                return false;

            var now = DateTime.UtcNow;
            started ??= now;

            // The beds carry the patch's real height; until they've loaded, use the player's.
            var beds        = BedsOf(patch);
            var height      = beds.Count > 0 ? beds[0].Position.Y : player.Position.Y;
            var destination = new Vector3(patch.X, height, patch.Z);

            if (Garden.FlatDistance(player.Position, destination) <= CloseEnough)
            {
                if (NavmeshIpc.IsMoving())
                    NavmeshIpc.Stop();
                return true;
            }

            if (now - started > WalkTimeout)
            {
                runner.Abort($"couldn't reach {patch.Name} within {WalkTimeout.TotalSeconds} seconds.",
                    "Walk next to the garden patch yourself, then click Scan crops again.");
                return false;
            }

            // vNavmesh builds the zone's navmesh after zoning in; wait for it.
            if (!NavmeshIpc.IsReady() || NavmeshIpc.IsMoving())
                return false;

            // Not moving and not there yet: (re)start the walk, a few times at most.
            if (now - lastRequest < TimeSpan.FromSeconds(2))
                return false;

            if (++tries > MaxWalkTries)
            {
                runner.Abort($"vNavmesh couldn't find a way to {patch.Name}.",
                    "Walk next to the garden patch yourself, then click Scan crops again. If this keeps happening, rebuild the navmesh in /vnav.");
                return false;
            }

            lastRequest = now;
            NavmeshIpc.MoveCloseTo(destination, WalkToRange);
            return false;
        });
    }

    private enum BedState { Start, Interact, WaitMenu, WaitChat, Close }

    private static void EnqueueBeds(ActionRunner runner, Configuration config, GardenPatch patch)
    {
        var state      = BedState.Start;
        var stateSince = DateTime.MinValue;
        var queue      = new Queue<(int Plot, ulong EntityId)>();
        var tries      = 0;
        (int Plot, ulong EntityId) current = default;
        DateTime? quietSince        = null;
        var       lastDialogueClick = DateTime.MinValue;

        void SetState(BedState next)
        {
            state      = next;
            stateSince = DateTime.UtcNow;
        }

        // One step that works through all the patch's beds, as a small state machine:
        // Interact -> WaitMenu -> WaitChat -> Close -> Interact (next bed) ...
        runner.Enqueue($"Checking the beds of {patch.Name}", () =>
        {
            var now = DateTime.UtcNow;
            if (stateSince == DateTime.MinValue)
                stateSince = now;

            switch (state)
            {
                case BedState.Start:
                {
                    var beds = BedsOf(patch);
                    if (beds.Count == 0)
                    {
                        if (now - stateSince > BedsLoadTimeout)
                            runner.Abort($"the beds of {patch.Name} can't be found.",
                                "Stand right next to the garden patch, then click Scan crops again.");
                        return false;
                    }

                    patch.EnsurePlotCount();
                    for (var i = 0; i < beds.Count && i < patch.Plots.Count; ++i)
                    {
                        if (patch.Plots[i].LastChecked == null)
                            queue.Enqueue((i, beds[i].EntityId));
                    }

                    // Every bed is known but the patch number isn't: one interaction is enough to learn it.
                    if (queue.Count == 0 && patch.PatchNumber == 0)
                        queue.Enqueue((0, beds[0].EntityId));

                    if (queue.Count == 0)
                        return true;

                    current = queue.Dequeue();
                    SetState(BedState.Interact);
                    return false;
                }

                case BedState.Interact:
                {
                    // Wait until the previous menu / dialogue is really gone.
                    if (LogInAction.IsBusy())
                    {
                        AdvanceDialogue(ref lastDialogueClick);
                        LogInAction.CloseOpenMenus();
                        return false;
                    }

                    var bed = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                    if (bed == null)
                    {
                        runner.Abort($"bed {current.Plot + 1} of {patch.Name} disappeared.",
                            "Stand right next to the garden patch, then click Scan crops again.");
                        return false;
                    }

                    // CropWatcher works out which bed was used from the current target, so target it first.
                    Plugin.TargetManager.Target = bed;
                    TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bed.Address, true);
                    SetState(BedState.WaitMenu);
                    return false;
                }

                case BedState.WaitMenu:
                {
                    // The crop status dialogue can come before the Tend / Harvest menu; either means the bed responded.
                    if (IsVisible(CropMenu) || IsVisible(PlantingMenu) || IsVisible(StatusDialogue))
                    {
                        SetState(BedState.WaitChat);
                        return false;
                    }

                    if (now - stateSince > MenuTimeout)
                    {
                        if (++tries < MaxInteractTries)
                        {
                            SetState(BedState.Interact);
                            return false;
                        }

                        runner.Abort($"bed {current.Plot + 1} of {patch.Name} didn't respond.",
                            "Move closer to the garden patch (or out of the way of furniture), then click Scan crops again.");
                    }
                    return false;
                }

                case BedState.WaitChat:
                {
                    // The crop's chat message arrives together with the menu; give CropWatcher a moment.
                    if (now - stateSince < ChatWait)
                        return false;

                    // CropWatcher marks the bed as checked from the menu. The planting window (empty bed)
                    // isn't something it listens to, so record that here.
                    var plot = patch.Plots[current.Plot];
                    if (plot.LastChecked == null || IsVisible(PlantingMenu))
                    {
                        plot.LastChecked = now;
                        if (IsVisible(PlantingMenu))
                        {
                            plot.Stage      = PlantStage.Empty;
                            plot.SeedItemId = 0;
                        }
                    }
                    config.Save();

                    SetState(BedState.Close);
                    quietSince = null;
                    return false;
                }

                case BedState.Close:
                {
                    // Click the status dialogue on, and close the Tend / Harvest menu if it's (still) open.
                    // Non-short-circuiting "|" so both are handled in the same frame.
                    var active = AdvanceDialogue(ref lastDialogueClick) | LogInAction.CloseOpenMenus() | LogInAction.IsBusy();
                    if (active)
                    {
                        quietSince = null;
                        if (now - stateSince > CloseTimeout)
                            runner.Abort($"the menu or dialogue of bed {current.Plot + 1} won't close.",
                                "Close any open menus or dialogue (Esc / click), then click Scan crops again.");
                        return false;
                    }

                    // The menu can open a moment after the dialogue is clicked away, so only move on
                    // once nothing has been open for a short while.
                    quietSince ??= now;
                    if (now - quietSince < SettleTime)
                        return false;

                    if (queue.Count == 0)
                        return true;

                    current = queue.Dequeue();
                    tries   = 0;
                    SetState(BedState.Interact);
                    return false;
                }
            }

            return false;
        });
    }

    /// <summary>
    /// If the status dialogue is open, clicks it on (at most every DialogueClickGap, so a click isn't sent
    /// every frame). Returns true while it's open.
    ///
    /// A dialogue can't be closed like a menu; it's advanced by clicking it. To click it we hand the window
    /// a fake mouse-click event, like the game does for a real click (and like TextAdvance does).
    /// </summary>
    private static bool AdvanceDialogue(ref DateTime lastClick)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(StatusDialogue);
        if (addon == null || !addon->IsVisible)
            return false;

        var now = DateTime.UtcNow;
        if (now - lastClick < DialogueClickGap)
            return true;
        lastClick = now;

        var evt = new AtkEvent
        {
            Listener = (AtkEventListener*)addon,
            Target   = &AtkStage.Instance()->AtkEventTarget,
        };
        var data = new AtkEventData();
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        return true;
    }

    private static bool IsVisible(string addonName)
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>(addonName);
        return addon != null && addon->IsVisible;
    }
}
