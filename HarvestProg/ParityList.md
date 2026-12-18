# HarvestProg — Parity List

Feature checklist for the HarvestProg Dalamud plugin. Tick items off (`[x]`) as they're built.

---

## 1. Enums / Static Data

- [x] **Seeds** — every seed available in FFXIV
- [x] **Spoil time** — how long each plant lasts before it spoils
- [x] **Soils** — every soil available in FFXIV
- [x] **Housing zones** — every housing zone, every plot, and which house size each plot is

---

## 2. Stored Data (JSON)

Saved per character, nested like this:

```
Character
└── House (incl. shared estates and FC houses)
    └── Garden Patch
        └── Crop
            ├── Plant stage (automatic)
            └── Last watered (timestamp)
```

- [ ] Settings can be set at each level: per house, per garden patch, per crop

---

## 3. Menus

### 3.1 Main Window

**Top-level buttons**

- [x] **"Start Harvest"** button
- [x] **"Abort Actions"** button
  - [x] Only appears while the plugin is executing a sequence of actions
  - [x] Right-aligned on the toolbar's line *(added)*
- [x] **"Running: <step>"** shown to the left of Abort Actions while actions run, instead of only as its tooltip *(added; "Paused at: <step>" while paused; long step names are cut short, full name in the tooltip)*
- [x] **"Pause"** button to the left of that, replaced by **"Resume"** while paused *(added; for Start Harvest, Scan crops and Log in)*
  - [x] Pause stops where it is (also vNavmesh and Lifestream) without an error; Resume starts the same run again with the same Harvest Summary and skips every bed this run already handled or Start Harvest did in the last 2 hours, so it carries on from the bed it was paused at (that bed is looked at again from the start)
  - [x] Resuming while still in that house's ward walks from there instead of teleporting back to the gate
  - [x] Start Harvest and the other actions can't start while paused; Abort Actions ends the paused run (with its recap)
- [x] Hide the **"Add current character"** button (keep the functionality behind it)
  - [x] The current character is added automatically, but only when they enter an estate where they can use the housing menu **and** it has valid garden patches

**Character list** — each character row has:

