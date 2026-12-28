using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Слабые места", "1.0.0")]
public sealed class WeakSpots : BaseUnityPlugin
{
    private const string Id = "valheimru.weakspots";
    private static ConfigEntry<float> headMultiplier;
    private static ConfigEntry<float> bossMultiplier;
    private static ConfigEntry<bool> feedback;
    private static AccessTools.FieldRef<Character, Transform> head;
    private static readonly Dictionary<string, Spot> Anatomy = new(StringComparer.OrdinalIgnoreCase);
    private static float lastNotice;

    private readonly struct Spot
    {
        public readonly Vector3 Offset;
        public readonly float Radius;

        public Spot(Vector3 offset, float radius)
        {
            Offset = offset;
            Radius = radius;
        }
    }

    private void Awake()
    {
        headMultiplier = Config.Bind("Урон", "Попадание в голову", 1.35f, "Множитель для головы обычного гуманоида.");
        bossMultiplier = Config.Bind("Урон", "Особое слабое место", 1.30f, "Множитель для особой уязвимой зоны.");
        feedback = Config.Bind("Интерфейс", "Уведомление", true, "Короткое сообщение при точном попадании.");
        var anatomy = Config.Bind("Анатомия", "Существа",
            "Eikthyr:0,0.84,0.72,0.26;gd_king:0,0.77,0.64,0.25;Bonemass:0,0.73,0.70,0.30;Dragon:0,0.71,0.82,0.32;GoblinKing:0,0.77,0.66,0.24;SeekerQueen:0,0.80,0.70,0.28;Fader:0,0.74,0.78,0.30;Serpent:0,0.73,0.82,0.28;Hatchling:0,0.62,0.75,0.30;Troll:0,0.86,0.60,0.25",
            "Имя prefab, двоеточие, затем боковое смещение, высота, смещение вперёд и радиус. Доли от габаритов; точка с запятой между существами.");
        foreach (var row in anatomy.Value.Split(';'))
        {
            var pair = row.Split(':');
            if (pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0])) continue;
            var parts = pair[1].Split(',');
            if (parts.Length != 4) continue;
            float[] values = new float[4];
            bool valid = true;
            for (int i = 0; i < parts.Length; ++i)
                valid &= float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]);
            if (valid && values[3] > 0) Anatomy[pair[0].Trim()] = new Spot(new Vector3(values[0], values[1], values[2]), values[3]);
        }
        head = AccessTools.FieldRefAccess<Character, Transform>("m_head");
        new Harmony(Id).PatchAll();
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    private static class Hit
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character __instance, ref HitData hit)
        {
            var attacker = Player.m_localPlayer;
            if (!attacker || __instance.IsPlayer() || __instance.IsTamed() || __instance.IsDead() ||
                hit.m_hitCollider == null || hit.m_point == Vector3.zero ||
                hit.GetAttacker() != attacker || hit.GetTotalDamage() <= 0f) return;
            if (__instance.m_weakSpots != null)
                foreach (var spot in __instance.m_weakSpots)
                    if (spot && spot.m_collider == hit.m_hitCollider)
                    {
                        Notify(attacker);
                        return;
                    }

            var collider = __instance.GetCollider();
            if (!collider) return;
            var bounds = collider.bounds;
            var shape = __instance.transform;
            var origin = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            float ratio;
            float radius;
            Vector3 center;
            if (Anatomy.TryGetValue(Utils.GetPrefabName(__instance.gameObject), out var special))
            {
                ratio = bossMultiplier.Value;
                center = origin + Vector3.up * (bounds.size.y * special.Offset.y) +
                    (shape.right * special.Offset.x + shape.forward * special.Offset.z) * Mathf.Max(bounds.extents.x, bounds.extents.z);
                radius = Mathf.Max(bounds.extents.x, bounds.extents.z) * special.Radius + bounds.size.y * 0.075f;
            }
            else
            {
                if (__instance is not Humanoid || __instance.IsBoss() || !head(__instance)) return;
                ratio = headMultiplier.Value;
                center = head(__instance).position;
                radius = Mathf.Max(0.17f, bounds.size.y * 0.16f);
            }

            if ((hit.m_point - center).sqrMagnitude > radius * radius) return;
            hit = hit.Clone();
            hit.ApplyModifier(Mathf.Clamp(ratio, 1f, 2f));
            Notify(attacker);
        }
    }

    private static void Notify(Player player)
    {
        if (!feedback.Value || Time.unscaledTime < lastNotice + 1.35f) return;
        lastNotice = Time.unscaledTime;
        player.Message(MessageHud.MessageType.TopLeft, "Точное попадание");
    }
}
