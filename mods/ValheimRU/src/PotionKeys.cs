using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimRU;

[BepInPlugin(Id, "Клавиши зелий", "1.0.0")]
public sealed class PotionKeys : BaseUnityPlugin
{
    private const string Id = "valheimru.potions";
    private static ConfigEntry<KeyboardShortcut>[] keys;
    private static ConfigEntry<string>[] priorities;

    private void Awake()
    {
        keys = new[]
        {
            Config.Bind("Клавиши", "Здоровье", new KeyboardShortcut(KeyCode.Z, KeyCode.LeftAlt), "Выпить зелье здоровья."),
            Config.Bind("Клавиши", "Выносливость", new KeyboardShortcut(KeyCode.X, KeyCode.LeftAlt), "Выпить зелье выносливости."),
            Config.Bind("Клавиши", "Эйтр", new KeyboardShortcut(KeyCode.C, KeyCode.LeftAlt), "Выпить зелье эйтра.")
        };
        priorities = new[]
        {
            Config.Bind("Приоритет зелий", "Здоровье", "MeadHealthMajor,MeadHealthMedium,MeadHealthMinor,MeadHealthLingering", "Имена игровых предметов от высшего приоритета к низшему."),
            Config.Bind("Приоритет зелий", "Выносливость", "MeadStaminaLingering,MeadStaminaMedium,MeadStaminaMinor,MeadStaminaLingeringMedium_TW,MeadStaminaLingeringMinor_TW", "Имена игровых предметов от высшего приоритета к низшему."),
            Config.Bind("Приоритет зелий", "Эйтр", "MeadEitrLingering,MeadEitrMinor,MeadEitrMountain_TW,MeadEitrBlackForest_TW", "Имена игровых предметов от высшего приоритета к низшему.")
        };
        new Harmony(Id).PatchAll(typeof(InputPatch));
    }

    [HarmonyPatch(typeof(Player), "TakeInput")]
    private static class InputPatch
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!__result || __instance != Player.m_localPlayer) return;
            for (int category = 0; category < keys.Length; ++category)
            {
                if (!keys[category].Value.IsDown()) continue;
                Drink(__instance, priorities[category].Value);
                return;
            }
        }
    }

    private static void Drink(Player player, string priority)
    {
        var inventory = player.GetInventory();
        foreach (string entry in priority.Split(','))
        {
            string prefab = entry.Trim();
            foreach (Item item in inventory.GetAllItems())
            {
                if (!item.m_dropPrefab || item.m_dropPrefab.name != prefab ||
                    item.m_shared.m_itemType != Item.ItemType.Consumable || !item.m_shared.m_consumeStatusEffect ||
                    item.m_worldLevel < Game.m_worldLevel)
                    continue;
                player.UseItem(inventory, item, fromInventoryGui: true);
                return;
            }
        }
        player.Message(MessageHud.MessageType.Center, "Подходящего зелья в инвентаре нет.");
    }
}


