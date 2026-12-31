using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    // Both the original IXYPanel and the retained IXYUIToolkitPanel are supported.
    public abstract class XYEditorWindowBase<TPanel> : EditorWindow where TPanel : class
    {
        private TPanel panel;
        private Exception error;
        protected abstract TPanel CreatePanel();

        protected virtual void OnEnable()
        {
            try
            {
                panel = CreatePanel();
                if (panel is IXYUIToolkitPanel native) native.Init();
                else if (panel is IXYPanel legacy) legacy.Init();
                else throw new InvalidOperationException("面板未实现受支持的接口。");
            }
            catch (Exception ex) { error = ex; }
        }
        protected virtual void OnDisable()
        {
            try
            {
                if (panel is IXYUIToolkitPanel native) native.Cleanup();
                else if (panel is IXYPanel legacy) legacy.Cleanup();
            }
            finally { panel = null; error = null; }
        }
        public virtual void CreateGUI()
        {
            rootVisualElement.Clear();
            if (!(panel is IXYUIToolkitPanel) && error == null) return;
            var root = XYUIToolkit.CreateRoot();
            rootVisualElement.Add(root);
            if (error == null)
            {
                try { XYUIToolkit.Mount(root, ((IXYUIToolkitPanel)panel).CreateGUI()); return; }
                catch (Exception ex) when (!(ex is ExitGUIException)) { error = ex; }
            }
            root.Add(XYUIToolkit.Error(error, () => { OnDisable(); OnEnable(); CreateGUI(); }));
        }
        protected virtual void OnGUI()
        {
            if (panel is IXYUIToolkitPanel || error != null || !(panel is IXYPanel legacy)) return;
            try { legacy.Draw(position.width); }
            catch (Exception ex) when (!(ex is ExitGUIException))
            {
                if (Event.current.type != EventType.Repaint) return;
                error = ex;
                rootVisualElement.schedule.Execute(CreateGUI);
            }
        }
    }
}
