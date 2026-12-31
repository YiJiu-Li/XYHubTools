using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed class MaterialSlotRef
    {
        public Renderer renderer;
        public int slotIndex;
        public Material material;
        public string displayName;
    }

    public sealed class MaterialPropertyChange
    {
        public string property;
        public string kind; // color | float | range | tiling | offset | emission_enable | shader
        public string oldDisplay;
        public string newDisplay;
        public Color colorValue;
        public float floatValue;
        public Vector2 vec2Value;
        public bool boolValue;
        public string stringValue;
    }

    public sealed class MaterialPatchPlan
    {
        public Material target;
        public string summary;
        public readonly List<MaterialPropertyChange> changes = new List<MaterialPropertyChange>();

        public string BuildDiffText()
        {
            if (changes.Count == 0) return summary;
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(summary)) sb.AppendLine(summary);
            foreach (var c in changes)
                sb.Append("• ").Append(c.property).Append("：").Append(c.oldDisplay).Append(" → ").AppendLine(c.newDisplay);
            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// 模型与材质调参引擎：支持读取 URP/Standard/自定义 Shader 属性、安全克隆独立材质变体、
    /// AI 自然语言材质调色/发光/金属度/透明/溶解参数规划与 Unity Undo 一键应用。
    /// </summary>
    public static class MaterialStudioService
    {
        public const string MaterialsOutput = "Assets/XYArtWorkbench/Materials";

        public static string Schema => @"{
          ""type"":""object"",""additionalProperties"":false,
          ""required"":[""summary"",""changes""],
          ""properties"":{
            ""summary"":{""type"":""string""},
            ""changes"":{""type"":""array"",""items"":{
              ""type"":""object"",""additionalProperties"":false,
              ""required"":[""property"",""type"",""value""],
              ""properties"":{
                ""property"":{""type"":""string""},
                ""type"":{""type"":""string"",""enum"":[""color"",""float"",""tiling"",""offset"",""emission_enable""]},
                ""value"":{""type"":""string""}
              }
            }}
          }}";

        public static List<MaterialSlotRef> CollectMaterials(GameObject root)
        {
            var list = new List<MaterialSlotRef>();
            if (!root) return list;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var r in renderers)
                nameCounts[r.name] = nameCounts.TryGetValue(r.name, out int n) ? n + 1 : 1;

            foreach (var r in renderers)
            {
                var mats = r.sharedMaterials;
                bool dup = nameCounts.TryGetValue(r.name, out int cnt) && cnt > 1;
                string labelName = dup && r.transform.parent && r.transform != root.transform
                    ? $"{r.transform.parent.name}/{r.name}"
                    : r.name;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i]) continue;
                    list.Add(new MaterialSlotRef
                    {
                        renderer = r,
                        slotIndex = i,
                        material = mats[i],
                        displayName = $"{labelName}[{i}] · {mats[i].name}"
                    });
                }
            }
            return list;
        }

        /// <summary>Clone each distinct source once for this scene instance, retaining shared slots inside the model.</summary>
        public static Material[] CloneAllMaterialsOnObject(GameObject root, string outputFolder = null)
        {
            if (!root || EditorUtility.IsPersistent(root) || !root.scene.IsValid() || !root.scene.isLoaded)
                throw new InvalidOperationException("请选择场景中的模型实例，不能直接改 Prefab 或 FBX 原件。");
            string folder = string.IsNullOrWhiteSpace(outputFolder) ? MaterialsOutput : outputFolder.Trim().Replace('\\', '/').TrimEnd('/');
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal) || folder.Split('/').Any(s => s.Length == 0 || s == "." || s == "..") ||
                (folder + "/").StartsWith("Assets/Modules/", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请选择 Assets 下独立的输出目录，不可覆盖业务 Modules。");
            var slots = CollectMaterials(root);
            if (slots.Count == 0) throw new InvalidOperationException("此模型没有可克隆的材质槽。");
            var tx = new WorkbenchAssetTransaction();
            var copies = new Dictionary<Material, Material>();
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
            const string label = "克隆整模型材质"; Undo.SetCurrentGroupName(label);
            try
            {
                tx.EnsureFolder(folder);
                foreach (var source in slots.Select(slot => slot.material).Distinct())
                {
                    string stem = string.Concat(source.name.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
                    if (stem.Length == 0) stem = "Material";
                    string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + stem + "_Copy.mat");
                    tx.Reserve(path);
                    var copy = new Material(source) { name = Path.GetFileNameWithoutExtension(path) };
                    AssetDatabase.CreateAsset(copy, path);
                    tx.Created(path);
                    AssetDatabase.SaveAssetIfDirty(copy);
                    copies.Add(source, copy);
                }
                foreach (var r in slots.Select(slot => slot.renderer).Distinct())
                {
                    Undo.RegisterCompleteObjectUndo(r, label);
                    var m = r.sharedMaterials;
                    for (int i = 0; i < m.Length; i++) if (m[i]) m[i] = copies[m[i]];
                    r.sharedMaterials = m;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                }
                tx.Commit(label); Undo.CollapseUndoOperations(group);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(root.scene);
                NativeTimelineCopilotService.RefreshNativeTimeline();
                return copies.Values.ToArray();
            }
            catch { Undo.RevertAllDownToGroup(group); tx.Rollback(); throw; }
        }

        static readonly string[] MainColorAliases = { "_BaseColor", "_Color", "_TintColor", "_MainColor" };

        public static string FindColorProperty(Material mat)
        {
            if (!mat || !mat.shader) return null;
            var shader = mat.shader;
            // Honour an explicit [MainColor] even when a custom Shader Graph uses a nonstandard reference.
            for (int i = 0; i < shader.GetPropertyCount(); i++)
                if (shader.GetPropertyType(i) == ShaderPropertyType.Color
                    && (shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainColor) != 0)
                    return shader.GetPropertyName(i);
            foreach (var name in MainColorAliases)
            {
                int index = shader.FindPropertyIndex(name);
                if (index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Color) return name;
            }
            return null; // A rim, emission or other effect colour is not necessarily the main colour.
        }

        public static string FindSmoothnessProperty(Material mat)
        {
            if (!mat) return null;
            if (mat.HasProperty("_Smoothness")) return "_Smoothness";
            if (mat.HasProperty("_Glossiness")) return "_Glossiness";
            return null;
        }

        public static string FindMainTexProperty(Material mat)
        {
            if (!mat) return null;
            if (mat.HasProperty("_BaseMap")) return "_BaseMap";
            if (mat.HasProperty("_MainTex")) return "_MainTex";
            return null;
        }

        /// <summary>克隆为独立材质资产并挂载回 Renderer，避免污染工程中其他模型共享的公共材质。</summary>
        public static Material CloneAsIndependent(Renderer renderer, int slotIndex, Material source)
        {
            if (!source) throw new InvalidOperationException("请先选择要克隆的材质。");
            SceneSandboxBuilder.EnsureFolder(MaterialsOutput);
            string safeName = string.Concat(source.name.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
            if (string.IsNullOrEmpty(safeName)) safeName = "ArtMaterial";
            string dstPath = AssetDatabase.GenerateUniqueAssetPath($"{MaterialsOutput}/{safeName}_Copy.mat");
            var clone = new Material(source) { name = Path.GetFileNameWithoutExtension(dstPath) };
            AssetDatabase.CreateAsset(clone, dstPath);
            AssetDatabase.SaveAssets();

            if (renderer != null && slotIndex >= 0)
            {
                Undo.RecordObject(renderer, "替换为独立材质");
                var mats = renderer.sharedMaterials;
                if (slotIndex < mats.Length)
                {
                    mats[slotIndex] = clone;
                    renderer.sharedMaterials = mats;
                    EditorUtility.SetDirty(renderer);
                }
            }
            EditorGUIUtility.PingObject(clone);
            return clone;
        }

        public static string DescribeMaterial(Material mat)
        {
            if (!mat) return "未选中材质";
            var sb = new StringBuilder();
            sb.Append("材质名: ").Append(mat.name)
              .Append(" | Shader: ").Append(mat.shader ? mat.shader.name : "None")
              .Append(" | RenderQueue: ").Append(mat.renderQueue)
              .Append(" | EmissionKeyword: ").Append(mat.IsKeywordEnabled("_EMISSION")).AppendLine();

            if (!mat.shader) return sb.ToString();
            int count = mat.shader.GetPropertyCount();
            sb.AppendLine("可调属性清单：");
            for (int i = 0; i < count && i < 40; i++)
            {
                string name = mat.shader.GetPropertyName(i);
                string desc = mat.shader.GetPropertyDescription(i);
                var pType = mat.shader.GetPropertyType(i);
                if (pType == ShaderPropertyType.Color)
                {
                    Color c = mat.GetColor(name);
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "  - {0} ({1}) [color] = #{2} (r={3:0.##},g={4:0.##},b={5:0.##},a={6:0.##})\n",
                        name, desc, ColorUtility.ToHtmlStringRGBA(c), c.r, c.g, c.b, c.a);
                }
                else if (pType == ShaderPropertyType.Float || pType == ShaderPropertyType.Range)
                {
                    float v = mat.GetFloat(name);
                    string rangeInfo = "";
                    if (pType == ShaderPropertyType.Range)
                    {
                        var lim = mat.shader.GetPropertyRangeLimits(i);
                        rangeInfo = string.Format(CultureInfo.InvariantCulture, " range=[{0:0.##},{1:0.##}]", lim.x, lim.y);
                    }
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "  - {0} ({1}) [float{2}] = {3:0.###}\n", name, desc, rangeInfo, v);
                }
                else if (pType == ShaderPropertyType.Texture && (name == "_BaseMap" || name == "_MainTex"))
                {
                    var sc = mat.GetTextureScale(name);
                    var of = mat.GetTextureOffset(name);
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "  - {0} [tiling/offset] tiling=({1:0.##},{2:0.##}) offset=({3:0.##},{4:0.##})\n",
                        name, sc.x, sc.y, of.x, of.y);
                }
            }
            return sb.ToString();
        }

        public static string BuildAiPrompt(Material mat, string request, string sceneContext, string historyContext = "", bool hasSceneImage = false)
        {
            if (!mat) throw new InvalidOperationException("请先在场景或 Project 中选择带材质的模型。");
            if (string.IsNullOrWhiteSpace(request)) throw new InvalidOperationException("请描述希望调整的材质质感、颜色、自发光或透明度效果。");

            var sb = new StringBuilder(
                "你是 Unity 美术材质调参专家。根据美术描述，只修改下方材质已有属性，严格输出约定 JSON 对象。\n" +
                "规则：\n" +
                "1. property 必须是下方属性清单中存在的真实属性名（如 _BaseColor、_Color、_EmissionColor、_Metallic、_Smoothness、_Cutoff、_Transparency、_DissolveThreshold、_BaseMap）。\n" +
                "2. type 仅限 color / float / tiling / offset / emission_enable。\n" +
                "3. value 统一为字符串格式：\n" +
                "   - color：支持 #RRGGBBAA 或 r,g,b,a（HDR 自发光可用 >1 的浮点，例如 \"0.4,1.8,2.2,1\"）\n" +
                "   - float：数值字符串，例如 \"0.85\"\n" +
                "   - tiling / offset：\"x,y\"，例如 \"2,2\"\n" +
                "   - emission_enable：\"true\" 或 \"false\"（当修改 _EmissionColor 时请一并输出 emission_enable=true）\n" +
                "4. summary 用简短中文说明整体质感调整方向。如无法实现请输出空 changes 并在 summary 说明。\n");
            if (hasSceneImage)
                sb.AppendLine("随附图片是当前相机实时画面，请结合当前场景明暗与色调进行材质匹配。");
            if (!string.IsNullOrEmpty(historyContext)) sb.AppendLine(historyContext);
            if (!string.IsNullOrEmpty(sceneContext)) sb.AppendLine(sceneContext);
            sb.AppendLine(DescribeMaterial(mat));
            sb.Append("美术要求：").Append(request.Trim());
            return sb.ToString();
        }

        public static MaterialPatchPlan ParseAiPlan(Material mat, string json)
        {
            if (!mat) throw new InvalidOperationException("目标材质已失效。");
            var root = ArtJson.ParseObject(ArtJson.ExtractJsonObject(json));
            var plan = new MaterialPatchPlan
            {
                target = mat,
                summary = ArtJson.GetString(root, "summary", "材质参数调整方案")
            };
            var list = ArtJson.GetList(root, "changes");
            if (list == null || list.Count == 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(plan.summary) ? "AI 未给出可应用的材质改动。" : plan.summary);

            foreach (var obj in list)
            {
                if (!(obj is Dictionary<string, object> item)) continue;
                string prop = ArtJson.GetString(item, "property").Trim();
                string type = ArtJson.GetString(item, "type").Trim().ToLowerInvariant();
                string rawVal = ArtJson.GetString(item, "value").Trim();

                if (type == "emission_enable")
                {
                    bool enable = rawVal.Equals("true", StringComparison.OrdinalIgnoreCase) || rawVal == "1";
                    plan.changes.Add(new MaterialPropertyChange
                    {
                        property = "_EMISSION",
                        kind = "emission_enable",
                        boolValue = enable,
                        oldDisplay = mat.IsKeywordEnabled("_EMISSION") ? "开启" : "关闭",
                        newDisplay = enable ? "开启" : "关闭"
                    });
                    continue;
                }

                if (string.IsNullOrEmpty(prop) || !mat.HasProperty(prop)) continue;

                if (type == "color")
                {
                    if (!TryParseColor(rawVal, out Color nc)) continue;
                    Color oc = mat.GetColor(prop);
                    plan.changes.Add(new MaterialPropertyChange
                    {
                        property = prop,
                        kind = "color",
                        colorValue = nc,
                        oldDisplay = FormatColor(oc),
                        newDisplay = FormatColor(nc)
                    });
                }
                else if (type == "float")
                {
                    if (!float.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out float nf)) continue;
                    float of = mat.GetFloat(prop);
                    plan.changes.Add(new MaterialPropertyChange
                    {
                        property = prop,
                        kind = "float",
                        floatValue = nf,
                        oldDisplay = of.ToString("0.###", CultureInfo.InvariantCulture),
                        newDisplay = nf.ToString("0.###", CultureInfo.InvariantCulture)
                    });
                }
                else if (type == "tiling" || type == "offset")
                {
                    if (!TryParseVec2(rawVal, out Vector2 nv)) continue;
                    Vector2 ov = type == "tiling" ? mat.GetTextureScale(prop) : mat.GetTextureOffset(prop);
                    plan.changes.Add(new MaterialPropertyChange
                    {
                        property = prop,
                        kind = type,
                        vec2Value = nv,
                        oldDisplay = $"({ov.x:0.##}, {ov.y:0.##})",
                        newDisplay = $"({nv.x:0.##}, {nv.y:0.##})"
                    });
                }
            }

            if (plan.changes.Count == 0)
                throw new InvalidOperationException("AI 返回的属性名在当前材质的 Shader 中不存在，请检查 Shader 或换一种描述。");
            return plan;
        }

        public static string ApplyPlanWithUndo(MaterialPatchPlan plan)
        {
            if (plan == null || !plan.target) throw new InvalidOperationException("材质方案或目标材质无效。");
            var mat = plan.target;
            Undo.RecordObject(mat, "AI 调整材质 " + mat.name);
            foreach (var c in plan.changes)
            {
                switch (c.kind)
                {
                    case "color":
                        mat.SetColor(c.property, c.colorValue);
                        if (c.property == "_EmissionColor")
                        {
                            mat.EnableKeyword("_EMISSION");
                            mat.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                        }
                        break;
                    case "float":
                        mat.SetFloat(c.property, c.floatValue);
                        break;
                    case "tiling":
                        mat.SetTextureScale(c.property, c.vec2Value);
                        break;
                    case "offset":
                        mat.SetTextureOffset(c.property, c.vec2Value);
                        break;
                    case "emission_enable":
                        if (c.boolValue)
                        {
                            mat.EnableKeyword("_EMISSION");
                            mat.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                        }
                        else mat.DisableKeyword("_EMISSION");
                        break;
                }
            }
            EditorUtility.SetDirty(mat);
            SceneView.RepaintAll();
            return plan.BuildDiffText();
        }

        public static bool TryParseColor(string s, out Color color)
        {
            color = Color.white;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal))
                return ColorUtility.TryParseHtmlString(s, out color);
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

        static bool TryParseVec2(string s, out Vector2 v)
        {
            v = Vector2.one;
            var parts = (s ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
            {
                v = new Vector2(x, y);
                return true;
            }
            return false;
        }

        static string FormatColor(Color c)
        {
            if (c.maxColorComponent > 1.01f)
                return string.Format(CultureInfo.InvariantCulture, "HDR({0:0.##},{1:0.##},{2:0.##},{3:0.##})", c.r, c.g, c.b, c.a);
            return "#" + ColorUtility.ToHtmlStringRGBA(c);
        }
    }
}
