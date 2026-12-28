using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Utils;
using UnityEngine;

namespace ValheimRU;

[BepInPlugin(Id, "Глобальные события", "1.0.0")]
[BepInDependency(Jotunn.Main.ModGuid)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class WorldEvents : BaseUnityPlugin
{
    private const string Id = "valheimru.worldevents";
    private const string GlobalKey = "valheimru_nightevent";
    private static ConfigEntry<bool> scheduleEnabled;
    private static ConfigEntry<int> cycle;
    private static ConfigEntry<int> chance;
    private static Action<SpawnSystem, List<SpawnSystem.SpawnData>, DateTime, bool, string> spawn;
    private static AccessTools.FieldRef<List<Player>> nearby;
    private static readonly Heightmap.Biome Land = Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest |
        Heightmap.Biome.Swamp | Heightmap.Biome.Mountain | Heightmap.Biome.Plains | Heightmap.Biome.Mistlands;
    private static readonly Event[] Events =
    {
        new("blood", "Кровавая луна", "ThunderStorm", new Color(.90f,.14f,.12f), .04f, new[] { "Skeleton", "Greydwarf_Elite" }),
        new("spirits", "Ночь духов", "Misty", new Color(.34f,.78f,.87f), .05f, new[] { "Ghost", "Wraith" }),
        new("fog", "Проклятый туман", "Misty", new Color(.44f,.56f,.29f), .115f, new[] { "Greydwarf_Shaman", "Blob" }),
        new("undead", "Нашествие нежити", "SwampRain", new Color(.60f,.53f,.36f), .055f, new[] { "Draugr", "Skeleton" })
    };

    private sealed class Event
    {
        public readonly string Id;
        public readonly string Name;
        public readonly string Weather;
        public readonly Color Tint;
        public readonly float Fog;
        public readonly string[] Monsters;
        public readonly List<SpawnSystem.SpawnData> Spawns = new();
        public string Environment => "ValheimRU_Event_" + Id;

        public Event(string id, string name, string weather, Color tint, float fog, string[] monsters)
        {
            Id = id;
            Name = name;
            Weather = weather;
            Tint = tint;
            Fog = fog;
            Monsters = monsters;
        }
    }

    private float tick;
    private int announced = -1;
    private static ZNetScene spawnScene;
    private static EnvMan configuredEnvironment;

    private void Awake()
    {
        scheduleEnabled = Config.Bind("Мир", "Включено", true, "Параметр хоста. Включает редкие события на открытом воздухе.");
        cycle = Config.Bind("Мир", "Ночей между возможностями", 4, "Как часто возможна попытка события.");
        chance = Config.Bind("Мир", "Вероятность", 40, "Процент вероятности в подходящую ночь.");
        spawn = (Action<SpawnSystem, List<SpawnSystem.SpawnData>, DateTime, bool, string>)
            Delegate.CreateDelegate(typeof(Action<SpawnSystem, List<SpawnSystem.SpawnData>, DateTime, bool, string>),
                AccessTools.Method(typeof(SpawnSystem), "UpdateSpawnList"));
        nearby = AccessTools.StaticFieldRefAccess<List<Player>>(AccessTools.Field(typeof(SpawnSystem), "m_tempNearPlayers"));
        new Harmony(Id).PatchAll();
    }

    private void Update()
    {
        if (Time.unscaledTime < tick) return;
        tick = Time.unscaledTime + 1.4f;
        if (!ZNet.instance || !ZoneSystem.instance || !EnvMan.instance || !ZNetScene.instance)
        {
            announced = -1;
            return;
        }
        Prepare();
        if (ZNet.instance.IsServer()) Schedule();
        int active = Current();
        var player = Player.m_localPlayer;
        if (!player || player.InIntro() || player.InInterior() || active == announced) return;
        if (active >= 0)
            player.Message(MessageHud.MessageType.Center, Events[active].Name);
        else if (announced >= 0)
            player.Message(MessageHud.MessageType.TopLeft, "Мир возвращается к привычной жизни.");
        announced = active;
    }

    private static void Prepare()
    {
        var envMan = EnvMan.instance;
        if (configuredEnvironment != envMan)
        {
            configuredEnvironment = envMan;
            foreach (var ev in Events)
            {
                var basis = envMan.m_environments.Find(e => e.m_name == ev.Weather) ??
                    envMan.m_environments.Find(e => e.m_name == "Clear") ?? envMan.GetCurrentEnvironment();
                if (basis == null) continue;
                var env = basis.Clone();
                env.m_name = ev.Environment;
                env.m_ambColorNight = Color.Lerp(env.m_ambColorNight, ev.Tint, .45f);
                env.m_fogColorNight = Color.Lerp(env.m_fogColorNight, ev.Tint, .52f);
                env.m_fogColorMorning = Color.Lerp(env.m_fogColorMorning, ev.Tint, .45f);
                env.m_fogColorEvening = Color.Lerp(env.m_fogColorEvening, ev.Tint, .52f);
                env.m_fogColorSunNight = Color.Lerp(env.m_fogColorSunNight, ev.Tint, .52f);
                env.m_sunColorNight = Color.Lerp(env.m_sunColorNight, ev.Tint, .6f);
                env.m_sunColorEvening = Color.Lerp(env.m_sunColorEvening, ev.Tint, .55f);
                env.m_fogDensityNight = ev.Fog;
                env.m_fogDensityMorning = ev.Fog * .75f;
                env.m_fogDensityEvening = ev.Fog * .75f;
                env.m_lightIntensityNight = Mathf.Clamp(env.m_lightIntensityNight * .8f + .08f, .08f, .45f);
                env.m_musicMorning = env.m_musicDay = env.m_musicEvening = env.m_musicNight = "";
                envMan.AppendEnvironment(env);
            }
        }

        if (spawnScene == ZNetScene.instance) return;
        spawnScene = ZNetScene.instance;
        foreach (var ev in Events)
        {
            ev.Spawns.Clear();
            for (int i = 0; i < ev.Monsters.Length; i++)
            {
                var prefab = spawnScene.GetPrefab(ev.Monsters[i]);
                if (!prefab) continue;
                ev.Spawns.Add(new SpawnSystem.SpawnData
                {
                    m_name = ev.Environment + "_" + prefab.name,
                    m_prefab = prefab,
                    m_biome = Land,
                    m_maxSpawned = i == 0 ? 3 : 2,
                    m_spawnInterval = i == 0 ? 50 : 75,
                    m_spawnChance = i == 0 ? 65 : 45,
                    m_groupSizeMax = i == 0 ? 2 : 1,
                    m_spawnRadiusMin = 26,
                    m_spawnRadiusMax = 65,
                    m_spawnDistance = 25,
                    m_spawnAtDay = false,
                    m_spawnAtNight = true,
                    m_minLevel = 1,
                    m_maxLevel = 1,
                    m_huntPlayer = ev.Id == "undead"
                });
            }
        }
    }

    private static bool IsNight(out int night)
    {
        var env = EnvMan.instance;
        night = 0;
        if (!env || !ZNet.instance) return false;
        double time = ZNet.instance.GetTimeSeconds();
        night = env.GetDay(time);
        double fraction = (time % env.m_dayLengthSec) / env.m_dayLengthSec;
        if (fraction < .22)
        {
            night--;
            return true;
        }
        return fraction >= .76;
    }

    private static int Current()
    {
        if (!ZoneSystem.instance || !IsNight(out int night) ||
            !ZoneSystem.instance.GetGlobalKey(GlobalKey, out var value)) return -1;
        string[] fields = value.Split(':');
        return fields.Length == 2 && int.TryParse(fields[0], out int startNight) && startNight == night &&
            int.TryParse(fields[1], out int index) && (uint)index < Events.Length ? index : -1;
    }

    private static void Schedule()
    {
        string next = null;
        if (scheduleEnabled.Value && IsNight(out int night) && night >= 2 && night % Mathf.Clamp(cycle.Value, 1, 50) == 0)
        {
            int seed = unchecked((int)ZNet.instance.GetWorldUID() ^ (night * 1103515245));
            var random = new System.Random(seed);
            if (random.Next(100) < Mathf.Clamp(chance.Value, 0, 100))
                next = night.ToString(CultureInfo.InvariantCulture) + ":" + random.Next(Events.Length).ToString(CultureInfo.InvariantCulture);
        }

        var zones = ZoneSystem.instance;
        bool existing = zones.GetGlobalKey(GlobalKey, out var old);
        if (existing && old == next) return;
        if (existing) zones.RemoveGlobalKey(GlobalKey);
        if (next != null) zones.SetGlobalKey(GlobalKey + " " + next);
    }

    [HarmonyPatch(typeof(EnvMan), "GetEnvironmentOverride")]
    private static class Weather
    {
        private static void Postfix(ref string __result)
        {
            var player = Player.m_localPlayer;
            if (!string.IsNullOrEmpty(__result) || !player || player.InInterior() || player.InIntro()) return;
            int index = Current();
            if (index >= 0) __result = Events[index].Environment;
        }
    }

    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawning")]
    private static class Spawners
    {
        private static void Postfix(SpawnSystem __instance, ZNetView ___m_nview, Heightmap ___m_heightmap)
        {
            if (!Player.m_localPlayer || !___m_heightmap || !___m_nview.IsValid() || !___m_nview.IsOwner() ||
                nearby().Count == 0 || !RandEventSystem.instance || RandEventSystem.instance.GetActiveEvent() != null) return;
            int index = Current();
            if (index < 0 || Events[index].Spawns.Count == 0) return;
            spawn(__instance, Events[index].Spawns, ZNet.instance.GetTime(), false, "vmru_" + Events[index].Id);
        }
    }
}



