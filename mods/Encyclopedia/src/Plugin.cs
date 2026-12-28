using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace VM.Encyclopedia
{
    [BepInPlugin(Guid,"VM Энциклопедия","0.9.2")]
    [BepInDependency("com.jotunn.jotunn",BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("vm.russian.localization",BepInDependency.DependencyFlags.SoftDependency)]
    public sealed partial class EncyclopediaPlugin : BaseUnityPlugin
    {
        public const string Guid="vm.encyclopedia";
        private static EncyclopediaPlugin instance;
        private ConfigEntry<KeyboardShortcut> hotkey;
        private ConfigEntry<bool> spoilers;
        private ConfigEntry<string> favoritesEntry;
        private ConfigEntry<float> scaleEntry;
        private readonly HashSet<string> favorites=new HashSet<string>();
        private readonly List<string> history=new List<string>();
        private int historyIndex=-1;
        private string category="Все", subcategory="Все", query="", sort="Название", selected="";
        private bool open,compare,nextOnly,loading,dirty=true,filterDirty=true,chain;
        private float readyAt,dirtyAt;
        private bool subOpen; private Vector2 subScroll; private string cachedTooltipKey="",cachedTooltip=""; private string inlineGuide="";
        private Catalog catalog;
        private ObjectDB lastDb;
        private int lastItemCount,lastRecipeCount,lastPrefabCount;
        private float nextCheck;
        private string directory;
        private string error="";
        private Vector2 listScroll,detailScroll,categoryScroll;
        private List<Article> filtered=new List<Article>();
        private string[] categories={"Все","Оружие","Боеприпасы","Броня","Инструменты","Аксессуары","Ресурсы","Еда и зелья","Строительство","Мебель и комфорт","Станки","Существа","Боссы","Источники ресурсов","Локации и торговцы","Биомы","Эффекты и способности","Руководства и механики","Избранное","Служебные объекты"};
        private void Awake()
        {
            instance=this; directory=Path.GetDirectoryName(Info.Location)??Path.Combine(Paths.PluginPath,"VM-Encyclopedia");
            hotkey=Config.Bind("Интерфейс","Открыть",new KeyboardShortcut(KeyCode.F11),"Горячая клавиша энциклопедии");
            spoilers=Config.Bind("Интерфейс","Скрыть спойлеры",false,"Показывать только известные предметы и доступные рецепты");
            scaleEntry=Config.Bind("Интерфейс","Масштаб",1f,"Масштаб интерфейса (0,8–1,3)");
            favoritesEntry=Config.Bind("Избранное","Предметы","","Сохранённые идентификаторы статей");
            foreach(var x in favoritesEntry.Value.Split(new[]{'|'},StringSplitOptions.RemoveEmptyEntries))favorites.Add(x);
            new Harmony(Guid).PatchAll(typeof(EncyclopediaPlugin).Assembly);
            Logger.LogInfo("Энциклопедия готова к загрузке. Клавиша: "+hotkey.Value);
        }
        private void Start()
        { foreach(var info in Chainloader.PluginInfos.Values) if(info.Instance&&info.Instance!=this) try {info.Instance.Config.SettingChanged+=OnConfigChanged;}catch{} }
        private void OnDestroy()
        { foreach(var info in Chainloader.PluginInfos.Values) if(info.Instance&&info.Instance!=this) try{info.Instance.Config.SettingChanged-=OnConfigChanged;}catch{} new Harmony(Guid).UnpatchSelf(); Close(); theme?.Dispose(); }
        private void OnConfigChanged(object sender,SettingChangedEventArgs e){dirty=true;dirtyAt=Time.realtimeSinceStartup+2;}
        private void Update()
        {
            bool ready=Player.m_localPlayer&&ObjectDB.instance&&ZNetScene.instance;
            if(!ready){if(open)Close();lastDb=null;readyAt=0;return;}
            if(lastDb!=ObjectDB.instance){lastDb=ObjectDB.instance;readyAt=Time.realtimeSinceStartup+12;dirty=true;catalog=null;}
            if(Time.realtimeSinceStartup>=nextCheck){nextCheck=Time.realtimeSinceStartup+10;int items=R.Many(R.Get(ObjectDB.instance,"m_items")).Count(),recipes=R.Many(R.Get(ObjectDB.instance,"m_recipes")).Count(),prefabs=R.Many(R.Get(ZNetScene.instance,"m_prefabs")).Count(); if(items!=lastItemCount||recipes!=lastRecipeCount||prefabs!=lastPrefabCount){lastItemCount=items;lastRecipeCount=recipes;lastPrefabCount=prefabs;dirty=true;}}
            if(dirty&&!loading&&Time.realtimeSinceStartup>=readyAt&&Time.realtimeSinceStartup>=dirtyAt&&(catalog==null||open))StartCoroutine(Rebuild());
            if(hotkey.Value.IsDown()&&!Console.IsVisible()&&(!Chat.instance||!Chat.instance.HasFocus())){if(open)Close();else Open();}
            if(open&&Input.GetKeyDown(KeyCode.Escape))Close();
        }
        private IEnumerator Rebuild()
        {
            loading=true;dirty=false;error="";float start=Time.realtimeSinceStartup;var next=new Catalog(directory);var it=next.Build();bool failed=false;
            while(true){bool more;try{more=it.MoveNext();}catch(Exception e){Logger.LogError(e);error="Ошибка загрузки базы: "+e.Message;failed=true;break;}if(!more)break;yield return it.Current;}
            if(!failed){catalog=next;filterDirty=true;Logger.LogInfo("База: "+catalog.Articles.Count+" статей, "+catalog.Issues.Count+" замечаний; время "+(Time.realtimeSinceStartup-start).ToString("0.00")+" с");
                try{string audit=Path.Combine(Paths.ConfigPath,"VM-Encyclopedia-audit.json");var snap=catalog;var version=Application.version;var plugins=Chainloader.PluginInfos.Values.Select(x=>x.Metadata.GUID+" "+x.Metadata.Version).ToArray();System.Threading.Tasks.Task.Run(()=>{try{snap.Audit(audit,version,plugins);}catch(Exception e){Logger.LogWarning(e.Message);}});}catch(Exception e){Logger.LogWarning(e.Message);}}
            loading=false;
        }
        private void Open(){open=true;filterDirty=true;Cursor.lockState=CursorLockMode.None;Cursor.visible=true;}
        private void Close(){if(!open)return;open=false;sortOpen=false;subOpen=false;GUIUtility.keyboardControl=0;}
        [HarmonyPatch(typeof(Player),"TakeInput")]
        private static class InputGate { static bool Prefix(ref bool __result){if(instance==null||!instance.open)return true;__result=false;return false;} }
        [HarmonyPatch(typeof(GameCamera),"UpdateMouseCapture")]
        private static class MouseGate { static bool Prefix(){if(instance==null||!instance.open)return true;Cursor.lockState=CursorLockMode.None;Cursor.visible=true;return false;} }
        private void RefreshFilter()
        {
            if(!filterDirty)return;filterDirty=false;IEnumerable<Article> q=catalog.Articles.Values;
            if(category=="Избранное")q=q.Where(a=>favorites.Contains(a.Id));else if(category!="Все")q=q.Where(a=>a.Category==category);else if(string.IsNullOrWhiteSpace(query))q=q.Where(a=>a.Category!="Служебные объекты");
            if(subcategory!="Все")q=q.Where(a=>a.Subtype==subcategory);
            if(!string.IsNullOrWhiteSpace(query)){string[] words=query.ToLowerInvariant().Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);q=q.Where(a=>words.All(word=>a.SearchText.Contains(word)));}
            if(spoilers.Value)q=q.Where(catalog.Known);if(nextOnly)q=q.Where(catalog.Available);
            switch(sort){case "Этап":q=q.OrderBy(a=>a.Stage==0?99:a.Stage).ThenBy(a=>a.Name);break;case "Характеристики":q=q.OrderByDescending(a=>a.Damage+a.Armor+a.FoodHealth+a.FoodStamina+a.FoodEitr).ThenBy(a=>a.Name);break;case "Комфорт":q=q.OrderByDescending(a=>a.Comfort).ThenBy(a=>a.ComfortGroup).ThenBy(a=>a.Name);break;default:q=q.OrderBy(a=>a.Name);break;}
            filtered=q.ToList();
        }
        private string SourceName(string source){return Chainloader.PluginInfos.TryGetValue(source??"",out var info)?info.Metadata.Name:source;}
        private void Select(string id,bool record=true)
        { if(catalog==null||!catalog.Articles.ContainsKey(id))return;selected=id;detailScroll=Vector2.zero;chain=false;quality=1;expandedGroups.Clear();inlineGuide=id=="rae_OdinHorse"?"guide:horse":"";cachedTooltipKey="";if(record){if(historyIndex<history.Count-1)history.RemoveRange(historyIndex+1,history.Count-historyIndex-1);if(history.Count==0||history.Last()!=id){history.Add(id);historyIndex=history.Count-1;}} }
        private int quality=1; private readonly HashSet<string> expandedGroups=new HashSet<string>();
        private static readonly Dictionary<string,string> ConfigLabels=new Dictionary<string,string>{
            {"Time to Tame","Приручение, с"},{"Fed Duration","Сытость, с"},{"Food items","Корм (ID)"},{"Biome","Биом"},{"Spawn chance","Шанс появления"},{"Maximum spawn interval","Интервал появления, с"},{"Running Speed","Скорость галопа"},{"Stamina","Выносливость"},{"Wait Here Key","Ждать"},{"Saddlebags Key","Седельные сумки"},{"Remove Armor Key","Снять броню"},
            {"EnableModKey","Переключение мода"},{"EnableSnappingKey","Привязка"},{"ToggleAutoReplantKey","Автопосадка"},{"KeyboardModifierKey","Модификатор посадки"},{"HarvestRadius","Радиус сбора"},{"ReplantOnHarvest","Пересадка при сборе"},
            {"Container Range","Радиус контейнеров"},{"Prevent Pulling Logic","Отключение взятия из сундуков"},{"Container Toggle Key","Переключить сундук"},{"Toggle build mode","Камера строительства"},{"Distance Can Build From Avatar","Дальность от персонажа"},{"Distance Can Build From Workbench","Дальность от верстака"},
            {"QuickStackKeybind","Сложить"},{"RestockKeybind","Пополнить"},{"SortKeybind","Сортировка"},{"Toggle Compass Key","Переключение компаса"},{"StationToggleKey","Автотопливо станка"},{"Mod ToggleKey","Автотопливо"},{"SmelterFuelRange","Радиус топлива"},{"Use Dropped Items for Fuel","Топливо с земли"},
            {"Open Backpack","Рюкзак"},{"Quickdrop Backpack","Сброс рюкзака"},{"Enable Craft From Backpack","Крафт из рюкзака"},{"Enable Auto Store to Backpack","Автоскладирование"},{"Enable Inventory Overflow To Backpack","Переполнение в рюкзак"},{"Leave One Item In Backpack","Оставлять одну единицу"},
            {"Enable Trainers","Тренеры"},{"Enable Traders","Торговцы"},{"Enable Shrines","Святилища"},{"Enable Waystones","Путевые камни"},{"Enable Port Locations","Порты"},{"Time Per Meter","Время перевозки на метр"},{"Expires","Истечение отправки"},{"Teleport To Ports","Телепорт в порты"},
            {"AnimalTamingSpeedFactor","Фактор приручения"},{"TamingHandFeedMinPercent","Ручное кормление, мин. %"},{"TamingHandFeedMaxPercent","Ручное кормление, макс. %"},{"TamingHandFeedCooldown","Перерыв кормления, с"},{"AnimalBonusStarRequiredLevel","Уровень бонусной звезды"},{"MasterworkLevel","Мастерская работа"},{"LightweightLevel","Облегчение"},{"MiningAOELevel","Добыча площадью"},{"RockBreakerRequiredLevel","Разрушитель камней"},{"VoyagerSkillGainRate","Опыт мореплавания"},{"SharedKnowledgeCap","Предел обмена знаниями"}};
        private IEnumerable<Article> Recommendations()
        {
            var player=Player.m_localPlayer;var equipped=new Dictionary<string,float>();
            if(player)foreach(var item in player.GetInventory().GetAllItems().Where(i=>i.m_equipped)){var prefab=item.m_dropPrefab;if(prefab&&catalog.Articles.TryGetValue(prefab.name,out var a))equipped[a.Subtype]=Mathf.Max(equipped.TryGetValue(a.Subtype,out var old)?old:0,a.Category=="Броня"?item.GetArmor():item.GetDamage().GetTotalDamage());}
            var available=catalog.Articles.Values.Where(catalog.Available).Where(x=>x.Category=="Оружие"||x.Category=="Броня"||x.Category=="Инструменты").ToList();
            return available.Where(a=>!equipped.TryGetValue(a.Subtype,out var score)||a.Damage+a.Armor>score).OrderBy(a=>equipped.ContainsKey(a.Subtype)?0:1).ThenBy(a=>a.Stage==0?99:a.Stage).ThenBy(a=>a.Damage+a.Armor).Take(12);
        }
    }
}
