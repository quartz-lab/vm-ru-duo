using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;
using UnityEngine.UI;
using Item = ItemDrop.ItemData;

namespace ValheimRU;

[BepInPlugin(Id, "Слоты аксессуаров", "1.0.0")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Accessories : BaseUnityPlugin
{
    public const string Id = "valheimru.accessories";
    private const string SlotTag = Id + ".slot";
    private static readonly Dictionary<string, Definition> Definitions = new(StringComparer.Ordinal);
    private static ConfigEntry<int> slots;
    private static GameObject panel;
    private static Text[] labels;
    private static Image[] icons;
    private static UITooltip[] tooltips;
    private float nextRefresh;

    public sealed class Definition
    {
        public string Prefab { get; set; }
        public string Model { get; set; }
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
        item?.m_dropPrefab && Definitions.ContainsKey(item.m_dropPrefab.name);

    private static string SlotValue(Player player, int slot) =>
        Game.instance.GetPlayerProfile().GetPlayerID() + "/" + slot;

    public static Item GetEquipped(Player player, int slot)
    {
        if (!player || player != Player.m_localPlayer || !Game.instance) return null;
        string value = SlotValue(player, slot);
        return player.GetInventory().GetAllItems().FirstOrDefault(item =>
            IsAccessory(item) && item.m_customData.TryGetValue(SlotTag, out string tag) && tag == value);
    }

    public static bool Has(Player player, string ability)
    {
        for (int slot = 0; player && slots != null && slot < SlotCount; slot++)
        {
            Item equipped = GetEquipped(player, slot);
            if (equipped != null && Array.IndexOf(Definitions[equipped.m_dropPrefab.name].Effects, ability) >= 0)
                return true;
        }

        return false;
    }

    public static int SlotCount => Mathf.Clamp(slots.Value, 1, 4);

    private void Awake()
    {
        slots = Config.Bind("Инвентарь", "Слоты аксессуаров", 2, "От 1 до 4. Для изменения размещения панели перезапустите игру.");
        PrefabManager.OnVanillaPrefabsAvailable += AddItems;
        new Harmony(Id).PatchAll();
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
                Weight = 0.3f
            };
            var item = new CustomItem(definition.Prefab, definition.Model, config);
            var shared = item.ItemDrop.m_itemData.m_shared;
            shared.m_itemType = Item.ItemType.Misc;
            shared.m_maxStackSize = 1;
            shared.m_maxQuality = 1;
            shared.m_equipStatusEffect = null;
            shared.m_setStatusEffect = null;
            shared.m_setSize = 0;
            shared.m_questItem = false;
            shared.m_teleportable = true;
            if (!Jotunn.Managers.ItemManager.Instance.AddItem(item)) throw new InvalidOperationException(definition.Name);
        }
        PrefabManager.OnVanillaPrefabsAvailable -= AddItems;
    }

    private static void Toggle(Player player, Item item)
    {
        if (Enumerable.Range(0, SlotCount).Any(slot => GetEquipped(player, slot) == item))
        {
            item.m_customData.Remove(SlotTag);
            Say(player, "Аксессуар снят.");
            return;
        }
        for (int slot = 0; slot < SlotCount; slot++)
        {
            if (GetEquipped(player, slot) != null) continue;
            item.m_customData[SlotTag] = SlotValue(player, slot);
            Say(player, "Аксессуар надет.");
            return;
        }
        Say(player, "Снимите один из надетых аксессуаров.");
    }

    private static void Say(Player player, string text) => player.Message(MessageHud.MessageType.Center, text);

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UseItem))]
    private static class Use
    {
        private static bool Prefix(Humanoid __instance, Inventory inventory, Item item)
        {
            if (__instance is not Player player || player != Player.m_localPlayer || !IsAccessory(item))
                return true;
            var carried = player.GetInventory();
            if ((inventory == null || inventory == carried) && carried.ContainsItem(item))
                Toggle(player, item);
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RemoveItem), new[] { typeof(Item) })]
    private static class Remove
    {
        private static void Postfix(Inventory __instance, Item item, bool __result)
        {
            if (__result && __instance == Player.m_localPlayer?.GetInventory() && IsAccessory(item))
                item.m_customData.Remove(SlotTag);
        }
    }

    private void Update()
    {
        var player = Player.m_localPlayer;
        bool show = player && InventoryGui.IsVisible() && !StoreGui.IsVisible() && GUIManager.CustomGUIFront;
        if (!show)
        {
            if (panel && panel.activeSelf) panel.SetActive(false);
            return;
        }
        if (!panel) CreatePanel();
        if (!panel.activeSelf) panel.SetActive(true);
        if (Time.unscaledTime < nextRefresh) return;
        nextRefresh = Time.unscaledTime + 0.15f;
        for (int slot = 0; slot < labels.Length; slot++)
        {
            Item item = slot < SlotCount ? GetEquipped(player, slot) : null;
            labels[slot].text = item == null ? "Свободный слот" : Localization.instance.Localize(item.m_shared.m_name);
            icons[slot].sprite = item?.GetIcon();
            icons[slot].enabled = icons[slot].sprite != null;
            tooltips[slot].m_text = item == null ? "Нажмите правой кнопкой мыши на аксессуаре в сумке." : Localization.instance.Localize(item.m_shared.m_description) + "\nЩёлкните, чтобы снять.";
        }
    }

    private static void CreatePanel()
    {
        var gui = GUIManager.Instance;
        var anchor = new Vector2(0.5f, 0.1f);
        panel = gui.CreateWoodpanel(GUIManager.CustomGUIFront.transform, anchor, anchor,
            new Vector2(0, 0), 370, 56 + SlotCount * 38, true);
        var titleAnchor = new Vector2(0.5f, 1f);
        gui.CreateText("Аксессуары", panel.transform, titleAnchor, titleAnchor, new Vector2(0, -22),
            gui.AveriaSerifBold, 21, gui.ValheimOrange, true, Color.black, 310, 35, false)
            .GetComponent<Text>().alignment = TextAnchor.MiddleCenter;
        labels = new Text[SlotCount];
        icons = new Image[SlotCount];
        tooltips = new UITooltip[SlotCount];
        for (int slot = 0; slot < SlotCount; slot++)
        {
            int capturedSlot = slot;
            var position = new Vector2(0, -54 - 38 * slot);
            var button = gui.CreateButton("Свободный слот", panel.transform, titleAnchor, titleAnchor, position, 286, 34);
            labels[slot] = button.GetComponentInChildren<Text>();
            var iconObject = new GameObject("Значок", typeof(RectTransform), typeof(Image));
            iconObject.transform.SetParent(button.transform, false);
            var rect = (RectTransform)iconObject.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0, 0.5f);
            rect.anchoredPosition = new Vector2(24, 0);
            rect.sizeDelta = new Vector2(26, 26);
            icons[slot] = iconObject.GetComponent<Image>();
            icons[slot].raycastTarget = false;
            var tooltip = button.GetComponent<UITooltip>() ?? button.AddComponent<UITooltip>();
            tooltips[slot] = tooltip;
            tooltip.m_text = "Щёлкните, чтобы снять аксессуар. Надеть можно правой кнопкой мыши в инвентаре.";
            button.GetComponent<Button>().onClick.AddListener(() =>
            {
                var player = Player.m_localPlayer;
                Item item = GetEquipped(player, capturedSlot);
                if (item != null) Toggle(player, item);
            });
        }
    }
}


