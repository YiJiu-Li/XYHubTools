using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// UI 快速搭建与 AI 排版服务：支持 Canvas/Panel/Image/Text(优先 TMP 反射兼容)/Button/LayoutGroup，
    /// 全部操作包裹 Unity Undo 组并可一键衔接 Timeline 显隐或 CanvasGroup 淡入淡出。
    /// </summary>
    public static class UiBuilderService
    {
        public static string Schema => @"{
          ""type"":""object"",""additionalProperties"":false,
          ""required"":[""summary"",""nodes""],
          ""properties"":{
            ""summary"":{""type"":""string""},
            ""nodes"":{""type"":""array"",""items"":{
              ""type"":""object"",""additionalProperties"":false,
              ""required"":[""name"",""kind""],
              ""properties"":{
                ""name"":{""type"":""string""},
                ""parent"":{""type"":""string""},
                ""kind"":{""type"":""string"",""enum"":[""Panel"",""Image"",""Text"",""Button"",""HorizontalGroup"",""VerticalGroup""]},
                ""anchor"":{""type"":""string"",""enum"":[""center"",""stretch"",""top"",""bottom"",""left"",""right"",""top-left"",""top-right"",""bottom-left"",""bottom-right""]},
                ""x"":{""type"":""number""},
                ""y"":{""type"":""number""},
                ""width"":{""type"":""number""},
                ""height"":{""type"":""number""},
                ""color"":{""type"":""string""},
                ""text"":{""type"":""string""},
                ""textColor"":{""type"":""string""},
                ""fontSize"":{""type"":""number""},
                ""spacing"":{""type"":""number""},
                ""alpha"":{""type"":""number""}
              }
            }}
          }}";

        static Type _tmpType;
        static Type _tmpFontType;
        static bool _tmpResolved;
        static UnityEngine.Object _cachedCjkTmpFont;
        static bool _cjkTmpFontResolved;

        static Type ResolveTmpType()
        {
            if (_tmpResolved) return _tmpType;
            _tmpResolved = true;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (_tmpType == null) _tmpType = asm.GetType("TMPro.TextMeshProUGUI");
                if (_tmpFontType == null) _tmpFontType = asm.GetType("TMPro.TMP_FontAsset");
                if (_tmpType != null && _tmpFontType != null) break;
            }
            return _tmpType;
        }

        public static Type TmpFontAssetType { get { ResolveTmpType(); return _tmpFontType; } }

        /// <summary>自动查找工程内包含中文字形的 TMP_FontAsset，避免中文 UI 渲染成方块。</summary>
        public static UnityEngine.Object FindProjectCjkTmpFont(bool forceRescan = false)
        {
            if (_cjkTmpFontResolved && !forceRescan && _cachedCjkTmpFont) return _cachedCjkTmpFont;
            _cjkTmpFontResolved = true;
            _cachedCjkTmpFont = null;
            ResolveTmpType();
            if (_tmpFontType == null) return null;

            string[] priorityHints = { "notosanssc", "sourcehan", "pingfang", "yahei", "simhei", "simsun", "cjk", "chinese", "_sc", "-sc" };
            var guids = AssetDatabase.FindAssets("t:TMP_FontAsset");
            UnityEngine.Object fallbackCjk = null;
            int bestScore = int.MinValue;
            var hasCharMethod = _tmpFontType.GetMethod("HasCharacter", new[] { typeof(char) });

            foreach (var g in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(g);
                if (string.IsNullOrEmpty(path)) continue;
                var asset = AssetDatabase.LoadAssetAtPath(path, _tmpFontType);
                if (!asset) continue;
                string lower = path.ToLowerInvariant();
                int score = 0;
                for (int i = 0; i < priorityHints.Length; i++)
                    if (lower.Contains(priorityHints[i])) { score = 100 - i * 5; break; }
                bool hasCjk = false;
                if (hasCharMethod != null)
                {
                    try { hasCjk = (bool)hasCharMethod.Invoke(asset, new object[] { '中' }); } catch { }
                }
                if (hasCjk) score += 200;
                if (score > bestScore && (hasCjk || score >= 50))
                {
                    bestScore = score;
                    fallbackCjk = asset;
                }
            }
            _cachedCjkTmpFont = fallbackCjk;
            return _cachedCjkTmpFont;
        }

        public static Component FindTextComponent(GameObject go)
        {
            if (!go) return null;
            var tmpType = ResolveTmpType();
            if (tmpType != null)
            {
                var c = go.GetComponent(tmpType);
                if (c) return c;
            }
            return go.GetComponent<Text>();
        }

        public static string GetTextContent(Component comp)
        {
            if (!comp) return "";
            if (comp is Text t) return t.text ?? "";
            var p = comp.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
            return p?.GetValue(comp) as string ?? "";
        }

        public static void SetTextContent(Component comp, string value)
        {
            if (!comp) return;
            if (comp is Text t) { t.text = value ?? ""; return; }
            SetProp(comp.GetType(), comp, "text", value ?? "");
        }

        public static float GetTextFontSize(Component comp)
        {
            if (!comp) return 24f;
            if (comp is Text t) return t.fontSize;
            var p = comp.GetType().GetProperty("fontSize", BindingFlags.Public | BindingFlags.Instance);
            return p != null && p.GetValue(comp) is float f ? f : 24f;
        }

        public static void SetTextFontSize(Component comp, float size)
        {
            if (!comp) return;
            float clamped = Mathf.Clamp(size, 10f, 160f);
            if (comp is Text t) { t.fontSize = Mathf.RoundToInt(clamped); return; }
            SetProp(comp.GetType(), comp, "fontSize", clamped);
        }

        public static UnityEngine.Object GetTmpFont(Component comp)
        {
            if (!comp || comp is Text) return null;
            var p = comp.GetType().GetProperty("font", BindingFlags.Public | BindingFlags.Instance);
            return p?.GetValue(comp) as UnityEngine.Object;
        }

        public static void SetTmpFont(Component comp, UnityEngine.Object fontAsset)
        {
            if (!comp || comp is Text) return;
            SetProp(comp.GetType(), comp, "font", fontAsset);
        }

        public static Canvas EnsureCanvas(Scene scene, RenderMode mode = RenderMode.ScreenSpaceOverlay)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("当前无活动场景。");
            var existing = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Canvas>(true)).FirstOrDefault();
            if (existing) return existing;

            var go = new GameObject("UI_Canvas");
            SceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, "创建 Canvas");
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = mode;
            if (mode == RenderMode.ScreenSpaceCamera) canvas.worldCamera = LayoutFrame.FindCamera(scene);
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();

            if (!scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<EventSystem>(true)).Any())
            {
                var es = new GameObject("EventSystem");
                SceneManager.MoveGameObjectToScene(es, scene);
                Undo.RegisterCreatedObjectUndo(es, "创建 EventSystem");
                es.AddComponent<EventSystem>();
                es.AddComponent<StandaloneInputModule>();
            }
            return canvas;
        }

        // Only create new scene children. Never apply a template to the prefab source or reuse its text nodes.
        public static GameObject CreateTitleCardTemplate(Transform parent = null) => CreatePointTemplate(parent, 0);
        public static GameObject CreateSubtitleBarTemplate(Transform parent = null) => CreatePointTemplate(parent, 1);
        public static GameObject CreateNextPromptTemplate(Transform parent = null) => CreatePointTemplate(parent, 2);

        static GameObject CreatePointTemplate(Transform parent, int kind)
        {
            if (parent && (EditorUtility.IsPersistent(parent) || !parent.gameObject.scene.IsValid() || !parent.GetComponentInParent<Canvas>(true)))
                throw new InvalidOperationException("请选择场景 Canvas 或其子节点，不可直接编辑资产。");
            if (ResolveTmpType() == null || !FindProjectCjkTmpFont())
                throw new InvalidOperationException("未找到可用的中文 TMP 字体，请先导入中文 SDF Font Asset。");
            const string label = "创建点位 UI 模板";
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(label);
            try
            {
                if (!parent) parent = EnsureCanvas(SceneManager.GetActiveScene()).transform;
                GameObject root;
                if (kind == 2)
                    root = CreateNode(parent, "ui-next", "Button", "bottom-right", -64, 80, 240, 80,
                        "#315D89FF", "下一步", "#FFFFFFFF", 32);
                else
                {
                    bool title = kind == 0;
                    root = CreateNode(parent, title ? "TitleCard" : "SubtitleBar", "Panel",
                        title ? "top" : "bottom", 0, title ? -76 : 72, title ? 820 : 1120, title ? 144 : 92,
                        title ? "#23394FEE" : "#151C24DC");
                    CreateNode(root.transform, title ? "Title" : "Subtitle", "Text", "stretch", 24, 8,
                        text: title ? "点位标题" : "在此填写讲解字幕", fontSize: title ? 52 : 34);
                    root.GetComponent<CanvasGroup>().blocksRaycasts = false;
                }
                Undo.CollapseUndoOperations(group);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(root.scene);
                NativeTimelineCopilotService.RefreshNativeTimeline();
                return root;
            }
            catch { Undo.RevertAllDownToGroup(group); throw; }
        }

        public static GameObject CreateNode(Transform parent, string name, string kind,
            string anchor = "center", float x = 0, float y = 0, float width = 320, float height = 90,
            string colorHex = "#1A222CE0", string text = "", string textColorHex = "#F4F7FAFF",
            float fontSize = 28, float spacing = 12, float alpha = 1f)
        {
            if (!parent)
                parent = EnsureCanvas(SceneManager.GetActiveScene()).transform;

            var go = new GameObject(string.IsNullOrWhiteSpace(name) ? kind : name.Trim(), typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "创建 UI 节点 " + go.name);
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            ApplyAnchor(rt, anchor);
            rt.anchoredPosition = new Vector2(x, y);
            if (anchor != "stretch")
            {
                if (width > 0) rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                if (height > 0) rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            }
            else
            {
                rt.offsetMin = new Vector2(Math.Max(0, x), Math.Max(0, y));
                rt.offsetMax = new Vector2(-Math.Max(0, x), -Math.Max(0, y));
            }

            if (alpha < 0.999f || kind == "Panel")
            {
                var cg = go.AddComponent<CanvasGroup>();
                cg.alpha = Mathf.Clamp01(alpha);
            }

            Color bg = MaterialStudioService.TryParseColor(colorHex, out var parsedBg) ? parsedBg : new Color(0.1f, 0.14f, 0.18f, 0.85f);
            Color fg = MaterialStudioService.TryParseColor(textColorHex, out var parsedFg) ? parsedFg : Color.white;

            switch (kind)
            {
                case "Panel":
                case "Image":
                {
                    var img = go.AddComponent<Image>();
                    img.color = bg;
                    break;
                }
                case "Text":
                {
                    AddTextComponent(go, string.IsNullOrEmpty(text) ? go.name : text, fg, fontSize);
                    break;
                }
                case "Button":
                {
                    var img = go.AddComponent<Image>();
                    img.color = bg;
                    var btn = go.AddComponent<Button>();
                    btn.targetGraphic = img;
                    var labelGo = new GameObject("Label", typeof(RectTransform));
                    Undo.RegisterCreatedObjectUndo(labelGo, "创建按钮文字");
                    labelGo.transform.SetParent(go.transform, false);
                    var lrt = labelGo.GetComponent<RectTransform>();
                    ApplyAnchor(lrt, "stretch");
                    lrt.offsetMin = Vector2.zero;
                    lrt.offsetMax = Vector2.zero;
                    AddTextComponent(labelGo, string.IsNullOrEmpty(text) ? go.name : text, fg, fontSize);
                    break;
                }
                case "HorizontalGroup":
                {
                    var img = go.AddComponent<Image>();
                    img.color = bg;
                    var hlg = go.AddComponent<HorizontalLayoutGroup>();
                    hlg.spacing = spacing;
                    hlg.padding = new RectOffset(16, 16, 12, 12);
                    hlg.childAlignment = TextAnchor.MiddleCenter;
                    hlg.childControlWidth = false;
                    hlg.childControlHeight = false;
                    break;
                }
                case "VerticalGroup":
                {
                    var img = go.AddComponent<Image>();
                    img.color = bg;
                    var vlg = go.AddComponent<VerticalLayoutGroup>();
                    vlg.spacing = spacing;
                    vlg.padding = new RectOffset(16, 16, 12, 12);
                    vlg.childAlignment = TextAnchor.MiddleCenter;
                    vlg.childControlWidth = false;
                    vlg.childControlHeight = false;
                    break;
                }
            }
            EditorUtility.SetDirty(go);
            return go;
        }

        static void AddTextComponent(GameObject go, string content, Color color, float fontSize)
        {
            // 优先使用 UnityEngine.UI.Text 或 TMP（反射挂载，避免强耦合 TMP 程序集）
            var tmpType = ResolveTmpType();
            if (tmpType != null)
            {
                var comp = go.AddComponent(tmpType);
                if (comp != null)
                {
                    var cjkFont = FindProjectCjkTmpFont();
                    if (cjkFont != null) SetProp(tmpType, comp, "font", cjkFont);
                    SetProp(tmpType, comp, "text", content);
                    SetProp(tmpType, comp, "color", color);
                    SetProp(tmpType, comp, "fontSize", Mathf.Clamp(fontSize, 10f, 160f));
                    // TextAlignmentOptions.Center = 514
                    var alignProp = tmpType.GetProperty("alignment");
                    if (alignProp != null && alignProp.PropertyType.IsEnum)
                    {
                        try { alignProp.SetValue(comp, Enum.ToObject(alignProp.PropertyType, 514)); } catch { }
                    }
                    return;
                }
            }
            var txt = go.AddComponent<Text>();
            txt.text = content;
            txt.color = color;
            txt.fontSize = Mathf.Clamp(Mathf.RoundToInt(fontSize), 10, 160);
            txt.alignment = TextAnchor.MiddleCenter;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            var builtinFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (!builtinFont) builtinFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (builtinFont) txt.font = builtinFont;
        }

        static void SetProp(Type t, object inst, string prop, object val)
        {
            var p = t.GetProperty(prop, BindingFlags.Public | BindingFlags.Instance);
            if (p != null && p.CanWrite)
            {
                try { p.SetValue(inst, val); } catch { }
            }
        }

        public static void ApplyAnchor(RectTransform rt, string anchor)
        {
            if (!rt) return;
            switch ((anchor ?? "center").Trim().ToLowerInvariant())
            {
                case "stretch":
                    rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.pivot = new Vector2(.5f, .5f); break;
                case "top":
                    rt.anchorMin = new Vector2(.5f, 1f); rt.anchorMax = new Vector2(.5f, 1f); rt.pivot = new Vector2(.5f, 1f); break;
                case "bottom":
                    rt.anchorMin = new Vector2(.5f, 0f); rt.anchorMax = new Vector2(.5f, 0f); rt.pivot = new Vector2(.5f, 0f); break;
                case "left":
                    rt.anchorMin = new Vector2(0f, .5f); rt.anchorMax = new Vector2(0f, .5f); rt.pivot = new Vector2(0f, .5f); break;
                case "right":
                    rt.anchorMin = new Vector2(1f, .5f); rt.anchorMax = new Vector2(1f, .5f); rt.pivot = new Vector2(1f, .5f); break;
                case "top-left":
                    rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(0f, 1f); rt.pivot = new Vector2(0f, 1f); break;
                case "top-right":
                    rt.anchorMin = new Vector2(1f, 1f); rt.anchorMax = new Vector2(1f, 1f); rt.pivot = new Vector2(1f, 1f); break;
                case "bottom-left":
                    rt.anchorMin = new Vector2(0f, 0f); rt.anchorMax = new Vector2(0f, 0f); rt.pivot = new Vector2(0f, 0f); break;
                case "bottom-right":
                    rt.anchorMin = new Vector2(1f, 0f); rt.anchorMax = new Vector2(1f, 0f); rt.pivot = new Vector2(1f, 0f); break;
                default:
                    rt.anchorMin = new Vector2(.5f, .5f); rt.anchorMax = new Vector2(.5f, .5f); rt.pivot = new Vector2(.5f, .5f); break;
            }
        }

        public static string InspectCanvasTree(Canvas canvas)
        {
            if (!canvas) return "当前场景尚无 Canvas（将自动创建 1920x1080 ScreenSpaceOverlay Canvas）。";
            var sb = new StringBuilder();
            sb.AppendLine($"当前 Canvas: {canvas.name} ({canvas.renderMode})");
            void Walk(Transform t, int depth)
            {
                if (depth > 4) return;
                var rt = t as RectTransform;
                string indent = new string(' ', depth * 2);
                string sizeStr = rt ? $" pos=({rt.anchoredPosition.x:0},{rt.anchoredPosition.y:0}) size=({rt.rect.width:0}x{rt.rect.height:0})" : "";
                var comps = t.GetComponents<Component>().Where(c => c && !(c is RectTransform) && !(c is CanvasRenderer)).Select(c => c.GetType().Name);
                sb.AppendLine($"{indent}- {t.name}{sizeStr} [{string.Join(",", comps)}]");
                for (int i = 0; i < t.childCount && i < 20; i++) Walk(t.GetChild(i), depth + 1);
            }
            Walk(canvas.transform, 0);
            return sb.ToString();
        }

        public static string BuildAiPrompt(Canvas canvas, string request, string sceneContext, string historyContext = "", bool hasSceneImage = false)
        {
            if (string.IsNullOrWhiteSpace(request)) throw new InvalidOperationException("请描述要创建或调整的 UI 界面结构。");
            var sb = new StringBuilder(
                "你是 Unity UI 美术排版助手。根据美术需求生成结构化的 UI 节点清单，参考分辨率 1920x1080。严格输出约定 JSON 对象。\n" +
                "规则：\n" +
                "1. nodes 按父子先后顺序排列。parent 留空表示挂在 Canvas 下，否则填写前面已定义节点名或现有节点名。\n" +
                "2. kind 可选 Panel / Image / Text / Button / HorizontalGroup / VerticalGroup。\n" +
                "3. anchor 可选 center / stretch / top / bottom / left / right / top-left / top-right / bottom-left / bottom-right。\n" +
                "4. color / textColor 用 #RRGGBBAA 十六进制；Button 会自动带文字子对象，直接写 text、textColor、fontSize 即可。\n" +
                "5. 留出合理边距、字号层级（标题 42–60、正文 24–32、按钮 24–28），避免遮挡画面主体。\n");
            if (hasSceneImage) sb.AppendLine("随附图片是当前场景画面，请结合画面构图留白设计 UI 摆放与配色。");
            if (!string.IsNullOrEmpty(historyContext)) sb.AppendLine(historyContext);
            if (!string.IsNullOrEmpty(sceneContext)) sb.AppendLine(sceneContext);
            sb.AppendLine(InspectCanvasTree(canvas));
            sb.Append("美术 UI 需求：").Append(request.Trim());
            return sb.ToString();
        }

        public static GameObject ApplyAiPlan(Canvas targetCanvas, string json, out string summary, out string diff)
        {
            var root = ArtJson.ParseObject(ArtJson.ExtractJsonObject(json));
            summary = ArtJson.GetString(root, "summary", "已生成 UI 结构");
            var list = ArtJson.GetList(root, "nodes");
            if (list == null || list.Count == 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(summary) ? "AI 未返回任何 UI 节点。" : summary);

            var scene = SceneManager.GetActiveScene();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("XY AI 生成 UI");

            var canvas = targetCanvas ? targetCanvas : EnsureCanvas(scene);
            var lookup = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in canvas.GetComponentsInChildren<Transform>(true))
                if (!lookup.ContainsKey(t.name)) lookup[t.name] = t;

            GameObject firstCreated = null;
            var lines = new List<string>();
            foreach (var obj in list)
            {
                if (!(obj is Dictionary<string, object> n)) continue;
                string name = ArtJson.GetString(n, "name", "UI_Node");
                string parentName = ArtJson.GetString(n, "parent", "");
                string kind = ArtJson.GetString(n, "kind", "Panel");
                string anchor = ArtJson.GetString(n, "anchor", "center");
                float x = ArtJson.GetFloat(n, "x", 0f);
                float y = ArtJson.GetFloat(n, "y", 0f);
                float w = ArtJson.GetFloat(n, "width", 360f);
                float h = ArtJson.GetFloat(n, "height", 96f);
                string color = ArtJson.GetString(n, "color", "#141B24CC");
                string text = ArtJson.GetString(n, "text", "");
                string textColor = ArtJson.GetString(n, "textColor", "#F4F7FAFF");
                float fontSize = ArtJson.GetFloat(n, "fontSize", 28f);
                float spacing = ArtJson.GetFloat(n, "spacing", 12f);
                float alpha = ArtJson.GetFloat(n, "alpha", 1f);

                Transform parent = canvas.transform;
                if (!string.IsNullOrWhiteSpace(parentName) && lookup.TryGetValue(parentName.Trim(), out var found))
                    parent = found;

                var created = CreateNode(parent, name, kind, anchor, x, y, w, h, color, text, textColor, fontSize, spacing, alpha);
                lookup[created.name] = created.transform;
                if (!firstCreated) firstCreated = created;
                lines.Add($"• [{kind}] {created.name} ({anchor}, {w:0}×{h:0})");
            }

            Undo.CollapseUndoOperations(group);
            if (firstCreated)
            {
                Selection.activeGameObject = firstCreated;
                EditorGUIUtility.PingObject(firstCreated);
            }
            diff = summary + "\n" + string.Join("\n", lines);
            return firstCreated;
        }
    }
}
