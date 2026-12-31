using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Framework.XYEditor
{
    public static class XYUIToolkit
    {
        private const string SheetGuid = "bf045ddab2e641e4bb87841001fd4717";
        private static StyleSheet sheet;
        private static FontAsset cjkFontAsset;
        private static bool cjkFontResolved;

        private static void PinFontAssetResources(FontAsset fa)
        {
            if (fa == null) return;
            fa.hideFlags = HideFlags.HideAndDontSave;
            if (fa.material != null) fa.material.hideFlags = HideFlags.HideAndDontSave;
            if (fa.atlasTextures != null)
            {
                foreach (var tex in fa.atlasTextures)
                    if (tex != null) tex.hideFlags = HideFlags.HideAndDontSave;
            }
        }

        private static bool IsFontAssetAlive(FontAsset fa)
            => fa != null && fa.material != null && fa.atlasTexture != null;

        private static FontAsset GetCjkFontAsset()
        {
            if (IsFontAssetAlive(cjkFontAsset))
            {
                PinFontAssetResources(cjkFontAsset);
                return cjkFontAsset;
            }
            if (cjkFontResolved && cjkFontAsset == null) return null;
            cjkFontResolved = true;
            cjkFontAsset = null;
            string[] families = { "Microsoft YaHei", "Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC", "SimHei" };
            foreach (string family in families)
            {
                try
                {
                    var fa = FontAsset.CreateFontAsset(family, "Regular", 48);
                    if (IsFontAssetAlive(fa))
                    {
                        fa.isMultiAtlasTexturesEnabled = true;
                        PinFontAssetResources(fa);
                        cjkFontAsset = fa;
                        break;
                    }
                }
                catch { }
            }
            return cjkFontAsset;
        }

        public static VisualElement CreateRoot()
        {
            var root = Element("xy-root");
            ApplyTheme(root);
            // A detached element's schedule is paused by UI Toolkit.
            root.schedule.Execute(() => ApplyTheme(root)).Every(750);
            return root;
        }

        public static void ApplyTheme(VisualElement root)
        {
            if (sheet == null)
                sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(SheetGuid));
            if (sheet != null && !root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);
            var fa = GetCjkFontAsset();
            if (fa != null)
                root.style.unityFontDefinition = FontDefinition.FromSDFFont(fa);
            bool dark = EditorGUIUtility.isProSkin;
            root.EnableInClassList("xy-dark", dark);
            root.EnableInClassList("xy-light", !dark);
        }

        public static VisualElement Element(string className)
        {
            var e = new VisualElement();
            e.AddToClassList(className);
            return e;
        }

        public static VisualElement Row() => Element("xy-row");

        internal static void AddBrand(VisualElement host, string title)
        {
            host.Add(Text("XY", "xy-brand-badge"));
            host.Add(Text(title, "xy-brand"));
        }
        public static VisualElement Card(string title = null)
        {
            var e = Element("xy-card");
            if (!string.IsNullOrEmpty(title)) e.Add(SectionHeader(title));
            return e;
        }
        public static Label SectionHeader(string title) => Text(title, "xy-section-title");
        public static Label Text(string text, string className = "xy-body")
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(className);
            return label;
        }
        // Semantic empty states; do not style warnings/errors or dynamic status messages as placeholders.
        public static VisualElement EmptyState(string title, string hint = null)
        {
            var empty = Element("xy-empty-state");
            empty.Add(Text(title, "xy-empty-title"));
            if (!string.IsNullOrWhiteSpace(hint)) empty.Add(Text(hint, "xy-empty-hint"));
            return empty;
        }

        public static VisualElement Divider() => Element("xy-divider");
        public static HelpBox HelpBox(string message, HelpBoxMessageType severity = HelpBoxMessageType.Info)
        {
            var e = new HelpBox(message, severity);
            e.AddToClassList("xy-help");
            return e;
        }
        private static Button ActionButton(string text, Action action, string css)
        {
            var b = new Button(action) { text = text };
            b.AddToClassList("xy-button");
            b.AddToClassList(css);
            return b;
        }
        public static Button PrimaryButton(string text, Action action) => ActionButton(text, action, "xy-primary");
        public static Button SecondaryButton(string text, Action action) => ActionButton(text, action, "xy-secondary");
        public static Button DangerButton(string text, Action action) => ActionButton(text, action, "xy-danger");
        public static Button MiniButton(string text, Action action) => ActionButton(text, action, "xy-mini");

        public static VisualElement TabBar(IReadOnlyList<string> tabs, int selected, Action<int> onSelect)
        {
            var row = Element("xy-tabs");
            for (int i = 0; i < tabs.Count; i++)
            {
                int index = i;
                var b = ActionButton(tabs[i], () =>
                {
                    for (int j = 0; j < row.childCount; j++)
                        row[j].EnableInClassList("xy-selected", j == index);
                    onSelect?.Invoke(index);
                }, "xy-tab");
                b.EnableInClassList("xy-selected", i == selected);
                row.Add(b);
            }
            return row;
        }
        public static Label StatusBadge(string text, string variant = null)
        {
            var label = Text(text, "xy-badge");
            if (!string.IsNullOrEmpty(variant)) label.AddToClassList("xy-" + variant);
            return label;
        }
        public static ObjectField CreateObjectField<T>(string label, T value = null,
            Action<T> changed = null, bool allowSceneObjects = false) where T : Object
        {
            var field = new ObjectField(label) { objectType = typeof(T), allowSceneObjects = allowSceneObjects };
            field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(e => changed?.Invoke(e.newValue as T));
            field.AddToClassList("xy-input");
            return field;
        }
        public static ColorField CreateColorField(string label, Color value, Action<Color> changed = null)
        {
            var field = new ColorField(label);
            field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(e => changed?.Invoke(e.newValue));
            field.AddToClassList("xy-input");
            return field;
        }
        public static ToolbarSearchField CreateSearchField(string value = "", Action<string> changed = null)
        {
            var field = new ToolbarSearchField();
            field.SetValueWithoutNotify(value ?? "");
            field.RegisterValueChangedCallback(e => changed?.Invoke(e.newValue));
            field.AddToClassList("xy-search");
            field.RegisterCallback<FocusInEvent>(_ => field.AddToClassList("xy-search-focused"));
            field.RegisterCallback<FocusOutEvent>(e =>
            {
                if (!(e.relatedTarget is VisualElement next) || (next != field && !field.Contains(next)))
                    field.RemoveFromClassList("xy-search-focused");
            });
            return field;
        }
        public static void BindDragDrop(VisualElement target, Func<Object[], bool> accepts,
            Action<Object[]> dropped)
        {
            target.RegisterCallback<DragUpdatedEvent>(e =>
            {
                if (!accepts(DragAndDrop.objectReferences)) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                target.AddToClassList("xy-drop-active");
                e.StopPropagation();
            });
            target.RegisterCallback<DragLeaveEvent>(e => target.RemoveFromClassList("xy-drop-active"));
            target.RegisterCallback<DragPerformEvent>(e =>
            {
                target.RemoveFromClassList("xy-drop-active");
                var refs = DragAndDrop.objectReferences;
                if (!accepts(refs)) return;
                DragAndDrop.AcceptDrag();
                dropped?.Invoke(refs);
                e.StopPropagation();
            });
        }
        internal static VisualElement Error(Exception ex, Action retry)
        {
            var box = Card("工具未能打开");
            box.Add(HelpBox(ex.Message, HelpBoxMessageType.Error));
            var row = Row();
            row.Add(SecondaryButton("复制堆栈", () => GUIUtility.systemCopyBuffer = ex.ToString()));
            row.Add(PrimaryButton("重试", retry));
            box.Add(row);
            return box;
        }
        internal static void Mount(VisualElement parent, VisualElement view)
        {
            if (view == null) throw new InvalidOperationException("工具返回了空视图。");
            view.AddToClassList("xy-form");
            view.style.flexGrow = 1;
            view.style.minHeight = 0;
            view.style.minWidth = 0;

            // Pad scrolling content, not its viewport; multi-pane workspaces own their spacing.
            if (!view.ClassListContains("xy-fullbleed") && !view.ClassListContains("aw-root"))
            {
                var scroll = view as ScrollView;
                if (scroll == null && view.childCount == 1)
                    scroll = view[0] as ScrollView;
                (scroll != null ? scroll.contentContainer : view).AddToClassList("xy-panel-padding");
            }
            parent.Add(view);
        }
    }
}
