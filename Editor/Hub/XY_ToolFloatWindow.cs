using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    internal class XY_ToolFloatWindow : EditorWindow
    {
        private IXYEditorTool tool;
        private XY_EditorHub hub;
        private VisualElement view;
        private Exception error;
        private Button returnButton;
        [SerializeField] private string toolType;

        internal static XY_ToolFloatWindow Create(IXYEditorTool t, XY_EditorHub owner, VisualElement existing)
        {
            var win = CreateInstance<XY_ToolFloatWindow>();
            win.tool = t;
            win.toolType = t.GetType().AssemblyQualifiedName;
            win.hub = owner;
            win.view = existing;
            win.titleContent = new GUIContent(t.ToolName, t.Icon);
            win.minSize = new Vector2(400, 300);
            win.Bind();
            win.Show();
            return win;
        }

        private void Bind()
        {
            if (tool is IXYRepaintHostAware aware)
                aware.SetRepaintHost(() => { if (this != null) Repaint(); });
        }
        public void CreateGUI()
        {
            rootVisualElement.Clear();
            try
            {
                if (tool == null && !string.IsNullOrEmpty(toolType))
                {
                    var type = Type.GetType(toolType);
                    if (type != null)
                    {
                        tool = (IXYEditorTool)Activator.CreateInstance(type);
                        Bind();
                        tool.OnEnable();
                    }
                }
                if (tool is IXYUIToolkitTool native)
                {
                    var root = XYUIToolkit.CreateRoot();
                    rootVisualElement.Add(root);
                    var header = XYUIToolkit.Element("xy-heading");
                    header.style.flexWrap = Wrap.Wrap;
                    var title = XYUIToolkit.Text(tool.ToolName, "xy-title");
                    title.style.flexGrow = 1;
                    title.style.minWidth = 100;
                    header.Add(title);
                    var actions = XYUIToolkit.Element("xy-heading-actions");
                    if (!string.IsNullOrEmpty(tool.DocumentPath))
                        actions.Add(XYUIToolkit.SecondaryButton("文档", () => XY_MarkdownViewerWindow.Open(tool.ToolName, tool.DocumentPath)));
                    returnButton = XYUIToolkit.SecondaryButton("收回工具集", Close);
                    returnButton.style.display = hub != null ? DisplayStyle.Flex : DisplayStyle.None;
                    actions.Add(returnButton);
                    header.Add(actions);
                    root.Add(header);
                    view ??= native.CreateGUI();
                    XYUIToolkit.Mount(root, view);
                }
            }
            catch (Exception ex) when (!(ex is ExitGUIException)) { ShowError(ex); }
        }
        // Only external pre-Toolkit tools reach this path. Native views never invoke legacy OnGUI.
        private void OnGUI()
        {
            if (tool == null || tool is IXYUIToolkitTool || error != null) return;
            try { XY_HubStyles.EnsureInited(); tool.OnGUI(new Rect(0, 0, position.width, position.height)); }
            catch (Exception ex) when (!(ex is ExitGUIException))
            { if (Event.current.type == EventType.Repaint) ShowError(ex); }
        }
        private void ShowError(Exception ex)
        {
            error = ex;
            rootVisualElement.Clear();
            var root = XYUIToolkit.CreateRoot();
            rootVisualElement.Add(root);
            root.Add(XYUIToolkit.Error(ex, () =>
            {
                error = null;
                view = null;
                CreateGUI();
            }));
        }
        internal void DetachHub()
        {
            hub = null;
            if (returnButton != null) returnButton.style.display = DisplayStyle.None;
        }
        private void OnDestroy()
        {
            view?.RemoveFromHierarchy();
            if (hub != null) hub.OnFloatWindowClosed(tool, view);
            else tool?.OnDisable();
            tool = null;
        }
    }
}
