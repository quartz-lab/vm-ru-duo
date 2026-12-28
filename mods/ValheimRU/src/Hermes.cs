using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Наколенники Гермеса", "1.0.0")]
[BepInDependency(Accessories.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Hermes : BaseUnityPlugin
{
    public const string Id = "valheimru.hermes";
    public const string Knees = "ValheimRU_Hermes";
    public const string Ring = "ValheimRU_JumpingRing";
    public const string Sprint = "hermes_sprint";
    public const string Jump = "hermes_jump";
    private static ConfigEntry<float> cap;
    private static ConfigEntry<float> ramp;
    private static ConfigEntry<float> jump;
    private static float runTime;
    private static float combatUntil;
    private Player previous;
    private TrailRenderer trail;

    private void Awake()
    {
        cap = Config.Bind("Бег", "Предел ускорения", 0.30f, "Доля от обычной скорости, от 0 до 1.");
        ramp = Config.Bind("Бег", "Разгон", 8f, "Секунды непрерывного бега для полного ускорения.");
        jump = Config.Bind("Прыжок", "Бонус высоты", 0.30f, "Доля прибавки к вертикальной скорости прыжка.");
        Accessories.Register(new Accessories.Definition
        {
            Prefab = Knees, Model = "AmberPearl", Name = "Наколенники Гермеса",
            Description = "При непрерывном беге скорость постепенно растёт. Атака и бой сбрасывают разгон.",
            Recipe = new[] { new RequirementConfig("Bronze", 5), new RequirementConfig("LeatherScraps", 6), new RequirementConfig("Feathers", 8) },
            Effects = new[] { Sprint }
        });
        Accessories.Register(new Accessories.Definition
        {
            Prefab = Ring, Model = "Ruby", Name = "Медное кольцо прыгуна",
            Description = "Поднимает выше при обычном прыжке.",
            Recipe = new[] { new RequirementConfig("Copper", 4), new RequirementConfig("Ruby", 1) },
            Effects = new[] { Jump }
        });
        new Harmony(Id).PatchAll();
    }

    private void Update()
    {
        var player = Player.m_localPlayer;
        if (!player || player != previous)
        {
            if (trail) Destroy(trail.gameObject);
            trail = null;
            previous = player;
            runTime = combatUntil = 0;
            return;
        }
        bool running = player.IsRunning() && player.IsOnGround() && !player.IsDead() && !player.IsTeleporting() &&
            !player.InAttack() && !player.IsSensed() && Time.time >= combatUntil &&
            Accessories.Has(player, Sprint) && player.GetVelocity().sqrMagnitude > 1f;
        runTime = running ? runTime + Time.deltaTime : 0f;
        if (runTime >= 1f && !trail) MakeTrail(player);
        if (trail) trail.emitting = runTime >= 1f;
    }

    private void MakeTrail(Player player)
    {
        var effect = new GameObject("След Гермеса");
        effect.transform.SetParent(player.transform, false);
        effect.transform.localPosition = new Vector3(0, 0.18f, -0.3f);
        trail = effect.AddComponent<TrailRenderer>();
        trail.time = 0.22f;
        trail.startWidth = 0.18f;
        trail.endWidth = 0f;
        trail.startColor = new Color(1f, 0.78f, 0.28f, 0.7f);
        trail.endColor = new Color(1f, 0.78f, 0.28f, 0f);
        var shader = Shader.Find("Sprites/Default");
        if (shader) trail.material = new Material(shader);
    }

    [HarmonyPatch(typeof(Player), "GetRunSpeedFactor")]
    private static class Speed
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            if (__instance == Player.m_localPlayer && runTime > 0 && !__instance.InAttack())
                __result *= 1f + Mathf.Clamp01(cap.Value) * Mathf.Clamp01(runTime / Mathf.Max(0.5f, ramp.Value));
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    private static class Hit
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            if (__instance == Player.m_localPlayer && hit.GetTotalDamage() > 0)
            {
                combatUntil = Time.time + 8;
                runTime = 0;
            }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ForceJump))]
    private static class HighJump
    {
        private static void Prefix(Character __instance, ref Vector3 vel)
        {
            if (__instance is Player player && player.IsOnGround() && vel.y > 0 && Accessories.Has(player, Jump))
                vel.y *= 1 + Mathf.Clamp01(jump.Value);
        }
    }
}
