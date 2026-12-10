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
- [x] Hide the **"Add current character"** button (keep the functionality behind it)
  - [x] The current character is added automatically, but only when they enter an estate where they can use the housing menu **and** it has valid garden patches

**Character list** — each character row has:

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

Actions run **sequentially** and can be cancelled at any time with the **"Abort Actions"** button.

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
- [x] Requires being logged in to that character, in the house's ward (otherwise aborts with a HOW TO FIX line)

1. [x] Path towards each unregistered garden patch using vNavmesh
2. [x] Interact with each bed on the garden patch to fully assign plants (empty beds are recorded as empty)
3. [x] Repeat until all garden patches are fully registered (2 passes, then abort with a HOW TO FIX line)

- [x] "Abort Actions" also stops vNavmesh's walking
- [ ] Click through the crop status dialogue after each bed (see the known issue below)

> [!WARNING]
> **Known issue: Scan crops gets stuck on the crop status dialogue**
> Interacting with a bed shows a dialogue box with the crop's name and status, e.g.
> *"Thavnairian Onion — This crop is ready to be harvested."*
> The scan stops there and doesn't move on to the next bed. *(The Tend / Harvest / Remove / Quit menu is **not** the problem: the scan closes that one fine.)*
>
> **Likely cause:** that dialogue is the game's speech-bubble window (`Talk`, the same kind used for NPC dialogue). It has to be **clicked to advance**; it can't be closed like a menu. The scan's close list (`LogInAction.MenusToClose`) doesn't include `Talk`, because it's deliberately only closed at a summoning bell (so quest dialogue is never touched). So the character stays "occupied" (`ConditionFlag.OccupiedInEvent`) and the scan waits until it times out.
>
> **Planned fix** (in `ScanCropsAction.cs`):
> 1. In the `WaitMenu` step, also accept the `Talk` window as "the bed responded", since it can appear before the Tend / Harvest menu.
> 2. While the scan is at a bed, and only then, advance the `Talk` window the way a click does: send it a mouse-click event (`AtkUnitBase.ReceiveEvent` with `AtkEventType.MouseClick`), which is how dialogue-skipping plugins such as TextAdvance do it. Repeat until it's gone.
> 3. Wait for CropWatcher to read the crop line first: the status text in the dialogue is the same "<crop name> / <status>" message it already listens for in chat.
> 4. Then close the Tend / Harvest menu as it does now.
> 5. Confirm with `/harvestprog debug` ("Menus opened") that the dialogue's window name really is `Talk` before relying on it.
>
> **Workaround until then:** when it stops at a bed, click the dialogue box yourself and the scan carries on with the next bed. If it has already aborted, run Scan crops again: beds already checked are skipped.

