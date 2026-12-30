using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.UI;
using Item = ItemDrop.ItemData;
using Type = ItemDrop.ItemData.ItemType;

namespace ValheimRU;

[BepInPlugin(Id, "Перековка снаряжения", "1.0.1")]
[BepInDependency(Jotunn.Main.ModGuid)]
public sealed class Reforge : BaseUnityPlugin
{
    private const string Id = "valheimru.reforge";
    private const string RollKey = Id + ".roll";
    private const string CountKey = Id + ".count";
    private const string Coins = "$item_coins";
    private static ConfigEntry<int> baseCost;
    private static ConfigEntry<int> increase;
    private static ConfigEntry<string> traders;
    private static AccessTools.FieldRef<StoreGui, Trader> currentTrader;
    private static GameObject openButton;
    private static GameObject window;
    private static Text itemText;
    private static Text trendText;
    private static Text costText;
    private static Image itemIcon;
    private static Button rollButton;
    private static Item selected;
    private static int selectedIndex;
    private static float refreshAfter;

    private sealed class Modifier
    {
        public string Name { get; }
        public string Color { get; }
        public float Value { get; }

        public Modifier(string name, string color, float value)
        {
            Name = name;
            Color = color;
            Value = value;
        }
    }

    private static readonly Modifier[] Pool =
    {
        new("Изъян", "#bf645c", 0.83f),
        new("Грубая работа", "#d39161", 0.93f),
        new("Точная работа", "#93c981", 1.07f),
        new("Мастерская работа", "#64c4e8", 1.13f),
        new("Руническая работа", "#dfb55d", 1.20f)
    };
    private static readonly int[] Weights = { 12, 20, 33, 25, 10 };
    private static readonly System.Random Random = new();

    private void Awake()
    {
        baseCost = Config.Bind("Цена", "Первая перековка", 60, "Стоимость первой перековки без учёта качества предмета.");
        increase = Config.Bind("Цена", "Доплата за повтор", 25, "На сколько монет дорожает каждая перековка предмета.");
        traders = Config.Bind("Торговцы", "Кузнецы", "Haldor,Hildir", "Имена торговцев через запятую.");
        currentTrader = AccessTools.FieldRefAccess<StoreGui, Trader>("m_trader");
        new Harmony(Id).PatchAll();
    }

    public static bool IsArmor(Item item) => item?.m_shared.m_itemType is Type.Chest or Type.Legs or Type.Helmet or Type.Shoulder;
    private static bool IsTool(Item item) => item?.m_shared.m_itemType == Type.Tool;
    private static bool IsAccessory(Item item) => item?.m_shared.m_itemType is Type.Trinket or Type.Utility ||
        (item?.m_dropPrefab && item.m_dropPrefab.name.StartsWith("ValheimRU_", StringComparison.Ordinal) &&
         item.m_shared.m_maxStackSize == 1 && item.m_shared.m_itemType == Type.Misc);
    private static bool IsShield(Item item) => item?.m_shared.m_itemType == Type.Shield;

    private static bool Eligible(Item item) => item != null && item.m_shared.m_maxStackSize == 1 &&
        (item.IsWeapon() || IsArmor(item) || IsTool(item) || IsAccessory(item) || IsShield(item));

    private static Modifier Current(Item item)
    {
        return item != null && item.m_customData.TryGetValue(RollKey, out string value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && (uint)index < Pool.Length
            ? Pool[index] : null;
    }
    private static float Multiplier(Item item) => Current(item)?.Value ?? 1f;
    private static int Count(Item item) => item.m_customData.TryGetValue(CountKey, out var value) &&
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? Mathf.Clamp(count, 0, 100000) : 0;
    private static int Price(Item item) => Mathf.Clamp(baseCost.Value, 1, 10000) + 10 * Mathf.Clamp(item.m_quality - 1, 0, 30) +
        Count(item) * Mathf.Clamp(increase.Value, 1, 1000);

    private static string Caption(Item item)
    {
        string name = Localization.instance.Localize(item.m_shared.m_name);
        var mod = Current(item);
        return mod == null ? name : $"<color={mod.Color}>{mod.Name}</color> · {name}";
    }

    private static string Summary(Item item)
    {
        var mod = Current(item);
        if (mod == null) return "Модификаторов пока нет.";
        string effect = IsArmor(item) ? "Броня" : IsShield(item) ? "Сила блока" :
            IsAccessory(item) ? "Переносимый вес" : IsTool(item) ? "Прочность" : "Урон";
        int value = Mathf.RoundToInt((mod.Value - 1) * (IsAccessory(item) ? 50 : 100));
        string suffix = IsAccessory(item) ? " кг" : "%";
        return $"<color={mod.Color}>{effect} {value:+0;-0;0}{suffix}</color>\nПерековок: {Count(item)}";
    }

    private static Trader AvailableTrader()
    {
        if (!StoreGui.IsVisible() || !StoreGui.instance || !Player.m_localPlayer) return null;
        var trader = currentTrader(StoreGui.instance);
        if (!trader || Vector3.Distance(trader.transform.position, Player.m_localPlayer.transform.position) > 5.2f) return null;
        string prefab = Utils.GetPrefabName(trader.gameObject);
        return traders.Value.Split(',').Any(value => prefab.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)) ? trader : null;
    }

