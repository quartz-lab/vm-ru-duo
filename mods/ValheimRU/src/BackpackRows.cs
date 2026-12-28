using System;
using System.Globalization;
using System.Linq;
using AdventureBackpacks.Extensions;
using AdventureBackpacks.Features;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Рюкзак в инвентаре", "1.0.0")]
[BepInDependency("vapok.mods.adventurebackpacks")]
public sealed class BackpackRows : BaseUnityPlugin
{
    private const string Id = "valheimru.backpackrows";
    private const string BaselineKey = "valheimru_baseinvrows";
    private static Player tracked;
    private static int baseRows;
    private static bool applying;
    private static bool spawning;
    private float nextCheck;

    private void Awake()
    {
        new Harmony(Id).PatchAll();
    }

    private void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 0.35f;
        var player = Player.m_localPlayer;
        if (!player || player != tracked || player.IsDead() || spawning) return;
        ApplyRows(player, migrate: !InventoryGui.IsVisible());
    }

    internal static void ApplyRows(Player player, bool migrate)
    {
        var inventory = player.GetInventory();
        var pack = player.GetEquippedBackpack();
        var legacy = pack?.GetInventory();
        var capacity = legacy == null ? 0 : legacy.GetWidth() * legacy.GetHeight();
        var width = inventory.GetWidth();
        int desired = Mathf.Clamp(baseRows + (capacity + width - 1) / width, 4, 9);
        if (inventory.GetHeight() != desired)
        {
            // Compact occupied overflow rows before shrinking. Retain any still occupied rows.
            foreach (var item in inventory.GetAllItems())
            {
                if (item.m_gridPos.y < desired) continue;
                if (FindEmpty(inventory, desired, out int x, out int y))
                    item.m_gridPos = new Vector2i(x, y);
            }
            int occupied = inventory.GetAllItems().Count == 0 ? 0 :
                inventory.GetAllItems().Max(item => item.m_gridPos.y + 1);
            int visible = Mathf.Clamp(Math.Max(occupied, desired), desired, 9);
            if (inventory.GetHeight() != visible || !player.HaveUniqueKeyValue("invrows", visible.ToString(CultureInfo.InvariantCulture)))
            {
                applying = true;
                try { player.SetInventorySize(visible); }
                finally { applying = false; }
            }
        }

        if (!migrate || legacy == null || legacy.NrOfItems() == 0) return;
        bool moved = false;
        foreach (var item in legacy.GetAllItems().ToArray())
        {
            if (!FindEmpty(inventory, desired, out int x, out int y)) break;
            moved |= inventory.MoveItemToThis(legacy, item, item.m_stack, x, y);
        }
        if (moved) pack.Save();
    }

    private static bool FindEmpty(Inventory inventory, int rows, out int x, out int y)
    {
        for (y = 1; y < rows; ++y)
        {
            for (x = 0; x < inventory.GetWidth(); ++x)
                if (inventory.GetItemAt(x, y) == null) return true;
        }

        x = -1;
        return false;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    private static class Spawn
    {
        private static void Prefix(Player __instance)
        {
            spawning = true;
            tracked = __instance;
            baseRows = __instance.TryGetUniqueKeyValue(BaselineKey, out var saved) && int.TryParse(saved, out int baseline)
                ? Mathf.Clamp(baseline, 4, 9)
                : (__instance.TryGetUniqueKeyValue("invrows", out var native) && int.TryParse(native, out int initial)
                    ? Mathf.Clamp(initial, 4, 9)
                    : 4);
        }

        private static void Postfix(Player __instance)
        {
            spawning = false;
            __instance.AddUniqueKeyValue(BaselineKey, baseRows.ToString(CultureInfo.InvariantCulture));
            ApplyRows(__instance, migrate: true);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetInventorySize))]
    private static class UpdateBaseline
    {
        private static bool Prefix(Player __instance, int rows)
        {
            if (applying || spawning || __instance != tracked) return true;
            baseRows = Mathf.Clamp(rows, 4, 9);
            __instance.AddUniqueKeyValue(BaselineKey, baseRows.ToString(CultureInfo.InvariantCulture));
            ApplyRows(__instance, migrate: false);
            return false;
        }
    }

    [HarmonyPatch(typeof(StoreToBackpack), nameof(StoreToBackpack.ShouldStoreToBackpack))]
    private static class KeepPickupInInventory
    {
        private static bool Prefix(ref bool __result, ref Inventory backpackInventory)
        {
            backpackInventory = null;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(CraftFromBackpack), nameof(CraftFromBackpack.CanCraftOutputToBackpack))]
    private static class KeepCraftsInInventory
    {
        private static bool Prefix(ref bool __result, ref Inventory backpackInventory)
        {
            backpackInventory = null;
            __result = false;
            return false;
        }
    }
}


