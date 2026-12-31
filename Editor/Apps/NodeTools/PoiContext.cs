using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YZJ
{
    internal static class PoiContext
    {
        [MenuItem("GameObject/XY Tools/复制点位上下文给 AI", false, 1)]
        private static void Copy()
        {
            var selection = Selection.gameObjects;
            if (selection.Length == 0) return;
            var text = new StringBuilder(ReviewTask).AppendLine().AppendLine(ProjectRules).Append(BuildContext(selection));
            text.AppendLine(DefaultTask);
            text.AppendLine("\n## 策划原文");
            EditorGUIUtility.systemCopyBuffer = text.ToString();
        }

        internal const string ProjectRules =
            "## 工程约定\n使用 `$xy-unity-agent`。**点位业务脚本由模块入口或现有加载框架运行时挂载并初始化，重复进入时防止重复挂载。固定的 UI、音视频和交互节点提前在 Prefab 中建好并复用。**\n" +
            "需要核对现场时，通过 XY MCP Bridge 确认目标工程后读取。Skill 或 Bridge 不可用时，依据可访问的源码、Prefab 和文案继续，标明未验证项。\n";

        internal const string ReviewTask =
            "## 本轮交付：点位逻辑需求审核稿（待审核）\n" +
            "先只读核对策划、节点和资源。交付一份独立、离线可编辑的流程 HTML（可改文字、拖动节点、保存副本），并在对话中给出文件链接、简短摘要与关键待决项。\n" +
            "1. 概述玩家目标、进入条件、完成条件；保留原文编号、台词和时长。\n" +
            "2. 按段列清触发条件、提示或媒体、开放操作的时机、成功判定、反馈和下一步；写明适用的失败、重试、中途退出与再次进入逻辑。\n" +
            "3. 对照各段列出所需节点、资源、候选手势模板及依据，注明已核实项；未定规则单列待确认，不自行补成要求。\n" +
            "4. 首页展示全流程与点位标识，重复玩法只画一次并列出轮次差异。分支箭头写清无人操作、最后时刻触发和并行汇合的结果；把原文、工程事实、建议和待确认选择标在对应节点旁。给出可观察的验收条件。提交后停在待审核状态。我的修改意见只用于更新审核稿，更新后再次等我确认。\n" +
            "本次需求、策划原文或附件里的实施措辞都描述待审核的目标。只有在我看到当前稿并在后续消息中明确同意执行后，才能按获批范围实施。" +
            "审核前仅允许在 Unity 工程外生成独立的待审核 HTML。修改意见用于另存新版；不得覆盖用户原稿、修改 Unity 工程或执行点位开发。可读取 xy-unity-agent 的 references/solution-design.md 使用离线模板；无法访问时按上述要求独立生成。\n";

        internal const string DefaultTask =
            "先整理点位方案。读取 xy-unity-agent 下的 references/solution-design.md，沿用策划原文的编号、台词和时长。\n" +
            "逐段写出玩家看到或听到什么、何时可以操作、什么结果算成功、接下来发生什么。纯展示段一句即可。\n" +
            "按玩家动作和预期反馈选已有模板，简述匹配依据。先查指定资源和工程，把仍会改变体验或验收的歧义集中列出，说明不同选择的效果。";

        internal static string BuildContext(GameObject[] selection)
        {
            var selected = new HashSet<GameObject>(selection);
            var text = new StringBuilder("## 工程快照\n");
            foreach (var node in selection)
            {
                // A selected ancestor already includes this subtree.
                var parent = node.transform.parent;
                while (parent && !selected.Contains(parent.gameObject)) parent = parent.parent;
                if (parent) continue;
                text.Append("\n来源 ").AppendLine(FindNodePath.SourcePath(node));
                text.Append("根节点 ").AppendLine(SelectionHelper.GetGameObjectPath(node.transform));
                AppendNode(text, node.transform, 0);
            }
            text.AppendLine("\n以上为复制时的编辑器快照。空引用可能是可选项；修改前请通过 Bridge 或当前源码核实，动态绑定查入口脚本。");
            return text.ToString();
        }

        private static void AppendNode(StringBuilder text, Transform node, int depth)
        {
            string indent = new string(' ', depth * 2);
            text.Append(indent).Append("- ").Append(node.name);
            if (!node.gameObject.activeSelf) text.Append(" [自身未启用]");
            text.AppendLine();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component is Transform) continue;
                text.Append(indent).Append("  · ");
                if (!component)
                {
                    text.AppendLine("Missing Script");
                    continue;
                }
                text.Append(component.GetType().Name);
                if (component is Behaviour behaviour && !behaviour.enabled) text.Append(" [未启用]");
                if (component is MonoBehaviour script)
                {
                    var source = MonoScript.FromMonoBehaviour(script);
                    if (source) text.Append(" (").Append(AssetDatabase.GetAssetPath(source)).Append(')');
                }
                text.AppendLine();
                if (component is MonoBehaviour || component is AudioSource ||
                    component is UnityEngine.Video.VideoPlayer || component is Renderer ||
                    component is MeshFilter || component is Animator)
                    AppendBindings(text, component, indent);
            }
            foreach (Transform child in node) AppendNode(text, child, depth + 1);
        }

        private static void AppendBindings(StringBuilder text, Component component, string indent)
        {
            using (var serialized = new SerializedObject(component))
            {
                var field = serialized.GetIterator();
                var visited = new HashSet<long>();
                bool descend = true;
                while (field.NextVisible(descend))
                {
                    // Only containers can have nested serialized reference fields.
                    descend = field.propertyType == SerializedPropertyType.Generic ||
                              (field.propertyType == SerializedPropertyType.ManagedReference && visited.Add(field.managedReferenceId));
                    if (field.propertyType != SerializedPropertyType.ObjectReference || field.propertyPath == "m_Script")
                        continue;
                    var value = field.objectReferenceValue;
                    string target = value ? ReferencePath(value) :
                        field.objectReferenceInstanceIDValue == 0 ? "未绑定" : "引用丢失";
                    text.Append(indent).Append("    ").Append(field.propertyPath).Append(" → ").AppendLine(target);
                }
            }
        }

        internal static string ReferencePath(Object value)
        {
            var node = value as GameObject;
            if (value is Component component) node = component.gameObject;
            if (node)
                return FindNodePath.SourcePath(node) + " → " + SelectionHelper.GetGameObjectPath(node.transform)
                    + (value is Component ? " (" + value.GetType().Name + ")" : "");
            string path = AssetDatabase.GetAssetPath(value);
            return string.IsNullOrEmpty(path) ? value.name : path + " (" + value.name + ")";
        }
    }
}