    private void Update()
    {
        if (!GUIManager.CustomGUIFront || !StoreGui.IsVisible() || !AvailableTrader())
        {
            if (openButton) openButton.SetActive(false);
            if (window) window.SetActive(false);
            return;
        }
        if (!openButton) MakeWindow();
        openButton.SetActive(!window.activeSelf);
        if (window.activeSelf && Time.unscaledTime >= refreshAfter)
        {
            refreshAfter = Time.unscaledTime + 0.25f;
            Refresh(0);
        }
    }

    private static void MakeWindow()
    {
        var gui = GUIManager.Instance;
        var root = GUIManager.CustomGUIFront.transform;
        var center = new Vector2(0.5f, 0.5f);
        var shop = (RectTransform)StoreGui.instance.m_rootPanel.transform;
        var shopBottom = new Vector2(.5f, 0f);
        openButton = gui.CreateButton("Перековка", shop, shopBottom, shopBottom, new Vector2(0, -30), 220, 48);
        openButton.transform.SetAsLastSibling();
        window = gui.CreateWoodpanel(root, center, center, Vector2.zero, 520, 378, true);
        window.SetActive(false);
        TextLine("Перековка снаряжения", 148, 29, gui.ValheimOrange, 450);
        TextLine("Выберите предмет из своего инвентаря", 111, 17, Color.white, 450);
        itemText = TextLine("", 22, 21, Color.white, 370);
        trendText = TextLine("", -33, 17, Color.white, 430);
        costText = TextLine("", -85, 17, gui.ValheimOrange, 400);
        var icon = new GameObject("Предмет", typeof(RectTransform), typeof(Image));
        icon.transform.SetParent(window.transform, false);
        var rect = (RectTransform)icon.transform;
        rect.anchorMin = rect.anchorMax = center;
        rect.anchoredPosition = new Vector2(0, 71);
        rect.sizeDelta = new Vector2(48, 48);
        itemIcon = icon.GetComponent<Image>();
        itemIcon.preserveAspect = true;
        itemIcon.raycastTarget = false;
        ButtonAt("‹", -196, 50, 42, () => Refresh(-1));
        ButtonAt("›", 196, 50, 42, () => Refresh(1));
        rollButton = ButtonAt("Перековать", -94, -136, 158, Roll);
        ButtonAt("Закрыть", 94, -136, 158, () => window.SetActive(false));
        openButton.GetComponent<Button>().onClick.AddListener(() =>
        {
            window.SetActive(true);
            Refresh(0);
        });
    }

    private static Text TextLine(string value, float y, int size, Color color, float width)
    {
        var gui = GUIManager.Instance;
        var center = new Vector2(0.5f, 0.5f);
        var text = gui.CreateText(value, window.transform, center, center, new Vector2(0, y),
            gui.AveriaSerifBold, size, color, true, Color.black, width, 54, false).GetComponent<Text>();
        text.alignment = TextAnchor.MiddleCenter;
        return text;
    }

    private static Button ButtonAt(string value, float x, float y, float width, UnityEngine.Events.UnityAction callback)
    {
        var center = new Vector2(0.5f, 0.5f);
        var button = GUIManager.Instance.CreateButton(value, window.transform, center, center,
            new Vector2(x, y), width, 37).GetComponent<Button>();
        button.onClick.AddListener(callback);
        return button;
    }

