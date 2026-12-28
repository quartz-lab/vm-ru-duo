using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace VM.Encyclopedia
{
    public sealed partial class EncyclopediaPlugin
    {
        private EncyclopediaTheme theme;
        private bool sortOpen;
        private Rect sortAnchor;
        private Catalog groupCatalog;
        private readonly Dictionary<string, string[]> subcategories = new Dictionary<string, string[]>();
        private Article groupedArticle;
        private IGrouping<string, Link>[] linkGroups;
        private Link[] guideLinks;
        private string[] primaryFacts = new string[0], additionalFacts = new string[0];
        private bool showFullStats;
        private readonly Dictionary<string, int> inventoryCounts = new Dictionary<string, int>();
        private float countsNext, recommendationsNext;
        private Article[] recommendations = new Article[0];
        private static readonly string[] SortOptions = { "Название", "Этап", "Характеристики", "Комфорт" };

        private void OnGUI()
        {
            if (!open || !Player.m_localPlayer) return;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color, oldContent = GUI.contentColor, oldBackground = GUI.backgroundColor;
            GUISkin oldSkin = GUI.skin;
            bool oldEnabled = GUI.enabled;
            try
            {
                GUI.color = GUI.contentColor = GUI.backgroundColor = Color.white;
                if (theme == null) { theme = new EncyclopediaTheme(directory); Logger.LogInfo("Интерфейс: штатных UI-ресурсов Valheim — " + theme.NativeAssets); }
                GUI.skin = theme.Skin;
                // At 3440 x 1440 this is approximately the reference's 1940 x 810 coordinate space.
                float preferred = Mathf.Min(Screen.width / 1130f, Screen.height / 810f) * Mathf.Clamp(scaleEntry.Value, .8f, 1.3f);
                float scale = Mathf.Max(.48f, Mathf.Min(preferred, Screen.width / 1000f, Screen.height / 560f));
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
                float w = Screen.width / scale, h = Screen.height / scale;
                float margin = 10, gap = 6;
                Rect root = new Rect(margin, margin, w - margin * 2, h - margin * 2);
                float headerHeight = root.width >= 1500 ? 59 : 103;
                Rect header = new Rect(root.x, root.y, root.width, headerHeight);
                DrawHeader(header);
                Rect body = new Rect(root.x, header.yMax + gap, root.width, root.height - headerHeight - gap);

                if (catalog == null)
                {
                    theme.Paint(body, theme.Window);
                    GUI.Label(new Rect(body.x + 24, body.y + 24, body.width - 48, 120), string.IsNullOrEmpty(error) ? "Ожидание полной загрузки мира и модов…" : error, theme.ArticleTitle);
                }
                else
                {
                    if (groupCatalog != catalog) CacheSubcategories();
                    float categoriesWidth = Mathf.Clamp(body.width * .145f, 190, 286);
                    float listWidth = compare ? body.width - categoriesWidth - gap : Mathf.Clamp(body.width * .218f, 248, 430);
                    bool renderPass = Event.current.type == EventType.Repaint || Event.current.type == EventType.Layout;
                    GUI.enabled = oldEnabled && (!sortOpen || renderPass);
                    DrawCategories(new Rect(body.x, body.y, categoriesWidth, body.height));
                    DrawList(new Rect(body.x + categoriesWidth + gap, body.y, listWidth, body.height));
                    if (!compare) DrawDetail(new Rect(body.x + categoriesWidth + listWidth + gap * 2, body.y, body.width - categoriesWidth - listWidth - gap * 2, body.height));
                    GUI.enabled = oldEnabled;
                    if (sortOpen) DrawSortMenu();
                }
                if (Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseUp || Event.current.type == EventType.ScrollWheel) Event.current.Use();
            }
            catch (Exception ex)
            {
                if (error != ex.Message) { error = ex.Message; Logger.LogError(ex); }
            }
            finally
            {
                GUI.skin = oldSkin;
                GUI.matrix = oldMatrix;
                GUI.color = oldColor;
                GUI.contentColor = oldContent;
                GUI.backgroundColor = oldBackground;
                GUI.enabled = oldEnabled;
            }
        }

        private bool IconButton(Rect rect, string icon, string label, bool active)
        {
            bool click = GUI.Button(rect, GUIContent.none, active ? theme.ActiveButton : theme.Button);
            float s = Mathf.Min(25, rect.height - 8);
            theme.Symbol(icon, new Rect(rect.x + 7, rect.center.y - s / 2, s, s));
            GUI.Label(new Rect(rect.x + s + 11, rect.y, rect.width - s - 15, rect.height), label, theme.Category);
            return click;
        }

        private void DrawHeader(Rect area)
        {
            theme.Paint(area, theme.Header);
            bool wide = area.height < 80;
            theme.Symbol("raven", new Rect(area.x + 15, area.y + 7, 42, 42));
            GUI.Label(new Rect(area.x + 63, area.y + 12, 288, 33), "ЭНЦИКЛОПЕДИЯ", theme.Title);
            float top = area.y + 10;
            float right = area.xMax - 13;
            if (GUI.Button(new Rect(right - 38, top, 38, 38), "×", theme.Button)) Close();
            if (GUI.Button(new Rect(right - 82, top, 38, 38), "↻", theme.Button)) { dirty = true; dirtyAt = 0; }
            string count = loading ? "Обновление…" : catalog == null ? "Загрузка…" : catalog.Articles.Count + " статей";
            GUI.Label(new Rect(right - 198, top + 9, 112, 28), count, theme.Small);
            if (catalog == null) return;

            float x = wide ? area.x + 347 : area.x + 15;
            float y = wide ? top : area.y + 55;
            float end = wide ? right - 207 : right;
            float height = 37, spacing = 5;
            if (GUI.Button(new Rect(x, y, 34, height), "‹", theme.Button) && historyIndex > 0) { historyIndex--; Select(history[historyIndex], false); }
            if (GUI.Button(new Rect(x + 38, y, 34, height), "›", theme.Button) && historyIndex < history.Count - 1) { historyIndex++; Select(history[historyIndex], false); }
            x += 78;
            float sortWidth = 180, spoilerWidth = 145, availableWidth = 108, compareWidth = 137;
            float controlsWidth = sortWidth + spoilerWidth + availableWidth + compareWidth + spacing * 4;
            Rect search = new Rect(x, y, Mathf.Max(135, end - x - controlsWidth), height);
            theme.Paint(search, theme.Card);
            theme.Symbol("search", new Rect(search.x + 8, search.y + 8, 21, 21));
            GUI.SetNextControlName("encyclopedia-search");
            string previous = query;
            query = GUI.TextField(new Rect(search.x + 33, search.y + 1, search.width - 34, height - 2), query, theme.Input);
            if (query != previous)
            {
                filterDirty = true; listScroll = Vector2.zero; subOpen = false;
                if (!string.IsNullOrWhiteSpace(query)) { category = "Все"; subcategory = "Все"; }
            }
            if (query.Length == 0 && GUI.GetNameOfFocusedControl() != "encyclopedia-search") GUI.Label(new Rect(search.x + 44, search.y + 10, search.width - 52, 23), "Поиск по названию, типу, ID или биому…", theme.Small);

            x = search.xMax + spacing;
            sortAnchor = new Rect(x, y, sortWidth, height);
            if (IconButton(sortAnchor, "sort", sort + "  ▾", sortOpen)) { sortOpen = !sortOpen; subOpen = false; }
            x += sortWidth + spacing;
            if (GUI.Button(new Rect(x, y, spoilerWidth, height), spoilers.Value ? "Спойлеры: скрыты" : "Спойлеры: все", spoilers.Value ? theme.ActiveButton : theme.Button)) { spoilers.Value = !spoilers.Value; filterDirty = true; listScroll = Vector2.zero; }
            x += spoilerWidth + spacing;
            if (GUI.Button(new Rect(x, y, availableWidth, height), "Доступно", nextOnly ? theme.ActiveButton : theme.Button)) { nextOnly = !nextOnly; filterDirty = true; listScroll = Vector2.zero; }
            x += availableWidth + spacing;
            if (IconButton(new Rect(x, y, compareWidth, height), "compare", compare ? "Статьи" : "Сравнение", compare)) compare = !compare;
        }

        private void DrawSortMenu()
        {
            Rect menu = new Rect(sortAnchor.x, sortAnchor.yMax + 3, Mathf.Max(sortAnchor.width, 170), SortOptions.Length * 34 + 10);
            theme.Paint(menu, theme.Card);
            for (int i = 0; i < SortOptions.Length; i++)
            {
                string option = SortOptions[i];
                if (GUI.Button(new Rect(menu.x + 5, menu.y + 5 + i * 34, menu.width - 10, 32), option, sort == option ? theme.LeftActive : theme.LeftButton))
                {
                    sort = option; filterDirty = true; listScroll = Vector2.zero; sortOpen = false;
                }
            }
            if (Event.current.type == EventType.MouseDown && !menu.Contains(Event.current.mousePosition) && !sortAnchor.Contains(Event.current.mousePosition)) sortOpen = false;
        }

        private void CacheSubcategories()
        {
            groupCatalog = catalog;
            subcategories.Clear();
            foreach (var group in catalog.Articles.Values.GroupBy(a => a.Category)) subcategories[group.Key] = group.Select(a => a.Subtype).Where(s => !string.IsNullOrEmpty(s)).Distinct().OrderBy(s => s).ToArray();
            groupedArticle = null;
            cachedTooltipKey = "";
            recommendationsNext = 0;
        }

        private void DrawCategories(Rect area)
        {
            theme.Paint(area, theme.Window);
            GUI.Label(new Rect(area.x + 16, area.y + 14, area.width - 30, 25), "РАЗДЕЛЫ", theme.Section);
            theme.Rule(new Rect(area.x + 14, area.y + 39, area.width - 28, 1));
            float height = Mathf.Clamp((area.height - 54) / categories.Length, 31, 40);
            Rect viewport = new Rect(area.x + 9, area.y + 44, area.width - 18, area.height - 53);
            float rowWidth = viewport.width - (categories.Length * height > viewport.height ? 18 : 1);
            categoryScroll = GUI.BeginScrollView(viewport, categoryScroll, new Rect(0, 0, rowWidth, categories.Length * height));
            for (int i = 0; i < categories.Length; i++)
            {
                string c = categories[i];
                Rect item = new Rect(0, i * height, rowWidth, height - 1);
                bool active = c == category;
                if (active) theme.Paint(item, theme.SelectedRow);
                else theme.Rule(new Rect(item.x + 8, item.yMax, item.width - 16, 1));
                theme.Symbol(EncyclopediaTheme.CategoryIcon(c), new Rect(item.x + 8, item.y + (item.height - 25) / 2, 25, 25));
                GUIStyle labelStyle = active ? theme.CategoryActive : theme.Category;
                Rect labelRect = new Rect(item.x + 40, item.y, item.width - 44, item.height);
                GUI.Label(labelRect, CategoryLabel(c, labelRect.width), labelStyle);
                if (GUI.Button(item, GUIContent.none, GUIStyle.none)) { category = c; subcategory = "Все"; subOpen = false; filterDirty = true; listScroll = Vector2.zero; }
            }
            GUI.EndScrollView();
        }

        private string CategoryLabel(string categoryName, float width)
        {
            if (width >= 202) return categoryName;
            switch (categoryName)
            {
                case "Источники ресурсов": return "Добыча ресурсов";
                case "Локации и торговцы": return "Локации";
                case "Эффекты и способности": return "Эффекты, навыки";
                case "Руководства и механики": return "Руководства";
                case "Служебные объекты": return "Служебные";
                default: return categoryName;
            }
        }

        private void DrawList(Rect area)
        {
            theme.Paint(area, theme.Window);
            RefreshFilter();
            theme.Symbol(EncyclopediaTheme.CategoryIcon(category), new Rect(area.x + 14, area.y + 11, 27, 27));
            GUI.Label(new Rect(area.x + 47, area.y + 13, area.width - 115, 28), category, theme.Section);
            GUI.Label(new Rect(area.xMax - 62, area.y + 15, 54, 25), filtered.Count.ToString(), theme.Small);
            float offset = 44;
            if (subcategories.TryGetValue(category, out var groups) && groups.Length > 1)
            {
                Rect drop = new Rect(area.x + 10, area.y + offset, area.width - 20, 34);
                if (GUI.Button(drop, "Подкатегория: " + subcategory + "  ▾", subOpen || subcategory != "Все" ? theme.LeftActive : theme.LeftButton)) { subOpen = !subOpen; sortOpen = false; subScroll = Vector2.zero; }
                offset += 40;
                if (subOpen)
                {
                    float popHeight = Mathf.Min(area.height - offset - 10, (groups.Length + 1) * 34 + 4);
                    Rect pop = new Rect(area.x + 10, area.y + offset, area.width - 20, popHeight);
                    theme.Paint(pop, theme.Card);
                    subScroll = GUI.BeginScrollView(new Rect(pop.x + 5, pop.y + 4, pop.width - 10, pop.height - 8), subScroll, new Rect(0, 0, pop.width - 28, (groups.Length + 1) * 34));
                    for (int g = 0; g <= groups.Length; g++)
                    {
                        string option = g == 0 ? "Все" : groups[g - 1];
                        if (GUI.Button(new Rect(0, g * 34, pop.width - 29, 32), option, subcategory == option ? theme.LeftActive : theme.LeftButton)) { subcategory = option; subOpen = false; filterDirty = true; listScroll = Vector2.zero; }
                    }
                    GUI.EndScrollView();
                    return;
                }
            }

            float rowHeight = compare ? 57 : 73;
            if (compare)
            {
                DrawComparisonHeader(new Rect(area.x + 11, area.y + offset, area.width - 40, 30));
                offset += 32;
            }
            float height = area.height - offset - 10;
            float width = area.width - 20 - (filtered.Count * rowHeight > height ? 17 : 1);
            listScroll = GUI.BeginScrollView(new Rect(area.x + 10, area.y + offset, area.width - 20, height), listScroll, new Rect(0, 0, width, Mathf.Max(height, filtered.Count * rowHeight)));
            int first = Mathf.Max(0, Mathf.FloorToInt(listScroll.y / rowHeight));
            int last = Mathf.Min(filtered.Count, Mathf.CeilToInt((listScroll.y + height) / rowHeight) + 1);
            for (int i = first; i < last; i++)
            {
                Article a = filtered[i];
                Rect rr = new Rect(0, i * rowHeight, width, rowHeight - 2);
                theme.Paint(rr, a.Id == selected ? theme.SelectedRow : theme.Row);
                if (a.Id != selected) theme.Rule(new Rect(rr.x + 6, rr.yMax - 1, rr.width - 12, 1));
                float size = compare ? 46 : 54;
                theme.Icon(a, new Rect(rr.x + 5, rr.y + (rr.height - size) / 2, size, size));
                if (compare) DrawComparisonRow(rr, a);
                else
                {
                    string name = (favorites.Contains(a.Id) ? "★ " : "") + a.Name;
                    Rect nameRect = new Rect(rr.x + 66, rr.y + 5, rr.width - 73, 44);
                    GUI.Label(nameRect, name, a.Id == selected ? theme.Stat : theme.Body);
                    GUI.Label(new Rect(rr.x + 66, rr.y + 47, rr.width - 73, 23), a.Subtype + "  ·  " + (a.Stage > 0 ? R.StageName(a.Stage) : SourceName(a.Source)), theme.Small);
                }
                if (GUI.Button(rr, GUIContent.none, GUIStyle.none)) { Select(a.Id); if (compare) compare = false; }
            }
            GUI.EndScrollView();
            if (filtered.Count == 0) GUI.Label(new Rect(area.x + 15, area.y + offset + 13, area.width - 30, 45), "Нет подходящих статей", theme.Small);
        }

        private void DrawComparisonHeader(Rect rect)
        {
            float[] positions = { .04f, .42f, .58f, .67f, .76f, .90f, 1f };
            string[] labels = { "Название", "Этап", "Урон", "Броня", "Еда (З / В / Э)", "Комфорт" };
            for (int i = 0; i < labels.Length; i++) GUI.Label(new Rect(rect.x + rect.width * positions[i], rect.y + 5, rect.width * (positions[i+1] - positions[i]), 25), labels[i], theme.Small);
            theme.Rule(new Rect(rect.x, rect.yMax - 2, rect.width, 1));
        }

        private void DrawComparisonRow(Rect rect, Article a)
        {
            float w = rect.width;
            GUI.Label(new Rect(rect.x + 56, rect.y + 4, w * .42f - 61, 29), (favorites.Contains(a.Id) ? "★ " : "") + a.Name, theme.Body);
            GUI.Label(new Rect(rect.x + 56, rect.y + 33, w * .42f - 61, 20), a.Subtype + " · " + SourceName(a.Source), theme.Small);
            GUI.Label(new Rect(rect.x + w * .42f, rect.y + 11, w * .16f - 4, 39), R.StageName(a.Stage), theme.Body);
            GUI.Label(new Rect(rect.x + w * .58f, rect.y + 11, w * .09f, 39), R.F(a.Damage), theme.Stat);
            GUI.Label(new Rect(rect.x + w * .67f, rect.y + 11, w * .09f, 39), R.F(a.Armor), theme.Stat);
            GUI.Label(new Rect(rect.x + w * .76f, rect.y + 11, w * .14f, 39), R.F(a.FoodHealth) + " / " + R.F(a.FoodStamina) + " / " + R.F(a.FoodEitr), theme.Body);
            GUI.Label(new Rect(rect.x + w * .90f, rect.y + 4, w * .10f - 4, 22), a.Comfort.ToString(), theme.Stat);
            GUI.Label(new Rect(rect.x + w * .90f, rect.y + 25, w * .10f - 4, 29), Catalog.ComfortGroup(a.ComfortGroup ?? ""), theme.Small);
        }

        private void DrawDetail(Rect area)
        {
            theme.Paint(area, theme.Window);
            GUILayout.BeginArea(new Rect(area.x + 9, area.y + 9, area.width - 18, area.height - 18));
            float contentWidth = area.width - 37;
            detailScroll = GUILayout.BeginScrollView(detailScroll, false, false);
            GUILayout.BeginVertical(GUILayout.Width(contentWidth));
            if (!catalog.Articles.TryGetValue(selected, out var a)) DrawWelcome();
            else
            {
                if (groupedArticle != a)
                {
                    groupedArticle = a;
                    linkGroups = a.Links.Where(l => l.Label != "Материал" && l.Label != "Руководство").GroupBy(l => l.Label).OrderBy(g => g.Key).ToArray();
                    guideLinks = a.Links.Where(l => l.Label == "Руководство").GroupBy(l => l.Id).Select(g => g.First()).Take(8).ToArray();
                    showFullStats = false;
                }
                if (Time.realtimeSinceStartup >= countsNext) { countsNext = Time.realtimeSinceStartup + .25f; inventoryCounts.Clear(); }
                DrawArticleHeader(a, contentWidth);
                if (a.IsGuide && !string.IsNullOrWhiteSpace(a.Description))
                {
                    BeginCard("Руководство", "guide");
                    GUILayout.Label(a.Description, theme.Body);
                    EndCard();
                }
                bool stats = a.Item || a.Facts.Count > 0;
                bool crafting = a.Recipes.Count > 0 || a.Comfort > 0 || (a.Piece && a.Piece.m_resources != null && a.Piece.m_resources.Length > 0);
                bool columns = stats && crafting && contentWidth >= 730;
                bool relatedColumns = stats && !crafting && contentWidth >= 730 && a.Facts.Count >= 6 && (guideLinks.Length > 0 || linkGroups.Length > 0);
                if (columns)
                {
                    float leftWidth = (contentWidth - 10) * .46f;
                    GUILayout.BeginHorizontal();
                    GUILayout.BeginVertical(GUILayout.Width(leftWidth));
                    DrawStatistics(a);
                    GUILayout.EndVertical();
                    GUILayout.Space(10);
                    GUILayout.BeginVertical(GUILayout.Width(contentWidth - 10 - leftWidth));
                    DrawCrafting(a);
                    GUILayout.EndVertical();
                    GUILayout.EndHorizontal();
                }
                else if (relatedColumns)
                {
                    float leftWidth = (contentWidth - 10) * .46f;
                    GUILayout.BeginHorizontal();
                    GUILayout.BeginVertical(GUILayout.Width(leftWidth));
                    DrawStatistics(a);
                    GUILayout.EndVertical();
                    GUILayout.Space(10);
                    GUILayout.BeginVertical(GUILayout.Width(contentWidth - 10 - leftWidth));
                    DrawGuides(a);
                    DrawConnections(a);
                    GUILayout.EndVertical();
                    GUILayout.EndHorizontal();
                }
                else
                {
                    if (stats) DrawStatistics(a);
                    if (crafting) DrawCrafting(a);
                }
                if (!relatedColumns) { DrawGuides(a); DrawConnections(a); }
                if (a.Recipes.Count == 0 && a.Links.Count == 0 && !a.IsGuide) GUILayout.Label("Способ получения и применение не подтверждены текущими данными.", theme.Small);
            }
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawWelcome()
        {
            GUILayout.Space(13);
            GUILayout.Label("Путь воина", theme.ArticleTitle);
            GUILayout.Label("Выберите статью, чтобы узнать рецепты, источники добычи и связанные механики. В разделе «Доступно» показаны рецепты, материалы и уровни станков которых уже известны вашему персонажу.", theme.Body);
            GUILayout.Space(12);
            if (Time.realtimeSinceStartup >= recommendationsNext)
            {
                recommendationsNext = Time.realtimeSinceStartup + 1;
                recommendations = Recommendations().ToArray();
            }
            BeginCard("Ближайшие доступные рецепты", "guide");
            foreach (var candidate in recommendations) LinkRow(candidate.Id, R.StageName(candidate.Stage));
            EndCard();
        }

        private void DrawArticleHeader(Article a, float width)
        {
            GUILayout.BeginHorizontal();
            float iconSize = width >= 730 ? 108 : 76;
            Rect icon = GUILayoutUtility.GetRect(iconSize, iconSize, GUILayout.Width(iconSize), GUILayout.Height(iconSize));
            theme.Icon(a, icon);
            GUILayout.Space(13);
            GUILayout.BeginVertical();
            GUILayout.Label(a.Name, theme.ArticleTitle);
            GUILayout.Label(a.Category + "  ◆  " + SourceName(a.Source) + (a.Stage > 0 ? "  ◆  " + R.StageName(a.Stage) : ""), theme.Section);
            GUILayout.Label(a.Id, theme.Tiny);
            if (!a.IsGuide && !string.IsNullOrWhiteSpace(a.Description)) GUILayout.Label(a.Description, theme.Body);
            GUILayout.EndVertical();
            if (GUILayout.Button(favorites.Contains(a.Id) ? "★" : "☆", favorites.Contains(a.Id) ? theme.ActiveButton : theme.Button, GUILayout.Width(40), GUILayout.Height(35)))
            {
                if (!favorites.Add(a.Id)) favorites.Remove(a.Id);
                favoritesEntry.Value = string.Join("|", favorites); filterDirty = true;
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(9);
        }

        private void BeginCard(string label, string icon)
        {
            GUILayout.BeginVertical(theme.Card);
            GUILayout.BeginHorizontal();
            Rect symbol = GUILayoutUtility.GetRect(27, 27, GUILayout.Width(27), GUILayout.Height(27));
            theme.Symbol(icon, symbol);
            GUILayout.Space(8);
            GUILayout.Label(label.ToUpperInvariant(), theme.Section, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            Divider();
        }

        private void EndCard() { GUILayout.EndVertical(); GUILayout.Space(9); }

        private void Divider()
        {
            Rect rule = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            theme.Rule(rule);
            GUILayout.Space(3);
        }

        private void FactLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            int delimiter = line.IndexOf(" · ", StringComparison.Ordinal);
            int delimiterLength = 3;
            if (delimiter < 0) { delimiter = line.IndexOf(": ", StringComparison.Ordinal); delimiterLength = 2; }
            if (delimiter > 0 && line.Length - delimiter - delimiterLength < 46)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(line.Substring(0, delimiter), theme.Body, GUILayout.ExpandWidth(true));
                GUILayout.Label(line.Substring(delimiter + delimiterLength), theme.Value, GUILayout.MaxWidth(190));
                GUILayout.EndHorizontal();
            }
            else GUILayout.Label(line, theme.Body);
            Divider();
        }

        private void DrawStatistics(Article a)
        {
            // Quality is controlled before the recipe is rendered, so both panes display the same level.
            if (a.Item)
            {
                int max = Math.Max(1, a.Item.m_itemData.m_shared.m_maxQuality);
                quality = Mathf.Clamp(quality, 1, max);
                BeginCard("Качество  ·  " + quality + " / " + max, "quality");
                DrawQualitySlider(max);
                EndCard();
            }
            BeginCard("Характеристики", "resource");
            if (a.Item)
            {
                RefreshItemFacts(a);
                foreach (string fact in primaryFacts) FactLine(fact);
                if (additionalFacts.Length > 0)
                {
                    if (GUILayout.Button(showFullStats ? "Свернуть характеристики" : "Все характеристики  ·  +" + additionalFacts.Length, theme.Button, GUILayout.Height(30))) showFullStats = !showFullStats;
                    if (showFullStats)
                    {
                        GUILayout.Space(4);
                        foreach (string fact in additionalFacts) FactLine(fact);
                    }
                }
            }
            else foreach (var fact in a.Facts) FactLine(fact);
            EndCard();
        }

        // Make a compact summary from the same tooltip and facts already shown by the
        // original article. Every remaining line is available in the expanded card.
        private void RefreshItemFacts(Article a)
        {
            string key = a.Id + ":" + quality;
            if (cachedTooltipKey == key) return;
            var data = a.Item.m_itemData;
            var rows = new List<string>();
            var damage = data.GetDamage(quality, 0);
            if (damage.GetTotalDamage() > 0)
            {
                rows.Add("Урон · " + R.F(damage.GetTotalDamage()));
                rows.Add("Броня · " + R.F(data.GetArmor(quality, 0)));
            }
            try
            {
                cachedTooltip = R.L(ItemDrop.ItemData.GetTooltip(data, quality, false, 0, 0, false));
                rows.AddRange(cachedTooltip.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(line => !string.IsNullOrWhiteSpace(line)));
            }
            catch (Exception ex) { rows.Add("Игровая подсказка недоступна: " + ex.Message); }
            rows.AddRange(a.Facts);
            var used = new HashSet<int>();
            var summary = new List<string>();
            string[] priorities = { "Колющий", "Рубящий", "Дробящий", "Огонь", "Мороз", "Молния", "Яд", "Дух", "Отбрасывание", "Броня", "Здоровье", "Выносливость", "Эйтр", "Вес", "Прочность", "Урон", "Размер стопки", "Макс. качество" };
            foreach (string prefix in priorities)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (used.Contains(i) || !rows[i].TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    used.Add(i); summary.Add(rows[i]); break;
                }
                if (summary.Count == 6) break;
            }
            for (int i = 0; i < rows.Count && summary.Count < 6; i++)
            {
                if (used.Contains(i) || rows[i] == a.Description || rows[i].Length > 80) continue;
                used.Add(i); summary.Add(rows[i]);
            }
            primaryFacts = summary.ToArray();
            additionalFacts = rows.Where((row, i) => !used.Contains(i)).ToArray();
            cachedTooltipKey = key;
        }

        private void DrawQualitySlider(int max)
        {
            Rect row = GUILayoutUtility.GetRect(150, max > 1 ? 50 : 30, GUILayout.ExpandWidth(true));
            float width = Mathf.Max(150, row.width);
            if (GUI.Button(new Rect(row.x, row.y, 34, 29), "−", theme.Button)) quality = Mathf.Max(1, quality - 1);
            if (GUI.Button(new Rect(row.x + width - 34, row.y, 34, 29), "+", theme.Button)) quality = Mathf.Min(max, quality + 1);
            Rect track = new Rect(row.x + 43, row.y + 3, width - 86, 24);
            if (max > 1)
            {
                quality = Mathf.Clamp(Mathf.RoundToInt(GUI.HorizontalSlider(track, quality, 1, max)), 1, max);
                int step = Mathf.Max(1, Mathf.CeilToInt(max / 8f));
                for (int level = 1; level <= max; level += step)
                {
                    float x = Mathf.Lerp(track.x + 9, track.xMax - 9, (level - 1f) / (max - 1));
                    GUI.Label(new Rect(x - 15, row.y + 28, 30, 20), level.ToString(), theme.Tick);
                }
            }
            else GUI.Label(new Rect(track.x, row.y, track.width, 29), "1", theme.Tick);
        }

        private void DrawCrafting(Article a)
        {
            if (a.Recipes.Count > 0)
            {
                BeginCard("Изготовление и улучшение", "tool");
                foreach (var recipe in a.Recipes) DrawRecipe(recipe, quality);
                if (GUILayout.Button(chain ? "Скрыть цепочку получения" : "Цепочка получения ресурсов", theme.ActiveButton, GUILayout.Height(33))) chain = !chain;
                EndCard();
                if (chain)
                {
                    BeginCard("Цепочка получения ресурсов", "source");
                    foreach (var recipe in a.Recipes.Where(r => r.m_enabled && !r.m_noCraftOnlyUpgrade)) DrawChain(a, recipe, new HashSet<string>(), 0);
                    EndCard();
                }
            }
            if (a.Comfort > 0)
            {
                BeginCard("Совместимость комфорта", "furniture");
                var planned = catalog.Articles.Values.Where(x => favorites.Contains(x.Id) && x.Comfort > 0).Concat(new[] { a }).GroupBy(x => x.ComfortGroup == "None" ? x.Token : x.ComfortGroup).Select(g => g.OrderByDescending(x => x.Comfort).First()).ToList();
                GUILayout.Label("В укрытии: расчётное значение с выбранными в избранное предметами " + (2 + planned.Sum(x => x.Comfort)) + " (активные объекты в радиусе отдыха)", theme.Body);
                foreach (var same in catalog.Articles.Values.Where(x => x.Id != a.Id && x.Comfort > 0 && x.ComfortGroup == a.ComfortGroup && a.ComfortGroup != "None").OrderByDescending(x => x.Comfort).Take(8)) LinkRow(same.Id, "Комфорт " + same.Comfort + " · та же группа");
                EndCard();
            }
            if (a.Piece && a.Piece.m_resources != null && a.Piece.m_resources.Length > 0)
            {
                BeginCard("Строительство", "build");
                foreach (var m in a.Piece.m_resources) if (m.m_resItem) LinkRow(m.m_resItem.gameObject.name, m.GetAmount(1) + " шт.");
                EndCard();
            }
        }

        private void DrawRecipe(Recipe recipe, int q)
        {
            string station = recipe.m_craftingStation ? R.L(recipe.m_craftingStation.m_name) : "Без станка";
            GUILayout.BeginVertical(theme.Row);
            GUILayout.Label((recipe.m_enabled ? "" : "ОТКЛЮЧЁН  ·  ") + (recipe.m_noCraftOnlyUpgrade ? "Только улучшение  ·  " : "") + station + "  ·  уровень " + recipe.GetRequiredStationLevel(q) + "  ·  выход " + recipe.m_amount, theme.Stat);
            GUILayout.Label(recipe.name, theme.Tiny);
            if (recipe.m_requireOnlyOneIngredient) GUILayout.Label("Достаточно одного подходящего ингредиента", theme.Small);
            GUILayout.EndVertical();
            foreach (var material in recipe.m_resources ?? new Piece.Requirement[0])
            {
                if (!material.m_resItem) continue;
                int amount = material.GetAmount(q);
                if (amount <= 0) continue;
                string token = material.m_resItem.m_itemData.m_shared.m_name;
                if (!inventoryCounts.TryGetValue(token, out var owned))
                {
                    owned = Player.m_localPlayer ? Player.m_localPlayer.GetInventory().CountItems(token) : 0;
                    inventoryCounts[token] = owned;
                }
                LinkRow(material.m_resItem.gameObject.name, owned + " / " + amount + " в инвентаре");
            }
            GUILayout.Space(6);
        }

        private void DrawGuides(Article a)
        {
            if (guideLinks.Length > 0)
            {
                BeginCard("Руководства", "guide");
                foreach (var link in guideLinks)
                {
                    if (!catalog.Articles.TryGetValue(link.Id, out var guide)) continue;
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(guide.Name, theme.LeftButton, GUILayout.MinHeight(32), GUILayout.ExpandWidth(true))) Select(guide.Id);
                    if (GUILayout.Button(inlineGuide == guide.Id ? "−" : "+", theme.Button, GUILayout.Width(34), GUILayout.Height(32))) inlineGuide = inlineGuide == guide.Id ? "" : guide.Id;
                    GUILayout.EndHorizontal();
                    if (inlineGuide == guide.Id) GUILayout.Label(guide.Description, theme.Body);
                }
                EndCard();
            }
            if (a.IsGuide && a.Source != "Valheim" && Chainloader.PluginInfos.TryGetValue(a.Source, out var guidePlugin))
            {
                BeginCard("Настройки мода", "mechanic");
                GUILayout.Label("Версия " + guidePlugin.Metadata.Version + " · значения руководства по исследованному снимку конфигурации.", theme.Small);
                DrawLiveConfig(guidePlugin.Instance.Config);
                EndCard();
            }
        }

        private void DrawLiveConfig(ConfigFile config)
        {
            var mapped = config.Where(e => ConfigLabels.ContainsKey(e.Key.Key)).ToList();
            if (mapped.Count == 0) return;
            if (GUILayout.Button(inlineGuide == "live-config" ? "Скрыть фактические настройки" : "Фактические настройки мода", theme.Button, GUILayout.Height(32))) inlineGuide = inlineGuide == "live-config" ? "" : "live-config";
            if (inlineGuide != "live-config") return;
            foreach (var e in mapped)
            {
                string v = Convert.ToString(e.Value.BoxedValue, System.Globalization.CultureInfo.InvariantCulture);
                v = v == "True" || v == "On" ? "Вкл." : v == "False" || v == "Off" ? "Выкл." : v;
                FactLine(ConfigLabels[e.Key.Key] + " · " + v);
            }
        }

        private void DrawConnections(Article a)
        {
            if (linkGroups.Length == 0) return;
            BeginCard("Связанные сведения", "link");
            foreach (var group in linkGroups)
            {
                GUILayout.BeginHorizontal(theme.Row);
                Rect symbol = GUILayoutUtility.GetRect(26, 26, GUILayout.Width(26), GUILayout.Height(26));
                theme.Symbol(EncyclopediaTheme.LinkIcon(group.Key), symbol);
                GUILayout.Space(8);
                GUILayout.Label(group.Key, theme.Section, GUILayout.ExpandWidth(true));
                GUILayout.Label(group.Count().ToString(), theme.Small, GUILayout.Width(42));
                GUILayout.EndHorizontal();
                bool expanded = expandedGroups.Contains(group.Key);
                foreach (var link in group.Take(expanded ? int.MaxValue : 30)) LinkRow(link.Id, link.Note);
                if (group.Count() > 30 && GUILayout.Button(expanded ? "Свернуть" : "Показать все (" + group.Count() + ")", theme.Button, GUILayout.Height(29)))
                {
                    if (expanded) expandedGroups.Remove(group.Key); else expandedGroups.Add(group.Key);
                }
                GUILayout.Space(7);
            }
            EndCard();
        }

        private void LinkRow(string id, string note)
        {
            GUILayout.BeginHorizontal();
            if (catalog.Articles.TryGetValue(id, out var a))
            {
                bool known = !spoilers.Value || catalog.Known(a);
                Rect icon = GUILayoutUtility.GetRect(38, 38, GUILayout.Width(38), GUILayout.Height(38));
                if (known) theme.Icon(a, icon); else theme.Symbol("other", icon);
                if (GUI.Button(icon, GUIContent.none, GUIStyle.none) && known) Select(id);
                if (GUILayout.Button(known ? a.Name : "Неизвестный объект", theme.Link, GUILayout.MinWidth(80), GUILayout.MinHeight(38), GUILayout.ExpandWidth(true)) && known) Select(id);
            }
            else GUILayout.Label(id + " (нет статьи)", theme.Small, GUILayout.ExpandWidth(true));
            if (!string.IsNullOrEmpty(note)) GUILayout.Label(note, theme.Note, GUILayout.MaxWidth(185), GUILayout.MinHeight(35));
            GUILayout.EndHorizontal();
            Divider();
        }

        private void DrawChain(Article article, Recipe recipe, HashSet<string> path, int depth)
        {
            if (depth > 4 || !path.Add(article.Id)) return;
            foreach (var resource in recipe.m_resources ?? new Piece.Requirement[0])
            {
                if (!resource.m_resItem) continue;
                string id = resource.m_resItem.gameObject.name;
                if (!catalog.Articles.TryGetValue(id, out var child)) continue;
                GUILayout.BeginHorizontal(); GUILayout.Space(depth * 12); LinkRow(id, "×" + resource.GetAmount(1)); GUILayout.EndHorizontal();
                var next = child.Recipes.FirstOrDefault(r => r.m_enabled && !r.m_noCraftOnlyUpgrade);
                if (next) DrawChain(child, next, path, depth + 1);
                else foreach (var link in child.Links.Where(l => l.Label == "Источник добычи" || l.Label == "Производится в").Take(4))
                {
                    GUILayout.BeginHorizontal(); GUILayout.Space((depth + 1) * 12); LinkRow(link.Id, link.Label); GUILayout.EndHorizontal();
                }
            }
            path.Remove(article.Id);
        }
    }
}