- [x] Highlight current character name *(the logged-in character's name is drawn in light blue)*
- [x] Change background panel of the character name to most urgent last-watered state color but with 50% opacity *(worst of any of their crops: red withered > yellow wilting > green healthy; no panel until a crop has watering data; hover the name to see it)*
- [x] Shorthand inventory count of fish meal (FM) *(shown after the name; live for the logged-in character, otherwise the count saved the last time they were logged in; "?" until then; item 7767, "Fish Meal")*
- [x] Shorthand inventory count of Grade 3 Thanalan topsoil (G3T) *(same as FM; hover the counts for details. Both are right-aligned on the character's row)*
- [x] Toggle: include in rotation
- [x] Button: log in to this character
- [x] Button: per-character configuration
  - [x] Hide manual addition of houses / garden patches

**House list** under each character (including shared estates and FC houses)

- [x] Button: **"Scan crops"**
  - [x] Walks to and checks every crop in the house *(see "Scan Crops" under Actions Performed)*
- [x] Limited to 4 houses: 1 FC, 1 personal, 2 shared estates
- [x] Populated automatically when the character enters a house where they can use the housing menu (once per house)

**Garden patch list** under each house

- [x] Limited by house size: Small = 1, Medium = 2, Large = 3
- [x] Populated automatically with every active garden patch found in the house (once per house)
- [x] Manual addition of garden patches removed

**Crop grid** for each garden patch (layouts below)

- [x] Populated automatically with every crop in the active garden patch list
- [x] Per-plot toggle: **Harvest Locked** — a locked plot can only be changed manually
- [x] Per-plot grid cell shows: active seed / soil, whether it's locked, and time since last watered
- [x] Per-plot outer ring is coloured by last-watered state:
  - 🟢 Green — healthy
  - 🟡 Yellow — wilting
  - 🔴 Red — withered

#### Garden patch layouts

| Patch size | Grid | Layout |
|---|---|---|
| 4-plot bed | 2×2 | <pre>x x<br>x x</pre> |
| 6-plot bed | 2×3 | <pre>x x x<br>x x x</pre> |
| 8-plot bed | 3×3, centre empty | <pre>x x x<br>x . x<br>x x x</pre> |

---

### 3.2 Garden Patch Window

- [x] Opens when a plot on the grid is clicked
- [x] Shows **Harvest Locked**
- [x] **Crop state** — shows the crop's current state
  - [x] Not a dropdown, since the value is read from the plant itself
- [x] **Current Soil** — in-game icon of the soil in the plot *(formerly "Active soil")*
  - [x] Defaults to **Grade 3 Thanalan Topsoil** *(the game never says which soil a bed has; planting with another soil replaces it. Saved plots without a soil were set to it too)*
  - [x] View only, no interactivity
- [x] **Current Seed** — in-game icon of the seed in the plot *(formerly "Active seed")*
  - [x] View only, no interactivity
- [x] **Next Soil** — in-game icon of the soil to use next
  - [x] Stored for the next harvest
  - [ ] Becomes **Current Soil** after the plant is harvested *(currently happens when seeds are next planted; harvest chat message not identified yet)*
- [x] **Next Seed** — in-game icon of the seed to plant next
  - [x] Stored for the next harvest
  - [ ] Becomes **Current Seed** after the plant is harvested *(currently happens when seeds are next planted; harvest chat message not identified yet)*

---

### 3.3 Item Picker Window

Used to pick a seed / soil.

- [x] Opens when a **Next** soil / seed icon is right-clicked
- [x] No window header
- [x] Doesn't open if no applicable items are available
- [x] Opens above the item being picked
- [x] Locked to the Garden Patch window
- [x] Displays every applicable item in the inventory
- [x] Items are clickable, and show the item name on hover
- [x] Clicking an item sets it as the selected item
- [x] Closes after a new item is selected

---

## 4. Actions Performed

### Dependencies

The plugin requires both of these to be installed to function:

| Plugin | What it does | Repository |
|---|---|---|
| **vNavmesh** | Navigation within a map — used to move to specific garden plots | https://github.com/awgil/ffxiv_navmesh |
| **Lifestream** | Travel between data centres, worlds, instances and residential areas — visit another world, DC or house with a single command | https://github.com/NightmareXIV/Lifestream |

- [x] Declare a dependency on vNavmesh and Lifestream *(checked at runtime — Dalamud manifests can't declare plugin dependencies. The main window warns and actions won't start while either is missing)*

### Behaviour

Actions run **sequentially** and can be cancelled at any time with the **"Abort Actions"** button, or paused and resumed with **"Pause"** / **"Resume"**.

**Every action that paths somewhere and then interacts** must catch the game's *"Unable to execute action from this location"* error and path closer to the thing it's interacting with, then try again:

- [x] Shared error detection: `InteractionErrors` watches chat and the red on-screen error text, in any client language
- [x] Shared "path closer" helper: `Approach` walks with vNavmesh to 2 → 1.2 → 0.6 yalms from the target, then gives up so the action can abort with a HOW TO FIX line
- [x] Used by: **Scan Crops**

#### "Log in to character"

1. [x] Exit any open context menus
2. [x] Use Lifestream to log out of the current character and log in to the selected one
3. [x] Wait until the selected character is logged in

- [x] Abort automatically if the character is stuck in a context menu and can't open the log-out menu
- [x] Leave the summoning bell (closes the retainer windows) before logging out
- [x] Stop AutoRetainer's current task first; abort if its Multi Mode is on

> [!WARNING]
> **Stuck at a summoning bell? (also affects AutoRetainer)**
> If "Log in to character" aborts with *"stuck at a summoning bell"*, chat prints a red **HOW TO FIX** line. The fix:
> 1. Press **Esc** until the retainer list is closed, and step away from the summoning bell.
> 2. If **AutoRetainer** is enabled, open `/autoretainer` and turn off **Multi Mode** (and auto-opening the bell). Otherwise it re-opens the bell straight away.
> 3. Click **log in** again.

#### "Scan Crops"

- [x] Only appears when garden patches aren't registered and plants aren't assigned to plots
  - A patch is **registered** once its in-game patch number is known and every bed has been interacted with at least once
- [x] Requires being logged in to that character, in the house's ward (otherwise the button is hidden)

1. [x] Path towards each unregistered garden patch using vNavmesh
   - [x] Restrict pathing to stay within the estate plot's boundaries (if possible) *(8 standing spots around the patch, snapped to walkable floor; takes the shortest path that stays on the plot, otherwise the shortest one)*
   - [x] Don't path back and forth through the estate's fence *(walks to ONE chosen spot and only counts as arrived there, not just "near the patch", which can be outside the fence; re-tries keep that spot; walking closer stays on the side the character is on)*
   - [x] No walk when already standing beside the patch on the house's own plot
   - [x] Don't path via the estate's placard (dead end just outside the gate) *(every path is checked to keep 2 yalms away from the placard and from any spot it got stuck; if every direct path goes past one, it tries detours around it; only if nothing keeps clear does it take the path that keeps farthest away)*
   - [x] Dead-end detection: if the character barely moves for 2.5 s while walking, stop and re-plan around that spot
   - [x] Last resort: rebuild the navmesh once during the walk when the fence / dead-end issue persists *(after 2 dead ends on the way to a patch, or when no way is found at all; vNavmesh's saved mesh for a housing ward can be stale or missing the fences)*
     - [x] **Rebuild and retry instead of aborting** whenever vNavmesh can't find a way to a garden patch: no path found, every spot next to the patch unreachable, or the 60-second walk timing out. Once **per garden patch** (it used to be once per ward, and never if the ward had already been rebuilt that session); only if that rebuild doesn't help does it abort *(added; Scan Crops and Start Harvest)*
   - [x] ~~Setting in the config window: **"Rebuild the navmesh before walking"** (off by default; once per ward per game session)~~ replaced by:
   - [x] **"Rebuild the navmesh after walking into the yard"** *(config window, **on by default**; at every house visit, in Scan Crops and Start Harvest, once the character is inside the estate and before it paths to the first garden patch; waits up to 3 minutes for the build. Off = walks with the navmesh vNavmesh already has)*
   - [x] Standing spots are snapped with vNavmesh's plain nearest-point query (its "reachable" variant rejected whole estate yards); reachability is checked by pathfinding instead
2. [x] Interact with each bed on the garden patch to fully assign plants (empty beds are recorded as empty)
   - [x] On the first bed of each patch, let the game show the crop menu so the patch number ("8th Bed, 3rd Patch") is read and the patch registered *(waits up to 5 s before closing it)*
   - [x] Error catching: "Unable to execute action from this location" | path closer to interactable plot *(walks to 2 → 1.2 → 0.6 yalms from the bed, then aborts with a HOW TO FIX line)*
3. [x] Repeat until all garden patches are fully registered (2 passes, then abort with a HOW TO FIX line)

- [x] "Abort Actions" also stops vNavmesh's walking
- [x] Clicks through the crop status dialogue ("<crop> — This crop is ready to be harvested.") after each bed

#### "Start Harvest"

Runs through every character that has **include in rotation** ticked, starting with the current character.
Items marked *(added)* are steps Claude extrapolated as needed to make the run work; edit or remove freely.

> [!NOTE]
> **Planting and fertilizing are new and untested in game.** Items are picked through the game's planting
> agent. Planting answers **Yes** to the game's "Prepare the bed with ...?";
> fertilizing only counts once the game says "You fertilize the crop.". Anything that doesn't go through is
> listed in the Harvest Summary window, and `/xllog` shows what the agent offered.

**Before starting** *(added)*

- [x] Only characters in the rotation, and only houses with at least one **registered** garden patch
  - [x] A house with unregistered patches gets a note to run **Scan crops** there first, and its unregistered patches are skipped *(the note is in the Harvest Summary window)*
- [x] Check the inventory has what the run needs: **Fish Meal** for fertilizing, plus each plot's **Next Seed** / **Next Soil** for replanting *(checked at each bed when it's needed)*
  - [x] **YesAlready**: its seed / soil auto-select ("HousingGardening") is switched off while Start Harvest runs, so it can't fill the planting window with its own choice, and switched back on when the run finishes or is aborted (stays off while paused; also switched back on if this plugin is unloaded mid-run). Only if it was on, and only if YesAlready is installed *(added)*
  - [x] Missing items: skip that step for those plots and list them in chat at the end (don't abort the whole run) *(no Fish Meal: crops are only watered, noted once; a missing seed / soil: that bed is listed. Both in the Harvest Summary window; the chat line counts them)*
- [x] Check there's free inventory space for the harvest *(a full inventory makes harvesting fail; checked before each harvest, a full inventory skips that bed and lists it)*
- [x] Skip plots Start Harvest already finished in the last **2 hours**, so a run restarted after a crash or an interruption carries on where it stopped *(each bed is stamped when the run finishes it without anything listed for it; beds that had a problem are always tried again. Patches, houses and characters whose beds are all done are skipped too: no walking, travelling or logging in. Listed in the Harvest Summary notes)*

1. [x] Teleports to the first house on the housing list of current character
   - [x] Teleport directly to the estate *(added; picks the house's entry in the game's own Teleport list, like clicking it in the Teleport window; costs gil the same way)*
     - [x] **Always teleport to the house first**, even when already in the house's ward, so every house starts from the estate's entrance and the walk goes into the estate before pathing to the patches *(config window setting, on by default; off = a character already in the ward walks from where it stands. If the teleport can't happen there, it walks from where it stands)*
   - [x] Fall back to Lifestream when the character is on another world, the house isn't in the Teleport list, or the teleport doesn't happen *(added; Lifestream's address travel changes world first. Each house's world is read from the game's estate list once the character is logged in)*
   - [x] Wait until the character is standing in the house's ward *(added; a house Lifestream can't reach is skipped and listed)*
     - [x] **Wait out the teleport**: arriving only counts once the cast and loading screen are over and the character has been standing in the world for 1.5 seconds; walking to and tending the garden patches also wait while the character is casting or on a loading screen *(added)*
     - [x] **Walk forward through the gate** after the teleport: the character lands at the estate's entrance facing the house, so it walks straight forward for a set time (config window, default 1 second, 0 = off) before vNavmesh plans anything, ignoring the navmesh. Gets past gates the navmesh wrongly blocks (e.g. a phantom collision pillar at Mist W5 P10) *(added)*
2. [x] Paths towards registered garden patches using vNavmesh
   - [x] Same walking as **Scan Crops** (stays on the plot, avoids the placard, dead-end detection, last-resort navmesh rebuild) *(added)*
     - [x] Walk **into the estate first** (towards the plot's map marker in the yard) and only then path to the garden patch; prefer standing spots on the patch's inner side, and only accept a spot the game says is inside the estate *(a spot outside the fence is dropped and the walk re-enters; also in Scan Crops)*
       - [x] *(Emergency setting, off by default since the walk forward through the gate: "Emergency: Only if character keeps walking outside house boundaries" in the config window. Off = walking into the estate ends as soon as the character is inside it)* Go **further in**: walk half way into the yard (inside the estate, and half the straight-line distance from where the walk began to the plot's map marker in front of the house; never closer than 3 yalms), not just across the estate's boundary, before pathing to the garden patches *(also when already inside the estate but away from the yard, e.g. by the gate)*
3. [x] Interact with each plot on the garden patch
   - [x] Ignore patches that are harvest locked and fully grown
     - [x] **Harvest Locked** plots are never harvested, replanted or removed; they're only fertilized and watered, and only while **not fully grown**. A fully grown locked plot is skipped entirely
   - [x] Error catching: "Unable to execute action from this location" | path closer to interactable plot *(added; same as Scan Crops; a bed still out of reach is skipped and listed)*
   - [x] Error catching: "Unable to execute command. You must be within the estate." | path closer to the bed from the estate's side (towards its map marker) *(same handling in Scan Crops)*
   - [x] Click through the crop status dialogue, then read the crop menu to see which case applies *(added; menu options are matched in English for now)*
   - If **not harvestable**:
     - [x] Fertilize and water each plot
       - [x] Skip watering if the plot was watered in the last 10 minutes *(by hand or an earlier run; planting doesn't count, so a freshly planted bed is still watered)*
       - [x] Fertilize: "Fertilize Crop", then pick Fish Meal from the item list *(added)*
         - [x] "This crop has already been sufficiently fertilized.": skip fertilizing for that plot and go on to watering *(not listed in the summary)*
       - [x] Water: "Tend Crop" *(added)*
   - If **harvestable**:
     - [x] Harvest
     - [x] Replant with current seed / soil, then fertilize and water
       - [x] Use **Next Seed** / **Next Soil** if set, otherwise the current ones; they become the new **Current Seed** / **Current Soil** *(added; also ticks off the two open items under 3.2 Garden Patch Window)*
       - [x] Plant via the **Gardening** window (pick soil, then seed) *(added; "Plant Seeds" in the crop menu opens it. Each slot is filled the way picking an item from the inventory does, like fertilizing; then the game's "Prepare the bed with ...?" is answered yes)*
   - If **empty** *(added)*:
     - [x] Plant **Next Seed** / **Next Soil**, then fertilize and water
   - If **withered** *(added)*:
     - [x] Remove the dead crop *(answers yes to the confirmation)*
     - [x] Then plant like an empty bed
   - [x] Update the plot's stored state after each step: stage, last watered, last fertilized, seed / soil *(added; from the game's chat messages, by the same code that reads them when you garden by hand)*
4. [x] Repeat for the next house on the list
5. [x] When all houses are finished, log into the next character on the list
   - [x] Reuse **Log in to character** (Lifestream) *(added)*
6. [x] Wait for log-in and repeat starting from 1
7. [x] After the last character, show a recap of the run *(added)*:
   - [x] In a new **summary window**: plots harvested / replanted / fertilized / watered (per character and house), and anything skipped and why (locked and fully grown, missing seeds / soil / Fish Meal, unregistered patches, inventory full) *(updates live while the run goes; opens by itself at the end, also when the run is aborted)*
   - [x] As a chat message: the totals, plus how many plots were skipped

- [x] "Abort Actions" stops the run at any point *(added; same as the other actions)*