    private static void Refresh(int move)
    {
        var inv = Player.m_localPlayer?.GetInventory();
        if (inv == null || !window) return;
        var items = inv.GetAllItems().Where(Eligible).OrderBy(i => i.m_gridPos.y).ThenBy(i => i.m_gridPos.x).ToList();
        if (items.Count == 0)
        {
            selected = null;
            itemText.text = "Подходящих предметов нет.";
            trendText.text = costText.text = "";
            itemIcon.enabled = rollButton.interactable = false;
            return;
        }
        if (selected != null && items.Contains(selected)) selectedIndex = items.IndexOf(selected);
        selectedIndex = (Mathf.Clamp(selectedIndex, 0, items.Count - 1) + move + items.Count) % items.Count;
        selected = items[selectedIndex];
        itemText.text = Caption(selected) + $"\n<size=15>{selectedIndex + 1} из {items.Count}</size>";
        trendText.text = Summary(selected);
        int price = Price(selected);
        int paid = inv.CountItems(Coins, matchWorldLevel: false);
        costText.text = $"Цена: {price} монет  ·  В сумке: {paid}";
        itemIcon.sprite = selected.GetIcon();
        itemIcon.enabled = itemIcon.sprite;
        rollButton.interactable = paid >= price;
    }

    private static void Roll()
    {
        var inv = Player.m_localPlayer?.GetInventory();
        var item = selected;
        if (!AvailableTrader() || inv == null || !Eligible(item) || !inv.ContainsItem(item)) return;
        int price = Price(item);
        if (inv.CountItems(Coins, matchWorldLevel: false) < price) return;
        var previous = Current(item);
        int total = Weights.Sum() - (previous == null ? 0 : Weights[Array.IndexOf(Pool, previous)]);
        int random = Random.Next(total);
        int choice = 0;
        for (; choice < Weights.Length; choice++)
        {
            if (Pool[choice] == previous) continue;
            random -= Weights[choice];
            if (random < 0) break;
        }
        inv.RemoveItem(Coins, price, worldLevelBased: false);
        item.m_customData[RollKey] = choice.ToString(CultureInfo.InvariantCulture);
        item.m_customData[CountKey] = (Count(item) + 1).ToString(CultureInfo.InvariantCulture);
        if (item.m_shared.m_useDurability) item.m_durability = Mathf.Min(item.m_durability, item.GetMaxDurability());
        Refresh(0);
    }

    [HarmonyPatch(typeof(InventoryGrid), "CreateItemTooltip")]
    private static class Title
    {
        private static void Postfix(Item item, UITooltip tooltip)
        {
            if (Current(item) != null) tooltip.m_topic = Caption(item);
        }
    }

    [HarmonyPatch(typeof(ItemDrop), nameof(ItemDrop.GetHoverName))]
    private static class GroundName
    {
        private static void Postfix(ItemDrop __instance, ref string __result)
        {
            if (Current(__instance.m_itemData) != null) __result = Caption(__instance.m_itemData);
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.GetTooltip), new[] { typeof(Item), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    private static class Tooltip
    {
        private static void Postfix(Item item, bool crafting, bool appending, ref string __result)
        {
            if (!crafting && !appending && Current(item) != null) __result += "\n\n" + Summary(item);
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.GetDamage), new[] { typeof(int), typeof(float) })]
    private static class WeaponDamage
    {
        private static void Postfix(Item __instance, ref HitData.DamageTypes __result)
        {
            if (__instance.IsWeapon()) __result.Modify(Multiplier(__instance));
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.GetArmor), new[] { typeof(int), typeof(float) })]
    private static class Armor
    {
        private static void Postfix(Item __instance, ref float __result)
        {
            if (IsArmor(__instance)) __result *= Multiplier(__instance);
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.GetMaxDurability), new[] { typeof(int) })]
    private static class Durability
    {
        private static void Postfix(Item __instance, ref float __result)
        {
            if (IsTool(__instance)) __result *= Multiplier(__instance);
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.GetBaseBlockPower), new[] { typeof(int) })]
    private static class Block
    {
        private static void Postfix(Item __instance, ref float __result)
        {
            if (IsShield(__instance)) __result *= Multiplier(__instance);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetMaxCarryWeight))]
    private static class Carry
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            if (__instance != Player.m_localPlayer) return;
            foreach (var item in __instance.GetInventory().GetAllItems())
                if (IsAccessory(item) && (item.m_equipped || item.m_customData.ContainsKey("valheimru.accessories.slot")))
                    __result += Mathf.Round((Multiplier(item) - 1f) * 50f);
        }
    }
}
