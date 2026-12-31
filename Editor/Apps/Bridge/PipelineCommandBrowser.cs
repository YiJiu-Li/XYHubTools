using System;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Bridge
{
    internal sealed class PipelineCommandBrowser
    {
        [Serializable] private class Catalog { public Entry[] commands; public string error; }
        [Serializable] private class Entry
        {
            public string name, description, package, schema;
            [NonSerialized] public string originalDescription;
            public string[] tags;
            public Parameter[] parameters;
            public bool mainThreadRequired;
        }
        [Serializable] private class Parameter { public string name, description, type; public bool required; }
        private Entry[] _commands = Array.Empty<Entry>();
        private string[] _tags = new[] { "全部分类" };
        private string _search = "", _selected, _error;
        private int _tag;
        private bool _expanded = true, _loading, _requested;
        private Entry[] _filtered = Array.Empty<Entry>();
        private Foldout _fold;
        private DropdownField _category;
        private ListView _list;
        private Label _summary;
        private HelpBox _warning;
        private Button _refresh;
        private VisualElement _detail;

        internal void ReleaseView()
        {
            _fold = null; _category = null; _list = null; _summary = null;
            _warning = null; _refresh = null; _detail = null;
        }

        internal VisualElement CreateGUI()
        {
            var card = XYUIToolkit.Card();
            _fold = new Foldout { value = _expanded };
            _fold.RegisterValueChangedCallback(e => {
                if (e.target != _fold) return;
                _expanded = e.newValue;
                if (_expanded && !_requested) Refresh();
            });
            card.Add(_fold);
            _fold.Add(XYUIToolkit.Text("查看可用命令及参数，可复制命令名和参数规范。"));
            var toolbar = XYUIToolkit.Row();
            toolbar.style.flexWrap = Wrap.Wrap;
            toolbar.Add(XYUIToolkit.CreateSearchField(_search, q => { _search = q; Refilter(); }));
            _category = new DropdownField(new List<string>(_tags), _tag);
            _category.tooltip = "分类";
            _category.AddToClassList("xy-input");
            _category.RegisterValueChangedCallback(e => { _tag = Math.Max(0, _category.index); Refilter(); });
            toolbar.Add(_category);
            _refresh = XYUIToolkit.SecondaryButton("刷新命令", Refresh);
            toolbar.Add(_refresh);
            _fold.Add(toolbar);
            _warning = XYUIToolkit.HelpBox("", HelpBoxMessageType.Warning);
            _fold.Add(_warning);
            _summary = XYUIToolkit.Text("", "xy-description");
            _fold.Add(_summary);
            _list = new ListView
            {
                selectionType = SelectionType.None,
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                fixedItemHeight = 38,
                makeItem = () => {
                    var row = XYUIToolkit.Element("xy-nav-item");
                    var name = XYUIToolkit.MiniButton("", () => {
                        if (!(row.userData is Entry entry)) return;
                        _selected = entry.name;
                        _list.RefreshItems();
                        ShowDetails();
                    });
                    // Commands are identifiers (often one long word); let the row flow onto
                    // a second line before squeezing the identifier or hiding its suffix.
                    row.style.flexWrap = Wrap.Wrap;
                    row.style.alignItems = Align.FlexStart;
                    name.style.flexShrink = 0;
                    name.style.whiteSpace = WhiteSpace.Normal;
                    var description = XYUIToolkit.Text("", "xy-description");
                    description.style.flexGrow = 1;
                    description.style.flexShrink = 1;
                    description.style.minWidth = 120;
                    description.style.flexBasis = 120;
                    row.Add(name); row.Add(description);
                    return row;
                },
                bindItem = (row, i) => {
                    var entry = _filtered[i];
                    row.userData = entry;
                    row.EnableInClassList("xy-selected", entry.name == _selected);
                    ((Button)row[0]).text = entry.name;
                    ((Button)row[0]).tooltip = entry.name;
                    ((Label)row[1]).text = entry.description;
                }
            };
            _list.style.height = 260;
            _fold.Add(_list);
            _detail = new VisualElement();
            _fold.Add(_detail);
            SyncCatalog();
            if (_expanded && !_requested) Refresh();
            return card;
        }

        private void SyncCatalog()
        {
            if (_fold == null) return;
            _fold.text = $"Pipeline 命令浏览器（{_commands.Length} 个命令）";
            _refresh.text = _loading ? "读取中…" : "刷新命令";
            _refresh.SetEnabled(!_loading);
            _category.choices = new List<string>(_tags);
            _category.SetValueWithoutNotify(_tags[_tag]);
            _warning.text = _error ?? "";
            _warning.style.display = string.IsNullOrEmpty(_error) ? DisplayStyle.None : DisplayStyle.Flex;
            Refilter();
            ShowDetails();
        }

        private void Refilter()
        {
            if (_list == null) return;
            var query = (_search ?? "").Trim();
            _filtered = _commands.Where(c =>
                (_tag == 0 || (c.tags ?? Array.Empty<string>()).Contains(_tags[_tag]))
                && (Contains(c.name, query) || Contains(c.description, query) || Contains(c.originalDescription, query)
                    || (c.tags ?? Array.Empty<string>()).Any(t => Contains(t, query)))).ToArray();
            _list.itemsSource = _filtered;
            _list.style.display = _filtered.Length > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (_filtered.Length > 0 && _list.panel != null) _list.ScrollToItem(0);
            _summary.text = _commands.Length == 0 ? (_loading ? "正在读取 Pipeline 命令…" : "暂无命令，请确认 Pipeline 已启动后刷新。")
                : _filtered.Length == 0 ? "没有匹配的命令。可搜索命令名、中英文功能说明或分类标签。"
                : $"显示 {_filtered.Length} / {_commands.Length}　·　功能说明已中文化";
        }

        private void ShowDetails()
        {
            _detail.Clear();
            var selected = _commands.FirstOrDefault(c => c.name == _selected);
            if (selected == null)
            {
                _detail.Add(XYUIToolkit.Text("点击上方命令名称查看参数。", "xy-description"));
                return;
            }
            var header = XYUIToolkit.Row();
            header.style.flexWrap = Wrap.Wrap;
            header.Add(XYUIToolkit.SectionHeader(selected.name));
            header.Add(XYUIToolkit.MiniButton("复制名称", () => EditorGUIUtility.systemCopyBuffer = selected.name));
            var schema = XYUIToolkit.MiniButton("复制参数 Schema", () => EditorGUIUtility.systemCopyBuffer = selected.schema);
            schema.SetEnabled(!string.IsNullOrEmpty(selected.schema));
            header.Add(schema); _detail.Add(header);
            _detail.Add(XYUIToolkit.Text(selected.description));
            _detail.Add(XYUIToolkit.Text("分类：" + string.Join(" / ", selected.tags ?? Array.Empty<string>()) + "　来源：" + selected.package, "xy-description"));
            var parameters = selected.parameters ?? Array.Empty<Parameter>();
            if (parameters.Length == 0) _detail.Add(XYUIToolkit.Text("无需参数。"));
            foreach (var p in parameters)
            {
                _detail.Add(XYUIToolkit.SectionHeader(p.name + "  ·  " + p.type + (p.required ? "  ·  必填" : "  ·  可选")));
                _detail.Add(XYUIToolkit.Text(p.description));
            }
            if (parameters.Length > 0) _detail.Add(XYUIToolkit.Text("默认值、枚举与约束见“复制参数 Schema”。", "xy-description"));
        }

        private static bool Contains(string value, string query) =>
            (value ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        private async void Refresh()
        {
            if (_loading) return;
            _requested = true;
            _loading = true;
            _error = null;
            SyncCatalog();
            try
            {
                var json = await PipelineSelfTest.RequestJson("/api/commands");
                var catalog = JsonUtility.FromJson<Catalog>(json);
                if (catalog == null || catalog.commands == null || !string.IsNullOrEmpty(catalog.error))
                    throw new Exception(catalog?.error ?? "命令列表格式无效");
                _commands = catalog.commands.Where(c => c != null && !string.IsNullOrEmpty(c.name)).OrderBy(c => c.name).ToArray();
                foreach (var command in _commands)
                {
                    command.originalDescription = command.description;
                    command.description = PipelineCommandDescriptions.Get(command.name, command.description);
                }
                _tags = new[] { "全部分类" }.Concat(_commands.SelectMany(c => c.tags ?? Array.Empty<string>()).Distinct().OrderBy(t => t)).ToArray();
                _tag = 0;
                if (!_commands.Any(c => c.name == _selected)) _selected = null;
            }
            catch (Exception e) { _error = "读取失败：" + e.Message + (_commands.Length > 0 ? "（当前显示上次读取的列表）" : ""); }
            finally
            {
                _loading = false;
                SyncCatalog();
            }
        }
    }
}
