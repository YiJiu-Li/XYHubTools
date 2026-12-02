using UnityEditor;
using UnityEngine;
using XY.EditorTools;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "Rokid", "眼镜", "视野", "预览" })]
    public sealed class RokidGlassesPreviewTool : IXYEditorTool
    {
        public string ToolName => "眼镜画面模拟";
        public string Category => "Rokid";
        public string Description => "在 Game 视图叠加模拟视野（青框）和近距安全区（绿框）。适用于透视相机。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("Camera Icon");

        public void OnEnable() { }
        public void OnDisable() { }

        public void OnGUI(Rect rect)
        {
            GUILayout.BeginArea(rect);
            EditorGUILayout.LabelField(ToolName, EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(Description, MessageType.Info);
            if (!RokidGlassesPreview.Supported)
                EditorGUILayout.HelpBox("当前 Unity 版本无法读取 Game 视图画面范围。", MessageType.Warning);
            using (new EditorGUI.DisabledScope(!RokidGlassesPreview.Supported))
            {
                if (GUILayout.Button(RokidGlassesPreview.Enabled ? "关闭 Game 视图预览" : "开启 Game 视图预览"))
                    RokidGlassesPreview.SetEnabled(!RokidGlassesPreview.Enabled);
            }
            GUILayout.EndArea();
        }
    }
}
