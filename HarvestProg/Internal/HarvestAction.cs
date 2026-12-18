using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarvestProg.Data;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace HarvestProg.Internal;

/// <summary>
/// "Start Harvest" from the parity list, as ActionRunner steps:
///   for every character in the rotation (the logged-in one first):
///     log in (Lifestream) -> for every house with registered garden patches:
///       travel there (Lifestream's address travel, incl. world travel) -> walk to each registered patch
///       (the same walk as Scan crops) -> tend each bed: harvest it if it's ripe and replant it, clear it if
///       it's withered and replant it, plant it if it's empty, then fertilize and water it.
///   Then show the Harvest Summary window and print a recap in chat.
///
/// Planting and fertilizing pick their items through the game's planting agent (AgentHousingPlant): the
/// plugin fills in the agent's "selected items" from the items it offers, then confirms. Planting answers
/// "yes" to the game's "Prepare the bed with ...?"; fertilizing only counts once
/// the game prints "You fertilize the crop.". Anything that doesn't go through is listed in the summary.
/// Harvest Locked plots are never harvested, cleared or planted; they're only fertilized and watered while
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
    private const string PlantOption     = "Plant Seeds";
    private const string FertilizeOption = "Fertilize Crop";

    private const string NoFishmealNote = "Out of Fish Meal: crops were watered but not fertilized.";

    private const string CropMenu       = "SelectString";
    private const string PlantingMenu   = "HousingGardening";
    private const string StatusDialogue = "Talk";
    private const string Confirmation   = "SelectYesno";
    private const string HarvestResult  = "HousingHarvest"; // "obtained <crop>" after harvesting

    private const int MaxInteractTries = 3;
    private const int MaxInteractionsPerBed = 8;

    private static readonly TimeSpan TravelStartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TravelTimeout      = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TeleportStartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan TeleportTimeout      = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TeleportSettle       = TimeSpan.FromSeconds(1.5); // in the world this long after a teleport
    private static readonly TimeSpan ArrivalGrace       = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BedsLoadTimeout    = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MenuTimeout        = TimeSpan.FromSeconds(10); // per try; a dialogue click restarts it
    private static readonly TimeSpan MenuSettle         = TimeSpan.FromMilliseconds(200); // menu on screen before picking
    private static readonly TimeSpan ChoiceTimeout      = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BusyTimeout        = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SettleTime         = TimeSpan.FromSeconds(0.75); // quiet time after an action before interacting again
    private static readonly TimeSpan WindowTimeout      = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DoneTimeout        = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AgentSettle        = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan PlantSettle        = TimeSpan.FromSeconds(0.5);  // planting window up before picking
    private const int ConfirmSteps = 10;// PlantStepWait steps to wait for "Prepare the bed...?" after confirming
    private static readonly TimeSpan PlantStepWait      = TimeSpan.FromSeconds(0.6);
    private static readonly TimeSpan PlantAnimation     = TimeSpan.FromSeconds(2);   // after "You plant seeds..."
    private static readonly TimeSpan HarvestResultTime  = TimeSpan.FromSeconds(0.75);
    private static readonly TimeSpan RecentlyWatered    = TimeSpan.FromMinutes(10); // no watering if watered this recently

    /// <param name="resuming">
    /// Carrying on after Pause, with the same summary: beds handled earlier in the run are skipped, notes aren't
    /// repeated, and a character already standing in the house's ward walks from there instead of teleporting.
    /// </param>
    public static void Enqueue(Plugin plugin, HarvestSummary summary, bool resuming = false)
    {
        var config = plugin.Configuration;
        var runner = plugin.Actions;

        // The logged-in character first (saves a log-in), then the rest in list order.
        var current  = Garden.CurrentCharacter(config);
        var rotation = config.Characters.Where(c => c.InRotation).ToList();
        if (current != null && rotation.Remove(current))
            rotation.Insert(0, current);


        // A character whose beds were all done by Start Harvest in the last 2 hours (e.g. before a crash) isn't
        // logged in to at all.
        // Resuming after a pause: the same summary already has these notes (or the character was done in this
        // run, which isn't news), so they're not added again.
        var done = rotation.Where(c => CharacterDone(c, summary)).ToList();
        foreach (var character in done)
        {
            rotation.Remove(character);
            if (!resuming)
                summary.Notes.Add($"{character.DisplayName()}: all beds were done by Start Harvest in the last "
                                + $"{DoneRecentlyWindow.TotalHours} hours; skipped.");
        }

        for (var i = 0; i < rotation.Count; ++i)
        {
            var character = rotation[i];
            if (!(i == 0 && character == current))
                LogInAction.Enqueue(runner, character);
            EnqueueCharacter(runner, config, character, summary, resuming);
        }

        runner.Enqueue("Finishing the harvest", () =>
        {
            YesAlreadyIpc.RestoreGardening(); // switched off by Plugin.StartHarvest
            summary.Finish();
            Plugin.ChatGui.Print($"[HarvestProg] {summary.ChatLine()}");
            plugin.ShowHarvestSummary(summary);
            return true;
        });
    }

    /// <summary>Once the character is logged in: picks their houses and queues the trip to each.</summary>
    private static void EnqueueCharacter(ActionRunner runner, Configuration config, CharacterEntry character, HarvestSummary summary,
                                         bool resuming)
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

            foreach (var house in character.Houses.Where(h => !resuming && h.Patches.Any(p => !p.IsFullyRegistered())))
                summary.Notes.Add($"{character.DisplayName()}: {house.DisplayName()} has garden patches that aren't registered; "
                                + "run Scan crops there (they're skipped until then).");

            var houses = character.Houses.Where(h => h.Patches.Any(p => p.IsFullyRegistered())).ToList();
            if (houses.Count == 0)
            {
                if (!resuming)
                    summary.Notes.Add($"{character.DisplayName()}: no house with registered garden patches; skipped.");
                return true;
            }

            // Houses whose beds were all done in the last 2 hours (or earlier in this run) aren't travelled to.
            foreach (var house in houses.Where(h => HouseDone(h, summary)).ToList())
            {
                houses.Remove(house);
                if (!resuming)
                    summary.Notes.Add($"{character.DisplayName()}: {house.DisplayName()} was done by Start Harvest in the last "
                                    + $"{DoneRecentlyWindow.TotalHours} hours; skipped.");
            }

            runner.InsertAfterCurrent(() =>
            {
                foreach (var house in houses)
                    EnqueueHouse(runner, config, character, house, summary, resuming);
            });
            return true;
        });
    }

    /// <summary>
    /// Beds Start Harvest finished without problems this recently are skipped, so a run restarted after a crash
    /// or an interruption carries on where it stopped. Beds that had a problem are always looked at again.
    /// </summary>
    private static readonly TimeSpan DoneRecentlyWindow = TimeSpan.FromHours(2);

    private static bool DoneRecently(CropPlot plot)
        => plot.LastHarvestRun is { } done && DateTime.UtcNow - done < DoneRecentlyWindow;

    /// <summary>
    /// Nothing more to do for this bed in this run: done recently, or already handled earlier in this same run
    /// (before a pause), even if it had a problem. A paused run picks up from the bed after that.
    /// </summary>
    private static bool Done(CropPlot plot, HarvestSummary summary)
        => DoneRecently(plot) || summary.Handled.Contains(plot);

    private static bool PatchDone(GardenPatch patch, HarvestSummary summary)
        => patch.Plots.Count > 0 && patch.Plots.All(p => Done(p, summary));

    private static bool HouseDone(HouseEntry house, HarvestSummary summary)
        => house.Patches.Where(p => p.IsFullyRegistered()).All(p => PatchDone(p, summary));

    private static bool CharacterDone(CharacterEntry character, HarvestSummary summary)
    {
        var houses = character.Houses.Where(h => h.Patches.Any(p => p.IsFullyRegistered())).ToList();
        return houses.Count > 0 && houses.All(h => HouseDone(h, summary));
    }

    /// <summary>True when standing outside in the house's ward, on its world (if known).</summary>
    private static bool IsAtHouse(HouseEntry house)
        => Garden.TryGetCurrentWard(out var district, out var ward)
        && district.Name == house.District
        && ward + 1 == house.Ward
        && (house.WorldId == 0 || Plugin.PlayerState.CurrentWorld.RowId == house.WorldId);

    /// <summary>
    /// Travels to the house, then queues the walk to and tending of each registered patch.
    /// Teleports straight to the estate (the game's own Teleport list has an entry for each estate the character
    /// owns, belongs to or shares). Lifestream's address travel is the fallback: when on another world (it changes
    /// world first), when the Teleport list has no entry for the house, or when the teleport doesn't happen.
    /// </summary>
    private static void EnqueueHouse(ActionRunner runner, Configuration config, CharacterEntry character, HouseEntry house, HarvestSummary summary,
                                     bool resuming)
    {
        var result    = summary.For(character.DisplayName(), house.DisplayName());
        var mode      = Travel.None;
        var started   = DateTime.MinValue;
        var seenBusy  = false; // Lifestream said it's busy / the teleport cast or zoning started
        DateTime? travelWaitSince = null; // waiting for the character to be in the world
        var startedAtHouse = false;        // already in the house's ward when the travel began
        DateTime? idleSince = null;
        DateTime? arrivedSince = null;     // teleport: standing in the house's ward, in the world, since

        bool Arrived(bool byTeleport = false)
        {
            runner.InsertAfterCurrent(() =>
            {
                if (byTeleport && config.StepForwardAfterTeleport > 0f)
                    EnqueueStepForward(runner, TimeSpan.FromSeconds(config.StepForwardAfterTeleport));
                var houseVisit = ScanCropsAction.BeginWalking();
                foreach (var patch in house.Patches.Where(p => p.IsFullyRegistered() && !PatchDone(p, summary)))
                {
                    ScanCropsAction.EnqueueWalk(runner, config, house, patch, houseVisit);
                    EnqueueTend(runner, config, house, patch, result, summary);
                }
            });
            return true;
        }

        void StartLifestream(DateTime now)
        {
            var district = HousingDistricts.All.FirstOrDefault(d => d.Name == house.District);
            var world    = HouseWorld(house);
            Plugin.Log.Information($"Travelling to {house.DisplayName()} with Lifestream (world {world}).");
            LifestreamIpc.GoToHousingAddress(world, district, house.Ward, house.Plot);
            mode      = Travel.Lifestream;
            started   = now;
            seenBusy  = false;
            idleSince = null;
        }

        runner.Enqueue($"Travelling to {house.DisplayName()}", () =>
        {
            var now = DateTime.UtcNow;
            if (mode == Travel.None)
            {
                // Nothing that uses the game's UI until the character is standing in the world (right after a
                // log-in or a zone change the Teleport list isn't set up yet, and reading it crashed the game).
                if (!LogInAction.IsInWorld())
                {
                    travelWaitSince ??= now;
                    if (now - travelWaitSince > TimeSpan.FromMinutes(1))
                    {
                        result.Skipped.Add("The character never finished loading in; the whole house was skipped.");
                        return true;
                    }
                    return false;
                }

                // Already in the house's ward: with "Always teleport to the house first" (default) it still
                // teleports, so every house starts from the estate's entrance; otherwise it walks from here.
                // Resuming after a pause there: it was already at this house, so no teleport back to the gate.
                startedAtHouse = IsAtHouse(house);
                if (startedAtHouse && (!config.TeleportToHouseFirst || resuming))
                    return Arrived();

                if (house.WorldId == 0)
                    Plugin.Log.Warning($"{house.DisplayName()}: world unknown, assuming the home world.");

                // Estates can only be teleported to on their own world; Lifestream changes world first.
                if (Plugin.PlayerState.CurrentWorld.RowId == HouseWorld(house) && TryTeleportToEstate(house))
                {
                    mode    = Travel.Teleport;
                    started = now;
                    return false;
                }

                if (startedAtHouse)
                {
                    Plugin.Log.Warning($"Couldn't teleport to {house.DisplayName()}; already in its ward, so walking from here.");
                    return Arrived();
                }

                StartLifestream(now);
                return false;
            }

            var zoning = Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51];

            if (mode == Travel.Teleport)
            {
                if (Plugin.Condition[ConditionFlag.Casting] || zoning)
                {
                    seenBusy = true;
                    return false;
                }

                // Arrived. When it started in the ward already, only once the teleport has actually happened
                // (the cast / loading screen was seen), or it would count as arrived before the cast even began.
                // And only once the character has been standing in the world for TeleportSettle: right after the
                // cast ends there's a moment before the loading screen starts, and right after the loading screen
                // the character is still appearing. Either used to count as arrived.
                if (IsAtHouse(house) && (seenBusy || !startedAtHouse) && LogInAction.IsInWorld())
                {
                    arrivedSince ??= now;
                    if (now - arrivedSince >= TeleportSettle)
                        return Arrived(byTeleport: true);
                    return false;
                }
                arrivedSince = null;

                // The teleport never started (interrupted, can't teleport right now...) or didn't end up there.
                if ((!seenBusy && now - started > TeleportStartTimeout) || now - started > TeleportTimeout)
                {
                    if (IsAtHouse(house))
                    {
                        Plugin.Log.Warning($"Teleport to {house.DisplayName()} didn't happen; already in its ward, so walking from here.");
                        return Arrived();
                    }

                    Plugin.Log.Warning($"Teleport to {house.DisplayName()} didn't get there; using Lifestream instead.");
                    StartLifestream(now);
                }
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

            if (zoning)
                return false;

            if (IsAtHouse(house))
                return Arrived();

            idleSince ??= now;
            if (now - idleSince < ArrivalGrace && now - started < TravelTimeout)
                return false;

            result.Skipped.Add("Couldn't get there (teleport and Lifestream both failed); the whole house was skipped.");
            Plugin.Log.Warning($"Travel to {house.DisplayName()} failed; skipping it.");
            return true;
        });
    }

    private enum Travel { None, Teleport, Lifestream }

    /// <summary>
    /// Right after a teleport to the estate the character stands at its entrance, facing the house. This walks it
    /// straight forward for 'duration', through the gate, before vNavmesh plans anything. vNavmesh's mesh can
    /// wrongly block the gate (e.g. a collision pillar that isn't there in the game), but a straight line given
    /// to "Path.MoveTo" is just walked, without looking at the mesh: the same as holding the forward key.
    /// The game's rotation 0 faces +Z, so forward is (sin r, 0, cos r).
    /// </summary>
    private static void EnqueueStepForward(ActionRunner runner, TimeSpan duration)
    {
        var started = DateTime.MinValue;
        runner.Enqueue("Walking through the estate's gate", () =>
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null || LogInAction.IsTeleporting())
                return false;

            var now = DateTime.UtcNow;
            if (started == DateTime.MinValue)
            {
                started = now;
                var forward = new System.Numerics.Vector3(MathF.Sin(player.Rotation), 0f, MathF.Cos(player.Rotation));
                var ahead   = player.Position + forward * 50f; // far enough that it's never reached in time
                Plugin.Log.Information($"Walking forward from {player.Position} for {duration.TotalSeconds:F1}s (facing {player.Rotation:F2}).");
                NavmeshIpc.MoveTo(new List<System.Numerics.Vector3> { ahead });
                return false;
            }

            if (now - started < duration)
                return false;

            NavmeshIpc.Stop();
            return true;
        });
    }

    /// <summary>The house's world, or the home world if it isn't known yet (estates are on the home world).</summary>
    private static uint HouseWorld(HouseEntry house)
        => house.WorldId != 0 ? house.WorldId : Plugin.PlayerState.HomeWorld.RowId;

    /// <summary>
    /// Starts a teleport to the house's estate from the game's Teleport list (what clicking it in the Teleport
    /// window does; costs gil the same way). False if the list has no entry for it or the game refused.
    /// </summary>
    private static bool TryTeleportToEstate(HouseEntry house)
    {
        // Same check as before starting to travel: the Teleport list only exists once the character is in the world.
        if (!LogInAction.IsInWorld())
            return false;

        var telepo = Telepo.Instance();
        if (telepo == null)
            return false;

        telepo->UpdateAetheryteList();
        foreach (var info in telepo->TeleportList)
        {
            var id = info.HouseId;
            if (id.Id == 0 || id.Id == ulong.MaxValue || id.IsApartment
             || !HousingDistricts.TryGet(id.TerritoryTypeId, out var district)
             || district.Name != house.District || id.WardIndex + 1 != house.Ward || id.PlotIndex + 1 != house.Plot)
                continue;

            var ok = telepo->Teleport(info.AetheryteId, info.SubIndex);
            Plugin.Log.Information($"Teleporting to {house.DisplayName()} ({info.EstateType}, aetheryte {info.AetheryteId}/{info.SubIndex}, "
                                 + $"{info.GilCost} gil): {(ok ? "started" : "refused")}.");
            return ok;
        }

        Plugin.Log.Information($"{house.DisplayName()} isn't in the Teleport list.");
        return false;
    }

    private enum BedState { Start, Interact, WaitMenu, ApproachCloser, AfterChoice, Planting, Fertilizing, Close }

    private enum Choice { None, Harvest, Plant, Fertilize, Tend, Remove }

    private enum Phase { WaitWindow, WaitConfirm, WaitDone }

    /// <summary>What has been done to (or tried on) the current bed, so each action happens at most once per visit.</summary>
    private sealed class BedVisit
    {
        public bool Harvested, PlantTried, FertilizeTried, Watered, Removed, DidSomething;
        public int  Interactions;
        public uint Seed, Soil; // what to plant if the bed ends up empty
    }

    /// <summary>
    /// Works through every bed of the patch. Each bed is a loop: interact, read the crop menu, do the next thing
    /// the bed needs, interact again... until there's nothing left:
    ///   ripe -> harvest -> (now empty) plant -> fertilize -> water
    ///   growing -> fertilize -> water;  withered -> remove -> plant -> fertilize -> water;  empty -> plant -> ...
    /// Harvest Locked beds are only fertilized and watered while growing, never harvested / removed / planted.
    /// </summary>
    private static void EnqueueTend(ActionRunner runner, Configuration config, HouseEntry house, GardenPatch patch, HarvestSummary.HouseResult result,
                                    HarvestSummary summary)
    {
        var state      = BedState.Start;
        var stateSince = DateTime.MinValue;
        var phase      = Phase.WaitWindow;
        var phaseSince = DateTime.MinValue;
        var queue      = new Queue<(int Plot, ulong EntityId)>();
        (int Plot, ulong EntityId) current = default;
        var visit      = new BedVisit();
        var bedDone    = false;
        var skippedAtBedStart = 0; // result.Skipped.Count when the current bed started
        var hasCurrent = false;    // a bed has been started (current is set)
        var tries      = 0;
        var choice     = Choice.None;
        var lastClick  = DateTime.MinValue;
        DateTime? quietSince = null;
        DateTime? menuSince  = null; // when the crop menu was first seen this try
        var holdUntil = DateTime.MinValue;           // no interacting before this (e.g. planting animation)
        DateTime? plantWindowSince = null;           // when the planting window was first seen
        (InventoryType Type, uint Slot)? soilSlot = null, seedSlot = null;
        var plantStep = 0;
        var approach   = new Approach();

        void SetState(BedState next)
        {
            state      = next;
            stateSince = DateTime.UtcNow;
            quietSince = null;
        }

        void SetPhase(Phase next)
        {
            phase      = next;
            phaseSince = DateTime.UtcNow;
            plantWindowSince = null;
        }

        string Bed() => $"{patch.Name} bed {current.Plot + 1}";
        CropPlot Plot() => patch.Plots[current.Plot];

        // True when the bed needs no watering (done this visit, or watered in the last 10 minutes), so after
        // fertilizing there's nothing left to do and the bed needn't be looked at again.
        bool WateringDone()
            => visit.Watered || (Plot().LastTended is { } tended && DateTime.UtcNow - tended < RecentlyWatered);

        // Ends this bed's visit: close what's open, then go on with the next bed.
        void FinishBed()
        {
            if (!visit.DidSomething)
                ++result.Untouched;
            bedDone = true;
            SetState(BedState.Close);
        }

        // Moves on to the next bed, or finishes the patch.
        bool NextBed()
        {
            // The bed before this one is handled for this run (done or listed): a resumed run skips it.
            if (hasCurrent)
                summary.Handled.Add(Plot());
            hasCurrent = queue.Count > 0;

            if (queue.Count == 0)
                return true;

            current = queue.Dequeue();
            visit   = new BedVisit();
            bedDone = false;
            skippedAtBedStart = result.Skipped.Count;
            tries   = 0;
            choice  = Choice.None;
            approach.Reset();
            SetState(BedState.Interact);
            return false;
        }

        runner.Enqueue($"Tending {patch.Name} of {house.DisplayName()}", () =>
        {
            // Nothing while a teleport is still casting or loading.
            if (LogInAction.IsTeleporting())
                return false;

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
                    var recent = 0;
                    for (var i = 0; i < beds.Count && i < patch.Plots.Count; ++i)
                    {
                        if (Done(patch.Plots[i], summary))
                            ++recent;
                        else
                            queue.Enqueue((i, beds[i].EntityId));
                    }

                    if (recent > 0)
                        Plugin.Log.Information($"{patch.Name}: {recent} bed(s) done by Start Harvest in the last {DoneRecentlyWindow.TotalHours} hours; skipping them.");
                    return NextBed();
                }

                case BedState.Interact:
                {
                    // Wait until the previous menu / dialogue is really gone.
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

                    if (++visit.Interactions > MaxInteractionsPerBed)
                    {
                        result.Skipped.Add($"{Bed()}: kept needing something after {MaxInteractionsPerBed} tries; check it by hand.");
                        FinishBed();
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
                    // "Unable to execute action from this location" (too far) or "You must be within the estate"
                    // (standing outside its fence): walk closer to the bed. When outside, approach it from the
                    // estate's side (towards its map marker), not from where the character stands.
                    var outsideEstate = InteractionErrors.OutsideEstateSince(stateSince);
                    if (InteractionErrors.TooFarSince(stateSince) || outsideEstate)
                    {
                        var bed        = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == current.EntityId);
                        var standingAt = Plugin.ObjectTable.LocalPlayer?.Position ?? default;
                        if (outsideEstate && bed != null && Garden.MarkerOf(Garden.PlotAt(bed.Position)) is { } inside)
                            standingAt = inside;
                        if (bed == null || !approach.Start(bed.Position, standingAt))
                        {
                            result.Skipped.Add($"{Bed()}: still out of reach after walking closer, so it was skipped.");
                            FinishBed();
                            return false;
                        }

                        --visit.Interactions; // walking closer isn't a try
                        SetState(BedState.ApproachCloser);
                        return false;
                    }

                    // The crop status dialogue ("<crop> / This crop is doing well.") can come first: click it on.
                    // The game is responding, so the wait for the menu starts over.
                    if (ScanCropsAction.AdvanceDialogue(ref lastClick))
                    {
                        stateSince = now;
                        menuSince  = null;
                        return false;
                    }

                    // The menu can show up before its options are filled in: wait until it has been on screen for
                    // a moment and has options this knows, then pick.
                    if (ScanCropsAction.IsVisible(CropMenu))
                    {
                        menuSince ??= now;
                        if (now - menuSince >= MenuSettle && Choose(lastTry: now - menuSince > MenuTimeout))
                            menuSince = null;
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
                        FinishBed();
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
                    return AfterChoice(now);

                case BedState.Planting:
                    return Planting(now);

                case BedState.Fertilizing:
                    return Fertilizing(now);

                case BedState.Close:
                {
                    // Close whatever is still open (menu, planting window, harvest window, dialogue), then go on.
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
                    if (now - quietSince < SettleTime || now < holdUntil)
                        return false;

                    if (bedDone)
                    {
                        // Finished without anything listed for it: remember, so a run restarted within
                        // DoneRecentlyWindow (after a crash or an interruption) skips this bed.
                        if (result.Skipped.Count == skippedAtBedStart)
                        {
                            Plot().LastHarvestRun = now;
                            config.Save();
                        }
                        return NextBed();
                    }

                    // Something was done: look at the bed again for the next thing it needs.
                    tries = 0;
                    SetState(BedState.Interact);
                    return false;
                }
            }

            return false;
        });

        // Reads the crop menu's options and picks the next thing this bed needs (or finishes the bed).
        // Returns false (try again next frame) while the menu has no options this knows yet, unless lastTry.
        bool Choose(bool lastTry)
        {
            var plot    = Plot();
            var addon   = Plugin.GameGui.GetAddonByName<AddonSelectString>(CropMenu);
            if (addon == null)
                return false;

            var options = new List<string>();
            for (var i = 0; i < addon->PopupMenu.PopupMenu.EntryCount; ++i)
                options.Add(addon->PopupMenu.PopupMenu.EntryNames[i].ToString());

            int Find(string option) => options.FindIndex(o => o.Equals(option, StringComparison.OrdinalIgnoreCase));
            var harvest   = Find(HarvestOption);
            var plant     = Find(PlantOption);
            var fertilize = Find(FertilizeOption);
            var tend      = Find(TendOption);
            var remove    = Find(RemoveOption);

            if (harvest < 0 && plant < 0 && tend < 0 && remove < 0)
            {
                if (!lastTry)
                    return false;

                Plugin.Log.Warning($"{Bed()}: the crop menu had no known options [{string.Join(", ", options)}].");
                result.Skipped.Add($"{Bed()}: its menu didn't show the usual options, so it was skipped.");
                FinishBed();
                return true;
            }

            Plugin.Log.Information($"{Bed()}: menu options [{string.Join(", ", options)}].");

            // What to plant if this bed is (or becomes) empty: the picked "Next" ones, otherwise what's in it now.
            // Decided while looking at the bed, before a harvest empties it (the stored seed survives the harvest).
            if (visit.Seed == 0 || visit.Soil == 0)
            {
                visit.Seed = plot.NextSeedItemId != 0 ? plot.NextSeedItemId : plot.SeedItemId;
                visit.Soil = plot.NextSoilItemId != 0 ? plot.NextSoilItemId : plot.SoilItemId;
            }

            int Pick(int index, Choice what)
            {
                choice = what;
                return index;
            }

            var pick = -1;
            if (harvest >= 0)
            {
                // Fully grown. A Harvest Locked plot is left alone entirely.
                if (plot.Locked || visit.Harvested)
                    pick = -1;
                else if (Items.FreeInventorySlots() == 0)
                    result.Skipped.Add($"{Bed()}: ready to harvest, but the inventory is full.");
                else
                    pick = Pick(harvest, Choice.Harvest);
            }
            else if (plant >= 0)
            {
                // Empty ("There is nothing in this bed.").
                if (plot.Locked)
                    result.Skipped.Add($"{Bed()}: empty, but Harvest Locked; plant it by hand.");
                else if (!visit.PlantTried)
                    pick = Pick(plant, Choice.Plant);
            }
            else if (tend >= 0)
            {
                // Growing (locked or not): fertilize, then water.
                if (fertilize >= 0 && !visit.FertilizeTried)
                {
                    visit.FertilizeTried = true;
                    if (Items.CountInInventory(Items.FishMealId) > 0)
                        pick = Pick(fertilize, Choice.Fertilize);
                    else if (!summary.Notes.Contains(NoFishmealNote))
                        summary.Notes.Add(NoFishmealNote);
                }

                // Tended in the last 10 minutes (by hand or an earlier run): no need again. Planting doesn't count.
                var recentlyWatered = plot.LastTended is { } tended && DateTime.UtcNow - tended < RecentlyWatered;
                if (recentlyWatered && !visit.Watered)
                    Plugin.Log.Information($"{Bed()}: tended {(DateTime.UtcNow - plot.LastTended!.Value).TotalMinutes:0.#} min ago; skipping watering.");

                if (pick < 0 && !visit.Watered && !recentlyWatered)
                    pick = Pick(tend, Choice.Tend);
            }
            else if (remove >= 0)
            {
                // Withered: only "Remove Crop" is offered.
                if (plot.Locked)
                    result.Skipped.Add($"{Bed()}: withered, but Harvest Locked; remove it by hand.");
                else if (!visit.Removed)
                    pick = Pick(remove, Choice.Remove);
            }

            if (pick < 0)
            {
                FinishBed();
                return true;
            }

            ((AtkUnitBase*)addon)->FireCallbackInt(pick);
            visit.DidSomething = true;
            SetPhase(Phase.WaitWindow);
            SetState(choice switch
            {
                Choice.Plant     => BedState.Planting,
                Choice.Fertilize => BedState.Fertilizing,
                _                => BedState.AfterChoice,
            });
            return true;
        }

        // Harvest / Tend / Remove: wait until the game is done (answering yes to a confirmation), then count it.
        bool AfterChoice(DateTime now)
        {
            if (ScanCropsAction.IsVisible(Confirmation))
            {
                if (now - lastClick > TimeSpan.FromMilliseconds(500))
                {
                    lastClick = now;
                    Plugin.GameGui.GetAddonByName<AtkUnitBase>(Confirmation)->FireCallbackInt(0);
                }
                return false;
            }

            // After a harvest the game shows what was obtained; close it once it's had a moment on screen.
            if (ScanCropsAction.IsVisible(HarvestResult) && now - stateSince > HarvestResultTime)
                LogInAction.CloseOpenMenus();

            var busy = ScanCropsAction.AdvanceDialogue(ref lastClick)
                     | ScanCropsAction.IsVisible(CropMenu)
                     | ScanCropsAction.IsVisible(HarvestResult)
                     | LogInAction.IsBusy();
            if (busy)
            {
                quietSince = null;
                if (now - stateSince > ChoiceTimeout)
                {
                    result.Skipped.Add($"{Bed()}: \"{choice}\" didn't finish; check it by hand.");
                    FinishBed();
                }
                return false;
            }

            quietSince ??= now;
            if (now - quietSince < SettleTime)
                return false;

            var plot = Plot();
            switch (choice)
            {
                case Choice.Harvest:
                    ++result.Harvested;
                    visit.Harvested = true;
                    plot.Stage      = PlantStage.Empty;
                    break;
                case Choice.Tend:
                    ++result.Watered;
                    visit.Watered = true;
                    bedDone       = true; // watering is always the last thing a bed needs: no final look
                    break;
                case Choice.Remove:
                    ++result.Removed;
                    visit.Removed = true;
                    break;
            }

            config.Save();
            SetState(BedState.Close);
            return false;
        }

        // "Plant Seeds" opens the Gardening window (HousingGardening) with two slots, soil and seed. Clicking a slot
        // puts the inventory into "pick an item" mode, like "Fertilize Crop" does, and the picked item goes to the
        // planting agent's inventory callback. So, one step at a time (each logged to /xllog with the agent state):
        //   1. hand the soil over, 2. hand the seed over (the same callback that works for fertilizing);
        //   3. if the agent didn't take them that way, fill in its selected items directly;
        //   4. confirm, and answer "yes" to the game's "Prepare the bed with <soil> and <seed>?" (what it names
        //      is logged).
        bool Planting(DateTime now)
        {
            var plot  = Plot();
            var agent = AgentHousingPlant.Instance();

            // "You plant seeds in the ..." already came (CropWatcher records it): the bed is planted, whoever
            // filled in the Gardening window. Another plugin (e.g. YesAlready / Pandora's Box) can finish it before
            // this even sees the window, which used to be reported as "the Gardening window didn't open".
            if (phase != Phase.WaitDone && plot.Stage == PlantStage.Growing && plot.LastWatered >= stateSince)
            {
                Plugin.Log.Information($"{Bed()}: planted (the Gardening window was completed without this plugin).");
                plot.SeedItemId = visit.Seed != 0 ? visit.Seed : plot.SeedItemId;
                plot.SoilItemId = visit.Soil != 0 ? visit.Soil : plot.SoilItemId;
                visit.PlantTried = true;
                ++result.Planted;
                holdUntil = now + PlantAnimation;
                config.Save();
                SetState(BedState.Close);
                return false;
            }
            switch (phase)
            {
                case Phase.WaitWindow:
                {
                    if (!ScanCropsAction.IsVisible(PlantingMenu))
                    {
                        plantWindowSince = null;
                        if (now - phaseSince > WindowTimeout)
                            FailPlanting("the Gardening window didn't open");
                        return false;
                    }

                    // The window is up; give the game a moment to set it up.
                    plantWindowSince ??= now;
                    if (now - plantWindowSince < PlantSettle)
                        return false;

                    visit.PlantTried = true;
                    if (visit.Soil == 0 || visit.Seed == 0)
                    {
                        FailPlanting("no seed / soil known for it; pick a Next Seed and Next Soil in its Garden Patch window");
                        return false;
                    }

                    soilSlot = FindInMainInventory(visit.Soil);
                    seedSlot = FindInMainInventory(visit.Seed);
                    if (soilSlot == null || seedSlot == null)
                    {
                        FailPlanting($"{Items.Name(soilSlot == null ? visit.Soil : visit.Seed)} isn't in the main inventory");
                        return false;
                    }

                    plantStep = 0;
                    SetPhase(Phase.WaitConfirm);
                    return false;
                }

                case Phase.WaitConfirm:
                {
                    if (!ScanCropsAction.IsVisible(Confirmation))
                    {
                        // One step every PlantStepWait, so the game can take each item in.
                        if (now - phaseSince < PlantStepWait)
                            return false;

                        switch (plantStep)
                        {
                            case 0:
                                LogAgent(agent, $"planting: handing over {Items.Name(visit.Soil)} ({soilSlot!.Value.Type} #{soilSlot.Value.Slot})");
                                agent->InventoryContextEvent.HandleCallback(soilSlot.Value.Slot, soilSlot.Value.Type, 0, 0);
                                break;
                            case 1:
                                LogAgent(agent, $"planting: handing over {Items.Name(visit.Seed)} ({seedSlot!.Value.Type} #{seedSlot.Value.Slot})");
                                agent->InventoryContextEvent.HandleCallback(seedSlot.Value.Slot, seedSlot.Value.Type, 0, 0);
                                break;
                            case 2:
                            {
                                LogAgent(agent, "planting: after handing both over");
                                if (!HasSelected(agent, visit.Soil) || !HasSelected(agent, visit.Seed))
                                {
                                    // The callback didn't fill the slots: put them in directly.
                                    var soilItem = FindSelectable(agent, visit.Soil) ?? AsSelected(soilSlot!.Value, visit.Soil);
                                    var seedItem = FindSelectable(agent, visit.Seed) ?? AsSelected(seedSlot!.Value, visit.Seed);
                                    agent->SelectedItems[0]  = soilItem;
                                    agent->SelectedItems[1]  = seedItem;
                                    agent->SelectedItems2[0] = soilItem;
                                    agent->SelectedItems2[1] = seedItem;
                                    LogAgent(agent, "planting: filled the selected items directly");
                                }

                                agent->ConfirmSeedAndSoilSelection();
                                break;
                            }
                            default:
                                // Waited PlantStepWait * (ConfirmSteps) for the question after confirming.
                                if (plantStep < 2 + ConfirmSteps)
                                    break;

                                LogAgent(agent, "planting: no confirmation, gave up");
                                FailPlanting("the game didn't ask to confirm the seed and soil");
                                return false;
                        }

                        ++plantStep;
                        phaseSince = now;
                        return false;
                    }

                    // "Prepare the bed with <soil> and <seeds>?": always Yes. Whether it named the soil and seed
                    // meant is only logged (the text can carry formatting that a plain comparison misses).
                    var text  = ConfirmationText();
                    var named = Normalized(text).Contains(Normalized(Items.Name(visit.Soil)))
                             && Normalized(text).Contains(Normalized(Items.Name(visit.Seed)));
                    Plugin.Log.Information($"{Bed()}: planting confirmation \"{text}\" -> yes"
                                         + (named ? "." : $" (expected {Items.Name(visit.Soil)} and {Items.Name(visit.Seed)})."));

                    Plugin.GameGui.GetAddonByName<AtkUnitBase>(Confirmation)->FireCallbackInt(0);
                    SetPhase(Phase.WaitDone);
                    return false;
                }

                case Phase.WaitDone:
                {
                    // CropWatcher records "You plant seeds in the ..." (stage, watered time, Next -> Current).
                    if (plot.Stage == PlantStage.Growing && plot.LastWatered >= phaseSince)
                    {
                        plot.SeedItemId = visit.Seed;
                        plot.SoilItemId = visit.Soil;
                        ++result.Planted;
                        config.Save();
                        holdUntil = now + PlantAnimation; // let the planting animation finish before the next interaction
                        SetState(BedState.Close);
                        return false;
                    }

                    if (now - phaseSince > DoneTimeout)
                        FailPlanting("planting wasn't confirmed by the game");
                    return false;
                }
            }

            return false;
        }

        void FailPlanting(string why)
        {
            visit.PlantTried = true;
            result.Skipped.Add($"{Bed()}: couldn't plant: {why}. Plant it by hand.");
            Plugin.Log.Warning($"{Bed()}: couldn't plant: {why}.");
            SetState(BedState.Close); // closes the planting window; the bed is looked at once more
        }

        // "Fertilize Crop": the game offers the fertilizers in the inventory through the same planting agent.
        // Fish Meal is picked there; "You fertilize the crop." confirms it.
        bool Fertilizing(DateTime now)
        {
            var plot     = Plot();
            var agent    = AgentHousingPlant.Instance();
            var fishmeal = Items.FishMealId;

            // "This crop has already been sufficiently fertilized.": nothing to do, go on to watering.
            // Not a problem, so it isn't listed in the summary.
            if (InteractionErrors.AlreadyFertilizedSince(stateSince))
            {
                Plugin.Log.Information($"{Bed()}: already sufficiently fertilized; skipping fertilizing.");
                bedDone = WateringDone();
                SetState(BedState.Close);
                return false;
            }
            switch (phase)
            {
                case Phase.WaitWindow:
                {
                    // "Fertilize Crop" puts the inventory into "pick an item" mode (no window of its own opens).
                    // Clicking an item there hands it to the planting agent's inventory callback, so Fish Meal's
                    // slot is handed over the same way. Give the game a moment to enter that mode first.
                    if (now - phaseSince < AgentSettle)
                        return false;

                    var slot = FindInMainInventory(fishmeal);
                    if (slot == null)
                    {
                        FailFertilizing(agent, "no Fish Meal in the inventory");
                        return false;
                    }

                    Plugin.Log.Information($"{Bed()}: fertilizing with Fish Meal from {slot.Value.Type} #{slot.Value.Slot} "
                                         + $"(plant agent state {agent->State}).");
                    agent->InventoryContextEvent.HandleCallback(slot.Value.Slot, slot.Value.Type, 0, 0);
                    SetPhase(Phase.WaitDone);
                    return false;
                }

                case Phase.WaitDone:
                {
                    // A confirmation, if the game asks one, is only answered yes when it's about Fish Meal.
                    if (ScanCropsAction.IsVisible(Confirmation) && now - lastClick > TimeSpan.FromMilliseconds(500))
                    {
                        lastClick = now;
                        var text = ConfirmationText();
                        var yes  = text.Contains(Items.Name(fishmeal), StringComparison.OrdinalIgnoreCase);
                        Plugin.Log.Information($"{Bed()}: fertilizing confirmation \"{text}\" -> {(yes ? "yes" : "no")}.");
                        Plugin.GameGui.GetAddonByName<AtkUnitBase>(Confirmation)->FireCallbackInt(yes ? 0 : 1);
                        return false;
                    }

                    // CropWatcher records "You fertilize the crop.".
                    if (plot.LastFertilized >= phaseSince)
                    {
                        ++result.Fertilized;
                        config.Save();
                        bedDone = WateringDone(); // nothing left after this, so no final look at the bed
                        SetState(BedState.Close);
                        return false;
                    }

                    if (now - phaseSince > DoneTimeout)
                        FailFertilizing(agent, "it wasn't confirmed by the game");
                    return false;
                }
            }

            return false;
        }

        void FailFertilizing(AgentHousingPlant* agent, string why)
        {
            // Leave the game's "pick a fertilizer" mode, then carry on (watering is still done).
            agent->HandleClose();
            result.Skipped.Add($"{Bed()}: couldn't fertilize: {why}. Fertilize it by hand.");
            Plugin.Log.Warning($"{Bed()}: couldn't fertilize: {why}.");
            SetState(BedState.Close);
        }

        void LogAgent(AgentHousingPlant* agent, string what)
        {
            var offered = new List<string>();
            for (var i = 0; i < agent->SelectableItemCount && i < agent->SelectableItems.Length; ++i)
            {
                var item = agent->SelectableItems[i];
                offered.Add($"{Items.Name(ItemIdAt(item.InventoryType, item.InventorySlot))} ({item.InventoryType} #{item.InventorySlot})");
            }

            var selected = new List<string>();
            foreach (var item in agent->SelectedItems)
                selected.Add(item.ItemId == 0 ? "-" : $"{Items.Name(item.ItemId)} ({item.InventoryType} #{item.InventorySlot})");

            Plugin.Log.Information($"{Bed()}: {what}: plant agent state {agent->State}, plot type {agent->PlotType}, "
                                 + $"offers [{string.Join(", ", offered)}], selected [{string.Join(", ", selected)}].");
        }
    }

    /// <summary>The planting agent's offered item that is itemId, as a "selected item", or null if it isn't offered.</summary>
    private static AgentHousingPlant.SelectedItem? FindSelectable(AgentHousingPlant* agent, uint itemId)
    {
        if (itemId == 0)
            return null;

        for (var i = 0; i < agent->SelectableItemCount && i < agent->SelectableItems.Length; ++i)
        {
            var item = agent->SelectableItems[i];
            if (ItemIdAt(item.InventoryType, item.InventorySlot) == itemId)
                return new AgentHousingPlant.SelectedItem { InventoryType = item.InventoryType, InventorySlot = item.InventorySlot, ItemId = itemId };
        }

        return null;
    }

    /// <summary>True if the planting agent has itemId among its selected items.</summary>
    private static bool HasSelected(AgentHousingPlant* agent, uint itemId)
    {
        foreach (var item in agent->SelectedItems)
            if (item.ItemId == itemId)
                return true;
        return false;
    }

    private static AgentHousingPlant.SelectedItem AsSelected((InventoryType Type, uint Slot) slot, uint itemId)
        => new() { InventoryType = slot.Type, InventorySlot = (ushort)slot.Slot, ItemId = itemId };

    /// <summary>The first main-inventory slot holding itemId (NQ or HQ), or null.</summary>
    private static (InventoryType Type, uint Slot)? FindInMainInventory(uint itemId)
    {
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var container = InventoryManager.Instance()->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; ++i)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId == itemId && item->Quantity > 0)
                    return (type, (uint)i);
            }
        }

        return null;
    }

    /// <summary>The item in an inventory slot (0 if empty).</summary>
    private static uint ItemIdAt(InventoryType type, ushort slot)
    {
        var container = InventoryManager.Instance()->GetInventoryContainer(type);
        if (container == null || slot >= container->Size)
            return 0;

        var item = container->GetInventorySlot(slot);
        return item == null ? 0 : item->ItemId;
    }

    /// <summary>The question of the yes / no confirmation that's open.</summary>
    /// <summary>Lower-case letters and digits only, for comparing game text loosely.</summary>
    private static string Normalized(string text)
        => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string ConfirmationText()
    {
        foreach (var value in Plugin.GameGui.GetAddonByName(Confirmation).AtkValues)
        {
            try
            {
                if (value.GetValue() is string { Length: > 0 } text)
                    return text;
            }
            catch (Exception)
            {
                // Unreadable value types are skipped.
            }
        }

        return string.Empty;
    }
}
