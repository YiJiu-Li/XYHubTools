using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public static class TimelineAiPlanner
    {
        static readonly string[] Vectors = { "fromPosition", "toPosition", "fromEuler", "toEuler", "fromScale", "toScale" };
        static readonly string[] Captions = { "起点位置", "终点位置", "起点旋转", "终点旋转", "起点缩放", "终点缩放" };
        static readonly string[] Eases = { "缓入缓出", "匀速", "加速", "减速" };
        static readonly string[] Keys = new[] { "start", "duration", "sway", "cycles", "ease", "fromAlpha", "toAlpha" }
            .Concat(Vectors.SelectMany(v => "XYZ".Select(axis => v + axis))).ToArray();

        public static string Schema =>
            "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"message\":{\"type\":\"string\"}," +
            "\"changes\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"additionalProperties\":false," +
            "\"properties\":{\"row\":{\"type\":\"integer\",\"minimum\":1},\"field\":{\"type\":\"string\",\"enum\":[\"" +
            string.Join("\",\"", Keys) + "\"]},\"value\":{\"type\":\"number\"}},\"required\":[\"row\",\"field\",\"value\"]}}}," +
            "\"required\":[\"message\",\"changes\"]}";

        [Serializable] class Line { public int row; public string clip, target, kind; public bool editable; public double start, duration; }
        [Serializable] class Instruction { public string request; }

        static InvalidOperationException Error(string text) => new InvalidOperationException(text);
        static string N(double x) => x.ToString("G7", CultureInfo.InvariantCulture);

        static string CleanName(string input)
        {
            var text = (input ?? "").Replace('\\', '/');
            return text.Substring(text.LastIndexOf('/') + 1).Replace('\r', ' ').Replace('\n', ' ');
        }

        internal static Shot MotionCopy(Shot source)
        {
            var temp = source.Clone();
            if (temp.motion == null && temp.kind == Kind.Animation)
            {
                try { temp.UseKeys(); }
                catch (InvalidOperationException) { }
            }
            return temp;
        }

        static void AppendCameraAxes(StringBuilder prompt, Transform node)
        {
            var cam = node ? node.GetComponentInChildren<Camera>(true) : null;
            if (!cam) return;
            Vector3 Axis(Vector3 world) => node.parent ? node.parent.InverseTransformVector(world) : world;
            prompt.Append(" 镜头局部推进方向=").Append(JsonUtility.ToJson(Axis(cam.transform.forward)))
                .Append("，向右=").Append(JsonUtility.ToJson(Axis(cam.transform.right)))
                .Append("，向上=").Append(JsonUtility.ToJson(Axis(cam.transform.up)));
        }

        public static string Prompt(TimelineBoard plan, int selected, bool all, string request, string historyContext = "")
        {
            if (string.IsNullOrWhiteSpace(request)) throw Error("请先填写动画或时间轴调整要求。");
            if (plan == null || plan.rows.Count == 0) throw Error("当前时间轴没有片段，请先添加片段或读取场景导演。");
            if (!all && (selected < 0 || selected >= plan.rows.Count || !plan.rows[selected].Timed))
                throw Error("请先选中一个可编辑的片段。");

            var p = new StringBuilder(
                "你只负责把美术要求转为精确的 Unity Timeline 参数改动。只返回约定的 JSON 对象。" +
                "message 为简短中文说明，changes 每项含 row、field、value。" +
                "row 为列表中的原始行号，不可重新编号。value 必须是最终绝对数值，不是增量。" +
                "start、duration 单位秒，不得越过总时长。相对调整（如“再慢一点”“推近幅度减半”）请基于下方当前草稿值计算。" +
                "Transform 动作字段：fromPosition/toPosition/fromEuler/toEuler/fromScale/toScale + X/Y/Z；sway 为局部 X 横摆幅度，cycles 为往返次数 1–16；ease 取 0 缓入缓出、1 匀速、2 加速、3 减速。" +
                "UI CanvasGroup 淡入淡出或材质浮点动画使用 fromAlpha、toAlpha（通常 0–1）。" +
                "显隐、音频、特效片段仅支持修改 start 和 duration。如需求模糊或不可行，输出空 changes 并在 message 中说明。\n");

            if (!string.IsNullOrEmpty(historyContext)) p.AppendLine(historyContext);

            p.Append("总长=").Append(N(plan.length)).Append(" 秒，fps=").Append(N(plan.fps))
                .Append("，当前行=").Append(selected + 1).AppendLine(all ? "，范围为所有可编辑片段。" : "，仅限当前行。");

            for (int i = 0; i < plan.rows.Count; i++)
            {
                var s = plan.rows[i];
                if (s.removed || (!all && i != selected) || (all && !s.Timed)) continue;
                var line = new Line
                {
                    row = i + 1,
                    clip = CleanName(s.Title),
                    target = s.target ? CleanName(s.target.name) : "",
                    kind = s.Caption,
                    editable = s.Timed && (s.target || s.kind == Kind.Audio),
                    start = s.start,
                    duration = s.duration
                };
                p.Append(JsonUtility.ToJson(line));
                if (line.editable && s.kind == Kind.Animation)
                {
                    var temp = MotionCopy(s);
                    if (temp.motion != null)
                    {
                        p.Append(" motion=").Append(JsonUtility.ToJson(temp.motion));
                        AppendCameraAxes(p, temp.Animated);
                    }
                }
                p.AppendLine();
            }
            return p.Append("美术要求=").Append(JsonUtility.ToJson(new Instruction { request = request })).ToString();
        }

        public static TimelineBoard Apply(TimelineBoard source, int selected, bool all, string json, out string message, out string diff, out int first)
        {
            first = -1;
            diff = "";
            if (source == null || source.rows.Count == 0) throw Error("请先读取时间轴。");
            var root = ArtJson.ParseObject(ArtJson.ExtractJsonObject(json));
            message = ArtJson.GetString(root, "message", "已更新参数");
            var changesList = ArtJson.GetList(root, "changes");
            if (changesList == null || changesList.Count == 0)
                throw Error(string.IsNullOrWhiteSpace(message) ? "没有可应用的改动，请具体说明目标和数值。" : message);

            var result = source.Clone();
            var seen = new HashSet<string>();
            var grouped = new Dictionary<int, List<(string field, double value)>>();
            foreach (var item in changesList)
            {
                if (!(item is Dictionary<string, object> edit)) throw Error("AI 返回的修改项格式不正确。");
                int rowNum = ArtJson.GetInt(edit, "row", 0);
                string field = ArtJson.GetString(edit, "field", "");
                if (!ArtJson.TryGetDouble(edit, "value", out double val)) throw Error("AI 返回了非数值参数。");
                if (!Keys.Contains(field) || !seen.Add(rowNum + "." + field))
                    throw Error("AI 返回了未知或重复的参数字段：" + field);
                if (!grouped.TryGetValue(rowNum, out var list))
                {
                    list = new List<(string, double)>();
                    grouped[rowNum] = list;
                }
                list.Add((field, val));
            }

            var lines = new List<string>();
            foreach (var kv in grouped.OrderBy(k => k.Key))
            {
                int i = kv.Key - 1;
                if (i < 0 || i >= result.rows.Count || (!all && i != selected))
                    throw Error($"AI 指定的第 {kv.Key} 行超出可编辑范围。");
                var shot = result.rows[i];
                if (!shot.Timed) throw Error($"第 {kv.Key} 行已锁定或受保护。");

                var changes = new List<string>();
                Shot keys = null;
                bool changedKeys = false;

                foreach (var (field, v) in kv.Value)
                {
                    if (field == "start" || field == "duration")
                    {
                        if (v < 0 || v > source.length + .0001 || !(source.fps > 0))
                            throw Error("时间参数超出当前时间轴总长。");
                        double value = Math.Round(v * source.fps, MidpointRounding.AwayFromZero) / source.fps;
                        bool isStart = field == "start";
                        double before = isStart ? shot.start : shot.duration;
                        if (Math.Abs(before - value) < .000001) continue;
                        if (isStart) shot.start = value; else shot.duration = value;
                        changes.Add((isStart ? "起点 " : "时长 ") + N(before) + " → " + N(value) + " 秒");
                        continue;
                    }
                    if (shot.kind != Kind.Animation)
                        throw Error($"{shot.Caption} 片段仅支持调整起止时间。");
                    if (keys == null)
                    {
                        keys = shot.Clone();
                        if (keys.motion == null) keys.UseKeys();
                    }
                    string change = SetMotionField(keys.motion, field, (float)v, v);
                    if (change != null) { changedKeys = true; changes.Add(change); }
                }
                if (changes.Count == 0) continue;
                if (changedKeys)
                {
                    shot.motion = keys.motion;
                    shot.path = keys.path;
                    shot.replacement = null;
                }
                if (first < 0) first = i;
                lines.Add("第 " + kv.Key + " 行 " + CleanName(shot.label) + "：" + string.Join("，", changes));
            }

            if (first < 0) throw Error("参数与当前草稿一致，无需更新。");
            result.Check(allowEmpty: false, requireSavedScene: false);
            diff = string.Join("\n", lines);
            return result;
        }

        static string SetMotionField(MotionSpec m, string field, float value, double exact)
        {
            if (field == "fromAlpha" || field == "toAlpha")
            {
                bool isFrom = field == "fromAlpha";
                float old = isFrom ? m.fromAlpha : m.toAlpha;
                if (Mathf.Approximately(old, value)) return null;
                if (isFrom) m.fromAlpha = value; else m.toAlpha = value;
                return (isFrom ? "起始值 " : "结束值 ") + N(old) + " → " + N(value);
            }
            if (field == "ease" || field == "cycles")
            {
                bool ease = field == "ease";
                if (Math.Truncate(exact) != exact || (ease ? exact < 0 || exact > 3 : exact < 1 || exact > 16))
                    throw Error(ease ? "缓动编号须为 0 至 3 的整数。" : "摆动次数须为 1 至 16 的整数。");
                int old = ease ? (int)m.easing : m.cycles, v = (int)exact;
                if (old == v) return null;
                if (ease) { m.easing = (EaseKind)v; return "缓动 " + Eases[old] + " → " + Eases[v]; }
                m.cycles = v;
                m.move = true;
                return "摆动次数 " + old + " → " + v;
            }
            if (field == "sway")
            {
                float old = m.sway;
                if (Mathf.Approximately(old, value)) return null;
                m.sway = value;
                m.move = true;
                return "横摆幅度 " + N(old) + " → " + N(value);
            }

            int k = Array.IndexOf(Keys, field) - 7;
            if (k < 0) return null;
            int slot = k / 3, axis = k % 3;
            var data = new[] { m.fromPosition, m.toPosition, m.fromEuler, m.toEuler, m.fromScale, m.toScale };
            float before = data[slot][axis];
            bool active = slot < 2 ? m.move : slot < 4 ? m.rotate : m.scale;
            if (Mathf.Approximately(before, value) && active) return null;
            data[slot][axis] = value;
            if (slot < 2) { m.move = true; m.fromPosition = data[0]; m.toPosition = data[1]; }
            else if (slot < 4) { m.rotate = true; m.fromEuler = data[2]; m.toEuler = data[3]; }
            else { m.scale = true; m.fromScale = data[4]; m.toScale = data[5]; }
            return Captions[slot] + " " + "XYZ"[axis] + " " + (active ? N(before) : "未启用") + " → " + N(value);
        }
    }
}
