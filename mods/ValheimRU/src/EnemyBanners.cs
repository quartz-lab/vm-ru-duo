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

namespace ValheimRU;

[BepInPlugin(Id, "Знамёна противников", "1.1.4")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class EnemyBanners : BaseUnityPlugin
{
    private const string Id = "valheimru.enemybanners";
    private const string Art = "BannerMeshy";
    private static ConfigEntry<int> required;
    private static ConfigEntry<int> trophies;
    private static ConfigEntry<float> radius;
    private static ConfigEntry<float> outgoing;
    private static ConfigEntry<float> incoming;
    private static readonly Dictionary<string, string> StatByPiece = new(StringComparer.Ordinal);
    private static readonly HashSet<BannerAura> Placed = new();
    private static readonly string[] Styles = { "piece_banner01", "piece_banner02", "piece_banner03", "piece_banner04", "piece_banner05" };
    private static GameObject rangeMarker;
    private readonly HashSet<int> activeBonuses = new();
    private readonly HashSet<int> nearbyBonuses = new();
    private Player statusOwner;
    private float nextScan;
    private static float Radius => Mathf.Clamp(radius.Value, 1, 100);
    private static float OutgoingFactor => Mathf.Clamp(outgoing.Value, 1, 2);
    private static float IncomingFactor => Mathf.Clamp(incoming.Value, .3f, 1);

    private void Awake()
    {
        required = Config.Bind("Рецепт", "Побед до открытия", 100, "Учитываются победы из штатной статистики персонажа.");
        trophies = Config.Bind("Рецепт", "Трофеи", 4, "Количество трофеев соответствующего вида.");
        radius = Config.Bind("Аура", "Радиус", 30f, "Радиус действия от игрока до знамени в метрах.");
        outgoing = Config.Bind("Аура", "Наносимый урон", 1.12f, "Множитель урона по соответствующим противникам.");
        incoming = Config.Bind("Аура", "Получаемый урон", 0.88f, "Множитель урона от соответствующих противников.");
        PrefabManager.OnVanillaPrefabsAvailable += AddBanners;
        new Harmony(Id).PatchAll();
    }

    private static void AddBanners()
    {
        var variants = PrefabManager.Cache.GetPrefabs(typeof(GameObject)).Values.OfType<GameObject>().Where(obj => obj).OrderBy(obj => obj.name, StringComparer.Ordinal).ToArray();
        var styles = Styles.Where(style => PrefabManager.Instance.GetPrefab(style)).ToArray();
        if (styles.Length == 0) throw new InvalidOperationException("Не найдены игровые модели знамён.");
        rangeMarker = PrefabManager.Instance.GetPrefab("piece_workbench").GetComponent<CraftingStation>().m_areaMarker;
        var species = new SortedDictionary<string, (string trophy, int hash)>(StringComparer.Ordinal);
        var skins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var candidate in variants)
        {
            if (!candidate || !candidate.GetComponent<MonsterAI>() || !candidate.GetComponent<CharacterDrop>()) continue;
            var character = candidate.GetComponent<Character>();
            if (!character || string.IsNullOrWhiteSpace(character.m_name) ||
                character.m_faction == Character.Faction.AnimalsVeg) continue;
            string skin = "BannerRaid_" + candidate.name;
            if (ItemArt.HasAlbedo(skin)) skins.TryAdd(character.m_name, skin);
            if (species.ContainsKey(character.m_name)) continue;
            var drops = candidate.GetComponent<CharacterDrop>().m_drops;
            var trophy = drops?.Select(drop => drop.m_prefab).FirstOrDefault(prefab =>
                prefab && prefab.name.StartsWith("Trophy", StringComparison.OrdinalIgnoreCase));
            if (trophy) species.Add(character.m_name, (trophy.name, character.m_name.GetStableHashCode()));
        }

        foreach (var pair in species)
        {
            string token = pair.Key;
            skins.TryGetValue(token, out string skin);
            int hash = pair.Value.hash;
            string prefab = "ValheimRU_Banner_" + unchecked((uint)hash).ToString("X8");
            string style = styles[(int)(unchecked((uint)hash) % (uint)styles.Length)];
            var config = new PieceConfig
            {
                Name = "Знамя · " + token,
                Description = $"Совершите {Mathf.Clamp(required.Value, 1, 10000)} побед над этим видом. Знамя уменьшает урон от него и усиливает ваши удары по нему.",
                PieceTable = "Hammer",
                Category = "Furniture",
                Icon = ItemArt.Icon(skin ?? Art),
                Requirements = new[]
                {
                    new RequirementConfig(pair.Value.trophy, Mathf.Clamp(trophies.Value, 1, 100), 0, true),
                    new RequirementConfig("Wood", 5, 0, true)
                }
            };
            var custom = new CustomPiece(prefab, style, config);
            ItemArt.HideSource(custom.PiecePrefab);
            var model = ItemArt.Add(custom.PiecePrefab, Art, skin);
            var aura = custom.PiecePrefab.AddComponent<BannerAura>();
            aura.Species = token;
            aura.Foot = AddPlacement(custom.Piece, model);
            if (!PieceManager.Instance.AddPiece(custom)) continue;
            StatByPiece.Add(prefab, token);

            var bonus = ScriptableObject.CreateInstance<BannerStatus>();
            bonus.name = prefab + "_Aura";
            bonus.m_name = "Знамя · " + token;
            bonus.m_icon = config.Icon;
            bonus.Species = token;
            aura.BonusHash = bonus.NameHash();
            Jotunn.Managers.ItemManager.Instance.AddStatusEffect(new CustomStatusEffect(bonus, false));
        }
        PrefabManager.OnVanillaPrefabsAvailable -= AddBanners;
    }

    private static Vector3 AddPlacement(Piece piece, GameObject model)
    {
        var root = piece.transform;
        foreach (var collider in piece.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
            Destroy(collider);
        }
        foreach (Transform child in root)
            if (child.CompareTag("snappoint")) child.tag = "Untagged";

        var meshes = model.GetComponentsInChildren<MeshFilter>();
        var bounds = meshes[0].sharedMesh.bounds;
        foreach (var mesh in meshes) bounds.Encapsulate(mesh.sharedMesh.bounds);
        Vector3 foot = new Vector3(0f, bounds.min.y, .06f);
        float barHeight = bounds.max.y - bounds.size.y * .075f;
        AddSnap(root, "Древко · Низ", foot);
        AddSnap(root, "Перекладина · Верх", new Vector3(0f, barHeight, 0f));

        var colliderRoot = new GameObject("Коллайдер знамени") { layer = LayerMask.NameToLayer("piece") };
        colliderRoot.transform.SetParent(root, false);
        var pole = colliderRoot.AddComponent<BoxCollider>();
        pole.center = new Vector3(foot.x, bounds.center.y, foot.z);
        pole.size = new Vector3(.085f, bounds.size.y, .085f);
        var cloth = colliderRoot.AddComponent<BoxCollider>();
        cloth.center = new Vector3(0f, barHeight - bounds.size.y * .36f, bounds.center.z);
        cloth.size = new Vector3(bounds.size.x, bounds.size.y * .72f, bounds.size.z);
        piece.m_clipGround = piece.m_clipEverything = piece.m_notOnFloor = false;
        return foot;
    }

    private static void AddSnap(Transform parent, string name, Vector3 position)
    {
        var snap = new GameObject(name) { tag = "snappoint" };
        snap.transform.SetParent(parent, false);
        snap.transform.localPosition = position;
    }

    public sealed class BannerAura : MonoBehaviour
    {
        public string Species;
        public Vector3 Foot;
        public int BonusHash;
        private CircleProjector preview;

        private void OnEnable() { if (GetComponent<ZNetView>()?.IsValid() == true) Placed.Add(this); }
        private void Start() { if (GetComponent<ZNetView>()?.IsValid() == true) Placed.Add(this); }
        private void OnDisable() => Placed.Remove(this);

        internal bool Covers(Vector3 position) =>
            (transform.TransformPoint(Foot) - position).sqrMagnitude <= Radius * Radius;

        internal void ShowPreview()
        {
            if (!preview)
            {
                if (!rangeMarker) return;
                var marker = Instantiate(rangeMarker, transform, false);
                marker.transform.localPosition = Foot;
                preview = marker.GetComponent<CircleProjector>();
                marker.SetActive(true);
            }
            if (preview) preview.m_radius = Radius;
        }
    }

    public sealed class BannerStatus : StatusEffect
    {
        public string Species;

        public override string GetTooltipString()
        {
            string enemy = Localization.instance.Localize(Species);
            int offense = Mathf.RoundToInt((OutgoingFactor - 1f) * 100);
            int defense = Mathf.RoundToInt((1f - IncomingFactor) * 100);
            return $"+{offense}% к урону по существам вида «{enemy}».\nУрон от них снижен на {defense}%.";
        }
    }

    private void Update()
    {
        var player = Player.m_localPlayer;
        if (!player || !player.IsOwner() || Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + .25f;
        if (player != statusOwner)
        {
            statusOwner = player;
            activeBonuses.Clear();
        }

        nearbyBonuses.Clear();
        if (!player.IsDead())
            foreach (var banner in Placed)
                if (banner && banner.BonusHash != 0 && banner.Covers(player.transform.position))
                    nearbyBonuses.Add(banner.BonusHash);

        var effects = player.GetSEMan();
        foreach (int effect in activeBonuses)
            if (!nearbyBonuses.Contains(effect)) effects.RemoveStatusEffect(effect, quiet: true);
        foreach (int effect in nearbyBonuses)
            if (!effects.HaveStatusEffect(effect)) effects.AddStatusEffect(effect);
        activeBonuses.Clear();
        activeBonuses.UnionWith(nearbyBonuses);
    }

    private static bool Near(Player player, Character enemy)
    {
        foreach (var aura in Placed)
            if (aura && aura.Species == enemy.m_name && aura.Covers(player.transform.position)) return true;
        return false;
    }

    [HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
    private static class PlacementPreview
    {
        private static void Postfix(Player __instance, GameObject ___m_placementGhost)
        {
            if (__instance == Player.m_localPlayer && ___m_placementGhost && ___m_placementGhost.activeInHierarchy &&
                ___m_placementGhost.TryGetComponent<BannerAura>(out var aura))
                aura.ShowPreview();
        }
    }

    private static float Wins(PlayerProfile profile, string species) =>
        profile != null && profile.m_playerStats[0].m_enemyStats[0].TryGetValue(species, out float value) ? value : 0f;

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Piece), typeof(Player.RequirementMode) })]
    private static class Recipe
    {
        private static void Postfix(Player __instance, Piece piece, Player.RequirementMode mode, ref bool __result)
        {
            if (__instance != Player.m_localPlayer || !Game.instance ||
                !StatByPiece.TryGetValue(Utils.GetPrefabName(piece.gameObject), out string species)) return;
            bool unlocked = Wins(Game.instance.GetPlayerProfile(), species) >= Mathf.Clamp(required.Value, 1, 10000);
            __result = unlocked && (mode == Player.RequirementMode.IsKnown || __result);
        }
    }

    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.IncrementStatEnemy))]
    private static class Unlock
    {
        private static void Postfix(PlayerProfile __instance, string name, float amount)
        {
            var player = Player.m_localPlayer;
            if (!player || !Game.instance || __instance != Game.instance.GetPlayerProfile() ||
                !StatByPiece.ContainsValue(name)) return;
            float total = Wins(__instance, name);
            int threshold = Mathf.Clamp(required.Value, 1, 10000);
            if (total < threshold || total - amount >= threshold) return;
            AccessTools.Method(typeof(Player), "UpdateKnownRecipesList").Invoke(player, null);
            player.Message(MessageHud.MessageType.TopLeft, Localization.instance.Localize("Открыто знамя · " + name));
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    private static class Attack
    {
        private static void Prefix(Character __instance, ref HitData hit)
        {
            if (Placed.Count == 0 || __instance.IsPlayer() || hit.GetAttacker() is not Player player ||
                player != Player.m_localPlayer || !Near(player, __instance)) return;
            hit = hit.Clone();
            hit.ApplyModifier(OutgoingFactor);
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    private static class Defend
    {
        private static void Prefix(Character __instance, ref HitData hit)
        {
            if (Placed.Count == 0 || __instance is not Player player || player != Player.m_localPlayer ||
                hit.GetAttacker() is not Character enemy || enemy.IsPlayer() || !Near(player, enemy)) return;
            hit = hit.Clone();
            hit.ApplyModifier(IncomingFactor);
        }
    }
}


