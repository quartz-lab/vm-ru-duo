using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Облик ворона", "1.0.0")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class RavenForm : BaseUnityPlugin
{
    private const string Id = "valheimru.raven";
    private const string CooldownKey = "valheimru_raven_ready";
    private static readonly int FlyingFlag = "ValheimRU_RavenUntil".GetStableHashCode();
    private static ConfigEntry<float> interval;
    private static ConfigEntry<float> duration;
    private static ConfigEntry<float> speed;
    private static ConfigEntry<KeyboardShortcut> toggle;
    private static ConfigEntry<KeyCode> up;
    private static ConfigEntry<KeyCode> down;
    private static AccessTools.FieldRef<Character, ZNetView> view;
    private static AccessTools.FieldRef<Character, Rigidbody> body;
    private static AccessTools.FieldRef<Character, float> peak;
    private static Player flyer;
    private static Vector3 returnPoint;
    private static Vector3 lastSafeGround;
    private static Quaternion returnRotation;
    private static float endTime;
    private static float landStart;
    private static float originalSpeed;
    private static float originalFast;
    private static bool originalFlying;
    private static bool landing;
    private static GameObject modelPrefab;
    private static readonly Dictionary<Player, BirdVisual> Birds = new();
    private float scanAt;

    private sealed class BirdVisual
    {
        public GameObject Model;
        public readonly HashSet<Renderer> Hidden = new();
    }

    private void Awake()
    {
        toggle = Config.Bind("Клавиши", "Облик ворона", new KeyboardShortcut(KeyCode.B, KeyCode.LeftAlt), "Взлететь или начать посадку.");
        up = Config.Bind("Клавиши", "Набрать высоту", KeyCode.Space, "Удерживайте, чтобы подняться.");
        down = Config.Bind("Клавиши", "Снизиться", KeyCode.LeftControl, "Удерживайте, чтобы спуститься.");
        duration = Config.Bind("Полёт", "Длительность", 35f, "Максимальное время управляемого полёта в секундах.");
        interval = Config.Bind("Полёт", "Восстановление", 420f, "Время восстановления в секундах.");
        speed = Config.Bind("Полёт", "Скорость", 19f, "Горизонтальная скорость полёта в метрах в секунду.");
        view = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        peak = AccessTools.FieldRefAccess<Character, float>("m_maxAirAltitude");
        new Harmony(Id).PatchAll();
    }

    private static GameObject GetModel()
    {
        if (modelPrefab) return modelPrefab;
        var source = new[] { "Raven", "Raven2", "Hugin", "Munin", "Ravens_TW" }
            .Select(name => PrefabManager.Instance.GetPrefab(name))
            .FirstOrDefault(prefab => prefab && prefab.GetComponent<Raven>());
        if (!source) return null;
        return modelPrefab = AccessTools.Field(typeof(Raven), "m_visual")?.GetValue(source.GetComponent<Raven>()) as GameObject;
    }

    private static void StartFlight(Player player)
    {
        if (!ZNet.instance || !player.IsOwner() || !player.IsOnGround() || player.IsAttached() ||
            player.IsSwimming() || player.InInterior() || player.InAttack() || player.IsEncumbered()) return;
        var zdo = view(player)?.GetZDO();
        if (zdo == null || !GetModel()) return;
        long now = ZNet.instance.GetTime().Ticks;
        if (player.TryGetUniqueKeyValue(CooldownKey, out string value) &&
            long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long next) && next > now)
        {
            player.Message(MessageHud.MessageType.Center,
                $"Облик ворона восстановится через {Math.Ceiling(TimeSpan.FromTicks(next - now).TotalSeconds)} с.");
            return;
        }

        float time = Mathf.Clamp(duration.Value, 6, 90);
        long usableAt = now + TimeSpan.FromSeconds(Math.Max(time, Mathf.Clamp(interval.Value, 30, 1800))).Ticks;
        player.AddUniqueKeyValue(CooldownKey, usableAt.ToString(CultureInfo.InvariantCulture));
        zdo.Set(FlyingFlag, now + TimeSpan.FromSeconds(time + 18).Ticks);
        flyer = player;
        landing = false;
        endTime = Time.time + time;
        returnPoint = player.transform.position;
        lastSafeGround = returnPoint;
        returnRotation = player.transform.rotation;
        originalFlying = player.m_flying;
        originalSpeed = player.m_flySlowSpeed;
        originalFast = player.m_flyFastSpeed;
        player.m_flySlowSpeed = Mathf.Clamp(speed.Value, 7, 28);
        player.m_flyFastSpeed = player.m_flySlowSpeed;
        player.m_flying = true;
        body(player).useGravity = false;
        player.HideHandItems();
        body(player).position = player.transform.position + 1.4f * Vector3.up;
        body(player).linearVelocity = Vector3.up * 3f;
        player.Message(MessageHud.MessageType.Center, "Облик ворона");
    }

    private static void Finish(Player player)
    {
        if (!player) return;
        view(player)?.GetZDO()?.Set(FlyingFlag, 0L);
        player.m_flying = originalFlying;
        player.m_flySlowSpeed = originalSpeed;
        player.m_flyFastSpeed = originalFast;
        body(player).useGravity = !originalFlying;
        body(player).linearVelocity = Vector3.zero;
        peak(player) = player.transform.position.y;
        flyer = null;
        landing = false;
        player.Message(MessageHud.MessageType.TopLeft, "Вы снова в человеческом облике.");
    }

    private void Update()
    {
        if (flyer)
        {
            if (flyer.IsDead() || flyer != Player.m_localPlayer || flyer.IsTeleporting())
            {
                Finish(flyer);
            }
            else
            {
                Vector3 position = flyer.transform.position;
                bool canLand = Ground(position, out float floor);
                if (canLand && position.y - floor <= 12)
                    lastSafeGround = new Vector3(position.x, floor + 0.6f, position.z);
                if (Time.time >= endTime) BeginLanding();
                if (landing && canLand && position.y - floor <= 1.15f)
                {
                    Finish(flyer);
                }
                else if (landing && (Time.time - landStart > 14 || !canLand))
                {
                    var player = flyer;
                    Vector3 safe = Ground(lastSafeGround, out _) ? lastSafeGround : returnPoint;
                    if (player.TeleportTo(safe, returnRotation, true)) Finish(player);
                }
            }
        }

        if (Time.unscaledTime < scanAt) return;
        scanAt = Time.unscaledTime + 0.2f;
        if (!ZNet.instance) return;
        long now = ZNet.instance.GetTime().Ticks;
        foreach (var player in Player.GetAllPlayers())
        {
            if (player && (view(player)?.GetZDO()?.GetLong(FlyingFlag) ?? 0L) > now && !player.IsDead())
                UpdateModel(player);
            else if (!ReferenceEquals(player, null) && Birds.TryGetValue(player, out var inactive))
                RestoreModel(player, inactive);
        }
        foreach (var stale in Birds.Keys.Where(player => !player).ToArray())
            RestoreModel(stale, Birds[stale]);
    }

    private static bool Ground(Vector3 position, out float floor)
    {
        floor = 0f;
        return ZoneSystem.instance && !Character.InInterior(position) &&
            ZoneSystem.instance.GetSolidHeight(position + 1.5f * Vector3.up, out floor, 150) &&
            floor >= ZoneSystem.c_WaterLevel + 0.15f;
    }

    private static void BeginLanding()
    {
        if (landing) return;
        landing = true;
        landStart = Time.time;
    }

    private static void UpdateModel(Player player)
    {
        if (!Birds.TryGetValue(player, out var bird))
        {
            var template = GetModel();
            if (!template) return;
            var holder = new GameObject("Облик ворона");
            holder.SetActive(false);
            holder.transform.SetParent(player.transform, false);
            holder.transform.localPosition = new Vector3(0, 0.4f, 0);
            var model = Instantiate(template, holder.transform, false);
            model.SetActive(true);
            model.transform.localPosition = Vector3.zero;
            model.transform.localScale *= 1.35f;
            foreach (var component in model.GetComponentsInChildren<Component>(true))
            {
                if (component is Transform or Renderer or MeshFilter or Animator or LODGroup) continue;
                if (component is Behaviour behaviour) behaviour.enabled = false;
                if (component is Collider collider) collider.enabled = false;
                Destroy(component);
            }
            holder.SetActive(true);
            foreach (var animator in model.GetComponentsInChildren<Animator>(true))
                foreach (var parameter in animator.parameters)
                    if (parameter.type == AnimatorControllerParameterType.Bool && parameter.name.IndexOf("fly", StringComparison.OrdinalIgnoreCase) >= 0)
                        animator.SetBool(parameter.nameHash, true);
            bird = new BirdVisual { Model = holder };
            Birds.Add(player, bird);
        }

        foreach (var renderer in player.GetVisual().GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!renderer.forceRenderingOff && !renderer.transform.IsChildOf(bird.Model.transform))
            {
                bird.Hidden.Add(renderer);
                renderer.forceRenderingOff = true;
            }
        }
        foreach (var renderer in player.GetVisual().GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!renderer.forceRenderingOff && !renderer.transform.IsChildOf(bird.Model.transform))
            {
                bird.Hidden.Add(renderer);
                renderer.forceRenderingOff = true;
            }
        }
    }

    private static void RestoreModel(Player player, BirdVisual bird)
    {
        foreach (var renderer in bird.Hidden) if (renderer) renderer.forceRenderingOff = false;
        if (bird.Model) Destroy(bird.Model);
        Birds.Remove(player);
    }

    [HarmonyPatch(typeof(Player), "TakeInput")]
    private static class Input
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!__result || __instance != Player.m_localPlayer || !toggle.Value.IsDown()) return;
            if (flyer == __instance) BeginLanding();
            else StartFlight(__instance);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    private static class FlightControl
    {
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool jump, ref bool crouch, ref bool dodge)
        {
            if (__instance != flyer) return;
            attack = attackHold = secondaryAttack = secondaryAttackHold = jump = crouch = dodge = false;
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateFlying")]
    private static class Flight
    {
        private static void Prefix(Character __instance, ref Vector3 ___m_moveDir, out Vector3 __state)
        {
            __state = ___m_moveDir;
            if (__instance != flyer) return;
            Vector3 position = __instance.transform.position;
            if (landing)
            {
                ___m_moveDir = Vector3.down * 0.42f;
                return;
            }
            if (Menu.IsVisible() || TextInput.IsVisible() || InventoryGui.IsVisible() || Minimap.IsOpen())
            {
                ___m_moveDir = Vector3.zero;
                return;
            }
            if (!ZNetScene.instance.IsAreaReady(position + ___m_moveDir * 8))
                ___m_moveDir = Vector3.zero;
            bool canClimb = position.y < 680;
            float altitude = !canClimb ? 0f : InputHeld(up.Value, "JoyJump") ? 0.55f : 0f;
            if (InputHeld(down.Value, "JoyCrouch") && (position.y > 32f || Ground(position, out _)))
                altitude = -0.5f;
            if (position.y < 31.7f && !Ground(position, out _)) altitude = 0.25f;
            ___m_moveDir.y = altitude;
            ___m_moveDir = Vector3.ClampMagnitude(___m_moveDir, 1f);
        }

        private static void Postfix(ref Vector3 ___m_moveDir, Vector3 __state) => ___m_moveDir = __state;

        private static bool InputHeld(KeyCode key, string pad) =>
            UnityEngine.Input.GetKey(key) || (ZInput.IsGamepadActive() && ZInput.GetButton(pad));
    }

    [HarmonyPatch(typeof(Character), nameof(Character.IsSwimming))]
    private static class Swim
    {
        private static void Postfix(Character __instance, ref bool __result)
        {
            if (__instance == flyer) __result = false;
        }
    }

    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.SaveLogoutPoint))]
    private static class SaveSafePosition
    {
        private static bool Prefix(PlayerProfile __instance)
        {
            if (!flyer || !Game.instance || Game.instance.GetPlayerProfile() != __instance) return true;
            __instance.SetLogoutPoint(lastSafeGround);
            return false;
        }
    }
}



