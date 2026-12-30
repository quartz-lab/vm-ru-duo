using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimRU;

[BepInPlugin(Id, "Комплекты оружия", "1.0.1")]
[BepInDependency("Therzie.Warfare", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class WeaponSets : BaseUnityPlugin
{
    private const string Id = "valheimru.weaponsets";
    private static ConfigEntry<KeyboardShortcut> swap;
    private static ConfigEntry<KeyboardShortcut>[] save;
    private static AccessTools.FieldRef<Humanoid, Item> right;
    private static AccessTools.FieldRef<Humanoid, Item> left;
    private static AccessTools.FieldRef<Humanoid, Item> hiddenRight;
    private static AccessTools.FieldRef<Humanoid, Item> hiddenLeft;
    private static int handledFrame = -1;
    private static Player lastPlayer;
    private static int activeSet = -1;
    private delegate void WarfareControls(Player __instance, bool attackHold, ref bool block, ref bool blockHold);
    private static WarfareControls warfareControls;

    private void Awake()
    {
        var defaultSwap = new KeyboardShortcut(KeyCode.F8);
        swap = Config.Bind("Клавиши", "Переключить", defaultSwap, "Достать оружие из другого комплекта.");
        var defaultsUpdated = Config.Bind("Обновление", "Проверка клавиши переключения", false);
        if (!defaultsUpdated.Value)
        {
            if (swap.Value.Equals(new KeyboardShortcut(KeyCode.R, KeyCode.LeftAlt))) swap.Value = defaultSwap;
            defaultsUpdated.Value = true;
        }
        save = new[]
        {
            Config.Bind("Клавиши", "Запомнить первый", new KeyboardShortcut(KeyCode.Alpha1, KeyCode.LeftAlt), "Запомнить оружие и щит в руках как первый комплект."),
            Config.Bind("Клавиши", "Запомнить второй", new KeyboardShortcut(KeyCode.Alpha2, KeyCode.LeftAlt), "Запомнить оружие и щит в руках как второй комплект.")
        };
        right = AccessTools.FieldRefAccess<Humanoid, Item>("m_rightItem");
        left = AccessTools.FieldRefAccess<Humanoid, Item>("m_leftItem");
        hiddenRight = AccessTools.FieldRefAccess<Humanoid, Item>("m_hiddenRightItem");
        hiddenLeft = AccessTools.FieldRefAccess<Humanoid, Item>("m_hiddenLeftItem");
        var harmony = new Harmony(Id);
        harmony.PatchAll();
        KeepBowBlock(harmony);
    }

    private void KeepBowBlock(Harmony harmony)
    {
        var controls = AccessTools.Method(typeof(Player), nameof(Player.SetControls));
        var zoomPatch = Harmony.GetPatchInfo(controls)?.Prefixes.FirstOrDefault(patch =>
            patch.PatchMethod.DeclaringType?.FullName == "Warfare.BowZoom+Player_SetControls_BowZoom");
        if (zoomPatch == null) return;
        MethodInfo original = zoomPatch.PatchMethod;
        warfareControls = AccessTools.MethodDelegate<WarfareControls>(original);
        var filter = new HarmonyMethod(AccessTools.Method(typeof(WeaponSets), nameof(FilterBowZoom)),
            zoomPatch.priority, zoomPatch.before, zoomPatch.after);
        harmony.Patch(controls, prefix: filter);
        harmony.Unpatch(controls, original);
    }

    private static void FilterBowZoom(Player __instance, bool attackHold, ref bool block, ref bool blockHold)
    {
        var weapon = __instance.GetCurrentWeapon();
        if (weapon?.m_shared.m_itemType == Item.ItemType.Bow && weapon.m_shared.m_attack.m_bowDraw)
        {
            // Let Warfare reset its zoom state while the original inputs reach vanilla bow draw.
            bool ignoredBlock = false;
            bool ignoredHold = false;
            warfareControls(__instance, attackHold, ref ignoredBlock, ref ignoredHold);
        }
        else
            warfareControls(__instance, attackHold, ref block, ref blockHold);
    }

    [HarmonyPatch(typeof(Player), "TakeInput")]
    private static class InputPatch
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!__result || __instance != Player.m_localPlayer || handledFrame == Time.frameCount || __instance.InAttack() ||
                __instance.InDodge() || __instance.InMinorAction() || __instance.IsDrawingBow() ||
                __instance.IsAttached() || __instance.IsStaggering()) return;
            if (lastPlayer != __instance)
            {
                lastPlayer = __instance;
                activeSet = -1;
            }
            for (int set = 0; set < save.Length; set++)
            {
                if (!save[set].Value.IsDown()) continue;
                handledFrame = Time.frameCount;
                Remember(__instance, set);
                return;
            }
            if (swap.Value.IsDown())
            {
                handledFrame = Time.frameCount;
                Swap(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.UseHotbarItem))]
    private static class Hotbar
    {
        private static bool Prefix(Player __instance) =>
            __instance != Player.m_localPlayer || handledFrame != Time.frameCount;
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
        activeSet = set;
        Say(player, $"Комплект {set + 1} сохранён.");
    }

    private static bool HasRole(Item item, string tag, string role) =>
        item != null && item.m_customData.TryGetValue(tag, out string value) && value == role;

    private static void Swap(Player player)
    {
        Item current = new[] { right(player), left(player), hiddenRight(player), hiddenLeft(player) }
            .FirstOrDefault(IsPrimary);
        bool first = HasRole(current, Tag(0), "weapon");
        bool second = HasRole(current, Tag(1), "weapon");
        int target = first && (!second || activeSet != 1) ? 1 : 0;
        var items = player.GetInventory().GetAllItems();
        string tag = Tag(target);
        Item weapon = items.FirstOrDefault(item => HasRole(item, tag, "weapon") && IsPrimary(item));
        Item shield = items.FirstOrDefault(item => HasRole(item, tag, "shield") && IsShield(item));
        bool expectsShield = player.TryGetUniqueKeyValue("valheimru_set_" + target, out string flag) && flag == "shield";
        if (weapon == null || (expectsShield && shield == null) ||
            !Usable(weapon) || (shield != null && (!Usable(shield) ||
                weapon.m_shared.m_itemType is not (Item.ItemType.OneHandedWeapon or Item.ItemType.Torch))))
        {
            Say(player, $"Комплект {target + 1} недоступен. Проверьте оружие и щит в инвентаре.");
            return;
        }

        var oldRight = right(player);
        var oldLeft = left(player);
        var oldHiddenRight = hiddenRight(player);
        var oldHiddenLeft = hiddenLeft(player);
        player.UnequipItem(oldLeft, false);
        player.UnequipItem(oldRight, false);
        if (!player.EquipItem(weapon, true) || (shield != null && !player.EquipItem(shield, true)))
        {
            player.UnequipItem(shield, false);
            player.UnequipItem(weapon, false);
            if (oldRight != null) player.EquipItem(oldRight, false);
            if (oldLeft != null) player.EquipItem(oldLeft, false);
            hiddenRight(player) = oldHiddenRight;
            hiddenLeft(player) = oldHiddenLeft;
            Say(player, "Сейчас этот комплект экипировать нельзя.");
            return;
        }

        hiddenLeft(player) = hiddenRight(player) = null;
        activeSet = target;
        Say(player, $"Комплект {target + 1}");
    }

    private static bool Usable(Item item) =>
        item.IsEquipable() && (!item.m_shared.m_useDurability || item.m_durability > 0);
}


