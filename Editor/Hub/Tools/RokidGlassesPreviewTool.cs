using UnityEditor;
using UnityEngine;
using XY.EditorTools;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "Rokid", "眼镜", "视野", "预览" })]
    public sealed class RokidGlassesPreviewTool : IXYUIToolkitTool
    {
        public string ToolName => "眼镜画面模拟";
        public string Category => "Rokid";
        public string Description => "在 Game 视图叠加模拟视野（青框）和近距安全区（绿框）。适用于透视相机。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("Camera Icon");

        public void OnEnable() { }
        public void OnDisable() { }


        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var root = new ScrollView();
            var card = XYUIToolkit.Card("Game 视图预览");
            root.Add(card);
            card.Add(XYUIToolkit.Text(Description));
            var status = XYUIToolkit.StatusBadge("");
            card.Add(status);
            var warning = XYUIToolkit.HelpBox("当前 Unity 版本无法读取 Game 视图画面范围。", HelpBoxMessageType.Warning);
            card.Add(warning);
            var toggle = XYUIToolkit.PrimaryButton("", () => RokidGlassesPreview.SetEnabled(!RokidGlassesPreview.Enabled));
            card.Add(toggle);
            void Sync()
            {
                bool available = RokidGlassesPreview.Supported;
                bool active = RokidGlassesPreview.Enabled;
                status.text = !available ? "不可用" : active ? "预览已开启" : "预览已关闭";
                status.EnableInClassList("xy-success", available && active);
                warning.style.display = available ? DisplayStyle.None : DisplayStyle.Flex;
                toggle.text = active ? "关闭 Game 视图预览" : "开启 Game 视图预览";
                toggle.SetEnabled(available);
            }
            Sync();
            toggle.clicked += Sync;
            root.schedule.Execute(Sync).Every(500);
            return root;
        }
    }
}
