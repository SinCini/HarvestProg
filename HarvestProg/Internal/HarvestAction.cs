using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarvestProg.Data;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace HarvestProg.Internal;

/// <summary>
/// "Start Harvest" from the parity list, as ActionRunner steps:
///   for every character in the rotation (the logged-in one first):
///     log in (Lifestream) -> for every house with registered garden patches:
///       travel there (Lifestream's address travel, incl. world travel) -> walk to each registered patch
///       (the same walk as Scan crops) -> tend each bed: harvest it if it's ripe, water it if it's growing,
///       clear it if it's withered.
///   Then show the Harvest Summary window and print a recap in chat.
///
/// Not automated yet: fertilizing and planting. Both go through the game's planting agent (AgentHousingPlant),
/// whose item-picking callback isn't documented, and guessing could use the wrong item. Beds that need either
/// are listed in the summary. Harvest Locked plots are never harvested or cleared; they're only watered while
/// not fully grown.
///
/// Characters and houses are only known once the run gets there (a character's houses get their world from
/// the game once they're logged in), so each "planning" step inserts the steps for what it found right after
/// itself with ActionRunner.InsertAfterCurrent.
/// </summary>
internal static unsafe class HarvestAction
{
    // TODO: English only, like CropWatcher. The crop menu's options as the game shows them.
    private const string HarvestOption = "Harvest Crop";
    private const string TendOption    = "Tend Crop";
    private const string RemoveOption  = "Remove Crop";

    private const string CropMenu       = "SelectString";
    private const string PlantingMenu   = "HousingGardening";
    private const string StatusDialogue = "Talk";
    private const string Confirmation   = "SelectYesno";

    private const int MaxInteractTries = 3;

    private static readonly TimeSpan TravelStartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TravelTimeout      = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ArrivalGrace       = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BedsLoadTimeout    = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MenuTimeout        = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ChoiceTimeout      = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BusyTimeout        = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SettleTime         = TimeSpan.FromMilliseconds(500);

    public static void Enqueue(Plugin plugin, HarvestSummary summary)
    {
        var config = plugin.Configuration;
        var runner = plugin.Actions;

        // The logged-in character first (saves a log-in), then the rest in list order.
        var current  = Garden.CurrentCharacter(config);
        var rotation = config.Characters.Where(c => c.InRotation).ToList();
        if (current != null && rotation.Remove(current))
            rotation.Insert(0, current);

        summary.Notes.Add("Fertilizing and planting aren't automated yet: harvested, cleared and empty beds are listed below to replant by hand.");

        for (var i = 0; i < rotation.Count; ++i)
        {
            var character = rotation[i];
            if (!(i == 0 && character == current))
                LogInAction.Enqueue(runner, character);
            EnqueueCharacter(runner, config, character, summary);
        }

        runner.Enqueue("Finishing the harvest", () =>
        {
            summary.Finish();
            Plugin.ChatGui.Print($"[HarvestProg] {summary.ChatLine()}");
            plugin.ShowHarvestSummary(summary);
            return true;
        });
    }

    /// <summary>Once the character is logged in: picks their houses and queues the trip to each.</summary>
    private static void EnqueueCharacter(ActionRunner runner, Configuration config, CharacterEntry character, HarvestSummary summary)
    {
        runner.Enqueue($"Planning {character.DisplayName()}", () =>
        {
            if (Garden.CurrentCharacter(config) != character)
            {
                runner.Abort($"expected to be logged in to {character.DisplayName()}.",
                    $"Log in to {character.DisplayName()} yourself, then click Start Harvest again.");
                return false;
            }

            // The game knows which world each of the character's estates is on.
            if (HousingWatcher.FillWorldIds(character) > 0)
                config.Save();

            foreach (var house in character.Houses.Where(h => h.Patches.Any(p => !p.IsFullyRegistered())))
                summary.Notes.Add($"{character.DisplayName()}: {house.DisplayName()} has garden patches that aren't registered; "
                                + "run Scan crops there (they're skipped until then).");

            var houses = character.Houses.Where(h => h.Patches.Any(p => p.IsFullyRegistered())).ToList();
            if (houses.Count == 0)
            {
                summary.Notes.Add($"{character.DisplayName()}: no house with registered garden patches; skipped.");
                return true;
            }

            runner.InsertAfterCurrent(() =>
            {
                foreach (var house in houses)
                    EnqueueHouse(runner, config, character, house, summary);
            });
            return true;
        });
    }

