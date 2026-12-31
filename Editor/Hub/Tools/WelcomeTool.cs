using Framework.XYEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Tools
{
    /// <summary>
    /// 欢迎页工具 —— 展示如何实现 IXYEditorTool
    /// </summary>
    // XYToolAttribute：设置同分类内排序（order:0 最靠前），并附加搜索标签
    [XYTool(order: 0, tags: new[] { "欢迎", "说明", "帮助" })]
    public class WelcomeTool : IXYUIToolkitTool
    {
        public string ToolName => "欢迎";
        public string Category => "关于";
        public string Description => "XY 编辑器工具集使用说明";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("d_UnityLogo");

        public void OnEnable() { }
        public void OnDisable() { }
        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var root = XYUIToolkit.CreateRoot();
            var page = new ScrollView();
            root.Add(page);
            var intro = XYUIToolkit.Card("XY 编辑器工具集");
            intro.Add(XYUIToolkit.Text("按分类浏览已注册的编辑器工具，或输入关键字直达工具。将常用工具加入收藏，就能在下次打开时快速找到。"));
            page.Add(intro);
            var controls = XYUIToolkit.Card("工作区速览");
            controls.Add(XYUIToolkit.Text("拖动分隔线可调整列表宽度；收藏和最近使用位于导航区顶部。"));
            controls.Add(XYUIToolkit.Text("在工具列表中使用 ↑ / ↓ 导航，右键可更改收藏。状态栏显示工具总数和搜索命中数。"));
            controls.Add(XYUIToolkit.Text("支持的工具可弹出为独立窗口，或打开 Markdown 文档。工具加载失败时可复制堆栈并重试。"));
            page.Add(controls);
            var dev = XYUIToolkit.Card("添加自定义工具");
            dev.Add(XYUIToolkit.Text("实现 IXYUIToolkitTool，填写名称、分类及说明，在 CreateGUI 中返回 VisualElement。Hub 会自动发现实现类。XYTool 标签可配置排序和搜索关键词。"));
            var code = new TextField { multiline = true, isReadOnly = true, value =
@"[XYTool(order: 10, tags: new[] { ""贴图"", ""纹理"" })]
public class MyTool : IXYUIToolkitTool
{
    public string ToolName => ""我的工具"";
    public string Category => ""自定义"";
    public string Description => ""工具描述"";
    public string DocumentPath => null;
    public Texture2D Icon => null;
    public void OnEnable() { }
    public void OnDisable() { }
    public void OnGUI(Rect rect) { }
    public VisualElement CreateGUI() => XYUIToolkit.Card(ToolName);
}" };
            code.AddToClassList("xy-doc-code");
            code.AddToClassList("xy-multiline");
            code.style.whiteSpace = WhiteSpace.Normal;
            dev.Add(code);
            page.Add(dev);
            page.Add(XYUIToolkit.HelpBox("快捷键：Alt+E 打开工具集。"));
            return root;
        }
    }
}
