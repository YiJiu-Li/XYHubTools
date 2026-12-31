using System;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 注册进 XY_EditorHub 的 AI 美术工作台工具（位于 AI 分组）。
    /// 支持 Hub 内嵌与 Hub 统一的浮动窗口入口。
    /// </summary>
    [XYTool(order: 1, tags: new[] { "AI", "美术", "工作台", "Timeline", "动画", "材质", "模型", "UI", "搭景", "素材", "视觉" })]
    public sealed class ArtWorkbenchTool : XYUIToolkitToolBase<ArtWorkbenchPanel>
    {
        public override string ToolName => "AI 美术工作台";
        public override string Category => "AI";
        public override string Description => "流程模板、FBX 拆分、NPC 机位与原生 Timeline 编排";
        public override string DocumentPath => "Editor/Apps/ArtWorkbench/README.md";
        public override Texture2D Icon => EditorGUIUtility.FindTexture("d_SceneViewFx");

        protected override ArtWorkbenchPanel CreatePanel(Action repaint)
            => new ArtWorkbenchPanel(repaint, isStandalone: false);
    }

    /// <summary>保留独立宽屏窗口类型供兼容调用；用户入口由 Hub 统一管理。</summary>
    public sealed class ArtWorkbenchWindow : EditorWindow
    {
        private ArtWorkbenchPanel _panel;

        public static ArtWorkbenchWindow Open()
        {
            var win = GetWindow<ArtWorkbenchWindow>(false, "XY AI 美术工作台");
            win.minSize = new Vector2(400, 400);
            win.Show();
            win.Focus();
            return win;
        }

        private void OnEnable()
        {
            minSize = new Vector2(400, 400);
            _panel = new ArtWorkbenchPanel(Repaint, isStandalone: true);
            _panel.Init();
        }

        private void OnDisable()
        {
            _panel?.Cleanup();
            _panel = null;
        }

        private void OnFocus()
        {
            _panel?.OnHostFocus();
        }

        public void CreateGUI()
        {
            if (_panel == null) OnEnable();
            rootVisualElement.Clear();
            rootVisualElement.Add(_panel.CreateGUI());
        }
    }
}
