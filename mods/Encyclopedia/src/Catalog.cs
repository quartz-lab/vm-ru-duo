using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace VM.Encyclopedia
{
    public sealed class Link
    {
        public string Id, Label, Note;
        public Link(string id, string label, string note = "") { Id = id; Label = label; Note = note; }
    }
    public sealed class Article
    {
        public string Id, Name, Token, Description, Category, Subtype, Source, Biome = "";
        public int Stage;
        public List<Link> Links = new List<Link>();
        public List<string> Facts = new List<string>();
        [JsonIgnore] public Sprite Icon;
        [JsonIgnore] public ItemDrop Item;
        [JsonIgnore] public Piece Piece;
        [JsonIgnore] public StatusEffect Effect;
        [JsonIgnore] public List<Recipe> Recipes = new List<Recipe>();
        public float Damage, Armor, FoodHealth, FoodStamina, FoodEitr;
        public int Comfort;
        public string ComfortGroup;
        public bool IsGuide, IsItem, IsPiece, IsEffect, Internal;
        [JsonIgnore] public string SearchText { get { return (Name + " " + Id + " " + Subtype + " " + Biome + " " + Source + " " + Description).ToLowerInvariant(); } }
    }
    internal static class R
    {
        private static readonly Dictionary<string, FieldInfo> Fields = new Dictionary<string, FieldInfo>();
        public static object Get(object obj, string field)
        {
            if (obj == null) return null;
            Type type = obj.GetType(); string key = type.FullName + "|" + field;
            FieldInfo info;
            if (!Fields.TryGetValue(key, out info)) {var cursor=type;while(cursor!=null&&info==null){info=cursor.GetField(field,BindingFlags.DeclaredOnly|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);cursor=cursor.BaseType;}Fields[key]=info;}
            return info == null ? null : info.GetValue(obj);
        }
        public static IEnumerable<object> Many(object obj)
        { if (obj is IEnumerable && !(obj is string)) foreach (object x in (IEnumerable)obj) if (x != null) yield return x; }
        public static string Str(object x) { return x == null ? "" : Convert.ToString(x, CultureInfo.InvariantCulture); }
        public static float Num(object x) { float result; return float.TryParse(Str(x), NumberStyles.Float, CultureInfo.InvariantCulture, out result) ? result : 0f; }
        public static string Id(object x)
        { if (x is Component c && c) return c.gameObject.name; if (x is UnityEngine.Object o && o) return o.name; return ""; }
        public static string L(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            try { return Regex.Replace(Localization.instance.Localize(key), "<[^>]+>", ""); } catch { return key; }
        }
        public static string F(float n) { return n.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")); }
        public static string Biome(object b)
        {
            string value = Str(b);
            foreach (var kv in new Dictionary<string, string> { {"Meadows","Луга"},{"BlackForest","Чёрный лес"},{"Swamp","Болота"},{"Mountain","Горы"},{"Plains","Равнины"},{"Mistlands","Туманные земли"},{"AshLands","Пепельные земли"},{"DeepNorth","Глубокий север"},{"Ocean","Океан"},{"All","Все биомы"},{"Land","Суша"},{"None","—"} }) value=value.Replace(kv.Key,kv.Value);
            return value;
        }
        public static int Stage(string biome)
        { string[] names={"Луга","Чёрный лес","Болота","Горы","Равнины","Туманные земли","Пепельные земли","Глубокий север"}; for(int i=names.Length-1;i>=0;i--) if(biome.Contains(names[i])) return i+1; return 0; }
        public static string StageName(int stage)
        { string[] names={"Не определён","Луга","Чёрный лес","Болота","Горы","Равнины","Туманные земли","Пепельные земли","Глубокий север"}; return stage>=0 && stage<names.Length?names[stage]:names[0]; }
        public static string Text(JToken j) { return j == null || j.Type == JTokenType.Null ? "" : j.Type==JTokenType.String?j.Value<string>():j.ToString(Formatting.None); }
    }
    internal sealed class Catalog
    {
        public readonly Dictionary<string, Article> Articles = new Dictionary<string, Article>(StringComparer.Ordinal);
        public readonly List<string> Issues = new List<string>();
        public readonly Dictionary<string, string> Ownership = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly HashSet<string> Vanilla = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, GameObject> Prefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        public int RegisteredItems, RegisteredRecipes, RegisteredPieces, RegisteredEffects, RegisteredLocations, RegisteredPrefabs;
        public readonly List<string> ObjectDbItems = new List<string>(), RecipeIds = new List<string>();
        private readonly string directory;
        private readonly Dictionary<string, Article> stationByToken = new Dictionary<string, Article>();
        public Catalog(string directory) { this.directory = directory; }
        public string Owner(string id)
        {
            string result; if (Ownership.TryGetValue(id, out result)) return result;
            if (Vanilla.Contains(id)) return "Valheim";
            return "Источник не установлен";
        }
        private Article Add(string id, string name, string desc, string category, string subtype, string token = "")
        {
            Article a;
            if (Articles.TryGetValue(id,out a)) return a;
            a = new Article { Id=id, Name=string.IsNullOrWhiteSpace(name)?id:name, Description=desc??"", Category=category, Subtype=subtype, Token=token, Source=Owner(id) };
            Articles.Add(id,a); return a;
        }
        private void Connect(Article a, string id, string label, string note = "")
        {
            if (a == null || string.IsNullOrEmpty(id) || id == a.Id || a.Links.Any(x=>x.Id==id&&x.Label==label&&x.Note==note)) return;
            a.Links.Add(new Link(id,label,note));
        }
        private void Fact(Article a,string label,object value)
        { if (value != null && !string.IsNullOrEmpty(R.Str(value))) a.Facts.Add(label+" · "+R.Str(value)); }
        private void LoadData()
        {
            try {
                var path=Path.Combine(directory,"origins.json");
                if (File.Exists(path)) foreach(var kv in JsonConvert.DeserializeObject<Dictionary<string,string>>(File.ReadAllText(path))) Ownership[kv.Key]=kv.Value;
                path=Path.Combine(directory,"vanilla.txt");
                if (File.Exists(path)) foreach(var line in File.ReadLines(path)) Vanilla.Add(line);
            } catch(Exception e) { Issues.Add("Источники: "+e.Message); }
        }
        public IEnumerator Build()
        {
            LoadData();
            foreach(var x in R.Many(R.Get(ZNetScene.instance,"m_prefabs")).OfType<GameObject>()) if(x) Prefabs[x.name]=x;
            var named=R.Get(ZNetScene.instance,"m_namedPrefabs") as IDictionary;
            if(named!=null) foreach(var x in named.Values.OfType<GameObject>()) if(x) Prefabs[x.name]=x;
            var items=R.Many(R.Get(ObjectDB.instance,"m_items")).OfType<GameObject>().Where(x=>x).ToList();
            RegisteredItems=items.Count; ObjectDbItems.AddRange(items.Select(x=>x.name));
            foreach(var x in items) Prefabs[x.name]=x;
            foreach(var x in items) {
                var item=x.GetComponent<ItemDrop>();
                if(item && item.m_itemData.m_shared.m_buildPieces) foreach(var p in R.Many(R.Get(item.m_itemData.m_shared.m_buildPieces,"m_pieces")).OfType<GameObject>()) if(p) Prefabs[p.name]=p;
            }
            RegisteredPrefabs=Prefabs.Count;
            int count=0;
            foreach(var x in Prefabs.Values) {
                try { RegisterPrefab(x); } catch(Exception e) { Issues.Add(x.name+": "+e.Message); }
                if(++count%35==0) yield return null;
            }
            var recipes=R.Many(R.Get(ObjectDB.instance,"m_recipes")).OfType<Recipe>().Where(x=>x).ToList(); RegisteredRecipes=recipes.Count; RecipeIds.AddRange(recipes.Select(x=>x.name));
            foreach(var recipe in recipes) {
                try { RegisterRecipe(recipe); } catch(Exception e) { Issues.Add(recipe.name+": "+e.Message); }
                if(++count%35==0) yield return null;
            }
            var effects=R.Many(R.Get(ObjectDB.instance,"m_StatusEffects")).OfType<StatusEffect>().Where(x=>x).ToList(); RegisteredEffects=effects.Count;
            foreach(var effect in effects) RegisterEffect(effect);
            foreach(var x in Prefabs.Values) {
                Article a; if(Articles.TryGetValue(x.name,out a)) try { ScanComponents(x,a); } catch(Exception e) { Issues.Add(x.name+" связи: "+e.Message); }
                if(++count%30==0) yield return null;
            }
            ScanWorld(); yield return null;
            LoadSupplement(); LoadGuides();
            var edges=Articles.Values.SelectMany(a=>a.Links.Select(l=>new {a, l})).ToList();
            foreach(var edge in edges) { var a=edge.a;var link=edge.l;
                Article other;
                if(Articles.TryGetValue(link.Id,out other)) {
                    string reverse=link.Label=="Материал"?"Используется в рецепте":link.Label=="Изготовление"?"На станке изготавливается":link.Label=="Добыча"?"Источник добычи":link.Label=="Продукт"?"Производится в":link.Label=="Корм"?"Корм для":link.Label=="Улучшает станок"?"Улучшение станка":link.Label=="Орудие"?"Строит":link.Label=="Руководство"?"Связанный объект":link.Label.StartsWith("Источник:")?"Добываемый предмет":link.Label=="Возможная находка"?"Источник: локация":link.Label=="Боеприпасы для"?"Подходящие боеприпасы":"Связанные объекты";
                    Connect(other,a.Id,reverse,link.Note);
                } else Issues.Add(a.Id+" → "+link.Id+" ("+link.Label+")");
            }
            AssignStages();
            foreach(var a in Articles.Values) { if(a.Item&&a.Recipes.Count==0&&((!a.Icon&&a.Item.m_itemData.m_shared.m_itemType!=ItemDrop.ItemData.ItemType.Material)||(a.Category=="Оружие"&&!a.Links.Any(l=>l.Label=="Источник добычи"||l.Label.StartsWith("Источник:")||l.Label=="Производится в")))) {a.Internal=true;a.Category="Служебные объекты";a.Subtype="Внутренний предмет / неподтверждённое получение";} if(a.Category=="Существа"||a.Category=="Боссы") {var trophy=a.Links.Select(x=>Articles.TryGetValue(x.Id,out var v)?v:null).FirstOrDefault(v=>v!=null&&v.Subtype=="Трофеи"&&v.Icon);if(trophy!=null){a.Icon=trophy.Icon;a.Facts.Add("Иконка · игровой трофей существа");}} }
            var localizedFallback=new Dictionary<string,string>{{"ArmorStand_Male","Стойка для доспехов (мужская)"},{"bar_ancientmetal_stack","Стопка древнего металла"},{"Bjorn_spiritcaller","Медведь-призыв"},{"Boar_spiritcaller","Кабан-призыв"},{"Deer_White","Белый олень"},{"DvergerTest","Дверг (тестовый)"},{"FrostWisp","Морозный огонёк"},{"GenericMoldUncooked","Неформованная заготовка"},{"Hive","Улей"},{"IceShoes","Ледовые башмаки"},{"IceSkates","Коньки"},{"Larva","Личинка"},{"LastBossGate_RuneTile","Рунная плитка"},{"MoldSmallParts","Форма для мелких деталей"},{"Moose_spiritcaller","Лось-призыв"},{"MWL_skillTome","Книга навыка"},{"Pot_Shard_Red","Красный осколок сосуда"},{"Sled","Сани"},{"SmallPartsGoldUncooked","Золотые мелкие детали (заготовка)"},{"TheHive","Улей"},{"TorchMist","Факел тумана"},{"TrophyDeerWhite","Трофей белого оленя"},{"TurretBoltBone","Костяной болт турели"},{"Wolf_spiritcaller","Волк-призыв"}};
            foreach(var x in Articles.Values) if(x.Name.StartsWith("$")||x.Name.StartsWith("[")) { Issues.Add("Перевод игры отсутствует: "+x.Id+" "+x.Name); if(localizedFallback.TryGetValue(x.Id,out string label)){x.Facts.Add("Название переведено для энциклопедии из идентификатора: "+x.Name);x.Name=label;} }
        }
        private void RegisterPrefab(GameObject go)
        {
            var item=go.GetComponent<ItemDrop>(); var piece=go.GetComponent<Piece>(); var creature=go.GetComponent<Character>();
            if(item && (item.m_itemData==null||item.m_itemData.m_shared==null)){var invalid=Add(go.name,go.name,"Компонент ItemDrop без игровых данных.","Служебные объекты","Неполная регистрация");invalid.Internal=true;Issues.Add("ItemDrop без SharedData: "+go.name);return;}
            if(item && item.m_itemData!=null && item.m_itemData.m_shared!=null) {
                var d=item.m_itemData; var s=d.m_shared; string type=s.m_itemType.ToString(), skill=s.m_skillType.ToString();
                string category,subtype;
                if(s.m_food>0||s.m_foodStamina>0||s.m_foodEitr>0){category="Еда и зелья";subtype="Еда";}
                else if(type=="Consumable"){category="Еда и зелья";subtype="Расходуемое";}
                else if(type=="Ammo"||type=="AmmoNonEquipable"){category="Боеприпасы";subtype=string.IsNullOrEmpty(s.m_ammoType)?"Боеприпасы":R.L(s.m_ammoType);}
                else if(new[]{"Helmet","Chest","Legs","Shoulder","Hands","Shoulder"}.Contains(type)) {category="Броня";subtype=type=="Helmet"?"Шлемы":type=="Chest"?"Нагрудники":type=="Legs"?"Поножи":type=="Shoulder"?"Плащи":"Перчатки";}
                else if(type=="Shield"){category="Оружие";subtype="Щиты";}
                else if(type=="Tool"||skill=="Pickaxes"||s.m_buildPieces||type=="Torch"||go.name=="GrapplingHook") {category="Инструменты";subtype=skill=="Pickaxes"?"Кирки":"Инструменты";}
                else if(type.Contains("Weapon")||type=="Bow") {category="Оружие"; subtype=WeaponType(skill,s.m_animationState.ToString());}
                else if(type=="Utility"||type=="Trinket"||type=="Customization"){category="Аксессуары";subtype="Аксессуары";}
                else {category="Ресурсы";subtype=type=="Trophy"?"Трофеи":type=="Fish"?"Рыбы":"Материалы";}
                var a=Add(go.name,R.L(s.m_name),R.L(s.m_description),category,subtype,s.m_name);
                a.Item=item; a.IsItem=true; a.Icon=s.m_icons!=null&&s.m_icons.Length>0?s.m_icons[0]:null;
                a.Damage=category=="Оружие"||category=="Боеприпасы"||category=="Инструменты"?d.GetDamage(1,0).GetTotalDamage():0; a.Armor=category=="Броня"?d.GetArmor(1,0):category=="Оружие"&&subtype=="Щиты"?s.m_blockPower:0; a.FoodHealth=s.m_food;a.FoodStamina=s.m_foodStamina;a.FoodEitr=s.m_foodEitr;
                Fact(a,"Вес, кг",R.F(s.m_weight)); Fact(a,"Размер стопки",s.m_maxStackSize); Fact(a,"Макс. качество",s.m_maxQuality);
                if(s.m_toolTier>0) Fact(a,"Уровень инструмента",s.m_toolTier);
                if(!s.m_teleportable) a.Facts.Add("Ограничение телепортации по базовым правилам предмета.");
                foreach(var field in new[]{"m_equipStatusEffect","m_setStatusEffect","m_consumeStatusEffect","m_attackStatusEffect","m_perfectBlockStatusEffect"}) if(R.Get(s,field) is StatusEffect se && se) {string effectId=string.IsNullOrEmpty(se.name)?"effect:item:"+go.name+":"+field:"effect:"+se.name;RegisterEffect(se,effectId);Connect(a,effectId,"Эффект");}
                if(s.m_buildPieces) foreach(var p in R.Many(R.Get(s.m_buildPieces,"m_pieces")).OfType<GameObject>()) if(p) Connect(a,p.name,"Доступно для строительства");
                if(!a.Icon) Issues.Add("Нет иконки предмета: "+a.Id);
                return;
            }
            if(piece) {
                RegisteredPieces++;
                var station=go.GetComponent<CraftingStation>(); var extension=go.GetComponent<StationExtension>();
                string category=station||extension||go.GetComponent<Smelter>()||go.GetComponent<CookingStation>()||go.GetComponent<Fermenter>()?"Станки":piece.m_comfort>0||R.Str(R.Get(piece,"m_category")).Contains("Furniture")?"Мебель и комфорт":"Строительство";
                var a=Add(go.name,R.L(piece.m_name),R.L(piece.m_description),category,station?"Станок":extension?"Улучшение":"Сооружение",piece.m_name);
                a.Piece=piece; a.IsPiece=true; a.Icon=piece.m_icon; a.Comfort=piece.m_comfort; a.ComfortGroup=R.Str(R.Get(piece,"m_comfortGroup"));
                if(a.Comfort>0) { Fact(a,"Комфорт",a.Comfort); Fact(a,"Группа совместимости",ComfortGroup(a.ComfortGroup)); }
                if(station) stationByToken[station.m_name]=a;
                if(!piece.m_enabled) Fact(a,"Строительство","Рецепт отключён");
                if(!a.Icon) Issues.Add("Нет иконки сооружения: "+a.Id);
                foreach(var res in piece.m_resources??new Piece.Requirement[0]) if(res.m_resItem) Connect(a,res.m_resItem.gameObject.name,"Материал",res.GetAmount(1).ToString());
                return;
            }
            if(creature) { var a=Add(go.name,R.L(creature.m_name),"",R.Str(R.Get(creature,"m_faction"))=="Boss"?"Боссы":"Существа","Существо",creature.m_name); Fact(a,"Здоровье",R.Get(creature,"m_health")); return; }
            if(go.GetComponent<Pickable>()||go.GetComponent<Destructible>()||go.GetComponent<MineRock>()||go.GetComponent<MineRock5>()||go.GetComponent<TreeBase>()||go.GetComponent<TreeLog>()||go.GetComponent<Plant>()||go.GetComponent<Trader>()||go.GetComponent<Container>()||go.GetComponent<OfferingBowl>()) {
                string token=R.Str(R.Get(go.GetComponent<Pickable>(),"m_overrideName"));
                if(string.IsNullOrEmpty(token)) token=R.Str(R.Get(go.GetComponent<Destructible>(),"m_name"));
                if(string.IsNullOrEmpty(token)) token=R.Str(R.Get(go.GetComponent<Trader>(),"m_name"));
                Add(go.name,R.L(token),"",go.GetComponent<Trader>()?"Локации и торговцы":"Источники ресурсов",go.GetComponent<Pickable>()?"Сбор":go.GetComponent<Trader>()?"Торговец":"Объект",token);
            }
        }
        private static string WeaponType(string skill,string anim)
        { if(skill=="ElementalMagic")return "Стихийная магия";if(skill=="BloodMagic")return "Магия крови";if(anim=="Crossbow"||skill=="Crossbows") return "Арбалеты"; if(anim=="Bow"||skill=="Bows") return "Луки"; switch(skill){case "Swords":return "Мечи";case "Axes":return "Топоры";case "Clubs":return "Дубины и молоты";case "Knives":return "Ножи";case "Spears":return "Копья";case "Polearms":return "Алебарды";case "Unarmed":return "Кулачное";case "ElementalMagic":return "Стихийная магия";case "BloodMagic":return "Магия крови";default:return R.L("$skill_"+skill.ToLowerInvariant());} }
        public static string ComfortGroup(string group)
        { switch(group){case "None":return "Без группы";case "Fire":return "Огонь";case "Bed":return "Кровати";case "Bench":return "Скамьи";case "Chair":return "Стулья";case "Table":return "Столы";case "Carpet":return "Ковры";case "Banner":return "Знамёна";case "Display":return "Подставки";case "Decor":return "Декор";case "Garland":return "Гирлянды";case "Lantern":return "Фонари";case "Leisure":return "Отдых";default:return group;} }
        private void RegisterRecipe(Recipe recipe)
        {
            if(!recipe.m_item) { var empty=Add("recipe:"+recipe.name,recipe.name,"Результат отсутствует в зарегистрированном рецепте.","Служебные объекты","Рецепт без предмета");empty.Recipes.Add(recipe);Issues.Add("Рецепт без результата: "+recipe.name);return; }
            Article a; if(!Articles.TryGetValue(recipe.m_item.gameObject.name,out a)){RegisterPrefab(recipe.m_item.gameObject);Articles.TryGetValue(recipe.m_item.gameObject.name,out a);} if(a==null){Issues.Add("Рецепт без статьи: "+recipe.name);return;}
            a.Recipes.Add(recipe);
            if(recipe.m_craftingStation) Connect(a,StationId(recipe.m_craftingStation),"Изготовление","Ур. "+recipe.m_minStationLevel);
            if(recipe.m_repairStation) Connect(a,StationId(recipe.m_repairStation),"Ремонт");
            foreach(var res in recipe.m_resources??new Piece.Requirement[0]) if(res.m_resItem) Connect(a,res.m_resItem.gameObject.name,"Материал",recipe.name);
        }
        private string StationId(CraftingStation s)
        { if(!s)return ""; Article a; return stationByToken.TryGetValue(s.m_name,out a)?a.Id:s.gameObject.name; }
        private void RegisterEffect(StatusEffect effect,string customId=null)
        { var a=Add(customId??"effect:"+effect.name,R.L(effect.m_name),R.L(R.Str(R.Get(effect,"m_tooltip"))),"Эффекты и способности","Эффект",effect.m_name); a.Effect=effect;a.IsEffect=true;a.Icon=effect.m_icon;if(!a.Facts.Any())Fact(a,"Длительность, с",R.Get(effect,"m_ttl")); }
        private void DropTable(Article a,object table,string label)
        {
            if(table==null)return;
            string info="Кол-во бросков "+R.Str(R.Get(table,"m_dropMin"))+"–"+R.Str(R.Get(table,"m_dropMax"))+", вероятность таблицы "+R.F(R.Num(R.Get(table,"m_dropChance"))*100)+"%";
            foreach(var d in R.Many(R.Get(table,"m_drops"))) Connect(a,R.Id(R.Get(d,"m_item")),label,R.Str(R.Get(d,"m_stackMin"))+"–"+R.Str(R.Get(d,"m_stackMax"))+"; вес "+R.Str(R.Get(d,"m_weight"))+"; "+info);
        }
        private void ScanComponents(GameObject go,Article a)
        {
            if(a.Piece){
                if(a.Piece.m_craftingStation) Connect(a,StationId(a.Piece.m_craftingStation),"Требуется станок");
                var extension=go.GetComponent<StationExtension>();if(extension) Connect(a,StationId(R.Get(extension,"m_craftingStation") as CraftingStation),"Улучшает станок");
            }
            if(a.Item&&a.Item.m_itemData.m_shared.m_buildPieces) foreach(var p in R.Many(R.Get(a.Item.m_itemData.m_shared.m_buildPieces,"m_pieces"))) if(Articles.TryGetValue(R.Id(p),out var other)) Connect(other,a.Id,"Орудие");
            foreach(var component in go.GetComponents<Component>()) {
                if(!component) continue;
                if(component is Humanoid) foreach(var field in new[]{"m_defaultItems","m_randomWeapon","m_randomShield","m_randomArmor"}) foreach(var attack in R.Many(R.Get(component,field)).OfType<GameObject>()) if(attack&&attack.GetComponent<ItemDrop>()){if(!Articles.ContainsKey(attack.name))RegisterPrefab(attack);Connect(a,attack.name,"Атака или экипировка");}
                string type=component.GetType().Name;
                switch(type) {
                case "CharacterDrop": foreach(var d in R.Many(R.Get(component,"m_drops"))) Connect(a,R.Id(R.Get(d,"m_prefab")),"Добыча",R.Str(R.Get(d,"m_amountMin"))+"–"+R.Str(R.Get(d,"m_amountMax"))+", шанс "+R.F(R.Num(R.Get(d,"m_chance"))*100)+"%"); break;
                case "Pickable": Connect(a,R.Id(R.Get(component,"m_itemPrefab")),"Добыча","Собрать вручную, кол-во "+R.Str(R.Get(component,"m_amount"))); Fact(a,"Восстановление, мин",R.Get(component,"m_respawnTimeMinutes")); DropTable(a,R.Get(component,"m_extraDrops"),"Добыча");break;
                case "PickableItem": Connect(a,R.Id(R.Get(component,"m_itemPrefab")),"Добыча","Собрать вручную");foreach(var d in R.Many(R.Get(component,"m_randomItemPrefabs"))) Connect(a,R.Id(R.Get(d,"m_itemPrefab")),"Добыча","Случайный предмет"); break;
                case "DropOnDestroyed": case "MineRock": case "MineRock5": case "TreeBase": case "TreeLog": case "Destructible": case "Container": case "LootSpawner":
                    foreach(string field in new[]{"m_dropWhenDestroyed","m_dropItems","m_dropTable","m_defaultItems","m_items","m_destroyedLoot"}) DropTable(a,R.Get(component,field),"Добыча");
                    if(type=="MineRock"||type=="MineRock5"||type=="TreeBase"||type=="TreeLog") {Fact(a,"Мин. уровень инструмента",R.Get(component,"m_minToolTier")); Fact(a,"Способ",type.StartsWith("Mine")?"Кирка":"Топор");} break;
                case "Tameable": Fact(a,"Приручение, с",R.Get(component,"m_tamingTime"));Fact(a,"Сытость, с",R.Get(component,"m_fedDuration"));Connect(a,R.Id(R.Get(component,"m_saddleItem")),"Седло");break;
                case "Humanoid": break;
                case "MonsterAI": foreach(var d in R.Many(R.Get(component,"m_consumeItems"))) Connect(a,R.Id(d),"Корм"); break;
                case "Procreation": Connect(a,R.Id(R.Get(component,"m_offspring")),"Потомство");Fact(a,"Беременность, с",R.Get(component,"m_pregnancyDuration"));Fact(a,"Макс. поблизости",R.Get(component,"m_maxCreatures"));Fact(a,"Радиус партнёра",R.Get(component,"m_partnerCheckRange"));break;
                case "Growup": Connect(a,R.Id(R.Get(component,"m_grownPrefab")),"Вырастает в");Fact(a,"Рост, с",R.Get(component,"m_growTime")); break;
                case "Plant": foreach(var d in R.Many(R.Get(component,"m_grownPrefabs"))) Connect(a,R.Id(d),"Вырастает в");Fact(a,"Время роста, с",R.Get(component,"m_growTime"));Fact(a,"Биом",R.Biome(R.Get(component,"m_biome")));break;
                case "Smelter":case "CookingStation":case "Fermenter":case "Incinerator":
                    foreach(var d in R.Many(R.Get(component,"m_conversion"))) {string from=R.Id(R.Get(d,"m_from"));string to=R.Id(R.Get(d,"m_to"));Connect(a,from,"Сырьё",to);Connect(a,to,"Продукт",from); if(Articles.TryGetValue(to,out var result)) Connect(result,from,"Переработка",a.Id);}
                    Connect(a,R.Id(R.Get(component,"m_fuelItem")),"Топливо");Fact(a,"Время процесса, с",R.Get(component,"m_secPerProduct")??R.Get(component,"m_fermentationDuration"));break;
                case "Trader": foreach(var d in R.Many(R.Get(component,"m_items"))) Connect(a,R.Id(R.Get(d,"m_prefab")),"Товар","Цена "+R.Str(R.Get(d,"m_price"))+", шт. "+R.Str(R.Get(d,"m_stack"))+", условие "+R.Str(R.Get(d,"m_requiredGlobalKey")));break;
                case "OfferingBowl": Connect(a,R.Id(R.Get(component,"m_bossPrefab")),"Призыв");Connect(a,R.Id(R.Get(component,"m_bossItem")),"Подношение",R.Str(R.Get(component,"m_bossItems")));break;
                }
            }
        }
        private void ScanWorld()
        {
            foreach(var b in Enum.GetValues(typeof(Heightmap.Biome))) {string name=R.Biome(b);if(name!="—"&&name!="Все биомы"&&name!="Суша") Add("biome:"+b,name,"","Биомы","Биом").Biome=name;}
            foreach(var location in R.Many(R.Get(ZoneSystem.instance,"m_locations"))) {
                string id=R.Str(R.Get(location,"m_prefabName"));if(string.IsNullOrEmpty(id))continue;
                var a=Add("loc:"+id,id,"","Локации и торговцы","Локация");a.Biome=R.Biome(R.Get(location,"m_biome"));a.Stage=R.Stage(a.Biome);RegisteredLocations++;
                Fact(a,"Биом",a.Biome);Fact(a,"Кол-во",R.Get(location,"m_quantity"));Fact(a,"Уникальная",R.Get(location,"m_unique"));
            }
            foreach(var v in R.Many(R.Get(ZoneSystem.instance,"m_vegetation"))) {
                string id=R.Id(R.Get(v,"m_prefab"));if(Articles.TryGetValue(id,out var a)) {string bio=R.Biome(R.Get(v,"m_biome"));a.Biome=bio;Fact(a,"Биом появления",bio);}
            }
            foreach(var list in Resources.FindObjectsOfTypeAll<SpawnSystemList>()) foreach(var spawn in R.Many(R.Get(list,"m_spawners"))) {
                if(Articles.TryGetValue(R.Id(R.Get(spawn,"m_prefab")),out var a)) { string bio=R.Biome(R.Get(spawn,"m_biome"));a.Biome=string.IsNullOrEmpty(a.Biome)?bio:a.Biome.Contains(bio)?a.Biome:a.Biome+", "+bio;Fact(a,"Появление",bio+"; шанс "+R.Str(R.Get(spawn,"m_spawnChance"))+"%; ключ "+R.Str(R.Get(spawn,"m_requiredGlobalKey"))); }
            }
            if(Player.m_localPlayer) {
                var skills=Player.m_localPlayer.GetSkills(); foreach(var d in R.Many(R.Get(skills,"m_skills"))) {string type=R.Str(R.Get(d,"m_skill"));if(type=="")continue;var a=Add("skill:"+type,R.L("$skill_"+type.ToLowerInvariant()),R.L(R.Str(R.Get(d,"m_description"))),"Эффекты и способности","Навык");a.Icon=R.Get(d,"m_icon") as Sprite;}
            }
        }
        private void LoadSupplement()
        {
            string file=Path.Combine(directory,"supplement.json");if(!File.Exists(file))return;
            try {
                foreach(var row in JArray.Parse(File.ReadAllText(file)).OfType<JObject>()) {
                    string id=R.Text(row["id"]); if(string.IsNullOrEmpty(id))continue;
                    if(Ownership.TryGetValue(id,out var owner)&&owner.Contains(".")&&!Chainloader.PluginInfos.ContainsKey(owner)&&!Vanilla.Contains(id))continue;
                    if(!Articles.TryGetValue(id,out var a)) { string category=R.Text(row["category"]);if(string.IsNullOrEmpty(category))continue;a=Add(id,R.Text(row["name"]),R.Text(row["description"]),category,R.Text(row["subtype"])); }
                    if(row["name"]!=null&&(a.Name==a.Id||a.Name.StartsWith("$")||a.Name.StartsWith("[")||(!Regex.IsMatch(a.Name,"[А-Яа-яЁё]")&&Regex.IsMatch(R.Text(row["name"]),"[А-Яа-яЁё]")))) a.Name=R.Text(row["name"]); if(row["description"]!=null&&(!Regex.IsMatch(a.Description??"","[А-Яа-яЁё]")&&Regex.IsMatch(R.Text(row["description"]),"[А-Яа-яЁё]")))a.Description=R.Text(row["description"]); if(row["category"]!=null&&(a.Category=="Существа"&&R.Text(row["category"])=="Боссы"))a.Category="Боссы";
                    if(row["biome"]!=null&&a.Biome.Length==0)a.Biome=R.Text(row["biome"]);
                    foreach(var f in (row["facts"] as JArray??new JArray())) if(!a.Facts.Contains(R.Text(f))) a.Facts.Add(R.Text(f));
                    foreach(var l in (row["links"] as JArray??new JArray()).OfType<JObject>()) {string target=R.Text(l["id"]);if(target!="effect:")Connect(a,target,R.Text(l["label"]),R.Text(l["note"]));}
                }
            } catch(Exception e){ Issues.Add("Дополнительные данные: "+e.Message); }
        }
        private void LoadGuides()
        {
            string file=Path.Combine(directory,"guides.json"); if(!File.Exists(file))return;
            try {
                foreach(var row in JArray.Parse(File.ReadAllText(file)).OfType<JObject>()){
                    string id="guide:"+R.Text(row["id"]); var a=Add(id,R.Text(row["title"]),R.Text(row["body"]),"Руководства и механики","Руководство");a.IsGuide=true;a.Source=R.Text(row["source"]);if(a.Source!="Valheim"&&Chainloader.PluginInfos.TryGetValue(a.Source,out var plugin)){a.Facts.Add("Установленная версия · "+plugin.Metadata.Version);}
                    var patterns=(row["patterns"] as JArray??new JArray()).Select(R.Text).Where(x=>x.Length>0).ToArray();
                    foreach(var x in Articles.Values.ToList().Where(x=>x.Id!=a.Id&&(patterns.Any(p=>x.Id.IndexOf(p,StringComparison.OrdinalIgnoreCase)>=0)||(!x.IsGuide&&a.Source!="Valheim"&&x.Source==a.Source&&(patterns.Length==0||new[]{"guide:warfare","guide:armory","guide:monstrum","guide:wizardry","guide:horse","guide:plants","guide:backpack","guide:mwl"}.Contains(a.Id)))))) Connect(x,a.Id,"Руководство");
                    foreach(var target in row["links"] as JArray??new JArray()) if(Articles.TryGetValue(R.Text(target),out var linked)){Connect(a,R.Text(target),"Связанный объект");Connect(linked,a.Id,"Руководство");}
                }
            } catch(Exception e){Issues.Add("Руководства: "+e.Message);}
        }
        private void AssignStages()
        {
            foreach(var a in Articles.Values) if(a.Stage==0)a.Stage=R.Stage(a.Biome);
            var anchors=new Dictionary<string,int>{{"Eikthyr",1},{"TrophyEikthyr",1},{"gd_king",2},{"TrophyTheElder",2},{"Bonemass",3},{"Dragon",4},{"GoblinKing",5},{"SeekerQueen",6},{"Fader",7},{"RoundLog",2},{"HardAntler",1},{"Chitin",2},{"Gold",8},{"Frostwood",8},{"Blackwood",7},{"YggdrasilWood",6},{"Mandible",6},{"AncientMetal",8},{"Wood",1},{"Stone",1},{"Flint",1},{"LeatherScraps",1},{"DeerHide",1},{"Copper",2},{"Tin",2},{"Bronze",2},{"FineWood",2},{"CoreWood",2},{"SurtlingCore",2},{"Iron",3},{"ElderBark",3},{"Root",3},{"Silver",4},{"WolfPelt",4},{"Obsidian",4},{"BlackMetal",5},{"LinenThread",5},{"YagluthDrop",5},{"Carapace",6},{"Eitr",6},{"BlackCore",6},{"FlametalNew",7},{"Flametal",7},{"Ashwood",7}};
            for(int i=0;i<8;i++){anchors["Upgrader"+i+"Armor"]=i+1;anchors["Upgrader"+i+"Weapon"]=i+1;}
            foreach(var kv in anchors) if(Articles.TryGetValue(kv.Key,out var a))a.Stage=kv.Value;
            // The earliest confirmed source is used for materials; recipes use the latest required ingredient.
            for(int round=0;round<12;round++) foreach(var a in Articles.Values) {
                if(anchors.ContainsKey(a.Id))continue;
                var sourceStages=a.Links.Where(l=>l.Label=="Источник добычи"||l.Label.StartsWith("Источник:")||l.Label=="Производится в").Select(l=>Articles.TryGetValue(l.Id,out var v)?v.Stage:0).Where(v=>v>0).ToArray();
                int earliest=sourceStages.Length>0?sourceStages.Min():0;
                var recipeStages=a.Recipes.Where(r=>r.m_enabled&&!r.m_noCraftOnlyUpgrade).Select(r=>(r.m_resources??new Piece.Requirement[0]).Where(m=>m.m_resItem).Select(m=>Articles.TryGetValue(m.m_resItem.gameObject.name,out var v)?v.Stage:0).DefaultIfEmpty(0).Max()).Where(v=>v>0).ToArray();
                int craft=recipeStages.Length>0?recipeStages.Min():0;
                if(a.Piece&&a.Piece.m_resources!=null) craft=a.Piece.m_resources.Where(m=>m.m_resItem).Select(m=>Articles.TryGetValue(m.m_resItem.gameObject.name,out var v)?v.Stage:0).DefaultIfEmpty(0).Max();
                int direct=R.Stage(a.Biome); var candidates=new[]{direct,earliest,craft}.Where(v=>v>0).ToArray(); if(candidates.Length>0)a.Stage=candidates.Min();
                if(a.Recipes.SelectMany(r=>r.m_resources??new Piece.Requirement[0]).Any(m=>m.m_resItem&&m.m_resItem.gameObject.name.StartsWith("Upgrader"))) {int tier=a.Recipes.SelectMany(r=>r.m_resources??new Piece.Requirement[0]).Where(m=>m.m_resItem&&m.m_resItem.gameObject.name.StartsWith("Upgrader")).Select(m=>anchors.TryGetValue(m.m_resItem.gameObject.name,out int n)?n:0).Where(n=>n>0).DefaultIfEmpty(0).Min();if(tier>0)a.Stage=tier;}
            }
        }
        public bool Known(Article a)
        { var p=Player.m_localPlayer;if(!p)return false;if(a.IsGuide)return true;if(a.Item) return p.IsKnownMaterial(a.Token)||p.IsRecipeKnown(a.Token);if(a.Piece)return p.IsRecipeKnown(a.Token);return a.Stage==1; }
        public bool Available(Article a)
        { var p=Player.m_localPlayer;if(!p||a.Recipes.Count==0)return false;var known=R.Get(p,"m_knownStations") as IDictionary;return a.Recipes.Any(r=>r.m_enabled&&!r.m_noCraftOnlyUpgrade&&(!r.m_craftingStation||(known!=null&&known.Contains(r.m_craftingStation.m_name)&&Convert.ToInt32(known[r.m_craftingStation.m_name])>=r.m_minStationLevel))&&(r.m_resources??new Piece.Requirement[0]).All(x=>!x.m_resItem||p.IsKnownMaterial(x.m_resItem.m_itemData.m_shared.m_name))); }
        public void Audit(string path, string gameVersion, string[] plugins)
        { var data=new{game=gameVersion,plugins=plugins,registered=new{RegisteredItems,RegisteredRecipes,RegisteredPieces,RegisteredEffects,RegisteredLocations,RegisteredPrefabs,objectDbItemIds=ObjectDbItems,recipeIds=RecipeIds,prefabIds=Prefabs.Keys.OrderBy(x=>x).ToArray()},counts=Articles.Values.GroupBy(x=>x.Category).ToDictionary(x=>x.Key,x=>x.Count()),sources=Articles.Values.GroupBy(x=>x.Source).ToDictionary(x=>x.Key,x=>x.Count()),issues=Issues.Distinct().OrderBy(x=>x),articles=Articles.Values.OrderBy(x=>x.Id).ToArray()};File.WriteAllText(path,JsonConvert.SerializeObject(data,Formatting.Indented),new UTF8Encoding(false)); }
    }
}
