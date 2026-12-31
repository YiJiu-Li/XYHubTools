// =======================================================================
//  XY_EditorHub.cs  —— partial 核心（字段 / 生命周期 / 工具发现 / 工具选择）
//  配套文件（均位于 Hub/ 目录，同属 partial class XY_EditorHub）：
//    XY_HubStyles.cs               —— 样式缓存
//    XY_ToolFloatWindow.cs         —— 浮动工具窗口
//    XY_EditorHub.Persistence.cs   —— 收藏 & 最近使用
//    XY_EditorHub.DrawToolbar.cs   —— OnGUI / 工具栏 / 状态栏 / 分隔线
//    XY_EditorHub.DrawList.cs      —— 左侧列表
//    XY_EditorHub.DrawContent.cs   —— 右侧内容区
// =======================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor
{
    // *** XY_HubStyles   → XY_HubStyles.cs
    // *** XY_ToolFloatWindow → XY_ToolFloatWindow.cs

    public partial class XY_EditorHub : EditorWindow
    {
        // -- 尺寸常量 --------------------------------------------------------
        private const float MIN_LIST_W = 150f;
        private const float MAX_LIST_W = 380f;
        private const float DEFAULT_LIST_W = 220f;
        private const float SPLITTER_W = 4f;
        private const float TOOLBAR_H = 40f;
        private const float STATUS_BAR_H = 20f;
        private const float SEARCH_H = 32f;
        private const float ITEM_H = 36f;
        private const float CATEGORY_H = 26f;
        private const float ACCENT_W = 3f;
        private const int RECENT_MAX = 3;

        // -- EditorPrefs 键名 ------------------------------------------------
        private const string PREF_LIST_W = "XYHub_ListWidth";
        private const string PREF_FAVS = "XYHub_Favorites";
        private const string PREF_RECENTS = "XYHub_Recents";
        private const string PREF_FOLDED = "XYHub_FoldedCats";

        // -- 状态 ------------------------------------------------------------
        private List<IXYEditorTool> _allTools = new();
        private Dictionary<string, List<IXYEditorTool>> _grouped = new();

        /// <summary>工具发现时缓存 XYToolAttribute，避免搜索/排序热路径重复反射。</summary>
        private Dictionary<IXYEditorTool, XYToolAttribute> _attrCache = new();
        private HashSet<string> _foldedCats = new();
        private HashSet<string> _favorites = new();
        private List<string> _recents = new();
        private IXYEditorTool _activeTool;
        private string _searchText = "";
        private float _listWidth = DEFAULT_LIST_W;
        private readonly List<IXYEditorTool> _navList = new();
        private readonly Dictionary<IXYEditorTool, XY_ToolFloatWindow> _floatWindows = new();
        private bool IsPopped =>
            _activeTool != null && _floatWindows.TryGetValue(_activeTool, out var w) && w != null;

        private Exception _lastError;

        // -- 入口 ------------------------------------------------------------
        [MenuItem("XY Tools/编辑器工具集 &e")]
        public static void Open()
        {
            var win = GetWindow<XY_EditorHub>(false, "XY 编辑器工具集");
            win.minSize = new Vector2(680, 480);
            win.Show();
        }

        public static TTool OpenAndSelectTool<TTool>() where TTool : class, IXYEditorTool
        {
            var win = GetWindow<XY_EditorHub>(false, "XY 编辑器工具集");
            win.minSize = new Vector2(680, 480);
            win.Show();
            for (int i = 0; i < win._allTools.Count; i++)
            {
                if (win._allTools[i] is TTool matched)
                {
                    win.SelectTool(matched);
                    return matched;
                }
            }
            return null;
        }

        // -- 生命周期 --------------------------------------------------------
        private void OnEnable()
        {
            _listWidth = EditorPrefs.GetFloat(PREF_LIST_W, DEFAULT_LIST_W);
            LoadFavorites();
            LoadRecents();
            LoadFoldedCats();
            DiscoverTools();
            if (_allTools.Count > 0)
                SelectTool(_allTools[0]);
        }

        private void OnDisable()
        {
            ClearActive();
            _activeTool = null;
            foreach (var window in _floatWindows.Values)
                if (window != null) window.DetachHub();
            _floatWindows.Clear();
            EditorPrefs.SetFloat(PREF_LIST_W, _listWidth);
            SaveFavorites();
            SaveRecents();
            SaveFoldedCats();
        }

        private static readonly string[] CategoryOrder =
            { "AI 与服务", "美术与资产", "Rokid 专项", "工程工具", "关于" };

        private static string NormalizeCategory(string raw)
        {
            switch ((raw ?? "").Trim())
            {
                case "AI":
                case "服务":
                    return "AI 与服务";
                case "动画工具":
                case "模型工具":
                case "贴图工具":
                case "资源":
                case "资源管理":
                    return "美术与资产";
                case "Rokid":
                    return "Rokid 专项";
                case "项目工具":
                    return "工程工具";
                case "关于":
                    return "关于";
                default:
                    return string.IsNullOrEmpty(raw) ? "工程工具" : raw.Trim();
            }
        }

        private static int CategoryRank(string cat)
        {
            int idx = Array.IndexOf(CategoryOrder, cat);
            return idx >= 0 ? idx : CategoryOrder.Length;
        }

        // -- 工具发现（TypeCache + XYToolAttribute 排序 + 属性缓存）----------
        private void DiscoverTools()
        {
            _allTools.Clear();
            _grouped.Clear();
            _attrCache.Clear();

            foreach (var t in TypeCache.GetTypesDerivedFrom<IXYEditorTool>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericTypeDefinition)
                    continue;
                try
                {
                    var tool = (IXYEditorTool)Activator.CreateInstance(t);
                    _allTools.Add(tool);
                    _attrCache[tool] =
                        t.GetCustomAttributes(typeof(XYToolAttribute), false).FirstOrDefault()
                        as XYToolAttribute;
                }
                catch { }
            }

            _allTools = _allTools
                .OrderBy(t => CategoryRank(NormalizeCategory(t.Category)))
                .ThenBy(t => NormalizeCategory(t.Category))
                .ThenBy(t => _attrCache.TryGetValue(t, out var a) ? (a?.Order ?? 0) : 0)
                .ThenBy(t => t.ToolName)
                .ToList();

            foreach (var tool in _allTools)
            {
                var cat = NormalizeCategory(tool.Category);
                if (!_grouped.ContainsKey(cat))
                    _grouped[cat] = new List<IXYEditorTool>();
                _grouped[cat].Add(tool);
            }
        }

        // 持久化方法（LoadFavorites / SaveFavorites / LoadRecents / SaveRecents /
        // PushRecent / IsFavorite / ToggleFavorite）已移至 XY_EditorHub.Persistence.cs

        // Retained layout, navigation and content live in the sibling partial classes.
        // DrawList/MatchesFilter/DrawSectionHeader/DrawToolItem/CalcListHeight → XY_EditorHub.DrawList.cs
        // DrawContent/DrawErrorPanel → XY_EditorHub.DrawContent.cs

        private void PopOut()
        {
            if (_activeTool == null || IsPopped) return;
            var existing = retainedView;
            existing?.RemoveFromHierarchy();
            retainedView = null;
            try { _floatWindows[_activeTool] = XY_ToolFloatWindow.Create(_activeTool, this, existing); }
            catch (Exception ex) { retainedView = existing; _lastError = ex; }
            RefreshContent();
        }
        private void DockBack()
        {
            if (_activeTool != null && _floatWindows.TryGetValue(_activeTool, out var win) && win != null) win.Close();
        }
        internal void OnFloatWindowClosed(IXYEditorTool tool, UnityEngine.UIElements.VisualElement view)
        {
            if (tool == null || !_floatWindows.Remove(tool)) return;
            if (_activeTool == tool)
            {
                BindRepaintHost(tool, this);
                retainedView = view;
                RefreshContent();
            }
            else tool.OnDisable();
        }
        private static void BindRepaintHost(IXYEditorTool tool, EditorWindow host)
        {
            if (tool is IXYRepaintHostAware aware)
                aware.SetRepaintHost(() => { if (host != null) host.Repaint(); });
        }
        private void ClearActive()
        {
            retainedView?.RemoveFromHierarchy();
            retainedView = null;
            if (!IsPopped && _activeTool != null) _activeTool.OnDisable();
            _activeTool = null;
            _lastError = null;
        }
        private void SelectTool(IXYEditorTool tool)
        {
            if (tool == null || _activeTool == tool) return;
            ClearActive();
            _activeTool = tool;
            if (!IsPopped)
            {
                BindRepaintHost(tool, this);
                try { tool.OnEnable(); }
                catch (Exception ex) { _lastError = ex; }
            }
            PushRecent(tool);
            RefreshNavigation();
            RefreshContent();
        }
    }
}
