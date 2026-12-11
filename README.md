# Harvest Prog

A [Dalamud](https://dalamud.dev) plugin for Final Fantasy XIV that keeps track of your garden patches across all
your characters, and can harvest, replant, fertilize and water them for you.

- **Character list:** every character's estates and garden patches, with each plot's crop, soil and watering state,
  and how much Fish Meal and Grade 3 Thanalan Topsoil each character has.
- **Scan crops:** walks to each garden patch on the estate you're at and registers its beds.
- **Start Harvest:** goes through the characters you've included in the rotation. For each one it travels to every
  estate with registered garden patches, harvests what's ripe, replants with the chosen seed and soil, fertilizes
  with Fish Meal and waters, then shows a summary of what was done and anything that needs a look.

Open it with `/harvestprog`.

## Requirements

- [Lifestream](https://github.com/NightmareXIV/Lifestream): travel between estates and logging in to other characters
- [vnavmesh](https://github.com/awgil/ffxiv_navmesh): walking to the garden patches

## Installing

1. In game, open `/xlsettings` and go to **Experimental**.
2. Under **Custom Plugin Repositories**, add:
   ```
   https://raw.githubusercontent.com/SinCini/HarvestProg/master/repo.json
   ```
   tick **Enabled**, and click **Save**.
3. Open `/xlplugins`, search for **Harvest Prog** and install it.

Updates show up in `/xlplugins` like any other plugin.

## Releasing a new version (for the maintainer)

Tag the commit with the new version and push the tag:

```
git tag v0.1.0.0
git push origin v0.1.0.0
```

The **Release** workflow builds the plugin with that version, publishes a GitHub Release with `latest.zip`, and
updates `repo.json` on `master` so players get the update. Each new tag needs a higher version than the last.
