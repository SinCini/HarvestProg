# HarvestProg — Parity List

Feature checklist for the HarvestProg Dalamud plugin. Tick items off (`[x]`) as they're built.

---

## 1. Enums / Static Data

- [ ] **Seeds** — every seed available in FFXIV
- [ ] **Spoil time** — how long each plant lasts before it spoils
- [ ] **Soils** — every soil available in FFXIV
- [ ] **Housing zones** — every housing zone, every plot and which house size they are

---

## 2. Stored Data (JSON)

Saved per character, nested like this:

```
Character
└── House (incl. shared estates and FC houses)
    └── Garden Patch
        └── Crop
            ├── Plant stage (automatically)
            └── Last watered (timestamp)
```

- [ ] Settings can be set at each level: per house, per garden patch, per crop

---

## 3. Menus

### 3.1 Main Window

- [x] **"Start Harvest"** button
- [x] **Character list** — each character row has:
  - [x] Toggle: include in rotation
  - [x] Button: log in to this character
  - [x] Button: per-character configuration
| - [ ] Automatically adds the current character if they enters an estate they can use the housing menu in
- [X] **House list** under each character (including shared estates and FC houses)
| - [ ] House limited to 4 houses (1 FC, 1 Personal, 2 Shared estates)
| - [ ] Automatically populates after a player is populated they can use the housing menu in (occurs once per house)
- [X] **Garden patch list** under each house
  - [X] Limited based on based on housing size (Small 1, Medium 2, Large 3)
  - [X] Automatically populates all active garden plots that are found the created house  (step happens once per house)
| - [ ] Remove Manual addition of Garden plots
- [ ] **Crop grid** for each garden patch (layouts below)
| - [ ] Automatically populates all the crops based on the active garden patch list created
- [X] Per-plot toggles: **Harvest Locked** a locked plot can only be changed manually
- [X] Per-plot Grid element: Shows Active Seed/Soil | Show if locked | Show timer of last time the plant was watered
| - [X] Pre-plot Grid Element highlight: Colors outer ring of the ring depending on last watered state
|   - [X] Green when healthy | yellow when wilting | red when withered
#### Garden patch layouts

| Patch size | Grid | Layout |
|---|---|---|
| 4-plot bed | 2×2 | <pre>x x<br>x x</pre> |
| 6-plot bed | 2×3 | <pre>x x x<br>x x x</pre> |
| 8-plot bed | 3×3, centre empty | <pre>x x x<br>x . x<br>x x x</pre> |

### 3.2 Garden Patch Window

- [x] Opens when a plot on the grid is clicked
- [X] Shows **Harvest Locked**
- [X] Crop state: Shows Crop's Current State
| - [X] Not a dropdown menu since it needs to read the value of the plant itself
- [X] Active Soil: Shows in-game icon of soil 
- [X] Active Seeds: Show in-game icon of seed
---
### 3.3 Item Picker Window (Used to pick Active seed/soil)
- [x] Opens when you right-click active item icon
| - [ ] Window header unnecesary
| - [ ] Window doesn't open if applicable items aren't available
| - [ ] Window opens above item being picked
| - [ ] Window is locked to Garden patch window
| - [X] Displays all the items available in the inventory
| - [X] Displayed items are clickable and when shows the name of seeds when hovered over
|   - [X] When displayed item is clicked, set selected item as active item
|     - [X] Item Picker Window is closed after new item is selected

## 4. Actions Performed

_TBD_
