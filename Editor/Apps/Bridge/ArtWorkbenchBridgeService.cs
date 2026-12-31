// ═══════════════════════════════════════════════════════════════
//  ArtWorkbenchBridgeService — AI 美术工作台 MCP Bridge 服务
//
//  op 列表：
//    material_inspect  — 检视目标对象或材质路径的 Shader 与可调属性
//    material_set      — 带 Undo 修改材质颜色/HDR自发光/浮点/平铺偏移/自发光开关
//    material_clone    — 克隆独立材质并替换回 Renderer 槽位（防污染公共材质）
//    ui_inspect        — 检视当前场景 Canvas UI 层级
//    ui_create         — 带 Undo 创建 Canvas/Panel/Image/Text(兼容TMP)/Button/LayoutGroup
//    scene_light_camera— 检视或调节活动场景主方向光与主相机 FOV（带 Undo）
//    timeline_inspect  — 检视活动场景 Timeline 轨道与片段（由 ArtWorkbench 注册）
//    timeline_add_clip — 添加动画/UI淡入淡出/材质浮点/显隐/音频片段（由 ArtWorkbench 注册）
//    timeline_set_clip — 调整已有片段起点与时长（由 ArtWorkbench 注册）
//    catalog_scan      — 扫描 Assets 下的美术素材目录并返回分类清单（由 ArtWorkbench 注册）
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Framework.XYEditor.Bridge
{
    public static class ArtWorkbenchBridgeService
    {
        /// <summary>
        /// 由 Framework.XYEditor.ArtWorkbench 通过 [InitializeOnLoad] 注册，
        /// 处理依赖 Unity.Timeline 或 ArtCatalog 的操作（timeline_* / catalog_scan）。
        /// </summary>
        public static Func<string, Dictionary<string, object>, string> ExtendedHandler;

        internal static string Execute(string json)
        {
            var args = FlatJson.Parse(json ?? "{}");
            string op = XyJ.Str(args, "op").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(op))
                return XyJ.Fail("缺少 op 参数（可选: material_inspect/material_set/material_clone/ui_inspect/ui_create/scene_light_camera/timeline_inspect/timeline_add_clip/timeline_set_clip/catalog_scan）。");

            try
            {
                switch (op)
                {
                    case "material_inspect": return MaterialInspect(args);
                    case "material_set": return MaterialSet(args);
                    case "material_clone": return MaterialClone(args);
                    case "ui_inspect": return UiInspect(args);
                    case "ui_create": return UiCreate(args);
                    case "scene_light_camera": return SceneLightCamera(args);
                    case "timeline_inspect":
                    case "timeline_add_clip":
                    case "timeline_set_clip":
                    case "catalog_scan":
                        if (ExtendedHandler == null)
                            return XyJ.Fail("当前工程未启用 Timeline 扩展（请确认已安装 com.unity.timeline 包）。");
                        return ExtendedHandler(op, args);
                    default:
                        return XyJ.Fail("未知 op: " + op);
                }
            }
            catch (Exception ex)
            {
                return XyJ.Fail(ex.GetBaseException().Message);
            }
        }

        static GameObject FindSceneTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return Selection.activeGameObject;
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            string clean = target.Trim().TrimStart('/');
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.name == clean) return root;
                if (clean.StartsWith(root.name + "/", StringComparison.Ordinal))
                {
                    var found = root.transform.Find(clean.Substring(root.name.Length + 1));
                    if (found) return found.gameObject;
                }
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (t.name == clean) return t.gameObject;
            }
            return null;
        }

        static Material ResolveMaterial(Dictionary<string, object> args, out Renderer renderer, out int slotIndex)
        {
            renderer = null;
            slotIndex = XyJ.Int(args, "slot", 0);
            string path = XyJ.Str(args, "path");
            if (!string.IsNullOrWhiteSpace(path))
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path.Trim());
                if (!mat) throw new InvalidOperationException("找不到材质资源: " + path);
                return mat;
            }
            var go = FindSceneTarget(XyJ.Str(args, "target"));
            if (!go) throw new InvalidOperationException("找不到目标场景对象（可传 target 或 path，或在编辑器先选中对象）。");
            renderer = go.GetComponentInChildren<Renderer>(true);
            if (!renderer) throw new InvalidOperationException($"对象 {go.name} 上没有 Renderer 组件。");
            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0 || slotIndex < 0 || slotIndex >= mats.Length || !mats[slotIndex])
                throw new InvalidOperationException($"对象 {go.name} 的材质槽 {slotIndex} 为空。");
            return mats[slotIndex];
        }

        static string MaterialInspect(Dictionary<string, object> args)
        {
            var mat = ResolveMaterial(args, out var renderer, out int slot);
            var sb = new StringBuilder(512);
            sb.Append("{\"ok\":true,\"material\":").Append(XyJ.Q(mat.name))
              .Append(",\"assetPath\":").Append(XyJ.Q(AssetDatabase.GetAssetPath(mat) ?? ""))
              .Append(",\"shader\":").Append(XyJ.Q(mat.shader ? mat.shader.name : ""))
              .Append(",\"renderQueue\":").Append(mat.renderQueue)
              .Append(",\"emissionEnabled\":").Append(XyJ.B(mat.IsKeywordEnabled("_EMISSION")));
            if (renderer) sb.Append(",\"renderer\":").Append(XyJ.Q(renderer.name)).Append(",\"slot\":").Append(slot);
            sb.Append(",\"properties\":[");
            bool first = true;
            if (mat.shader)
            {
                int count = mat.shader.GetPropertyCount();
                for (int i = 0; i < count && i < 48; i++)
                {
                    string name = mat.shader.GetPropertyName(i);
                    var pType = mat.shader.GetPropertyType(i);
                    if (pType != ShaderPropertyType.Color && pType != ShaderPropertyType.Float && pType != ShaderPropertyType.Range)
                        continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"name\":").Append(XyJ.Q(name))
                      .Append(",\"type\":").Append(XyJ.Q(pType.ToString().ToLowerInvariant()));
                    if (pType == ShaderPropertyType.Color)
                    {
                        Color c = mat.GetColor(name);
                        sb.Append(",\"value\":").Append(XyJ.Q("#" + ColorUtility.ToHtmlStringRGBA(c)));
                    }
                    else
                    {
                        sb.Append(",\"value\":").Append(XyJ.F(mat.GetFloat(name)));
                    }
                    sb.Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static string MaterialSet(Dictionary<string, object> args)
        {
            var mat = ResolveMaterial(args, out _, out _);
            string prop = XyJ.Str(args, "property").Trim();
            string propType = XyJ.Str(args, "propertyType").Trim().ToLowerInvariant();
            string val = XyJ.Str(args, "value").Trim();
            if (string.IsNullOrEmpty(prop)) return XyJ.Fail("缺少 property 参数。");

            Undo.RecordObject(mat, "MCP 修改材质 " + mat.name);
            string oldVal = "";
            if (propType == "emission_enable" || prop == "_EMISSION")
            {
                oldVal = mat.IsKeywordEnabled("_EMISSION") ? "true" : "false";
                bool on = val.Equals("true", StringComparison.OrdinalIgnoreCase) || val == "1";
                if (on) { mat.EnableKeyword("_EMISSION"); mat.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack; }
                else mat.DisableKeyword("_EMISSION");
            }
            else
            {
                if (!mat.HasProperty(prop)) return XyJ.Fail($"材质 {mat.name} 不包含属性 {prop}。");
                if (propType == "color")
                {
                    if (!TryParseColor(val, out Color nc)) return XyJ.Fail("无效颜色值（支持 #RRGGBBAA 或 r,g,b,a）：" + val);
                    oldVal = "#" + ColorUtility.ToHtmlStringRGBA(mat.GetColor(prop));
                    mat.SetColor(prop, nc);
                    if (prop == "_EmissionColor") { mat.EnableKeyword("_EMISSION"); mat.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack; }
                }
                else if (propType == "tiling" || propType == "offset")
                {
                    var parts = val.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2 ||
                        !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float vx) ||
                        !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float vy))
                        return XyJ.Fail("tiling/offset 格式应为 x,y");
                    Vector2 ov = propType == "tiling" ? mat.GetTextureScale(prop) : mat.GetTextureOffset(prop);
                    oldVal = $"{ov.x:0.##},{ov.y:0.##}";
                    if (propType == "tiling") mat.SetTextureScale(prop, new Vector2(vx, vy));
                    else mat.SetTextureOffset(prop, new Vector2(vx, vy));
                }
                else
                {
                    if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float nf))
                        return XyJ.Fail("无效浮点数值：" + val);
                    oldVal = XyJ.F(mat.GetFloat(prop));
                    mat.SetFloat(prop, nf);
                }
            }
            EditorUtility.SetDirty(mat);
            SceneView.RepaintAll();
            return $"{{\"ok\":true,\"material\":{XyJ.Q(mat.name)},\"property\":{XyJ.Q(prop)},\"old\":{XyJ.Q(oldVal)},\"new\":{XyJ.Q(val)}}}";
        }

        static string MaterialClone(Dictionary<string, object> args)
        {
            var mat = ResolveMaterial(args, out var renderer, out int slot);
            string outDir = "Assets/XYArtWorkbench/Materials";
            EnsureFolder(outDir);
            string safe = string.Concat(mat.name.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
            if (string.IsNullOrEmpty(safe)) safe = "ArtMaterial";
            string dst = AssetDatabase.GenerateUniqueAssetPath($"{outDir}/{safe}_Copy.mat");
            var clone = new Material(mat) { name = Path.GetFileNameWithoutExtension(dst) };
            AssetDatabase.CreateAsset(clone, dst);
            AssetDatabase.SaveAssets();
            if (renderer)
            {
                Undo.RecordObject(renderer, "MCP 替换独立材质");
                var mats = renderer.sharedMaterials;
                mats[slot] = clone;
                renderer.sharedMaterials = mats;
                EditorUtility.SetDirty(renderer);
            }
            return $"{{\"ok\":true,\"clonedPath\":{XyJ.Q(dst)},\"name\":{XyJ.Q(clone.name)}}}";
        }

        static string UiInspect(Dictionary<string, object> args)
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return XyJ.Fail("无活动场景。");
            var canvases = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Canvas>(true)).ToArray();
            var sb = new StringBuilder("{\"ok\":true,\"canvases\":[");
            for (int c = 0; c < canvases.Length; c++)
            {
                if (c > 0) sb.Append(',');
                var cv = canvases[c];
                sb.Append("{\"name\":").Append(XyJ.Q(cv.name))
                  .Append(",\"renderMode\":").Append(XyJ.Q(cv.renderMode.ToString()))
                  .Append(",\"nodes\":[");
                int idx = 0;
                foreach (var t in cv.GetComponentsInChildren<RectTransform>(true).Take(64))
                {
                    if (idx++ > 0) sb.Append(',');
                    sb.Append("{\"name\":").Append(XyJ.Q(t.name))
                      .Append(",\"x\":").Append(XyJ.F(t.anchoredPosition.x))
                      .Append(",\"y\":").Append(XyJ.F(t.anchoredPosition.y))
                      .Append(",\"w\":").Append(XyJ.F(t.rect.width))
                      .Append(",\"h\":").Append(XyJ.F(t.rect.height)).Append('}');
                }
                sb.Append("]}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static string UiCreate(Dictionary<string, object> args)
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return XyJ.Fail("无活动场景。");

            string kind = XyJ.Str(args, "kind");
            if (string.IsNullOrEmpty(kind)) kind = "Panel";
            string name = XyJ.Str(args, "name");
            if (string.IsNullOrEmpty(name)) name = "UI_" + kind;
            string parentName = XyJ.Str(args, "parent");
            string anchor = XyJ.Str(args, "anchor");
            if (string.IsNullOrEmpty(anchor)) anchor = "center";
            float x = XyJ.Float(args, "x", 0f);
            float y = XyJ.Float(args, "y", 0f);
            float w = XyJ.Float(args, "width", 360f);
            float h = XyJ.Float(args, "height", 96f);
            string colorHex = XyJ.Str(args, "color");
            string text = XyJ.Str(args, "text");
            string textColorHex = XyJ.Str(args, "textColor");
            float fontSize = XyJ.Float(args, "fontSize", 28f);
            float alpha = XyJ.Float(args, "alpha", 1f);

            var canvas = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Canvas>(true)).FirstOrDefault();
            if (!canvas)
            {
                var cgo = new GameObject("UI_Canvas");
                SceneManager.MoveGameObjectToScene(cgo, scene);
                Undo.RegisterCreatedObjectUndo(cgo, "MCP 创建 Canvas");
                canvas = cgo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                var scaler = cgo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                cgo.AddComponent<GraphicRaycaster>();
                if (!scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<EventSystem>(true)).Any())
                {
                    var es = new GameObject("EventSystem");
                    SceneManager.MoveGameObjectToScene(es, scene);
                    Undo.RegisterCreatedObjectUndo(es, "MCP 创建 EventSystem");
                    es.AddComponent<EventSystem>();
                    es.AddComponent<StandaloneInputModule>();
                }
            }

            Transform parent = canvas.transform;
            if (!string.IsNullOrWhiteSpace(parentName))
            {
                var found = canvas.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == parentName.Trim());
                if (found) parent = found;
            }

            var go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "MCP 创建 UI " + name);
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            ApplyUiAnchor(rt, anchor);
            rt.anchoredPosition = new Vector2(x, y);
            if (anchor != "stretch")
            {
                rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
                rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, h);
            }
            if (alpha < 0.999f || kind == "Panel")
            {
                var cg = go.AddComponent<CanvasGroup>();
                cg.alpha = Mathf.Clamp01(alpha);
            }

            Color bg = TryParseColor(colorHex, out var pb) ? pb : new Color(0.1f, 0.14f, 0.18f, 0.85f);
            Color fg = TryParseColor(textColorHex, out var pf) ? pf : Color.white;

            if (kind == "Panel" || kind == "Image")
            {
                var img = go.AddComponent<Image>();
                img.color = bg;
            }
            else if (kind == "Text")
            {
                AddUiText(go, string.IsNullOrEmpty(text) ? name : text, fg, fontSize);
            }
            else if (kind == "Button")
            {
                var img = go.AddComponent<Image>();
                img.color = bg;
                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                var lbl = new GameObject("Label", typeof(RectTransform));
                Undo.RegisterCreatedObjectUndo(lbl, "MCP 创建按钮文本");
                lbl.transform.SetParent(go.transform, false);
                var lrt = lbl.GetComponent<RectTransform>();
                ApplyUiAnchor(lrt, "stretch");
                lrt.offsetMin = Vector2.zero;
                lrt.offsetMax = Vector2.zero;
                AddUiText(lbl, string.IsNullOrEmpty(text) ? name : text, fg, fontSize);
            }
            else if (kind == "HorizontalGroup" || kind == "VerticalGroup")
            {
                var img = go.AddComponent<Image>();
                img.color = bg;
                HorizontalOrVerticalLayoutGroup lg = kind == "HorizontalGroup"
                    ? (HorizontalOrVerticalLayoutGroup)go.AddComponent<HorizontalLayoutGroup>()
                    : go.AddComponent<VerticalLayoutGroup>();
                lg.spacing = XyJ.Float(args, "spacing", 12f);
                lg.childAlignment = TextAnchor.MiddleCenter;
            }

            EditorUtility.SetDirty(go);
            return $"{{\"ok\":true,\"created\":{XyJ.Q(go.name)},\"kind\":{XyJ.Q(kind)},\"canvas\":{XyJ.Q(canvas.name)}}}";
        }

        static string SceneLightCamera(Dictionary<string, object> args)
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return XyJ.Fail("无活动场景。");
            var cam = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Camera>(true)).FirstOrDefault();
            var light = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Light>(true))
                .FirstOrDefault(l => l.type == LightType.Directional);

            if (args.ContainsKey("fov") && cam)
            {
                Undo.RecordObject(cam, "MCP 调整主相机 FOV");
                cam.fieldOfView = Mathf.Clamp(XyJ.Float(args, "fov", cam.fieldOfView), 10f, 120f);
                EditorUtility.SetDirty(cam);
            }
            if (args.ContainsKey("intensity") && light)
            {
                Undo.RecordObject(light, "MCP 调整主光强度");
                light.intensity = Mathf.Clamp(XyJ.Float(args, "intensity", light.intensity), 0f, 10f);
                EditorUtility.SetDirty(light);
            }
            if (args.ContainsKey("color") && light && TryParseColor(XyJ.Str(args, "color"), out Color lc))
            {
                Undo.RecordObject(light, "MCP 调整主光颜色");
                light.color = lc;
                EditorUtility.SetDirty(light);
            }

            return $"{{\"ok\":true,\"camera\":{XyJ.Q(cam ? cam.name : "")},\"fov\":{(cam ? XyJ.F(cam.fieldOfView) : "0")},\"light\":{XyJ.Q(light ? light.name : "")},\"intensity\":{(light ? XyJ.F(light.intensity) : "0")},\"lightColor\":{XyJ.Q(light ? "#" + ColorUtility.ToHtmlStringRGB(light.color) : "")}}}";
        }

        static void AddUiText(GameObject go, string content, Color color, float fontSize)
        {
            Type tmpType = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                tmpType = asm.GetType("TMPro.TextMeshProUGUI");
                if (tmpType != null) break;
            }
            if (tmpType != null)
            {
                var comp = go.AddComponent(tmpType);
                if (comp != null)
                {
                    tmpType.GetProperty("text")?.SetValue(comp, content);
                    tmpType.GetProperty("color")?.SetValue(comp, color);
                    tmpType.GetProperty("fontSize")?.SetValue(comp, Mathf.Clamp(fontSize, 10f, 160f));
                    return;
                }
            }
            var txt = go.AddComponent<Text>();
            txt.text = content;
            txt.color = color;
            txt.fontSize = Mathf.Clamp(Mathf.RoundToInt(fontSize), 10, 160);
            txt.alignment = TextAnchor.MiddleCenter;
        }

        static void ApplyUiAnchor(RectTransform rt, string anchor)
        {
            switch ((anchor ?? "center").Trim().ToLowerInvariant())
            {
                case "stretch": rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.pivot = new Vector2(.5f, .5f); break;
                case "top": rt.anchorMin = new Vector2(.5f, 1); rt.anchorMax = new Vector2(.5f, 1); rt.pivot = new Vector2(.5f, 1); break;
                case "bottom": rt.anchorMin = new Vector2(.5f, 0); rt.anchorMax = new Vector2(.5f, 0); rt.pivot = new Vector2(.5f, 0); break;
                case "top-left": rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(0, 1); rt.pivot = new Vector2(0, 1); break;
                case "top-right": rt.anchorMin = new Vector2(1, 1); rt.anchorMax = new Vector2(1, 1); rt.pivot = new Vector2(1, 1); break;
                case "bottom-left": rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(0, 0); rt.pivot = new Vector2(0, 0); break;
                case "bottom-right": rt.anchorMin = new Vector2(1, 0); rt.anchorMax = new Vector2(1, 0); rt.pivot = new Vector2(1, 0); break;
                default: rt.anchorMin = new Vector2(.5f, .5f); rt.anchorMax = new Vector2(.5f, .5f); rt.pivot = new Vector2(.5f, .5f); break;
            }
        }

        static bool TryParseColor(string s, out Color color)
        {
            color = Color.white;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) return ColorUtility.TryParseHtmlString(s, out color);
            var parts = s.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 &&
                float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) &&
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
            {
                float a = 1f;
                if (parts.Length >= 4) float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out a);
                color = new Color(r, g, b, a);
                return true;
            }
            return false;
        }

        static void EnsureFolder(string folder)
        {
            var parts = folder.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }
    }
}
