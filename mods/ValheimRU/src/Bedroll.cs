using BepInEx;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;

namespace ValheimRU;

[BepInPlugin(Id, "Спальный мешок", "1.0.0")]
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
            Requirements = new[]
            {
                new RequirementConfig("LeatherScraps", 4),
                new RequirementConfig("DeerHide", 2)
            }
        });
        kit.ItemDrop.m_itemData.m_shared.m_maxStackSize = 1;
        Jotunn.Managers.ItemManager.Instance.AddItem(kit);
        var config = new PieceConfig
        {
            Name = "Спальный мешок",
            Description = "Разложите у костра и отдохните. При разборе заберите спальник с собой.",
            PieceTable = "Hammer",
            Category = "Furniture",
            Requirements = new[]
            {
                new RequirementConfig(Kit, 1, 0, true)
            }
        };
        string baseName = "bed";
        var piece = new CustomPiece(Prefab, baseName, config);
        Restyle(piece.PiecePrefab);
        PieceManager.Instance.AddPiece(piece);
        PrefabManager.OnVanillaPrefabsAvailable -= AddPiece;
    }

    private static void Restyle(UnityEngine.GameObject prefab)
    {
        var bed = prefab.GetComponent<Bed>();
        var renderers = prefab.GetComponentsInChildren<UnityEngine.MeshRenderer>(true);
        UnityEngine.Material source = null;
        foreach (var renderer in renderers)
        {
            if (!source && renderer.sharedMaterial) source = renderer.sharedMaterial;
            renderer.enabled = false;
        }
        foreach (var collider in prefab.GetComponentsInChildren<UnityEngine.BoxCollider>(true))
        {
            var size = collider.size;
            size.y = UnityEngine.Mathf.Min(size.y, 0.18f);
            collider.size = size;
            var center = collider.center;
            center.y *= 0.25f;
            collider.center = center;
        }

        var position = bed.m_spawnPoint.localPosition;
        position.y *= 0.34f;
        bed.m_spawnPoint.localPosition = position;
        var cloth = source ? new UnityEngine.Material(source) : new UnityEngine.Material(UnityEngine.Shader.Find("Standard"));
        cloth.color = new UnityEngine.Color(0.39f, 0.27f, 0.17f);
        var seams = new UnityEngine.Material(cloth) { color = new UnityEngine.Color(0.25f, 0.15f, 0.08f) };
        var pillow = new UnityEngine.Material(cloth) { color = new UnityEngine.Color(0.62f, 0.51f, 0.34f) };
        Shape(prefab, UnityEngine.PrimitiveType.Cube, cloth,
            new UnityEngine.Vector3(0, 0.085f, 0), new UnityEngine.Vector3(0.9f, 0.17f, 1.85f),
            UnityEngine.Quaternion.identity);
        Shape(prefab, UnityEngine.PrimitiveType.Sphere, pillow,
            new UnityEngine.Vector3(0, 0.18f, 0.65f), new UnityEngine.Vector3(0.77f, 0.25f, 0.34f),
            UnityEngine.Quaternion.identity);
        foreach (float x in new[] { -0.39f, 0.39f })
            Shape(prefab, UnityEngine.PrimitiveType.Cube, seams,
                new UnityEngine.Vector3(x, 0.17f, 0), new UnityEngine.Vector3(0.055f, 0.02f, 1.86f),
                UnityEngine.Quaternion.identity);
    }

    private static void Shape(UnityEngine.GameObject prefab, UnityEngine.PrimitiveType shape,
        UnityEngine.Material material, UnityEngine.Vector3 offset, UnityEngine.Vector3 scale, UnityEngine.Quaternion rotation)
    {
        var part = UnityEngine.GameObject.CreatePrimitive(shape);
        part.transform.SetParent(prefab.transform, false);
        part.transform.localPosition = offset;
        part.transform.localScale = scale;
        part.transform.localRotation = rotation;
        part.GetComponent<UnityEngine.Renderer>().sharedMaterial = material;
        part.GetComponent<UnityEngine.Collider>().enabled = false;
        Destroy(part.GetComponent<UnityEngine.Collider>());
        part.layer = prefab.layer;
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


