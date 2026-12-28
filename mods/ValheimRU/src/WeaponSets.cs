using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimRU;

[BepInPlugin(Id, "Комплекты оружия", "1.0.0")]
public sealed class WeaponSets : BaseUnityPlugin
{
    private const string Id = "valheimru.weaponsets";
    private static ConfigEntry<KeyboardShortcut> swap;
    private static ConfigEntry<KeyboardShortcut>[] save;
    private static AccessTools.FieldRef<Humanoid, Item> right;
    private static AccessTools.FieldRef<Humanoid, Item> left;
    private static AccessTools.FieldRef<Humanoid, Item> hiddenRight;
    private static AccessTools.FieldRef<Humanoid, Item> hiddenLeft;

    private void Awake()
    {
        swap = Config.Bind("Клавиши", "Переключить", new KeyboardShortcut(KeyCode.R, KeyCode.LeftAlt), "Достать оружие из другого комплекта.");
        save = new[]
        {
            Config.Bind("Клавиши", "Запомнить первый", new KeyboardShortcut(KeyCode.Alpha1, KeyCode.LeftAlt), "Запомнить оружие и щит в руках как первый комплект."),
            Config.Bind("Клавиши", "Запомнить второй", new KeyboardShortcut(KeyCode.Alpha2, KeyCode.LeftAlt), "Запомнить оружие и щит в руках как второй комплект.")
        };
        right = AccessTools.FieldRefAccess<Humanoid, Item>("m_rightItem");
        left = AccessTools.FieldRefAccess<Humanoid, Item>("m_leftItem");
        hiddenRight = AccessTools.FieldRefAccess<Humanoid, Item>("m_hiddenRightItem");
        hiddenLeft = AccessTools.FieldRefAccess<Humanoid, Item>("m_hiddenLeftItem");
        new Harmony(Id).PatchAll(typeof(InputPatch));
    }

    [HarmonyPatch(typeof(Player), "TakeInput")]
    private static class InputPatch
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!__result || __instance != Player.m_localPlayer || __instance.InAttack() ||
                __instance.InDodge() || __instance.InMinorAction() || __instance.IsDrawingBow() ||
                __instance.IsAttached() || __instance.IsStaggering()) return;
            for (int set = 0; set < save.Length; set++)
            {
                if (!save[set].Value.IsDown()) continue;
                Remember(__instance, set);
                return;
            }
            if (swap.Value.IsDown()) Swap(__instance);
        }
    }

    private static string Tag(int set) => Id + "." + set;
    private static bool IsPrimary(Item item) => item?.IsWeapon() == true || item?.m_shared.m_itemType == Item.ItemType.Tool;
    private static bool IsShield(Item item) => item?.m_shared.m_itemType == Item.ItemType.Shield;
    private static void Say(Player player, string text) => player.Message(MessageHud.MessageType.Center, text);

    private static void Remember(Player player, int set)
    {
        Item main = IsPrimary(right(player)) ? right(player) : left(player);
        Item shield = IsShield(left(player)) ? left(player) : null;
        if (!IsPrimary(main))
        {
            Say(player, "Сначала возьмите оружие в руки.");
            return;
        }

        string tag = Tag(set);
        foreach (var item in player.GetInventory().GetAllItems()) item.m_customData.Remove(tag);
        main.m_customData[tag] = "weapon";
        if (shield != null) shield.m_customData[tag] = "shield";
        player.AddUniqueKeyValue("valheimru_set_" + set, shield != null ? "shield" : "none");
        Say(player, $"Комплект {set + 1} сохранён.");
    }

    private static bool HasRole(Item item, string tag, string role) =>
        item != null && item.m_customData.TryGetValue(tag, out string value) && value == role;

    private static void Swap(Player player)
    {
        Item current = right(player) ?? left(player) ?? hiddenRight(player) ?? hiddenLeft(player);
        int target = HasRole(current, Tag(0), "weapon") ||
            HasRole(left(player), Tag(0), "weapon") || HasRole(hiddenLeft(player), Tag(0), "weapon") ? 1 : 0;
        var items = player.GetInventory().GetAllItems();
        string tag = Tag(target);
        Item weapon = items.FirstOrDefault(item => HasRole(item, tag, "weapon") && IsPrimary(item));
        Item shield = items.FirstOrDefault(item => HasRole(item, tag, "shield") && IsShield(item));
        bool expectsShield = player.TryGetUniqueKeyValue("valheimru_set_" + target, out string flag) && flag == "shield";
        if (weapon == null || (expectsShield && shield == null) ||
            !Usable(weapon) || (shield != null && (!Usable(shield) || weapon.IsTwoHanded())))
        {
            Say(player, $"Комплект {target + 1} недоступен. Проверьте оружие и щит в инвентаре.");
            return;
        }

        var oldRight = right(player);
        var oldLeft = left(player);
        player.UnequipItem(oldLeft, false);
        player.UnequipItem(oldRight, false);
        if (!player.EquipItem(weapon, true) || (shield != null && !player.EquipItem(shield, true)))
        {
            player.UnequipItem(shield, false);
            player.UnequipItem(weapon, false);
            if (oldRight != null) player.EquipItem(oldRight, false);
            if (oldLeft != null) player.EquipItem(oldLeft, false);
            Say(player, "Сейчас этот комплект экипировать нельзя.");
            return;
        }

        hiddenLeft(player) = hiddenRight(player) = null;
        Say(player, $"Комплект {target + 1}");
    }

    private static bool Usable(Item item) =>
        item.IsEquipable() && (!item.m_shared.m_useDurability || item.m_durability > 0);
}


