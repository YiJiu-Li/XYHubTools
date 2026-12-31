using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    public partial class XY_EditorHub
    {
        private void RefreshContent()
        {
            if (workspace == null) return;
            workspace.Clear();
            var tool = _activeTool;
            if (tool == null) { workspace.Add(XYUIToolkit.Text("请在左侧选择工具")); return; }
            try
            {
                var heading = XYUIToolkit.Element("xy-heading");
                heading.style.flexWrap = Wrap.Wrap;
                var summary = new VisualElement();
                summary.style.flexGrow = 1;
                summary.style.flexShrink = 1;
                summary.style.minWidth = 132;
                summary.Add(XYUIToolkit.Text(tool.ToolName, "xy-title"));
                if (!string.IsNullOrWhiteSpace(tool.Description))
                    summary.Add(XYUIToolkit.Text(tool.Description, "xy-description"));
                heading.Add(summary);
                var actions = XYUIToolkit.Element("xy-heading-actions");
                var favorite = XYUIToolkit.SecondaryButton(IsFavorite(tool) ? "★ 已收藏" : "☆ 收藏", () =>
                { ToggleFavorite(tool); RefreshNavigation(); RefreshContent(); });
                favorite.tooltip = IsFavorite(tool) ? "取消收藏" : "加入收藏";
                actions.Add(favorite);
                if (!string.IsNullOrEmpty(tool.DocumentPath))
                {
                    var docs = XYUIToolkit.SecondaryButton("文档", () => XY_MarkdownViewerWindow.Open(tool.ToolName, tool.DocumentPath));
                    docs.tooltip = "查看此工具的使用说明";
                    actions.Add(docs);
                }
                var detach = XYUIToolkit.SecondaryButton(IsPopped ? "收回" : "独立窗口", () =>
                { if (IsPopped) DockBack(); else PopOut(); });
                detach.tooltip = IsPopped ? "将此工具收回工具集" : "在独立窗口打开此工具";
                actions.Add(detach);
                heading.Add(actions);
                workspace.Add(heading);
                if (_lastError != null) { workspace.Add(XYUIToolkit.Error(_lastError, RetryActive)); return; }
                if (IsPopped)
                {
                    var card = XYUIToolkit.Card("工具已在独立窗口中打开");
                    card.Add(XYUIToolkit.SecondaryButton("返回工具集", DockBack));
                    workspace.Add(card);
                }
                else if (tool is IXYUIToolkitTool native)
                {
                    retainedView ??= native.CreateGUI();
                    XYUIToolkit.Mount(workspace, retainedView);
                }
                else
                {
                    // External IXYEditorTool compatibility: run the original GUI in its own editor window.
                    // Built-in migrations never use a wrapper around legacy IMGUI.
                    var card = XYUIToolkit.Card("此扩展使用旧版编辑器界面");
                    card.Add(XYUIToolkit.PrimaryButton("在兼容窗口中打开", PopOut));
                    workspace.Add(card);
                }
            }
            catch (Exception ex) when (!(ex is ExitGUIException))
            {
                _lastError = ex;
                workspace.Add(XYUIToolkit.Error(ex, RetryActive));
            }
        }
        private void RetryActive()
        {
            _lastError = null;
            retainedView = null;
            if (!IsPopped && _activeTool != null)
            {
                try { _activeTool.OnDisable(); _activeTool.OnEnable(); }
                catch (Exception e) { _lastError = e; }
            }
            RefreshContent();
        }
    }
}
