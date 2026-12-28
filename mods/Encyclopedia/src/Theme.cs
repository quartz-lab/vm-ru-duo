using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VM.Encyclopedia
{
    // The IMGUI skin is local to the encyclopedia. It is built once, then reused.
    internal sealed class EncyclopediaTheme : IDisposable
    {
        // IMGUI is rendered in Valheim's linear-color player. These foreground
        // values retain the intended parchment and bronze contrast after rendering.
        internal static readonly Color Ink = new Color32(251, 244, 230, 255);
        internal static readonly Color Brass = new Color32(244, 220, 183, 255);
        internal static readonly Color Muted = new Color32(230, 215, 193, 255);
        internal static readonly Color Dim = new Color32(212, 194, 172, 255);
        internal readonly GUISkin Skin;
        internal readonly GUIStyle Window, Header, Card, Row, SelectedRow, Button, ActiveButton, Input;
        internal readonly GUIStyle Title, ArticleTitle, Section, Body, Small, Tiny, Stat, Value, Note, Tick, Link, Category, CategoryActive, LeftButton, LeftActive;
        internal readonly Texture2D Line;
        private readonly Texture2D backgroundTile;
        private readonly Texture2D atlas;
        private const float BackgroundTileSize = 256f;
        private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
        private readonly Font font;
        private readonly GUIStyle fallbackIcon;
        internal int NativeAssets { get; private set; }
        private static readonly string[] Icons = { "all", "weapon", "ammo", "armor", "tool", "accessory", "resource", "food", "build", "furniture", "station", "creature", "boss", "source", "location", "biome", "effect", "guide", "favorite", "other", "attack", "ability", "mechanic", "link", "search", "raven", "sort", "compare", "quality", "weight", "shield", "durability" };

        internal EncyclopediaTheme(string directory)
        {
            // These are the serif fonts already loaded by Valheim. Use the OS serif only
            // when the installed game font cannot render the Russian alphabet.
            foreach (var candidate in Resources.FindObjectsOfTypeAll<Font>())
            {
                if (candidate.name == "NotoSerif-Regular" && candidate.HasCharacter('Ж') && candidate.HasCharacter('Я')) { font = candidate; NativeAssets++; break; }
            }
            if (!font)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Georgia", "Cambria", "Times New Roman", "Segoe UI" }, 16);
                if (font) owned.Add(font); else font = GUI.skin.font;
            }
            Skin = UnityEngine.Object.Instantiate(GUI.skin);
            Skin.hideFlags = HideFlags.HideAndDontSave;
            owned.Add(Skin);
            Skin.font = font;

            var panel = Load(directory, "panel", new Color32(28, 24, 21, 255));
            var header = Load(directory, "header", new Color32(40, 30, 21, 255));
            var card = Load(directory, "card", new Color32(35, 29, 24, 255));
            var button = Load(directory, "button", new Color32(48, 36, 24, 255));
            var hover = Load(directory, "hover", new Color32(66, 45, 28, 255));
            var selected = Load(directory, "selected", new Color32(92, 63, 31, 255));
            var input = Load(directory, "input", new Color32(21, 17, 15, 255));
            var row = Load(directory, "row", new Color32(34, 29, 25, 255));
            backgroundTile = Load(directory, "background", new Color32(29, 25, 22, 255));
            backgroundTile.wrapMode = TextureWrapMode.Repeat;
            atlas = Load(directory, "pictograms", Color.clear);
            Line = Solid(new Color32(129, 94, 58, 105));

            // Some sprites reside in a compressed atlas: copy just the UV rectangle once
            // into a small private texture. No original sprite, material or game skin is modified.
            var native = Resources.FindObjectsOfTypeAll<Sprite>();
            var nativeButton = NativeTexture(native, "button", button);
            var nativeHover = NativeTexture(native, "button_highlight", hover);
            var nativePressed = NativeTexture(native, "button_pressed", selected);
            var nativeTrack = NativeTexture(native, "button_small_disabled", input);
            var nativeThumb = NativeTexture(native, "button_small_highlight", selected);
            var nativeSmall = NativeTexture(native, "button_small", button);

            Window = Frame(panel, 22, 6);
            Header = Frame(header, 22, 6);
            Card = Frame(card, 22, 12);
            Row = Frame(row, 0, 7);
            SelectedRow = Frame(selected, 8, 7);

            Title = Label(26, Brass, FontStyle.Bold, false);
            ArticleTitle = Label(32, Brass, FontStyle.Bold, true);
            Section = Label(17, Brass, FontStyle.Bold, true);
            Body = Label(16, Ink, FontStyle.Normal, true);
            Small = Label(13, Muted, FontStyle.Normal, true);
            Tiny = Label(12, Dim, FontStyle.Normal, false);
            Stat = Label(16, Ink, FontStyle.Bold, true);
            Value = new GUIStyle(Stat) { alignment = TextAnchor.UpperRight };
            Note = new GUIStyle(Small) { alignment = TextAnchor.MiddleRight };
            Tick = new GUIStyle(Small) { alignment = TextAnchor.MiddleCenter };
            Category = new GUIStyle(Body) { fontSize = 15, alignment = TextAnchor.MiddleLeft, wordWrap = false };
            CategoryActive = new GUIStyle(Category) { fontStyle = FontStyle.Bold };
            CategoryActive.normal.textColor = Brass;
            fallbackIcon = Label(23, Brass, FontStyle.Bold, false);
            fallbackIcon.alignment = TextAnchor.MiddleCenter;

            Button = Label(15, Ink, FontStyle.Normal, false);
            Button.alignment = TextAnchor.MiddleCenter;
            Button.clipping = TextClipping.Clip;
            Button.padding = new RectOffset(10, 10, 5, 5);
            Button.border = new RectOffset(8, 8, 8, 8);
            SetStates(Button, nativeButton, nativeHover, nativePressed, Ink);
            ActiveButton = new GUIStyle(Button);
            SetStates(ActiveButton, selected, hover, selected, Brass);
            LeftButton = new GUIStyle(Button) { alignment = TextAnchor.MiddleLeft, wordWrap = true, padding = new RectOffset(9, 9, 5, 5) };
            LeftActive = new GUIStyle(ActiveButton) { alignment = TextAnchor.MiddleLeft, wordWrap = true, padding = new RectOffset(9, 9, 5, 5) };
            Link = new GUIStyle(Body) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(6, 6, 3, 3), border = new RectOffset(8, 8, 8, 8) };
            SetStates(Link, null, hover, selected, Ink);
            Input = new GUIStyle(Skin.textField) { font = font, fontSize = 16, alignment = TextAnchor.MiddleLeft, border = new RectOffset(8, 8, 8, 8), padding = new RectOffset(10, 10, 5, 5), margin = new RectOffset(0, 0, 0, 0), richText = false };
            SetStates(Input, input, input, input, Ink);

            Skin.label = Body;
            Skin.button = Button;
            Skin.textField = Input;
            Skin.settings.cursorColor = Brass;
            Skin.settings.selectionColor = new Color32(151, 92, 35, 155);
            Skin.scrollView = new GUIStyle();
            Skin.verticalScrollbar = Track(nativeTrack, 15, 0);
            Skin.verticalScrollbarThumb = Track(nativeThumb, 15, 25);
            Skin.verticalScrollbarUpButton = Track(nativeSmall, 15, 12);
            Skin.verticalScrollbarDownButton = Track(nativeSmall, 15, 12);
            Skin.horizontalScrollbar = Track(nativeTrack, 0, 10);
            Skin.horizontalScrollbarThumb = Track(nativeThumb, 25, 10);
            Skin.horizontalScrollbarLeftButton = Track(nativeSmall, 12, 10);
            Skin.horizontalScrollbarRightButton = Track(nativeSmall, 12, 10);
            Skin.horizontalSlider = Track(nativeTrack, 0, 12);
            Skin.horizontalSliderThumb = Track(nativeThumb, 19, 23);
        }

        private Texture2D NativeTexture(Sprite[] sprites, string name, Texture2D fallback)
        {
            foreach (var sprite in sprites)
            {
                if (!sprite || sprite.name != name || !sprite.texture || !sprite.texture.name.Contains("UIAtlas")) continue;
                RenderTexture target = null, previous = RenderTexture.active;
                Texture2D copy = null;
                try
                {
                    Rect rect = sprite.textureRect;
                    if (rect.width < 8 || rect.height < 8 || rect.width > 512 || rect.height > 512) continue;
                    int w = Mathf.RoundToInt(rect.width), h = Mathf.RoundToInt(rect.height);
                    target = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(sprite.texture, target, new Vector2(rect.width / sprite.texture.width, rect.height / sprite.texture.height), new Vector2(rect.x / sprite.texture.width, rect.y / sprite.texture.height));
                    RenderTexture.active = target;
                    copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    copy.Apply(false, true);
                    copy.hideFlags = HideFlags.HideAndDontSave;
                    copy.wrapMode = TextureWrapMode.Clamp;
                    copy.name = "VM-Encyclopedia/" + name;
                    owned.Add(copy);
                    NativeAssets++;
                    return copy;
                }
                catch (Exception) { if (copy) UnityEngine.Object.Destroy(copy); }
                finally { RenderTexture.active = previous; if (target) RenderTexture.ReleaseTemporary(target); }
            }
            return fallback;
        }

        private Texture2D Load(string directory, string name, Color fallback)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.name = "VM-Encyclopedia/" + name;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            try
            {
                if (ImageConversion.LoadImage(texture, File.ReadAllBytes(Path.Combine(directory, "theme-" + name + ".png")), true))
                {
                    owned.Add(texture);
                    return texture;
                }
            }
            catch (Exception) { }
            UnityEngine.Object.Destroy(texture);
            return Solid(fallback);
        }

        private Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixel(0, 0, color);
            texture.Apply(false, true);
            owned.Add(texture);
            return texture;
        }

        private GUIStyle Label(int size, Color color, FontStyle weight, bool wrap)
        {
            var style = new GUIStyle { font = font, fontSize = size, fontStyle = weight, wordWrap = wrap, richText = true, alignment = TextAnchor.UpperLeft, clipping = TextClipping.Clip, margin = new RectOffset(0, 0, 2, 2) };
            SetStates(style, null, null, null, color);
            return style;
        }

        private static void SetStates(GUIStyle style, Texture2D normal, Texture2D hover, Texture2D active, Color color)
        {
            foreach (var state in new[] { style.normal, style.onNormal, style.focused, style.onFocused }) { state.background = normal; state.textColor = color; }
            foreach (var state in new[] { style.hover, style.onHover }) { state.background = hover; state.textColor = color; }
            foreach (var state in new[] { style.active, style.onActive }) { state.background = active; state.textColor = color; }
        }

        private static GUIStyle Frame(Texture2D texture, int border, int padding)
        {
            var style = new GUIStyle { border = new RectOffset(border, border, border, border), padding = new RectOffset(padding, padding, padding, padding), margin = new RectOffset(0, 0, 0, 0) };
            style.normal.background = texture;
            return style;
        }

        private static GUIStyle Track(Texture2D texture, int width, int height)
        {
            var style = Frame(texture, 6, 0);
            SetStates(style, texture, texture, texture, Ink);
            style.fixedWidth = width;
            style.fixedHeight = height;
            return style;
        }

        internal void Paint(Rect rect, GUIStyle style)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (style == Window || style == Header || style == Card)
            {
                // UVs follow one logical-coordinate grid. Enlarging a panel reveals
                // more repeats of the grain instead of stretching the image.
                var uv = new Rect(rect.x / BackgroundTileSize, -rect.yMax / BackgroundTileSize, rect.width / BackgroundTileSize, rect.height / BackgroundTileSize);
                GUI.DrawTextureWithTexCoords(rect, backgroundTile, uv, false);
            }
            // Nested GUILayout cards and rows use transparent 9-slice frames so
            // the same fixed-size grain shows through from the underlying panel.
            style.Draw(rect, GUIContent.none, false, false, false, false);
        }

        internal void Rule(Rect rect) { if (Event.current.type == EventType.Repaint) GUI.DrawTexture(rect, Line); }

        internal void Symbol(string name, Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            int index = Array.IndexOf(Icons, name);
            if (index < 0) index = 19;
            if (atlas && atlas.width == 512 && atlas.height == 256)
            {
                GUI.DrawTextureWithTexCoords(rect, atlas, new Rect((index % 8) / 8f, (3 - index / 8) / 4f, 1f / 8, 1f / 4), true);
            }
            else GUI.Label(rect, "◆", fallbackIcon);
        }

        internal static string CategoryIcon(string category)
        {
            switch (category)
            {
                case "Все": return "all";
                case "Оружие": return "weapon";
                case "Боеприпасы": return "ammo";
                case "Броня": return "armor";
                case "Инструменты": return "tool";
                case "Аксессуары": return "accessory";
                case "Ресурсы": return "resource";
                case "Еда и зелья": return "food";
                case "Строительство": return "build";
                case "Мебель и комфорт": return "furniture";
                case "Станки": return "station";
                case "Существа": return "creature";
                case "Боссы": return "boss";
                case "Источники ресурсов": return "source";
                case "Локации и торговцы": return "location";
                case "Биомы": return "biome";
                case "Эффекты и способности": return "effect";
                case "Руководства и механики": return "guide";
                case "Избранное": return "favorite";
                default: return "other";
            }
        }

        internal static string ArticleIcon(Article article)
        {
            if (article == null) return "other";
            string subtype = article.Subtype ?? "";
            if (subtype.IndexOf("Атак", StringComparison.OrdinalIgnoreCase) >= 0) return "attack";
            if (subtype.IndexOf("Способност", StringComparison.OrdinalIgnoreCase) >= 0 || subtype == "Навык") return "ability";
            if (subtype.IndexOf("Механик", StringComparison.OrdinalIgnoreCase) >= 0) return "mechanic";
            if (subtype == "Набег") return "attack";
            if (article.IsGuide && article.Name.IndexOf("механик", StringComparison.OrdinalIgnoreCase) >= 0) return "mechanic";
            return CategoryIcon(article.Category);
        }

        internal static string LinkIcon(string label)
        {
            if (label.IndexOf("Атак", StringComparison.OrdinalIgnoreCase) >= 0) return "attack";
            if (label.IndexOf("Источник", StringComparison.OrdinalIgnoreCase) >= 0 || label.IndexOf("добыч", StringComparison.OrdinalIgnoreCase) >= 0) return "source";
            if (label.IndexOf("Станок", StringComparison.OrdinalIgnoreCase) >= 0 || label.IndexOf("Производ", StringComparison.OrdinalIgnoreCase) >= 0) return "station";
            if (label.IndexOf("Биом", StringComparison.OrdinalIgnoreCase) >= 0) return "biome";
            if (label.IndexOf("Локац", StringComparison.OrdinalIgnoreCase) >= 0) return "location";
            if (label.IndexOf("Эффект", StringComparison.OrdinalIgnoreCase) >= 0) return "effect";
            if (label.IndexOf("Механик", StringComparison.OrdinalIgnoreCase) >= 0) return "mechanic";
            if (label.IndexOf("Руководств", StringComparison.OrdinalIgnoreCase) >= 0) return "guide";
            return "link";
        }

        internal void Icon(Article article, Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            var sprite = article == null ? null : article.Icon;
            if (sprite && sprite.texture)
            {
                try
                {
                    Rect pixels = sprite.textureRect;
                    if (pixels.width > 0 && pixels.height > 0)
                    {
                        Rect uv = new Rect(pixels.x / sprite.texture.width, pixels.y / sprite.texture.height, pixels.width / sprite.texture.width, pixels.height / sprite.texture.height);
                        float scale = Mathf.Min(rect.width / pixels.width, rect.height / pixels.height);
                        Rect fit = new Rect(rect.center.x - pixels.width * scale / 2, rect.center.y - pixels.height * scale / 2, pixels.width * scale, pixels.height * scale);
                        GUI.DrawTextureWithTexCoords(fit, sprite.texture, uv, true);
                        return;
                    }
                }
                catch (Exception) { }
            }
            Symbol(ArticleIcon(article), rect);
        }

        public void Dispose()
        {
            foreach (var asset in owned) if (asset) UnityEngine.Object.Destroy(asset);
        }
    }
}
