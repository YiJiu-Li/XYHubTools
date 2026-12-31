using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    public partial class XY_EditorHub
    {
        private bool _showRecents;

        private bool MatchesFilter(IXYEditorTool tool, string filter)
        {
            bool Match(string value) => value?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            return string.IsNullOrEmpty(filter)
                || Match(tool.ToolName)
                || Match(tool.Category)
                || Match(NormalizeCategory(tool.Category))
                || Match(tool.Description)
                || (_attrCache.TryGetValue(tool, out var a) && a?.Tags?.Any(Match) == true);
        }

        private static Texture2D ResolveToolIcon(IXYEditorTool tool)
        {
            if (tool?.Icon != null) return tool.Icon;
            string cat = NormalizeCategory(tool?.Category);
            string name = cat == "AI 与服务" ? "d_UnityEditor.ConsoleWindow"
                : cat == "美术与资产" ? "d_Material Icon"
                : cat == "Rokid 专项" ? "d_Prefab Icon"
                : cat == "关于" ? "d_console.infoicon.sml"
                : "d_CustomTool";
            return EditorGUIUtility.FindTexture(name) ?? EditorGUIUtility.FindTexture("d_UnityEditor.InspectorWindow");
        }

        private void RefreshNavigation()
        {
            if (navigation == null || footer == null) return;
            navigation.Clear();
            _navList.Clear();
            string filter = (_searchText ?? "").Trim();
            var matches = _allTools.Where(t => MatchesFilter(t, filter)).ToList();

            if (filter.Length == 0)
            {
                AddGroup("收藏", matches.Where(IsFavorite), null, highlightActive: false, defaultExpanded: true);
                var recent = _recents.Select(id => matches.Find(t => t.GetType().FullName == id)).Where(t => t != null);
                AddGroup("最近使用", recent, "__recents__", highlightActive: false, defaultExpanded: _showRecents);
            }

            foreach (var kv in _grouped)
                AddGroup(kv.Key, kv.Value.Where(t => MatchesFilter(t, filter)), kv.Key, highlightActive: true, defaultExpanded: true);

            if (matches.Count == 0)
                navigation.Add(XYUIToolkit.EmptyState("没有匹配的工具", "试试工具名或分类。"));

            footer.text = filter.Length == 0
                ? $"共 {_allTools.Count} 个工具  ·  {_grouped.Count} 个分组"
                : $"搜索到 {matches.Count} / {_allTools.Count} 个工具";
        }

        private void AddGroup(string title, IEnumerable<IXYEditorTool> entries, string category, bool highlightActive, bool defaultExpanded)
        {
            var tools = entries.ToList();
            if (tools.Count == 0) return;
            bool searching = !string.IsNullOrWhiteSpace(_searchText);
            var group = new Foldout { text = $"{title} ({tools.Count})" };
            group.AddToClassList("xy-nav-group");

            bool expanded = searching
                || (category == "__recents__" ? _showRecents : category == null ? defaultExpanded : !_foldedCats.Contains(category));
            group.SetValueWithoutNotify(expanded);
            group.RegisterValueChangedCallback(e =>
            {
                if (e.target != group) return;
                if (category == "__recents__")
                {
                    _showRecents = e.newValue;
                }
                else if (category != null && !searching)
                {
                    if (e.newValue) _foldedCats.Remove(category); else _foldedCats.Add(category);
                    SaveFoldedCats();
                }
                RebuildKeyboardList();
            });
            navigation.Add(group);

            foreach (var tool in tools)
            {
                var row = XYUIToolkit.Element("xy-nav-item");
                row.userData = tool;
                row.EnableInClassList("xy-selected", highlightActive && tool == _activeTool);

                var icon = ResolveToolIcon(tool);
                var image = new Image { image = icon, pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
                image.AddToClassList("xy-icon");
                row.Add(image);

                var button = new Button(() => SelectTool(tool)) { text = tool.ToolName, tooltip = tool.Description };
                button.AddToClassList("xy-nav-button");
                row.Add(button);

                if (IsFavorite(tool))
                {
                    var star = XYUIToolkit.Text("★", "xy-nav-star");
                    star.pickingMode = PickingMode.Ignore;
                    row.Add(star);
                }

                row.AddManipulator(new ContextualMenuManipulator(e =>
                    e.menu.AppendAction(IsFavorite(tool) ? "取消收藏" : "加入收藏",
                        _ => { ToggleFavorite(tool); RefreshNavigation(); RefreshContent(); })));
                group.Add(row);
                if (expanded && !_navList.Contains(tool)) _navList.Add(tool);
            }
        }

        private void RebuildKeyboardList()
        {
            _navList.Clear();
            foreach (var child in navigation.contentContainer.Children())
                if (child is Foldout group && group.value)
                    foreach (var row in group.contentContainer.Children())
                        if (row.userData is IXYEditorTool t && !_navList.Contains(t)) _navList.Add(t);
        }
    }
}
