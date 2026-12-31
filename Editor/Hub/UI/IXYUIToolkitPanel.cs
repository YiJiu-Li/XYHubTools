using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    // One panel is owned by one active tool/window; CreateGUI may be called again after reattachment.
    public interface IXYUIToolkitPanel
    {
        void Init();
        VisualElement CreateGUI();
        void Cleanup();
    }

    public interface IXYUIToolkitTool : IXYEditorTool
    {
        VisualElement CreateGUI();
    }

    public abstract class XYUIToolkitToolBase<TPanel> : IXYUIToolkitTool, IXYRepaintHostAware
        where TPanel : class, IXYUIToolkitPanel
    {
        protected internal TPanel Panel { get; private set; }
        private Action repaintHost;
        public abstract string ToolName { get; }
        public abstract string Category { get; }
        public abstract string Description { get; }
        public virtual string DocumentPath => null;
        public virtual Texture2D Icon => null;
        protected abstract TPanel CreatePanel(Action repaint);
        public void SetRepaintHost(Action repaint) => repaintHost = repaint;
        public void OnEnable()
        {
            if (Panel != null) return;
            Panel = CreatePanel(() => repaintHost?.Invoke());
            try { Panel.Init(); }
            catch { try { OnDisable(); } catch { } throw; }
        }
        public void OnDisable()
        {
            var old = Panel;
            Panel = null;
            old?.Cleanup();
        }
        public VisualElement CreateGUI() { OnEnable(); return Panel.CreateGUI(); }
        // Retained views are mounted by their host, not drawn inside a legacy GUI callback.
        public void OnGUI(Rect rect) { }
    }
}
