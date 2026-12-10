using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Game.Inventory;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using HarvestProg.Data;
using Lumina.Excel.Sheets;

namespace HarvestProg.Internal;

/// <summary>Item names, icons and inventory lookups for seeds and soils.</summary>
internal static class Items
{
    // The four main inventory pages.
    private static readonly GameInventoryType[] InventoryPages =
    {
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    };

    private static HashSet<uint>?          soilIds;
    private static Dictionary<string, uint>? seedByCropName;

    /// <summary>
    /// The seed for a crop, from the crop's name as the game prints it (e.g. "Old World Fig").
    /// Uses the client's language, since that is what the chat message is in. Returns 0 if unknown.
    /// </summary>
    public static uint SeedForCropName(string cropName)
    {
        if (seedByCropName == null)
        {
            seedByCropName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            var sheet = Plugin.DataManager.GetExcelSheet<Item>();
            foreach (var (cropId, seedId) in Crops.CropSeedPairs())
            {
                if (sheet.TryGetRow(cropId, out var crop))
                    seedByCropName.TryAdd(crop.Name.ToString(), seedId);
                // Some crops print the seed's own name instead, so accept that too.
                if (sheet.TryGetRow(seedId, out var seed))
                    seedByCropName.TryAdd(seed.Name.ToString(), seedId);
            }
        }

        return seedByCropName.GetValueOrDefault(cropName.Trim());
    }

    public static bool IsSeed(uint itemId)
        => Crops.IsSeed(itemId);

    // Soils are found by name ("... Soil" / "... Topsoil"). We read the English sheet on purpose,
    // so this works the same whatever language the game client uses.
    public static bool IsSoil(uint itemId)
    {
        if (soilIds == null)
        {
            soilIds = new HashSet<uint>();
            foreach (var item in Plugin.DataManager.GetExcelSheet<Item>(ClientLanguage.English))
            {
                if (item.Name.ToString().EndsWith("soil", StringComparison.OrdinalIgnoreCase))
                    soilIds.Add(item.RowId);
            }
        }

        return soilIds.Contains(itemId);
    }

    private static readonly Dictionary<string, uint> idByEnglishName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// An item's id from its English name (e.g. "Fishmeal"), whatever language the client uses; 0 if there's
    /// no such item. Looked up once per name, then remembered.
    /// </summary>
    public static uint IdByEnglishName(string name)
    {
        if (idByEnglishName.TryGetValue(name, out var cached))
            return cached;

        uint found = 0;
        foreach (var item in Plugin.DataManager.GetExcelSheet<Item>(ClientLanguage.English))
        {
            if (item.Name.ToString().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                found = item.RowId;
                break;
            }
        }

        if (found == 0)
            Plugin.Log.Warning($"No item called \"{name}\" in the game data; its count will show 0.");

        idByEnglishName[name] = found;
        return found;
    }

    /// <summary>How many of the item are in the main inventory (all four pages, NQ and HQ together).</summary>
    public static int CountInInventory(uint itemId)
    {
        if (itemId == 0)
            return 0;

        var total = 0;
        foreach (var page in InventoryPages)
        {
            foreach (var slot in Plugin.GameInventory.GetInventoryItems(page))
            {
                if (!slot.IsEmpty && slot.BaseItemId == itemId)
                    total += (int)slot.Quantity;
            }
        }

        return total;
    }

    /// <summary>Empty slots across the four main inventory pages.</summary>
    public static int FreeInventorySlots()
    {
        var free = 0;
        foreach (var page in InventoryPages)
        {
            foreach (var slot in Plugin.GameInventory.GetInventoryItems(page))
            {
                if (slot.IsEmpty)
                    ++free;
            }
        }

        return free;
    }

    public static string Name(uint itemId)
    {
        if (itemId == 0)
            return "(none)";

        // GetExcelSheet<Item>() without a language uses the client's language.
        return Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item)
            ? item.Name.ToString()
            : $"Unknown item {itemId}";
    }

    /// <summary>The item's in-game icon, or null while it loads / for item 0.</summary>
    public static IDalamudTextureWrap? Icon(uint itemId)
    {
        if (itemId == 0 || !Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item))
            return null;

        return Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(item.Icon)).GetWrapOrDefault();
    }

    /// <summary>All items in the main inventory that pass the filter, with their total quantity.</summary>
    public static List<(uint ItemId, int Quantity)> FindInInventory(Func<uint, bool> filter)
    {
        var totals = new Dictionary<uint, int>();
        foreach (var page in InventoryPages)
        {
            foreach (var slot in Plugin.GameInventory.GetInventoryItems(page))
            {
                // BaseItemId strips the HQ/collectable offset from the item id.
                var id = slot.BaseItemId;
                if (slot.IsEmpty || !filter(id))
                    continue;

                totals[id] = totals.GetValueOrDefault(id) + (int)slot.Quantity;
            }
        }

        var result = new List<(uint, int)>();
        foreach (var (id, quantity) in totals)
            result.Add((id, quantity));
        result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return result;
    }

    /// <summary>Draws an item icon at the cursor, or an empty framed box if there is no item.</summary>
    public static void DrawIcon(uint itemId, Vector2 size)
    {
        var icon = Icon(itemId);
        if (icon != null)
        {
            ImGui.Image(icon.Handle, size);
            return;
        }

        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        ImGui.GetWindowDrawList().AddRect(pos, pos + size, ImGui.GetColorU32(ImGuiCol.Border));
    }
}
