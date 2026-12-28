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

[BepInPlugin(Id, "Знамёна противников", "1.0.0")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class EnemyBanners : BaseUnityPlugin
{
    private const string Id = "valheimru.enemybanners";
    private static ConfigEntry<int> required;
    private static ConfigEntry<int> trophies;
    private static ConfigEntry<float> radius;
    private static ConfigEntry<float> outgoing;
    private static ConfigEntry<float> incoming;
    private static readonly Dictionary<string, string> StatByPiece = new(StringComparer.Ordinal);
    private static readonly HashSet<BannerAura> Placed = new();
    private static readonly string[] Styles = { "piece_banner01", "piece_banner02", "piece_banner03", "piece_banner04", "piece_banner05" };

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
        var species = new SortedDictionary<string, (string trophy, int hash)>(StringComparer.Ordinal);
        foreach (var candidate in variants)
        {
            if (!candidate || !candidate.GetComponent<MonsterAI>() || !candidate.GetComponent<CharacterDrop>()) continue;
            var character = candidate.GetComponent<Character>();
            if (!character || string.IsNullOrWhiteSpace(character.m_name) ||
                character.m_faction == Character.Faction.AnimalsVeg || species.ContainsKey(character.m_name)) continue;
            var drops = candidate.GetComponent<CharacterDrop>().m_drops;
            var trophy = drops?.Select(drop => drop.m_prefab).FirstOrDefault(prefab =>
                prefab && prefab.name.StartsWith("Trophy", StringComparison.OrdinalIgnoreCase));
            if (trophy) species.Add(character.m_name, (trophy.name, character.m_name.GetStableHashCode()));
        }

        foreach (var pair in species)
        {
            string token = pair.Key;
            int hash = pair.Value.hash;
            string prefab = "ValheimRU_Banner_" + unchecked((uint)hash).ToString("X8");
            string style = styles[(int)(unchecked((uint)hash) % (uint)styles.Length)];
            var config = new PieceConfig
            {
                Name = "Знамя · " + token,
                Description = $"Совершите {Mathf.Clamp(required.Value, 1, 10000)} побед над этим видом. Знамя уменьшает урон от него и усиливает ваши удары по нему.",
                PieceTable = "Hammer",
                Category = "Furniture",
                Requirements = new[]
                {
                    new RequirementConfig(pair.Value.trophy, Mathf.Clamp(trophies.Value, 1, 100), 0, true),
                    new RequirementConfig("Wood", 5, 0, true)
                }
            };
            var custom = new CustomPiece(prefab, style, config);
            var aura = custom.PiecePrefab.AddComponent<BannerAura>();
            aura.Species = token;
            if (PieceManager.Instance.AddPiece(custom)) StatByPiece.Add(prefab, token);
        }
        PrefabManager.OnVanillaPrefabsAvailable -= AddBanners;
    }

    public sealed class BannerAura : MonoBehaviour
    {
        public string Species;
        private void OnEnable() { if (GetComponent<ZNetView>()?.IsValid() == true) Placed.Add(this); }
        private void Start() { if (GetComponent<ZNetView>()?.IsValid() == true) Placed.Add(this); }
        private void OnDisable() => Placed.Remove(this);
    }

    private static bool Near(Player player, Character enemy)
    {
        float distance = Mathf.Clamp(radius.Value, 1, 100);
        foreach (var aura in Placed)
        {
            if (aura && aura.Species == enemy.m_name &&
                (aura.transform.position - player.transform.position).sqrMagnitude <= distance * distance) return true;
        }
        return false;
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
            hit.ApplyModifier(Mathf.Clamp(outgoing.Value, 1, 2));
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
            hit.ApplyModifier(Mathf.Clamp(incoming.Value, 0.3f, 1));
        }
    }
}


