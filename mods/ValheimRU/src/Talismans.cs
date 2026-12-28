using System;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Талисманы богов", "1.0.0")]
[BepInDependency(Accessories.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class Talismans : BaseUnityPlugin
{
    private const string Id = "valheimru.talismans";
    private const string Odin = "odin_rescue";
    private const string Loki = "loki_veil";
    private const string OdinKey = "valheimru_odin_ready";
    private const string LokiKey = "valheimru_loki_ready";
    private static readonly int VeilKey = "ValheimRU_LokiUntil".GetStableHashCode();
    private static AccessTools.FieldRef<Character, ZNetView> view;
    private static ConfigEntry<float> life;
    private static ConfigEntry<float> immune;
    private static ConfigEntry<float> duration;
    private static ConfigEntry<float> cooldown;
    private static ConfigEntry<KeyboardShortcut> veil;
    private static float immuneUntil;
    private static Player lastPlayer;
    private static int inDamage;
    private static bool lastVeil;
    private static AudioClip thunder;

    private void Awake()
    {
        life = Config.Bind("Один", "Доля здоровья", 0.4f, "Доля максимального здоровья после спасения.");
        immune = Config.Bind("Один", "Неуязвимость", 5f, "Секунды неуязвимости после спасения.");
        duration = Config.Bind("Локи", "Длительность", 18f, "Секунды незаметности.");
        cooldown = Config.Bind("Локи", "Восстановление", 180f, "Секунды между применениями способности.");
        veil = Config.Bind("Локи", "Клавиша", new KeyboardShortcut(KeyCode.V, KeyCode.LeftAlt), "Окутать себя покровом Локи.");
        view = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_OdinTotem", Model = "TrophyEikthyr", Name = "Тотем Одина",
            Description = "Отводит смертельный удар, возвращает часть здоровья и ненадолго защищает. Один раз за десять игровых суток.",
            Recipe = new[] { new RequirementConfig("Silver", 8), new RequirementConfig("TrophyEikthyr", 1), new RequirementConfig("Thunderstone", 1) },
            Effects = new[] { Odin }
        });
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_LokiTalisman", Model = "SilverNecklace", Name = "Талисман Локи",
            Description = "Прячет от зрения и слуха противников. Атака снимает покров. Клавиша задаётся в настройках.",
            Recipe = new[] { new RequirementConfig("Silver", 5), new RequirementConfig("TrophyWraith", 1), new RequirementConfig("SurtlingCore", 2) },
            Effects = new[] { Loki }
        });
        new Harmony(Id).PatchAll();
    }

    private void Update()
    {
        var player = Player.m_localPlayer;
        if (lastPlayer != player)
        {
            lastPlayer = player;
            immuneUntil = 0;
            lastVeil = false;
        }
        if (!player || !ZNet.instance || !lastVeil) return;
        if (player.IsDead() || player.InAttack() || player.IsTeleporting() || !Accessories.Has(player, Loki))
        {
            view(player)?.GetZDO()?.Set(VeilKey, 0L);
            lastVeil = false;
        }
        else if (!Invisible(player))
        {
            lastVeil = false;
            player.Message(MessageHud.MessageType.TopLeft, "Покров Локи рассеялся.");
        }
    }

    private static bool Invisible(Character target) =>
        target is Player && ZNet.instance && (view(target)?.GetZDO()?.GetLong(VeilKey) ?? 0L) > ZNet.instance.GetTime().Ticks;

    private static long Stamp(Player player, string key) =>
        player.TryGetUniqueKeyValue(key, out string value) &&
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) ? ticks : 0L;

    [HarmonyPatch(typeof(Player), "TakeInput")]
    private static class Input
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (__result && __instance == Player.m_localPlayer && veil.Value.IsDown()) TryVeil(__instance);
        }
    }

    private static void TryVeil(Player __instance)
    {
            if (!ZNet.instance || __instance.InAttack() || !Accessories.Has(__instance, Loki)) return;
            var zdo = view(__instance)?.GetZDO();
            if (zdo == null || !__instance.IsOwner()) return;
            var now = ZNet.instance.GetTime();
            var until = Stamp(__instance, LokiKey);
            if (until > now.Ticks)
            {
                __instance.Message(MessageHud.MessageType.Center,
                    $"Покров Локи восстановится через {Math.Ceiling(TimeSpan.FromTicks(until - now.Ticks).TotalSeconds)} с.");
                return;
            }
            double seconds = Mathf.Clamp(duration.Value, 1, 120);
            double interval = Math.Max(seconds, Mathf.Clamp(cooldown.Value, 10, 3600));
            __instance.AddUniqueKeyValue(LokiKey, now.AddSeconds(interval).Ticks.ToString(CultureInfo.InvariantCulture));
            zdo.Set(VeilKey, now.AddSeconds(seconds).Ticks);
            lastVeil = true;
            __instance.Message(MessageHud.MessageType.TopLeft, "Покров Локи скрыл вас.");
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanSenseTarget),
        new[] { typeof(Transform), typeof(Vector3), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(bool), typeof(Character), typeof(bool), typeof(bool) })]
    private static class Sense
    {
        private static bool Prefix(Character target, ref bool __result)
        {
            if (!Invisible(target)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateTarget")]
    private static class DropAggro
    {
        private static void Prefix(ref Character ___m_targetCreature)
        {
            if (Invisible(___m_targetCreature)) ___m_targetCreature = null;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    private static class Damage
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Character __instance, out bool __state)
        {
            __state = false;
            if (__instance is not Player player || player != Player.m_localPlayer || !player.IsOwner()) return true;
            if (Time.time < immuneUntil) return false;
            __state = true;
            inDamage++;
            return true;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) inDamage--;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.SetHealth))]
    private static class Rescue
    {
        private static void Prefix(Character __instance, ref float health)
        {
            if (health > 0 || inDamage == 0 || __instance is not Player player || player != Player.m_localPlayer ||
                !ZNet.instance || !EnvMan.instance || !Accessories.Has(player, Odin)) return;

            var now = ZNet.instance.GetTime();
            if (Stamp(player, OdinKey) > now.Ticks) return;
            long wait = EnvMan.instance.m_dayLengthSec * 10L;
            player.AddUniqueKeyValue(OdinKey, now.AddSeconds(wait).Ticks.ToString(CultureInfo.InvariantCulture));
            health = Mathf.Max(1f, player.GetMaxHealth() * Mathf.Clamp01(life.Value));
            immuneUntil = Time.time + Mathf.Clamp(immune.Value, 0, 30);
            player.Message(MessageHud.MessageType.Center, "Один вернул вас к жизни.");
            Vector3 at = player.transform.position;
            Effect("vfx_offering" , at);
            Effect("vfx_blobelite_death", at);
            PlayThunder(at + Vector3.up * 8);
            var bolt = new GameObject("Молния Одина");
            var line = bolt.AddComponent<LineRenderer>();
            var shader = Shader.Find("Sprites/Default");
            if (shader) line.material = new Material(shader);
            line.positionCount = 7;
            line.startWidth = 0.10f;
            line.endWidth = 0.04f;
            line.startColor = Color.white;
            line.endColor = new Color(0.65f, 0.85f, 1f);
            for (int i = 0; i < line.positionCount; i++)
                line.SetPosition(i, at + new Vector3(i == 0 ? 0f : Mathf.Sin(i * 3f) * 1.4f, i * 4f, i % 2));
            Destroy(bolt, 0.23f);
        }

        private static void PlayThunder(Vector3 at)
        {
            var native = ZNetScene.instance?.GetPrefab("sfx_thunder");
            if (native)
            {
                Instantiate(native, at, Quaternion.identity);
                return;
            }

            if (!thunder)
            {
                const int rate = 22050;
                float[] samples = new float[rate * 2];
                float rumble = 0f;
                var random = new System.Random(481);
                for (int i = 0; i < samples.Length; i++)
                {
                    float time = (float)i / rate;
                    float noise = (float)(random.NextDouble() * 2 - 1);
                    rumble = 0.982f * rumble + 0.018f * noise;
                    float attack = Mathf.Clamp01(time * 75);
                    samples[i] = attack * (noise * 0.24f * Mathf.Exp(-time * 13f) +
                        rumble * 1.9f * Mathf.Exp(-time * 2.4f)) * (1f - time / 2f);
                }
                thunder = AudioClip.Create("Гром Одина", samples.Length, 1, rate, false);
                thunder.SetData(samples, 0);
            }
            AudioSource.PlayClipAtPoint(thunder, at, 0.65f);
        }

        private static void Effect(string name, Vector3 at)
        {
            var prefab = ZNetScene.instance?.GetPrefab(name);
            if (prefab) Instantiate(prefab, at, Quaternion.identity);
        }
    }
}

