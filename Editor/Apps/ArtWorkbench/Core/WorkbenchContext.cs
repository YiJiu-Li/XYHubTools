using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 借鉴 AiFamiliar 的 @ 上下文芯片机制：自动感知当前 Unity 选中对象/资源与场景光照/相机状态，
    /// 支持美术一键固定（Pin）上下文，供所有 AI 任务共享。
    /// </summary>
    public sealed class WorkbenchContext
    {
        public GameObject PinnedObject { get; set; }
        public Material PinnedMaterial { get; set; }

        public GameObject ActiveObject => PinnedObject ? PinnedObject : Selection.activeGameObject;

        public Material ActiveMaterial
        {
            get
            {
                if (PinnedMaterial) return PinnedMaterial;
                if (Selection.activeObject is Material m) return m;
                var go = ActiveObject;
                if (go)
                {
                    var r = go.GetComponentInChildren<Renderer>();
                    if (r && r.sharedMaterial) return r.sharedMaterial;
                }
                return null;
            }
        }

        public static string HierarchyPath(Transform t)
        {
            if (!t) return "";
            var stack = new Stack<string>();
            for (var cur = t; cur; cur = cur.parent) stack.Push(cur.name);
            return string.Join("/", stack);
        }

        public string BuildSceneBrief()
        {
            var scene = SceneManager.GetActiveScene();
            var sb = new StringBuilder(512);
            sb.Append("活动场景: ").Append(string.IsNullOrEmpty(scene.name) ? "未命名" : scene.name);
            if (scene.isDirty) sb.Append(" (有未保存改动)");
            sb.AppendLine();

            var cam = LayoutFrame.FindCamera(scene);
            if (cam)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "主相机: {0} pos=({1:0.##},{2:0.##},{3:0.##}) fov={4:0.#} ortho={5}\n",
                    cam.name, cam.transform.position.x, cam.transform.position.y, cam.transform.position.z,
                    cam.fieldOfView, cam.orthographic);
            }

            var lights = scene.IsValid() && scene.isLoaded
                ? scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Light>(true)).Take(4).ToArray()
                : Array.Empty<Light>();
            if (lights.Length > 0)
            {
                sb.Append("灯光: ");
                sb.AppendLine(string.Join("; ", lights.Select(l =>
                    $"{l.name}({l.type}, intensity={l.intensity.ToString("0.##", CultureInfo.InvariantCulture)}, color=#{ColorUtility.ToHtmlStringRGB(l.color)})")));
            }

            var go = ActiveObject;
            if (go)
            {
                var comps = go.GetComponents<Component>().Where(c => c).Select(c => c.GetType().Name).Take(8);
                sb.Append("当前上下文对象: ").Append(HierarchyPath(go.transform))
                    .Append(" [").Append(string.Join(", ", comps)).AppendLine("]");
            }
            var mat = ActiveMaterial;
            if (mat)
            {
                sb.Append("当前上下文材质: ").Append(mat.name)
                    .Append(" (Shader=").Append(mat.shader ? mat.shader.name : "None").AppendLine(")");
            }
            return sb.ToString().Trim();
        }
    }

    [Serializable]
    public sealed class AiTurnEntry
    {
        public string timestamp;
        public string domain;
        public string provider;
        public string prompt;
        public string summary;
        public string diff;
        public bool ok;
    }

    /// <summary>
    /// 本地多轮对话与变更审阅记录：让美术能看见每次 AI 修改摘要并支持自然追问。
    /// </summary>
    public sealed class AiSessionHistory
    {
        public const int MaxEntries = 30;
        public readonly List<AiTurnEntry> Entries = new List<AiTurnEntry>();

        public void Add(string domain, string provider, string prompt, string summary, string diff, bool ok)
        {
            if (Entries.Count >= MaxEntries) Entries.RemoveAt(0);
            Entries.Add(new AiTurnEntry
            {
                timestamp = DateTime.Now.ToString("HH:mm:ss"),
                domain = domain ?? "",
                provider = provider ?? "",
                prompt = prompt ?? "",
                summary = summary ?? "",
                diff = diff ?? "",
                ok = ok
            });
        }

        public void Clear() => Entries.Clear();

        /// <summary>提取同域最近 3 轮成功记录作为追问上下文，避免每轮“失忆”。</summary>
        public string RecentContext(string domain, int maxTurns = 3)
        {
            var recent = Entries.Where(e => e.ok && e.domain == domain).Reverse().Take(maxTurns).Reverse().ToList();
            if (recent.Count == 0) return "";
            var sb = new StringBuilder("最近对话历史（用于理解“再”“刚才”等追问）：\n");
            foreach (var e in recent)
            {
                sb.Append("- 需求: ").Append(Trim(e.prompt, 120))
                  .Append(" -> 结果: ").Append(Trim(e.summary, 140)).AppendLine();
            }
            return sb.ToString();
        }

        static string Trim(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > max ? s.Substring(0, max) + "…" : s;
        }
    }
}
