using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Наколенники Гермеса", "1.1.1")]
[BepInDependency(Accessories.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Hermes : BaseUnityPlugin
{
    public const string Id = "valheimru.hermes";
    public const string Knees = "ValheimRU_Hermes";
    public const string Ring = "ValheimRU_JumpingRing";
    public const string Sprint = "hermes_sprint";
    public const string Jump = "hermes_jump";
    private static readonly int SprintKey = "ValheimRU_HermesSprint".GetStableHashCode();
    private static readonly int JumpKey = "ValheimRU_HermesJump".GetStableHashCode();
    private static readonly int JumpPosition = "ValheimRU_HermesJumpAt".GetStableHashCode();
    private static ConfigEntry<float> cap;
    private static ConfigEntry<float> ramp;
    private static ConfigEntry<float> stopDelay;
    private static ConfigEntry<float> jump;
    private static float runTime;
    private float idleTime;
    private float lastRunAt = float.NegativeInfinity;
    private static AccessTools.FieldRef<Character, ZNetView> view;
    private Player previous;
    private float scanAt;
    private static Material glow;
    private static Mesh fleck;
    private readonly Dictionary<Player, FootEffects> effects = new();

    private void Awake()
    {
        cap = Config.Bind("Бег", "Предел ускорения", 0.35f, "Доля от обычной скорости, от 0 до 1.");
        var defaultsUpdated = Config.Bind("Обновление", "Проверка предела ускорения", false);
        if (!defaultsUpdated.Value)
        {
            if (Mathf.Approximately(cap.Value, .30f)) cap.Value = .35f;
            defaultsUpdated.Value = true;
        }
        ramp = Config.Bind("Бег", "Разгон", 8f, "Сколько секунд бега нужно для полного ускорения.");
        stopDelay = Config.Bind("Бег", "Сброс после остановки", 2f,
            new ConfigDescription("Сколько секунд нужно стоять на месте для сброса разгона.",
                new AcceptableValueRange<float>(.25f, 15f)));
        jump = Config.Bind("Прыжок", "Бонус высоты", 0.30f, "Доля прибавки к вертикальной скорости прыжка.");
        view = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        Accessories.Register(new Accessories.Definition
        {
            Prefab = Knees, Art = "Hermes", Name = "Наколенники Гермеса",
            Description = "При беге скорость постепенно растёт. Разгон сбрасывается при получении урона или после остановки.",
            Recipe = new[] { new RequirementConfig("Bronze", 5), new RequirementConfig("LeatherScraps", 6), new RequirementConfig("Feathers", 8) },
            Effects = new[] { Sprint }
        });
        Accessories.Register(new Accessories.Definition
        {
            Prefab = Ring, Art = "JumpingRing", Name = "Медное кольцо прыгуна",
            Description = "Поднимает выше при обычном прыжке и уменьшает получаемый урон от падения на 50%.",
            Recipe = new[] { new RequirementConfig("Copper", 4), new RequirementConfig("Ruby", 1) },
            Effects = new[] { Jump }
        });
        new Harmony(Id).PatchAll();
    }

    private void Update()
    {
        var player = Player.m_localPlayer;
        if (player != previous)
        {
            previous = player;
            runTime = idleTime = 0;
            lastRunAt = float.NegativeInfinity;
        }
        bool showSparks = false;
        if (player && !player.IsDead() && Accessories.Has(player, Sprint))
        {
            Vector3 velocity = player.GetVelocity();
            bool moving = velocity.x * velocity.x + velocity.z * velocity.z > .15f * .15f;
            bool running = moving && player.IsRunning() && !player.IsTeleporting();
            idleTime = moving || Mathf.Abs(velocity.y) > .25f ? 0f : idleTime + Time.deltaTime;
            if (idleTime >= stopDelay.Value) runTime = 0f;
            if (running)
            {
                lastRunAt = Time.time;
                runTime = Mathf.Min(Mathf.Max(.5f, ramp.Value), runTime + Time.deltaTime);
            }
            showSparks = moving && runTime >= .15f && !player.IsTeleporting() && Time.time - lastRunAt < .45f;
        }
        else
        {
            runTime = idleTime = 0f;
            lastRunAt = float.NegativeInfinity;
        }
        if (Time.unscaledTime < scanAt || !ZNet.instance) return;
        scanAt = Time.unscaledTime + .12f;
        if (player && player.IsOwner() && view(player)?.GetZDO() is ZDO local)
        {
            int charge = showSparks ? 1 + Mathf.FloorToInt(RunCharge * 4f) : 0;
            if (local.GetInt(SprintKey) != charge) local.Set(SprintKey, charge);
        }
        long now = ZNet.instance.GetTime().Ticks;
        foreach (var target in Player.GetAllPlayers())
        {
            if (!target || view(target)?.GetZDO() is not ZDO state) continue;
            int charge = target.IsDead() || target.IsTeleporting() ? 0 : state.GetInt(SprintKey);
            long jumped = state.GetLong(JumpKey);
            bool freshJump = jumped > 0L && System.Math.Abs(now - jumped) < System.TimeSpan.TicksPerSecond;
            if (!effects.TryGetValue(target, out var effect))
            {
                if (charge == 0 && !freshJump) continue;
                effect = new FootEffects(target);
                effects.Add(target, effect);
            }
            effect.SetRun(charge);
            if (freshJump && effect.LastJump != jumped)
            {
                effect.LastJump = jumped;
                effect.DoJump(state.GetVec3(JumpPosition, target.transform.position));
            }
        }
        foreach (var stale in effects.Keys.Where(target => !target).ToArray())
            effects.Remove(stale);
    }

    private static float RunCharge => Mathf.Clamp01(runTime / Mathf.Max(.5f, ramp.Value));

    [HarmonyPatch(typeof(Player), "GetRunSpeedFactor")]
    private static class Speed
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            if (__instance == Player.m_localPlayer && runTime > 0f)
                __result *= 1f + Mathf.Clamp01(cap.Value) * RunCharge;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    private static class Hit
    {
        private static void Prefix(Character __instance, out float __state) =>
            __state = __instance == Player.m_localPlayer ? __instance.GetHealth() : 0f;

        private static void Postfix(Character __instance, float __state)
        {
            if (__instance == Player.m_localPlayer && __instance.GetHealth() < __state) runTime = 0f;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ForceJump))]
    private static class HighJump
    {
        private static void Prefix(Character __instance, ref Vector3 vel, bool effects)
        {
            if (!effects || __instance is not Player player || !player.IsOnGround() || vel.y <= 0 ||
                jump.Value <= 0 || !Accessories.Has(player, Jump)) return;
            vel.y *= 1 + Mathf.Clamp01(jump.Value);
            if (ZNet.instance && player.IsOwner() && view(player)?.GetZDO() is ZDO state)
            {
                state.Set(JumpPosition, player.transform.position);
                state.Set(JumpKey, ZNet.instance.GetTime().Ticks);
            }
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyFallDamage))]
    private static class FeatherLanding
    {
        private static void Postfix(Character ___m_character, ref float damage)
        {
            if (___m_character is Player player && Accessories.Has(player, Jump)) damage *= .5f;
        }
    }

    private sealed class FootEffects
    {
        internal long LastJump;
        private readonly ParticleSystem speed;

        internal FootEffects(Player player)
        {
            var root = new GameObject("Ветер Гермеса");
            root.transform.SetParent(player.transform, false);
            root.transform.localPosition = new Vector3(0, .14f, -.14f);
            speed = Particles(root.transform, new Color(1f, .74f, .34f, .82f), .035f, .42f, 1.45f,
                Quaternion.Euler(-14f, 180f, 0));
        }

        internal void SetRun(int charge)
        {
            var emission = speed.emission;
            emission.rateOverTime = charge == 0 ? 0 : 12 + charge * 4;
        }

        internal void DoJump(Vector3 at)
        {
            var gust = new GameObject("Порыв кольца прыгуна");
            gust.transform.position = at + Vector3.up * .13f;
            var burst = Particles(gust.transform, new Color(.77f, .94f, .97f, .88f), .052f, .62f, 2.9f,
                Quaternion.Euler(-90f, 0, 0));
            var shape = burst.shape;
            shape.angle = 62f;
            shape.radius = .22f;
            burst.Emit(30);
            Destroy(gust, .9f);
        }
    }

    private static Material Glow => glow ? glow : glow = new Material(Shader.Find("Sprites/Default"));

    private static ParticleSystem Particles(Transform parent, Color start, float size, float life, float speed,
        Quaternion direction)
    {
        var effect = new GameObject("Искры ветра");
        effect.transform.SetParent(parent, false);
        effect.transform.localRotation = direction;
        var particles = effect.AddComponent<ParticleSystem>();
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = particles.main;
        main.startLifetime = new ParticleSystem.MinMaxCurve(life * .55f, life);
        main.startSpeed = new ParticleSystem.MinMaxCurve(speed * .45f, speed);
        main.startSize = new ParticleSystem.MinMaxCurve(size * .45f, size);
        main.startColor = start;
        main.startRotation = new ParticleSystem.MinMaxCurve(-1.6f, 1.6f);
        main.gravityModifier = -.07f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 48;
        var shape = particles.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.radius = .26f;
        shape.angle = 24f;
        var emission = particles.emission;
        emission.rateOverTime = 0f;
        var lifetime = particles.colorOverLifetime;
        lifetime.enabled = true;
        var tint = new Gradient();
        tint.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(.85f, 0f), new GradientAlphaKey(0f, 1f) });
        lifetime.color = tint;
        var render = effect.GetComponent<ParticleSystemRenderer>();
        render.sharedMaterial = Glow;
        render.renderMode = ParticleSystemRenderMode.Mesh;
        if (!fleck)
        {
            fleck = new Mesh
            {
                vertices = new[] { new Vector3(-.26f, 0, 0), new Vector3(0, .73f, .07f),
                    new Vector3(.26f, 0, 0), new Vector3(0, -.62f, 0) },
                uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right },
                triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }
            };
        }
        render.mesh = fleck;
        particles.Play();
        return particles;
    }

}
