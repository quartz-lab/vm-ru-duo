using System;
using BepInEx;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Спальный мешок", "1.1.1")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Bedroll : BaseUnityPlugin
{
    private const string Id = "valheimru.bedroll";
    internal const string Prefab = "ValheimRU_Bedroll";
    private const string Kit = "ValheimRU_BedrollKit";
    private static AccessTools.FieldRef<Bed, ZNetView> view;

    private void Awake()
    {
        view = AccessTools.FieldRefAccess<Bed, ZNetView>("m_nview");
        PrefabManager.OnVanillaPrefabsAvailable += AddPiece;
        new Harmony(Id).PatchAll();
    }

    private void AddPiece()
    {
        var kit = new CustomItem(Kit, "DeerHide", new ItemConfig
        {
            Name = "Свёрнутый спальник",
            Description = "Разложите молотком в лагере или на привале. При разборе заберите свёрнутый мешок с собой.",
            CraftingStation = "piece_workbench",
            Weight = 1.5f,
            Icons = new[] { ItemArt.Icon("BedrollKit") },
            Requirements = new[]
            {
                new RequirementConfig("LeatherScraps", 4),
                new RequirementConfig("DeerHide", 2)
            }
        });
        ItemArt.ReplaceItem(kit.ItemPrefab, "BedrollKit");
        kit.ItemDrop.m_itemData.m_shared.m_maxStackSize = 1;
        Jotunn.Managers.ItemManager.Instance.AddItem(kit);
        var config = new PieceConfig
        {
            Name = "Спальный мешок",
            Description = "Разложите у костра и отдохните. При разборе заберите спальник с собой.",
            PieceTable = "Hammer",
            Category = "Furniture",
            Icon = ItemArt.Icon("Bedroll"),
            Requirements = new[]
            {
                new RequirementConfig(Kit, 1, 0, true)
            }
        };
        var piece = new CustomPiece(Prefab, "bed", config);
        Restyle(piece.PiecePrefab);
        PieceManager.Instance.AddPiece(piece);
        PrefabManager.OnVanillaPrefabsAvailable -= AddPiece;
    }

    private static void Restyle(GameObject prefab)
    {
        var bed = prefab.GetComponent<Bed>();
        ItemArt.HideSource(prefab);
        foreach (var collider in prefab.GetComponentsInChildren<Collider>(true))
            collider.enabled = false;
        var surface = prefab.AddComponent<BoxCollider>();
        surface.center = new Vector3(0, .085f, 0);
        surface.size = new Vector3(.97f, .17f, 1.98f);
        var roll = ItemArt.Add(prefab, "Bedroll");
        roll.transform.localRotation = Quaternion.Euler(0, 180f, 0);
        var wear = prefab.GetComponent<WearNTear>();
        wear.m_autoCreateFragments = false;
        wear.m_fragmentRoots = Array.Empty<GameObject>();
        var position = bed.m_spawnPoint.localPosition;
        bed.m_spawnPoint.localPosition = new Vector3(position.x, .15f, position.z);
    }

    private static bool IsBedroll(Bed bed) => Utils.GetPrefabName(bed.gameObject) == Prefab;

    [HarmonyPatch(typeof(Bed), nameof(Bed.GetHoverName))]
    private static class NamePatch
    {
        private static void Postfix(Bed __instance, ref string __result)
        {
            if (IsBedroll(__instance)) __result = "Спальный мешок";
        }
    }

    [HarmonyPatch(typeof(Bed), nameof(Bed.GetHoverText))]
    private static class HintPatch
    {
        private static void Postfix(Bed __instance, ref string __result)
        {
            if (IsBedroll(__instance))
                __result = Localization.instance.Localize("Спальный мешок\n[<color=yellow><b>$KEY_Use</b></color>] Лечь спать");
        }
    }

    [HarmonyPatch(typeof(Bed), nameof(Bed.Interact))]
    private static class SleepPatch
    {


        private static bool Prefix(Bed __instance, Humanoid human, bool repeat, ref bool __result)
        {
            if (!IsBedroll(__instance)) return true;
            __result = false;
            if (repeat || human is not Player player || !view(__instance).IsValid() ||
                !PrivateArea.CheckAccess(__instance.transform.position)) return false;

            string error = !EnvMan.CanSleep() ? "$msg_cantsleep" :
                player.IsSensed() ? "$msg_bedenemiesnearby" :
                player.GetSEMan().HaveStatusEffect("Wet".GetStableHashCode()) ? "$msg_bedwet" :
                !EffectArea.IsPointInsideArea(__instance.transform.position, EffectArea.Type.Heat) ? "$msg_bednofire" : null;
            if (error != null)
                player.Message(MessageHud.MessageType.Center, error);
            else
                player.AttachStart(__instance.m_spawnPoint, __instance.gameObject, true, true, false,
                    "attach_bed", new UnityEngine.Vector3(0f, 0.5f, 0f));
            return false;
        }
    }
}


