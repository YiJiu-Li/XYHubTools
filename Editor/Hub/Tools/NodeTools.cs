using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "AI", "Hierarchy", "Transform", "点位", "路径" })]
    public sealed class NodeTools : IXYEditorTool
    {
        public string ToolName => "节点路径与点位调整";
        public string Category => "Rokid";
        public string Description => "复制节点位置给 AI，在 Transform 检查器调整点位。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("Transform Icon");
        private Vector2 scroll;
        public void OnEnable() { }
        public void OnDisable() { }

        public void OnGUI(Rect rect)
        {
            GUILayout.BeginArea(rect);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("节点路径", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("在 Hierarchy 中选中一个或多个节点，右键选择「导出节点路径」。每个节点复制一行，包含所属场景或 Prefab 路径和完整层级路径。把策划发给 AI 时，可右键点位根节点，选择「复制点位上下文给 AI」，再在末尾贴入策划原文。", MessageType.Info);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("调整点位", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("在 Transform 检查器中，Copy 复制源点位。选择目标后用 PPos 粘贴位置、PRot 粘贴旋转。Local / Global 切换坐标系。", EditorStyles.wordWrappedLabel);
            YZJ.PlayTransformKeeper.Draw(Selection.gameObjects.Select(node => node.transform).ToArray());
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
