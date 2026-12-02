using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YZJ
{
    internal static class PoiContext
    {
        [MenuItem("GameObject/复制点位上下文给 AI", false, 1)]
        private static void Copy()
        {
            var selection = Selection.gameObjects;
            if (selection.Length == 0) return;
            var text = new StringBuilder(ProjectRules).AppendLine().Append(BuildContext(selection));
            text.AppendLine(DefaultTask);
            text.AppendLine("\n## 策划原文");
            EditorGUIUtility.systemCopyBuffer = text.ToString();
        }

        internal const string ProjectRules =
            "## 工程约定\n使用 `$xy-unity-agent`。**点位业务脚本由模块入口或现有加载框架运行时挂载并初始化，重复进入时防止重复挂载。固定的 UI、音视频和交互节点提前在 Prefab 中建好并复用。**\n" +
            "需要核对现场时，通过 XY MCP Bridge 确认目标工程后读取。Skill 或 Bridge 不可用时，依据可访问的源码、Prefab 和文案继续，标明未验证项。\n";

        internal const string DefaultTask =
            "先梳理玩法和流程。区分明确要求与推测，先查工程，只问会影响体验或造成返工的问题。";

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
