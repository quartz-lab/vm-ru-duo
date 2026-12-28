using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Проклятые аксессуары", "1.0.0")]
[BepInDependency(Accessories.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class CursedAccessories : BaseUnityPlugin
{
    private const string Id = "valheimru.cursedaccessories";
    private const string Glass = "cursed_glass";
    private static ConfigEntry<float> damage;
    private static ConfigEntry<float> health;

    private void Awake()
    {
        damage = Config.Bind("Проклятое стекло", "Множитель урона", 2f, "Множитель исходящего урона по существам.");
        health = Config.Bind("Проклятое стекло", "Доля здоровья", 0.5f, "Доля максимального здоровья от обычного.");
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_CursedGlass", Model = "Crystal", Name = "Проклятое стекло",
            Description = "Усиливает удары по противникам. Пока стекло надето, запас здоровья сильно снижен.",
            Recipe = new[] { new RequirementConfig("Crystal", 3), new RequirementConfig("Obsidian", 5), new RequirementConfig("Chain", 1) },
            Effects = new[] { Glass }
        });
        new Harmony(Id).PatchAll();
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    private static class Damage
    {
        private static void Prefix(Character __instance, ref HitData hit)
        {
            if (!__instance.IsPlayer() && hit.GetAttacker() is Player attacker && Accessories.Has(attacker, Glass))
            {
                hit = hit.Clone();
                hit.ApplyModifier(Mathf.Clamp(damage.Value, 1, 4));
            }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetMaxHealth), new[] { typeof(float), typeof(bool) })]
    private static class Health
    {
        private static void Prefix(Player __instance, ref float health, out bool __state)
        {
            __state = Accessories.Has(__instance, Glass);
            if (__state) health *= Mathf.Clamp(CursedAccessories.health.Value, 0.1f, 1f);
        }

        private static void Postfix(Player __instance, bool __state)
        {
            if (__state && __instance.GetHealth() > __instance.GetMaxHealth())
                __instance.SetHealth(__instance.GetMaxHealth());
        }
    }
}

