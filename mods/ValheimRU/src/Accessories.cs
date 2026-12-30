using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using Item = ItemDrop.ItemData;

namespace ValheimRU;

[BepInPlugin(Id, "Аксессуары", "1.1.2")]
[BepInDependency(Jotunn.Main.ModGuid)]
[BepInDependency("goldenrevolver.quick_stack_store", BepInDependency.DependencyFlags.SoftDependency)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Accessories : BaseUnityPlugin
{
    public const string Id = "valheimru.accessories";
    private const string LegacySlot = Id + ".slot";
    private const int Limit = 2;
    private static readonly Dictionary<string, Definition> Definitions = new(StringComparer.Ordinal);
    private static Action<Humanoid, Item> triggerEquipEffect;

    public sealed class Definition
    {
        public string Prefab { get; set; }
        public string Art { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Station { get; set; } = "piece_workbench";
        public RequirementConfig[] Recipe { get; set; }
        public string[] Effects { get; set; }
    }

    public static void Register(Definition definition)
    {
        Definitions.Add(definition.Prefab, definition);
    }

    public static bool IsAccessory(Item item) =>
        item?.m_dropPrefab && Definitions.ContainsKey(Utils.GetPrefabName(item.m_dropPrefab));

    public static bool Has(Player player, string ability)
    {
        if (!player || player != Player.m_localPlayer) return false;
        foreach (var item in player.GetInventory().GetAllItems())
        {
            if (item.m_equipped && IsAccessory(item) &&
                Array.IndexOf(Definitions[Utils.GetPrefabName(item.m_dropPrefab)].Effects, ability) >= 0)
                return true;
        }

        return false;
    }

    private void Awake()
    {
        triggerEquipEffect = AccessTools.MethodDelegate<Action<Humanoid, Item>>(
            AccessTools.Method(typeof(Humanoid), "TriggerEquipEffect"));
        PrefabManager.OnVanillaPrefabsAvailable += AddItems;
        var harmony = new Harmony(Id);
        harmony.PatchAll();
        var store = AccessTools.Method("QuickStackStore.StoreTakeAllModule:ShouldStoreItem");
        if (store != null)
            harmony.Patch(store, postfix: new HarmonyMethod(AccessTools.Method(typeof(Accessories), nameof(KeepEquipped))));
    }

    private static void AddItems()
    {
        foreach (var definition in Definitions.Values)
        {
            var config = new ItemConfig
            {
                Name = definition.Name,
                Description = definition.Description,
                CraftingStation = definition.Station,
                Requirements = definition.Recipe,
                Weight = 0.3f,
                Icons = new[] { ItemArt.Icon(definition.Art) }
            };
            var item = new CustomItem(definition.Prefab, "Amber", config);
            ItemArt.ReplaceItem(item.ItemPrefab, definition.Art);
            item.ItemDrop.m_autoDestroy = false;
            var shared = item.ItemDrop.m_itemData.m_shared;
            shared.m_itemType = Item.ItemType.Misc;
            shared.m_maxStackSize = 1;
            shared.m_maxQuality = 1;
            shared.m_equipDuration = 1f;
            shared.m_equipStatusEffect = null;
            shared.m_setStatusEffect = null;
            shared.m_setSize = 0;
            shared.m_value = 0;
            shared.m_questItem = false;
            shared.m_teleportable = true;
            if (!Jotunn.Managers.ItemManager.Instance.AddItem(item)) throw new InvalidOperationException(definition.Name);
        }
        PrefabManager.OnVanillaPrefabsAvailable -= AddItems;
    }

    private static void KeepEquipped(Item item, ref bool __result)
    {
        if (IsAccessory(item) && item.m_equipped) __result = false;
    }

    private static bool HasRoom(Player player) =>
        player.GetInventory().GetAllItems().Count(item => item.m_equipped && IsAccessory(item)) < Limit;

    private static void ShowLimit(Player player) =>
        player.Message(MessageHud.MessageType.Center, "Можно надеть только два аксессуара. Сначала снимите один из них.");

    [HarmonyPatch(typeof(Item), nameof(Item.IsEquipable))]
    private static class Equipable
    {
        private static void Postfix(Item __instance, ref bool __result)
        {
            if (!__result && IsAccessory(__instance)) __result = true;
        }
    }

    [HarmonyPatch(typeof(Player), "ToggleEquipped")]
    private static class StartEquip
    {
        private static bool Prefix(Player __instance, Item item, ref bool __result)
        {
            if (!IsAccessory(item) || item.m_equipped || __instance.IsEquipActionQueued(item) || HasRoom(__instance))
                return true;
            ShowLimit(__instance);
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    private static class FinishEquip
    {
        private static bool Prefix(Humanoid __instance, Item item, bool triggerEquipEffects, ref bool __result)
        {
            if (__instance is not Player player || !IsAccessory(item)) return true;
            __result = false;
            if (!player.GetInventory().ContainsItem(item)) return false;
            if (item.m_equipped)
            {
                __result = true;
                return false;
            }
            if (player.IsDead() || player.IsTeleporting() || player.InAttack() || player.InDodge() ||
                (player.IsSwimming() && !player.IsOnGround())) return false;
            if (!HasRoom(player))
            {
                if (triggerEquipEffects) ShowLimit(player);
                return false;
            }
            item.m_equipped = true;
            if (triggerEquipEffects) triggerEquipEffect(player, item);
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.IsItemEquiped))]
    private static class IsEquipped
    {
        private static void Postfix(Humanoid __instance, Item item, ref bool __result)
        {
            if (!__result && __instance is Player player && item?.m_equipped == true && IsAccessory(item))
                __result = player.GetInventory().ContainsItem(item);
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UnequipAllItems))]
    private static class ClearEquipment
    {
        private static void Postfix(Humanoid __instance)
        {
            if (__instance is not Player player) return;
            foreach (var item in player.GetInventory().GetAllItems())
                if (item.m_equipped && IsAccessory(item)) player.UnequipItem(item, triggerEquipEffects: false);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    private static class Migrate
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer || !Game.instance) return;
            var items = __instance.GetInventory().GetAllItems().Where(IsAccessory).ToArray();
            var equipped = items.Where(item => item.m_equipped).Take(Limit).ToHashSet();
            string owner = Game.instance.GetPlayerProfile().GetPlayerID() + "/";
            for (int slot = 0; slot < 4 && equipped.Count < Limit; slot++)
            {
                string value = owner + slot;
                var legacy = items.FirstOrDefault(item =>
                    item.m_customData.TryGetValue(LegacySlot, out var saved) && saved == value);
                if (legacy != null) equipped.Add(legacy);
            }
            foreach (var item in items)
            {
                item.m_equipped = equipped.Contains(item);
                item.m_customData.Remove(LegacySlot);
            }
        }
    }
}