    /// <summary>True when standing outside in the house's ward, on its world (if known).</summary>
    private static bool IsAtHouse(HouseEntry house)
        => Garden.TryGetCurrentWard(out var district, out var ward)
        && district.Name == house.District
        && ward + 1 == house.Ward
        && (house.WorldId == 0 || Plugin.PlayerState.CurrentWorld.RowId == house.WorldId);

    /// <summary>Travels to the house, then queues the walk to and tending of each registered patch.</summary>
    private static void EnqueueHouse(ActionRunner runner, Configuration config, CharacterEntry character, HouseEntry house, HarvestSummary summary)
    {
        var result    = summary.For(character.DisplayName(), house.DisplayName());
        var started   = DateTime.MinValue;
        var seenBusy  = false;
        DateTime? idleSince = null;

        bool Arrived()
        {
            runner.InsertAfterCurrent(() =>
            {
                ScanCropsAction.BeginWalking(runner, config);
                foreach (var patch in house.Patches.Where(p => p.IsFullyRegistered()))
                {
                    ScanCropsAction.EnqueueWalk(runner, house, patch);
                    EnqueueTend(runner, config, house, patch, result);
                }
            });
            return true;
        }

        runner.Enqueue($"Travelling to {house.DisplayName()}", () =>
        {
            var now = DateTime.UtcNow;
            if (started == DateTime.MinValue)
            {
                started = now;
                if (IsAtHouse(house))
                    return Arrived();

                var district = HousingDistricts.All.FirstOrDefault(d => d.Name == house.District);
                var world    = house.WorldId != 0 ? house.WorldId : Plugin.PlayerState.HomeWorld.RowId;
                if (house.WorldId == 0)
                    Plugin.Log.Warning($"{house.DisplayName()}: world unknown, assuming the home world.");

                Plugin.Log.Information($"Travelling to {house.DisplayName()} (world {world}).");
                LifestreamIpc.GoToHousingAddress(world, district, house.Ward, house.Plot);
                return false;
            }

            // Lifestream travels (world change, teleport, aethernet, walking to the plot); wait for it to finish.
            if (LifestreamIpc.IsBusy())
            {
                seenBusy  = true;
                idleSince = null;
                return false;
            }

            if (!seenBusy && now - started < TravelStartTimeout)
                return false;

            if (Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51])
                return false;

            if (IsAtHouse(house))
                return Arrived();

            idleSince ??= now;
            if (now - idleSince < ArrivalGrace && now - started < TravelTimeout)
                return false;

            result.Skipped.Add("Couldn't travel there with Lifestream; the whole house was skipped.");
            Plugin.Log.Warning($"Travel to {house.DisplayName()} failed; skipping it.");
            return true;
        });
    }

    private enum BedState { Start, Interact, WaitMenu, ApproachCloser, AfterChoice, Close }

    private enum Choice { None, Harvest, Tend, Remove }

    /// <summary>Works through every bed of the patch: interact, read the crop menu, choose, wait, next.</summary>
    private static void EnqueueTend(ActionRunner runner, Configuration config, HouseEntry house, GardenPatch patch, HarvestSummary.HouseResult result)
    {
        var state      = BedState.Start;
        var stateSince = DateTime.MinValue;
        var queue      = new Queue<(int Plot, ulong EntityId)>();
        (int Plot, ulong EntityId) current = default;
        var tries      = 0;
        var choice     = Choice.None;
        var lastClick  = DateTime.MinValue;
        DateTime? quietSince = null;
        var approach   = new Approach();

        void SetState(BedState next)
        {
            state      = next;
            stateSince = DateTime.UtcNow;
        }

        string Bed() => $"{patch.Name} bed {current.Plot + 1}";

        // Moves on to the next bed, or finishes the patch.
        bool NextBed()
        {
            if (queue.Count == 0)
                return true;

            current = queue.Dequeue();
            tries   = 0;
            choice  = Choice.None;
            approach.Reset();
            SetState(BedState.Interact);
            return false;
        }

        runner.Enqueue($"Tending {patch.Name} of {house.DisplayName()}", () =>
        {
            var now = DateTime.UtcNow;
            if (stateSince == DateTime.MinValue)
                stateSince = now;

            switch (state)
            {
                case BedState.Start:
                {
                    var beds = ScanCropsAction.BedsOf(patch);
                    if (beds.Count == 0)
                    {
                        if (now - stateSince <= BedsLoadTimeout)
                            return false;

                        result.Skipped.Add($"{patch.Name}: its beds couldn't be found, so it was skipped.");
                        return true;
                    }

                    patch.EnsurePlotCount();
                    for (var i = 0; i < beds.Count && i < patch.Plots.Count; ++i)
                        queue.Enqueue((i, beds[i].EntityId));
                    return NextBed();
                }

                case BedState.Interact:
                {
                    // Wait until the previous bed's menu / dialogue is really gone.
                    if (LogInAction.IsBusy())
                    {
                        ScanCropsAction.AdvanceDialogue(ref lastClick);
                        LogInAction.CloseOpenMenus();
                        if (now - stateSince > BusyTimeout)
                        {
                            runner.Abort("the character stayed busy (a menu or dialogue won't close).",
                                "Close any open menus or dialogue (Esc / click), then click Start Harvest again.");
                        }
                        return false;
                    }

                    var bed = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                    if (bed == null)
                    {
                        result.Skipped.Add($"{Bed()}: the bed disappeared, so it was skipped.");
                        return NextBed();
                    }

                    // CropWatcher works out which bed was used from the current target, so target it first.
                    Plugin.TargetManager.Target = bed;
                    TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bed.Address, true);
                    SetState(BedState.WaitMenu);
                    return false;
                }

                case BedState.WaitMenu:
                {
                    // "Unable to execute action from this location": walk closer to this bed and try again.
                    if (InteractionErrors.TooFarSince(stateSince))
                    {
                        var bed        = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                        var standingAt = Plugin.ObjectTable.LocalPlayer?.Position ?? default;
                        if (bed == null || !approach.Start(bed.Position, standingAt))
                        {
                            result.Skipped.Add($"{Bed()}: still out of reach after walking closer, so it was skipped.");
                            SetState(BedState.Close);
                            return false;
                        }

                        SetState(BedState.ApproachCloser);
                        return false;
                    }

                    // The crop status dialogue ("<crop> / This crop is doing well.") comes first: click it on.
                    if (ScanCropsAction.AdvanceDialogue(ref lastClick))
                        return false;

                    // An empty bed opens the planting window straight away.
                    if (ScanCropsAction.IsVisible(PlantingMenu))
                    {
                        result.Skipped.Add($"{Bed()}: empty; plant it by hand.");
                        SetState(BedState.Close);
                        return false;
                    }

                    if (ScanCropsAction.IsVisible(CropMenu))
                    {
                        Choose(patch.Plots[current.Plot]);
                        return false;
                    }

                    if (now - stateSince > MenuTimeout)
                    {
                        if (++tries < MaxInteractTries)
                        {
                            SetState(BedState.Interact);
                            return false;
                        }

                        result.Skipped.Add($"{Bed()}: didn't respond to interacting, so it was skipped.");
                        SetState(BedState.Close);
                    }
                    return false;
                }

                case BedState.ApproachCloser:
                {
                    if (approach.IsMoving())
                        return false;

                    SetState(BedState.Interact);
                    return false;
                }

                case BedState.AfterChoice:
                {
                    // A confirmation ("Remove the crop?") after our own choice: yes.
                    if (ScanCropsAction.IsVisible(Confirmation))
                    {
                        if (now - lastClick > TimeSpan.FromMilliseconds(500))
                        {
                            lastClick = now;
                            Plugin.GameGui.GetAddonByName<AtkUnitBase>(Confirmation)->FireCallbackInt(0);
                        }
                        return false;
                    }

                    var busy = ScanCropsAction.AdvanceDialogue(ref lastClick)
                             | ScanCropsAction.IsVisible(CropMenu)
                             | LogInAction.IsBusy();
                    if (busy)
                    {
                        quietSince = null;
                        if (now - stateSince > ChoiceTimeout)
                        {
                            result.Skipped.Add($"{Bed()}: \"{choice}\" didn't finish; check it by hand.");
                            choice = Choice.None;
                            SetState(BedState.Close);
                        }
                        return false;
                    }

                    quietSince ??= now;
                    if (now - quietSince < SettleTime)
                        return false;

                    switch (choice)
                    {
                        case Choice.Harvest:
                            ++result.Harvested;
                            result.Skipped.Add($"{Bed()}: harvested; replant it by hand.");
                            break;
                        case Choice.Tend:
                            ++result.Watered;
                            break;
                        case Choice.Remove:
                            ++result.Removed;
                            result.Skipped.Add($"{Bed()}: withered crop removed; replant it by hand.");
                            break;
                    }

                    config.Save();
                    SetState(BedState.Close);
                    return false;
                }

                case BedState.Close:
                {
                    // Close whatever is still open (menu, planting window, dialogue), then move on.
                    var open = ScanCropsAction.AdvanceDialogue(ref lastClick) | LogInAction.CloseOpenMenus() | LogInAction.IsBusy();
                    if (open)
                    {
                        quietSince = null;
                        if (now - stateSince > BusyTimeout)
                        {
                            runner.Abort($"the menu or dialogue of {Bed()} won't close.",
                                "Close any open menus or dialogue (Esc / click), then click Start Harvest again.");
                        }
                        return false;
                    }

                    quietSince ??= now;
                    if (now - quietSince < SettleTime)
                        return false;

                    quietSince = null;
                    return NextBed();
                }
            }

            return false;
        });

        // Reads the crop menu's options and picks one (or closes the menu if there's nothing to do).
        void Choose(CropPlot plot)
        {
            var addon   = Plugin.GameGui.GetAddonByName<AddonSelectString>(CropMenu);
            var options = new List<string>();
            for (var i = 0; i < addon->PopupMenu.PopupMenu.EntryCount; ++i)
                options.Add(addon->PopupMenu.PopupMenu.EntryNames[i].ToString());

            int Find(string option) => options.FindIndex(o => o.Equals(option, StringComparison.OrdinalIgnoreCase));
            var harvest = Find(HarvestOption);
            var tend    = Find(TendOption);
            var remove  = Find(RemoveOption);

            Plugin.Log.Debug($"{Bed()}: menu options [{string.Join(", ", options)}].");

            var index = -1;
            if (harvest >= 0)
            {
                // Fully grown. A Harvest Locked plot is left alone entirely.
                if (plot.Locked)
                    ++result.Untouched;
                else if (Items.FreeInventorySlots() == 0)
                    result.Skipped.Add($"{Bed()}: ready to harvest, but the inventory is full.");
                else
                    (index, choice) = (harvest, Choice.Harvest);
            }
            else if (tend >= 0)
            {
                // Still growing (locked or not): water it.
                (index, choice) = (tend, Choice.Tend);
            }
            else if (remove >= 0)
            {
                // Withered: only "Remove Crop" is offered.
                if (plot.Locked)
                    result.Skipped.Add($"{Bed()}: withered, but Harvest Locked; remove it by hand.");
                else
                    (index, choice) = (remove, Choice.Remove);
            }
            else
            {
                ++result.Untouched;
            }

            if (index < 0)
            {
                SetState(BedState.Close);
                return;
            }

            ((AtkUnitBase*)addon)->FireCallbackInt(index);
            quietSince = null;
            SetState(BedState.AfterChoice);
        }
    }
}
