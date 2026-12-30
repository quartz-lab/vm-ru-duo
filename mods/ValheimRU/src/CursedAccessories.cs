using System;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Проклятые аксессуары", "1.1.0")]
[BepInDependency(Accessories.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class CursedAccessories : BaseUnityPlugin
{
    private const string Id = "valheimru.cursedaccessories";
    private const string Glass = "cursed_glass";
    private const string Berserker = "curse_berserker";
    private const string BloodBow = "curse_blood_bow";
    private static readonly int BloodArrow = "ValheimRU_BloodArrow".GetStableHashCode();
    private static ConfigEntry<float> damage;
    private static ConfigEntry<float> health;
    private static int meleeDepth;
    private static float nextSparks;
    private static Material glow;
    private static Shot currentShot;
    private static readonly ConditionalWeakTable<Attack, Shot> Shots = new();

    private sealed class Shot
    {
        internal Player Archer;
        internal bool Charged;
        internal bool AffectsArrow;
    }

    private void Awake()
    {
        damage = Config.Bind("Проклятое стекло", "Множитель урона", 2f, "Множитель исходящего урона по существам.");
        health = Config.Bind("Проклятое стекло", "Доля здоровья", 0.5f, "Доля максимального здоровья от обычного.");
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_CursedGlass", Art = "CursedGlass", Name = "Проклятое стекло",
            Description = "Усиливает удары по противникам. Пока стекло надето, запас здоровья сильно снижен.",
            Recipe = new[] { new RequirementConfig("Crystal", 3), new RequirementConfig("Obsidian", 5), new RequirementConfig("Chain", 1) },
            Effects = new[] { Glass }
        });
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_BerserkerBone", Art = "BerserkerBone", Name = "Кость берсерка",
            Description = "Даёт +60% урона по существам в ближнем бою. Вы получаете на 40% больше урона.",
            Station = "forge",
            Recipe = new[] { new RequirementConfig("WitheredBone", 5), new RequirementConfig("Iron", 4), new RequirementConfig("Chain", 1) },
            Effects = new[] { Berserker }
        });
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_BloodThimble", Art = "BloodThimble", Name = "Напёрсток кровавой тетивы",
            Description = "Полностью натянутая стрела наносит на 60% больше урона. Такой выстрел отнимает 8% максимального здоровья, даже если промахнуться.",
            Station = "forge",
            Recipe = new[] { new RequirementConfig("Copper", 6), new RequirementConfig("Bloodbag", 4), new RequirementConfig("Chain", 1) },
            Effects = new[] { BloodBow }
        });
        new Harmony(Id).PatchAll();
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    private static class Damage
    {
        private static void Prefix(Character __instance, ref HitData hit)
        {
            if (__instance.IsPlayer() || hit.GetAttacker() is not Player attacker) return;
            bool glass = Accessories.Has(attacker, Glass);
            bool berserk = meleeDepth > 0 && Accessories.Has(attacker, Berserker);
            if (!glass && !berserk) return;
            hit = hit.Clone();
            hit.ApplyModifier((glass ? Mathf.Clamp(damage.Value, 1, 4) : 1f) * (berserk ? 1.6f : 1f));
            if (Time.time >= nextSparks && hit.GetTotalDamage() > 0f)
            {
                nextSparks = Time.time + .11f;
                Sparks(hit.m_point, berserk ? new Color(1f, .20f, .08f) : new Color(.93f, .48f, .96f));
            }
        }
    }

    [HarmonyPatch(typeof(Attack), "DoMeleeAttack")]
    private static class Melee
    {
        private static void Prefix(Humanoid ___m_character, out bool __state)
        {
            __state = ___m_character is Player player && Accessories.Has(player, Berserker);
            if (__state) meleeDepth++;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) meleeDepth--;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    private static class BerserkerCost
    {
        private static void Prefix(Character __instance, ref HitData hit)
        {
            if (__instance is not Player player || !Accessories.Has(player, Berserker)) return;
            hit = hit.Clone();
            hit.ApplyModifier(1.4f);
        }
    }

    [HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
    private static class BloodBurst
    {
        private static void Prefix(Attack __instance, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon,
            float ___m_attackDrawPercentage, out Shot __state)
        {
            __state = currentShot;
            if (!Shots.TryGetValue(__instance, out currentShot) &&
                ___m_character is Player player && player.IsOwner() && __instance.m_bowDraw &&
                ___m_weapon.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Bow &&
                ___m_attackDrawPercentage >= 1f && Accessories.Has(player, BloodBow))
            {
                currentShot = new Shot { Archer = player };
                Shots.Add(__instance, currentShot);
            }
        }

        private static Exception Finalizer(Exception __exception, Shot __state)
        {
            currentShot = __state;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    private static class BloodDamage
    {
        private static void Postfix(Character ___m_character, ref HitData hitData)
        {
            var shot = currentShot;
            if (shot == null || ___m_character != shot.Archer) return;
            hitData.ApplyModifier(1.6f);
            shot.AffectsArrow = true;
            if (shot.Charged) return;
            shot.Charged = true;
            shot.Archer.SetHealth(Mathf.Max(0f, shot.Archer.GetHealth() - shot.Archer.GetMaxHealth() * .08f));
            Sparks(shot.Archer.GetCenterPoint(), new Color(.98f, .18f, .10f));
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    private static class ArrowTrail
    {
        private static void Postfix(Projectile __instance, ZNetView ___m_nview)
        {
            if (currentShot?.AffectsArrow != true) return;
            ___m_nview?.GetZDO()?.Set(BloodArrow, true);
            MakeTrail(__instance);
        }
    }

    [HarmonyPatch(typeof(Projectile), "FixedUpdate")]
    private static class RemoteTrail
    {
        private static void Postfix(Projectile __instance, ZNetView ___m_nview)
        {
            if (___m_nview && !___m_nview.IsOwner() && ___m_nview.GetZDO()?.GetBool(BloodArrow) == true)
                MakeTrail(__instance);
        }
    }

    private static Material Glow => glow ? glow : glow = new Material(Shader.Find("Sprites/Default"));

    private static void MakeTrail(Projectile arrow)
    {
        if (arrow.transform.Find("Кровавая нить")) return;
        var thread = new GameObject("Кровавая нить");
        thread.transform.SetParent(arrow.transform, false);
        var line = thread.AddComponent<TrailRenderer>();
        line.sharedMaterial = Glow;
        line.startColor = new Color(1f, .22f, .11f, .86f);
        line.endColor = new Color(.43f, .02f, .06f, 0f);
        line.startWidth = .064f;
        line.endWidth = .007f;
        line.time = .22f;
        line.minVertexDistance = .09f;
    }

    private static void Sparks(Vector3 point, Color color)
    {
        var obj = new GameObject("Искры проклятия");
        obj.transform.position = point;
        obj.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
        var burst = obj.AddComponent<ParticleSystem>();
        burst.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var emission = burst.emission;
        emission.enabled = false;
        var main = burst.main;
        main.loop = false;
        main.startColor = color;
        main.startLifetime = new ParticleSystem.MinMaxCurve(.24f, .58f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(.65f, 2.8f);
        main.startSize = new ParticleSystem.MinMaxCurve(.035f, .077f);
        main.gravityModifier = .32f;
        main.maxParticles = 24;
        var shape = burst.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 49f;
        shape.radius = .13f;
        var lifetime = burst.colorOverLifetime;
        lifetime.enabled = true;
        var tint = new Gradient();
        tint.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
            new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
        lifetime.color = tint;
        var renderer = obj.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = Glow;
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.lengthScale = 1.7f;
        burst.Play();
        burst.Emit(18);
        Destroy(obj, .8f);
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

