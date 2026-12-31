using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    public partial class XY_EditorHub
    {
        private ScrollView navigation;
        private VisualElement workspace;
        private Label footer;
        private VisualElement retainedView;

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var root = XYUIToolkit.CreateRoot();
            rootVisualElement.Add(root);

            var split = new TwoPaneSplitView(0, Mathf.Clamp(_listWidth, MIN_LIST_W, MAX_LIST_W), TwoPaneSplitViewOrientation.Horizontal);
            split.name = "xy-hub-split";
            split.style.flexGrow = 1;
            split.style.minHeight = 0;
            root.Add(split);

            var sidebar = XYUIToolkit.Element("xy-sidebar");
            sidebar.style.minWidth = MIN_LIST_W;
            sidebar.style.maxWidth = MAX_LIST_W;
            sidebar.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.newRect.width >= MIN_LIST_W && e.newRect.width <= MAX_LIST_W)
                    _listWidth = e.newRect.width;
            });

            var navHeader = XYUIToolkit.Element("xy-nav-header");
            var search = XYUIToolkit.CreateSearchField(_searchText, s => { _searchText = s; RefreshNavigation(); });
            search.name = "xy-tool-search";
            search.tooltip = "搜索工具名称、分类、说明或标签";
            navHeader.Add(search);
            var refresh = XYUIToolkit.MiniButton("↻", RefreshRegistry);
            refresh.AddToClassList("xy-nav-refresh");
            refresh.tooltip = "重新扫描已注册工具";
            navHeader.Add(refresh);
            sidebar.Add(navHeader);

            navigation = new ScrollView(ScrollViewMode.Vertical);
            navigation.name = "xy-navigation";
            navigation.focusable = true;
            navigation.AddToClassList("xy-navigation");
            navigation.RegisterCallback<KeyDownEvent>(e =>
            {
                int step = e.keyCode == KeyCode.DownArrow ? 1 : e.keyCode == KeyCode.UpArrow ? -1 : 0;
                if (step == 0 || _navList.Count == 0) return;
                SelectTool(_navList[Mathf.Clamp(_navList.IndexOf(_activeTool) + step, 0, _navList.Count - 1)]);
                navigation.Focus();
                e.StopPropagation();
            });
            sidebar.Add(navigation);
            split.Add(sidebar);

            workspace = XYUIToolkit.Element("xy-workspace");
            split.Add(workspace);

            footer = XYUIToolkit.Text("", "xy-footer");
            root.Add(footer);
            RefreshNavigation();
            RefreshContent();
        }

        private void RefreshRegistry()
        {
            foreach (var w in _floatWindows.Values.ToArray()) if (w != null) w.Close();
            var previous = _activeTool?.GetType();
            ClearActive();
            DiscoverTools();
            var target = _allTools.Find(x => x.GetType() == previous) ?? _allTools.FirstOrDefault();
            if (target != null) SelectTool(target);
            else { RefreshNavigation(); RefreshContent(); }
        }
    }
}
