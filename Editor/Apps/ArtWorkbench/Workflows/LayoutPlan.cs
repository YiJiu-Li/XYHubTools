using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    [Serializable]
    public class Placement : ISerializationCallbackReceiver
    {
        public ArtItem item;
        public float x = .5f, y = .5f, depth = 1f, size = 1f, yaw;
        public float opacity = 1f;
        public string reason;

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }
        void ISerializationCallbackReceiver.OnAfterDeserialize() { if (opacity == 0) opacity = 1f; }
        public Placement Clone() => (Placement)MemberwiseClone();
    }

    [Serializable]
    public class LayoutPlan
    {
        public string folderGuid, summary;
        public bool byVision;
        public List<Placement> placements = new List<Placement>();

        public LayoutPlan Clone()
        {
            var copy = (LayoutPlan)MemberwiseClone();
            copy.placements = placements.Select(p => p.Clone()).ToList();
            return copy;
        }

        public static string Schema => @"{
          ""type"":""object"",""additionalProperties"":false,""required"":[""summary"",""placements""],
          ""properties"":{
            ""summary"":{""type"":""string""},
            ""placements"":{""type"":""array"",""items"":{
              ""type"":""object"",""additionalProperties"":false,
              ""required"":[""id"",""x"",""y"",""depth"",""size"",""yaw"",""opacity"",""reason""],
              ""properties"":{
                ""id"":{""type"":""integer"",""minimum"":1},
                ""x"":{""type"":""number"",""minimum"":0.02,""maximum"":0.98},
                ""y"":{""type"":""number"",""minimum"":0.02,""maximum"":0.98},
                ""depth"":{""type"":""number"",""minimum"":0.65,""maximum"":1.6},
                ""size"":{""type"":""number"",""minimum"":0.15,""maximum"":3},
                ""yaw"":{""type"":""number"",""minimum"":-180,""maximum"":180},
                ""opacity"":{""type"":""number"",""minimum"":0.05,""maximum"":1},
                ""reason"":{""type"":""string""}
              }
            }}
          }}";

        [Serializable] class Brief { public string context, request; }
        [Serializable] class Candidate { public int id, particles; public string name, kind, hints; public bool fx; public float span; }

        static InvalidOperationException Error(string text) => new InvalidOperationException(text);

        static void Require(ArtCatalog catalog, int limit)
        {
            if (limit < 1 || limit > 24) throw Error("请把本次摆放上限设为 1 到 24。");
            if (catalog == null || string.IsNullOrEmpty(catalog.folderGuid) || catalog.items == null || catalog.items.Count == 0)
                throw Error("请先选择素材文件夹并扫描可用的预制体或模型。");
        }

        static readonly Regex LocalData = new Regex(
            @"(?i)[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|(?:[a-z]:[\\/]|(?:Assets|Packages)[\\/])[^\s,，。;；]*",
            RegexOptions.CultureInvariant);

        static string Plain(string s, int length)
        {
            var clean = LocalData.Replace((s ?? "").Replace('\r', ' ').Replace('\n', ' '), "…").Trim();
            return clean.Length > length ? clean.Substring(0, length) : clean;
        }

        void AppendDraft(StringBuilder prompt, ArtCatalog catalog, int limit)
        {
            Check();
            if (folderGuid != catalog.folderGuid) throw Error("素材目录已改变，请回到原目录微调，或选择「重新搭景」。");
            var entries = new List<string>();
            foreach (var p in placements)
            {
                int index = catalog.items.FindIndex(a => a.guid == p.item.guid && a.hash == p.item.hash);
                if (index < 0) continue;
                entries.Add("{" + string.Format(CultureInfo.InvariantCulture,
                    "\"id\":{0},\"x\":{1:R},\"y\":{2:R},\"depth\":{3:R},\"size\":{4:R},\"yaw\":{5:R},\"opacity\":{6:R}",
                    index + 1, p.x, p.y, p.depth, p.size, p.yaw, p.opacity) + "}");
            }
            if (entries.Count == 0) throw Error("当前草稿的素材都未选中或已变动，请重新勾选素材或重新搭景。");
            if (entries.Count > limit) throw Error($"草稿中有 {entries.Count} 个实例，请提高摆放上限或移除多余实例。");
            prompt.AppendLine("本次在当前草稿上微调。返回调整后的完整清单（含未改动项并保留原顺序），除明确要求增删替换外，保留已有实例及手工微调数值。");
            prompt.Append("当前草稿：[").Append(string.Join(",", entries)).AppendLine("]");
        }

        public static string Prompt(ArtCatalog catalog, string request, string context, int limit,
            bool vision = false, bool hasSceneImage = false, LayoutPlan previous = null, string historyContext = "")
        {
            Require(catalog, limit);
            if (string.IsNullOrWhiteSpace(request) || request.Length > 1500)
                throw Error("请输入不超过 1500 字的场景描述。");
            var sb = new StringBuilder(
                "请以 Unity 场景美术身份从候选素材中筛选并摆放实例。只返回约定的 JSON 对象，禁止返回脚本或路径。" +
                "summary 用简短中文描述构图思路，每个实例的 reason 用一句中文说明选材与摆放位置。" +
                "只能使用候选清单中的原始数字 id，可重复选用，但不同实例中心须错开至少 0.03。" +
                "x、y 是相机画幅坐标（左下 0,0，右上 1,1，范围 0.02–0.98）；depth 为景深倍率 0.65–1.6（1 同层，>1 更远）；" +
                "size 为建议尺寸倍率 0.15–3（默认 1）；yaw 为水平旋转角度 -180–180；opacity 为粒子特效透明度 0.05–1（非特效填 1）。" +
                "优先满足明确数量、方位与留白要求。若素材不匹配，返回空 placements 并在 summary 说明原因。\n");
            if (vision)
            {
                if (hasSceneImage)
                    sb.AppendLine("第 1 张随附图片是当前 Unity 相机实时画面，请先观察现有主体位置、明暗与构图留白，避免遮挡主体。");
                sb.AppendLine((hasSceneImage ? "从第 2 张图开始" : "随附图片") +
                    "为编号素材缩略图图版，每格顶部三位数字是 id，左右为同一素材的两个视角/时刻。请依据真实外形、配色与美术风格选材；特效 yaw 尽量填 0。");
            }
            if (!string.IsNullOrEmpty(historyContext)) sb.AppendLine(historyContext);
            sb.Append("本次完整方案最多 ").Append(limit).AppendLine(" 个实例。候选清单如下：");
            for (int i = 0; i < catalog.items.Count; i++)
            {
                var a = catalog.items[i];
                if (vision)
                {
                    sb.Append("id=").Append(i + 1).Append(' ').Append(Plain(a.name, 32)).Append(a.fx ? " [特效]" : " [模型/预制体]").AppendLine();
                    continue;
                }
                sb.AppendLine(JsonUtility.ToJson(new Candidate
                {
                    id = i + 1,
                    name = Plain(a.name, 64),
                    kind = Plain(a.kind, 20),
                    hints = Plain(a.hints, 80),
                    fx = a.fx,
                    particles = a.particles,
                    span = (float)Math.Round(a.span, 4)
                }));
            }
            previous?.AppendDraft(sb, catalog, limit);
            sb.Append(JsonUtility.ToJson(new Brief { context = Plain(context, 1400), request = Plain(request, 1500) }));
            if (sb.Length > 42000) throw Error("候选清单过长，请选择更具体的素材子文件夹或取消勾选部分素材。");
            return sb.ToString();
        }

        static string Caption(string text, int max)
        {
            if (string.IsNullOrWhiteSpace(text)) return "AI 构图摆放";
            string clean = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            return clean.Length > max ? clean.Substring(0, max) : clean;
        }

        public static LayoutPlan Parse(ArtCatalog catalog, string json, int limit)
        {
            Require(catalog, limit);
            var root = ArtJson.ParseObject(ArtJson.ExtractJsonObject(json));
            string summary = Caption(ArtJson.GetString(root, "summary"), 320);
            var list = ArtJson.GetList(root, "placements");
            if (list == null) throw Error("缺少摆放清单 placements。");
            if (list.Count == 0) throw Error(summary);
            if (list.Count > limit) throw Error($"返回实例数 {list.Count} 超出上限 {limit}。");

            var result = new LayoutPlan { folderGuid = catalog.folderGuid, summary = summary };
            foreach (var obj in list)
            {
                if (!(obj is Dictionary<string, object> p)) throw Error("摆放项格式错误。");
                int id = ArtJson.GetInt(p, "id", 0);
                if (id < 1 || id > catalog.items.Count) throw Error($"素材编号 {id} 不在本次候选清单内。");
                float x = Mathf.Clamp(ArtJson.GetFloat(p, "x", 0.5f), 0.02f, 0.98f);
                float y = Mathf.Clamp(ArtJson.GetFloat(p, "y", 0.5f), 0.02f, 0.98f);
                float depth = Mathf.Clamp(ArtJson.GetFloat(p, "depth", 1f), 0.65f, 1.6f);
                float size = Mathf.Clamp(ArtJson.GetFloat(p, "size", 1f), 0.15f, 3f);
                float yaw = Mathf.Clamp(ArtJson.GetFloat(p, "yaw", 0f), -180f, 180f);
                var item = catalog.items[id - 1];
                float opacity = item.fx ? Mathf.Clamp(ArtJson.GetFloat(p, "opacity", 1f), 0.05f, 1f) : 1f;
                result.placements.Add(new Placement
                {
                    item = item,
                    x = x,
                    y = y,
                    depth = depth,
                    size = size,
                    yaw = yaw,
                    opacity = opacity,
                    reason = Caption(ArtJson.GetString(p, "reason"), 140)
                });
            }
            result.Check();
            return result;
        }

        public void Check()
        {
            if (string.IsNullOrWhiteSpace(folderGuid) || placements == null || placements.Count < 1 || placements.Count > 24)
                throw Error("请先生成或添加 1 到 24 个摆放实例。");
            for (int i = 0; i < placements.Count; i++)
            {
                var p = placements[i];
                if (p?.item == null || string.IsNullOrWhiteSpace(p.item.guid))
                    throw Error("第 " + (i + 1) + " 项缺少已扫描素材，请重新扫描。");
                p.x = Mathf.Clamp(p.x, .02f, .98f);
                p.y = Mathf.Clamp(p.y, .02f, .98f);
                p.depth = Mathf.Clamp(p.depth, .65f, 1.6f);
                p.size = Mathf.Clamp(p.size, .15f, 3f);
                p.yaw = Mathf.Clamp(p.yaw, -180f, 180f);
                p.opacity = p.item.fx ? Mathf.Clamp(p.opacity, .05f, 1f) : 1f;
            }
        }
    }
}
