using System;
using BepInEx;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Мусоросжигатель", "1.0.0")]
[BepInDependency(Jotunn.Main.ModGuid)]
[BepInDependency("goldenrevolver.quick_stack_store", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("Azumatt.AzuCraftyBoxes", BepInDependency.DependencyFlags.SoftDependency)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class WasteBurner : BaseUnityPlugin
{
    private const string Id = "valheimru.wasteburner";
    internal const string Prefab = "ValheimRU_WasteBurner";
    private int stone;
    private int coal;
    private int wood;

    private void Awake()
    {
        stone = Config.Bind("Рецепт", "Камень", 6, "Количество камня. Перезапустите игру после изменения.").Value;
        wood = Config.Bind("Рецепт", "Древесина", 4, "Количество древесины. Перезапустите игру после изменения.").Value;
        coal = Config.Bind("Рецепт", "Уголь", 0, "Количество угля для строительства. Перезапустите игру после изменения.").Value;
        PrefabManager.OnVanillaPrefabsAvailable += AddPiece;
        var harmony = new Harmony(Id);
        harmony.PatchAll(typeof(LeverHint));
        var quickStackType = AccessTools.TypeByName("QuickStackStore.AreaStackRestockHelper");
        var quickStack = quickStackType == null ? null : AccessTools.Method(quickStackType, "ShouldAffectNonOwnerContainer");
        if (quickStack != null)
            harmony.Patch(quickStack, postfix: new HarmonyMethod(typeof(WasteBurner), nameof(SkipNearbyStack)));
        var craftType = AccessTools.TypeByName("AzuCraftyBoxes.Util.Functions.MiscFunctions");
        var craft = craftType == null ? null : AccessTools.Method(craftType, "ShouldSkipContainer");
        if (craft != null)
            harmony.Patch(craft, postfix: new HarmonyMethod(typeof(WasteBurner), nameof(SkipNearbyCraft)));
    }

    private static bool IsBurner(Container container) => container &&
        (Utils.GetPrefabName(container.gameObject) == Prefab ||
            (container.GetComponentInParent<Incinerator>() is Incinerator incinerator &&
                Utils.GetPrefabName(incinerator.gameObject) == Prefab));

    private static void SkipNearbyStack(Container container, ref bool __result)
    {
        if (IsBurner(container)) __result = false;
    }

    private static void SkipNearbyCraft(Container container, ref bool __result)
    {
        if (IsBurner(container)) __result = true;
    }

    private void AddPiece()
    {
        var config = new PieceConfig
        {
            Name = "Мусоросжигатель",
            Description = "Сложите ненужные предметы внутрь, закройте контейнер и потяните рычаг. Всё содержимое исчезнет безвозвратно.",
            PieceTable = "Hammer",
            Category = "Crafting",
            Requirements = new[]
            {
                new RequirementConfig("Stone", Mathf.Clamp(stone, 1, 200)),
                new RequirementConfig("Wood", Mathf.Clamp(wood, 1, 200)),
                new RequirementConfig("Coal", Mathf.Clamp(coal, 0, 200))
            }
        };
        if (coal <= 0) config.Requirements = new[] { config.Requirements[0], config.Requirements[1] };

        var piece = new CustomPiece(Prefab, "incinerator", config);
        var burner = piece.PiecePrefab.GetComponent<Incinerator>();
        burner.m_conversions.Clear();
        burner.m_defaultResult = null;
        burner.m_defaultCost = 0;
        burner.m_effectDelayMin = 0.6f;
        burner.m_effectDelayMax = 0.8f;
        // The native lightning AOE is separate from the lever's visual and sound effects.
        var effect = new GameObject("WasteBurner_EmptyEffect");
        effect.transform.SetParent(piece.PiecePrefab.transform, false);
        effect.AddComponent<BurnerEffectCleanup>();
        burner.m_lightingAOEs = effect;
        burner.m_container.m_name = "Мусоросжигатель";
        if (!PieceManager.Instance.AddPiece(piece))
            throw new InvalidOperationException("Не удалось зарегистрировать мусоросжигатель.");
        PrefabManager.OnVanillaPrefabsAvailable -= AddPiece;
    }

    [HarmonyPatch(typeof(Incinerator), nameof(Incinerator.GetLeverHoverText))]
    private static class LeverHint
    {
        private static bool Prefix(Incinerator __instance, ref string __result)
        {
            if (Utils.GetPrefabName(__instance.gameObject) != Prefab) return true;
            bool allowed = PrivateArea.CheckAccess(__instance.transform.position);
            __result = Localization.instance.Localize(allowed
                ? "[<color=yellow><b>$KEY_Use</b></color>] Уничтожить всё содержимое"
                : "Мусоросжигатель\n$piece_noaccess");
            return false;
        }
    }
}


public sealed class BurnerEffectCleanup : MonoBehaviour
{
    private void Start()
    {
        if (transform.parent == null) Destroy(gameObject);
    }
}


