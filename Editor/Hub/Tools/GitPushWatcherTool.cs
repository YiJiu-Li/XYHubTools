// =======================================================================
//  GitPushWatcherTool — 把 Git 推送监听面板注册到 XY_EditorHub
//  XY_EditorHub 通过反射发现所有实现 IXYEditorTool 的类，无需手动注册。
// =======================================================================

using System;
using Framework.XYEditor.GitPushWatcher;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    /// <summary>
    /// Git 推送监听面板的 Hub 适配器。
    /// 工具分类: 项目工具
    /// </summary>
    [XYTool(order: 50, tags: new[] { "Git", "版本控制", "协作", "推送", "监听" })]
    public class GitPushWatcherTool : XYUIToolkitToolBase<GitPushWatcherPanel>
    {
        public override string ToolName => "Git 推送监听";
        public override string Category => "项目工具";
        public override string Description =>
            "监听 Git 远端是否有新推送，并在 Unity 内显示非模态提醒";
        public override string DocumentPath =>
            "Editor/Apps/GitPushWatcher/README.md";
        public override Texture2D Icon => EditorGUIUtility.FindTexture("d_VcsOverlay Icon");

        protected override GitPushWatcherPanel CreatePanel(Action repaint) => new GitPushWatcherPanel();
    }
}
