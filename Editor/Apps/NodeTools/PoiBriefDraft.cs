using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using YZJ;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.Tools
{
    [Serializable]
    internal class BriefReference
    {
        public string globalId;
        public string path;
        [NonSerialized] private Object cached;

        public Object Resolve()
        {
            if (!cached && GlobalObjectId.TryParse(globalId ?? "", out var id))
                cached = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            return cached;
        }

        public void Set(Object obj)
        {
            cached = obj;
            globalId = obj ? GlobalObjectId.GetGlobalObjectIdSlow(obj).ToString() : "";
            path = obj ? PoiContext.ReferencePath(obj) : "";
        }

        public string Describe()
        {
            var obj = Resolve();
            return obj ? PoiContext.ReferencePath(obj) : path;
        }
    }

    // Preserve serialized enum values when importing older drafts.
    internal enum ResourceGroup { 其他资源 = 0, 音频资源, UI资源, 视频资源, 模型资源, 特效资源, 动画资源 }

    [Serializable]
    internal sealed class BriefResource : BriefReference
    {
        public ResourceGroup group;
        public string role;
        public string note;
    }

    [FilePath("Library/XYHub/PoiBrief.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class PoiBriefDraft : ScriptableSingleton<PoiBriefDraft>
    {
        public string audioPaths, uiPaths, videoPaths, templateScriptPaths;
        public string title, script, requirements, resourceNotes;
        public BriefReference root = new BriefReference();
        public List<BriefResource> resources = new List<BriefResource>();
        public bool includeTree = true;
        public void Store() => Save(true);

        internal bool MigrateResources()
        {
            // Earlier releases appended a labelled list to the task. Preserve any later user text.
            bool split = false;
            if (!string.IsNullOrEmpty(requirements) && requirements.Contains("旧草稿资源备注"))
            {
                var lines = new List<string>(requirements.Replace("\r\n", "\n").Split('\n'));
                int pos = lines.IndexOf("旧草稿资源备注");
                if (pos >= 0 && pos + 1 < lines.Count && lines[pos + 1].StartsWith("- "))
                {
                    lines.RemoveAt(pos);
                    while (pos < lines.Count && lines[pos].StartsWith("- "))
                    {
                        resourceNotes = AddLine(resourceNotes, lines[pos]);
                        lines.RemoveAt(pos);
                    }
                    requirements = string.Join("\n", lines).TrimEnd();
                    split = true;
                }
            }
            if (resources.Count == 0) return split;
            var notes = new StringBuilder();
            foreach (var row in resources)
            {
                string path = row.Describe();
                var asset = row.Resolve();
                if (asset && EditorUtility.IsPersistent(asset)) path = AssetDatabase.GetAssetPath(asset);
                bool migrated = !string.IsNullOrWhiteSpace(path);
                if (migrated)
                {
                    switch (row.group)
                    {
                        case ResourceGroup.音频资源: audioPaths = AddLine(audioPaths, path); break;
                        case ResourceGroup.UI资源: uiPaths = AddLine(uiPaths, path); break;
                        case ResourceGroup.视频资源: videoPaths = AddLine(videoPaths, path); break;
                        default: migrated = false; break;
                    }
                }
                if (string.IsNullOrWhiteSpace(row.role) && string.IsNullOrWhiteSpace(row.note)
                    && (migrated || string.IsNullOrEmpty(path))) continue;
                notes.Append("- ").Append(row.group).Append(" ").Append(row.role)
                    .Append(" ").Append(path).Append(" ").AppendLine(row.note);
            }
            if (notes.Length > 0) resourceNotes = AddLine(resourceNotes, notes.ToString().TrimEnd());
            resources.Clear();
            return true;
        }

        private static string AddLine(string existing, string line) =>
            string.IsNullOrEmpty(existing) ? line : existing.TrimEnd() + "\n" + line;

        private static void AppendPaths(StringBuilder text, string label, string paths)
        {
            if (string.IsNullOrWhiteSpace(paths)) return;
            text.Append("### ").AppendLine(label);
            foreach (string line in paths.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string path = line.Trim();
                if (path.Length > 0) text.Append("- ").AppendLine(path);
            }
        }

        public string Build()
        {
            var text = new StringBuilder(PoiContext.ReviewTask).AppendLine().AppendLine("## 点位与本次任务");
            if (!string.IsNullOrWhiteSpace(title)) text.Append("点位：").AppendLine(title);
            var node = root.Resolve() as GameObject;
            if (node || !string.IsNullOrEmpty(root.path))
            {
                text.Append("根节点：").AppendLine(root.Describe());
                if (!node) text.AppendLine("当前无法读取节点，仅附上次记录的路径。");
            }
            if (string.IsNullOrWhiteSpace(requirements)) text.AppendLine(PoiContext.DefaultTask);
            else text.AppendLine("审核稿需覆盖以下需求：").AppendLine(requirements);
            text.AppendLine().AppendLine(PoiContext.ProjectRules);
            text.AppendLine("策划描述玩家体验。保留原文台词、编号和时长，缺少的素材或玩法细节标为待核实。");
            text.AppendLine("\n## 策划原文").AppendLine(script);
            if (!string.IsNullOrWhiteSpace(audioPaths) || !string.IsNullOrWhiteSpace(uiPaths) || !string.IsNullOrWhiteSpace(videoPaths)
                || !string.IsNullOrWhiteSpace(templateScriptPaths))
            {
                text.AppendLine("\n## 优先查找路径");
                text.AppendLine("查找音频、UI、视频或参考模板脚本时，先按对应分类逐条检查下列路径。文件路径直接查看，目录路径连同子目录一起搜索。只有列出的路径中没有合适内容时，再扩大到点位目录和工程其他位置；说明查过的位置，把相似素材列为候选。模板用于对照实现，引用资源须遵守点位资源边界。");
                AppendPaths(text, "音频", audioPaths);
                AppendPaths(text, "UI", uiPaths);
                AppendPaths(text, "视频", videoPaths);
                AppendPaths(text, "模板脚本", templateScriptPaths);
            }
            if (!string.IsNullOrWhiteSpace(resourceNotes))
                text.AppendLine("\n## 资源备注").AppendLine(resourceNotes);
            if (node && includeTree) text.AppendLine().Append(PoiContext.BuildContext(new[] { node }));
            return text.ToString();
        }
    }
}
