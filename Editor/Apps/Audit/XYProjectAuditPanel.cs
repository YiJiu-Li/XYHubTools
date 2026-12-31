using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Audit
{
    public sealed class XYProjectAuditPanel : IXYUIToolkitPanel
    {
        private static readonly string[] ScopeLabels = { "当前场景 (scene)", "Prefab 规范 (prefab)", "Rokid 点位专项 (rokid)", "工程基础 (project)" };
        private static readonly string[] ScopeValues = { "scene", "prefab", "rokid", "project" };

        private const string PrefScope = "XYAudit_ScopeIdx";
        private const string PrefModule = "XYAudit_ModuleFilter";

        private int _scopeIndex = 2; // 默认 Rokid 点位专项
        private string _moduleFilter = "";
        private string _prefabFilter = "";
        private string _severityFilter = "all"; // all / error / warning
        private AuditRunReport _report;
        private DropdownField _scopeField;
        private TextField _moduleField, _prefabField;
        private VisualElement _moduleRow, _prefabRow, _results;
        private Button _copy, _selectAll;
        private HelpBox _notice;
        private string _status = "";
        private bool _statusIsError;
        private readonly Action _repaint;

        public XYProjectAuditPanel(Action repaint)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _scopeIndex = Mathf.Clamp(EditorPrefs.GetInt(PrefScope, 2), 0, ScopeValues.Length - 1);
            _moduleFilter = EditorPrefs.GetString(PrefModule, "");
        }

        public void RunForAssetPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            _scopeIndex = 2; // rokid
            EditorPrefs.SetInt(PrefScope, _scopeIndex);
            if (assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                _prefabFilter = assetPath;
                _moduleFilter = Path.GetDirectoryName(assetPath)?.Replace('\\', '/') ?? "";
            }
            else
            {
                _prefabFilter = "";
                _moduleFilter = AssetDatabase.IsValidFolder(assetPath)
                    ? assetPath
                    : (Path.GetDirectoryName(assetPath)?.Replace('\\', '/') ?? "");
            }
            EditorPrefs.SetString(PrefModule, _moduleFilter ?? "");
            RunAudit();
        }

        public void Cleanup()
        {
            _results = null; _notice = null; _scopeField = null; _moduleField = _prefabField = null;
            _moduleRow = _prefabRow = null; _copy = _selectAll = null;
            EditorPrefs.SetInt(PrefScope, _scopeIndex);
            EditorPrefs.SetString(PrefModule, _moduleFilter ?? "");
        }

        public VisualElement CreateGUI()
        {
            var root = XYUIToolkit.CreateRoot();
            var page = new ScrollView();
            root.Add(page);
            var card = XYUIToolkit.Card("一键体检 & AI 修复上下文");
            page.Add(card);
            card.Add(XYUIToolkit.Text("共用 Agent~/rules/<pack>/rules.json 进行只读检查。发现问题后可定位对象或资源，勾选所需问题，再复制结构化修复上下文。"));
            _scopeField = new DropdownField("体检范围", new List<string>(ScopeLabels), _scopeIndex);
            _scopeField.AddToClassList("xy-input");
            card.Add(_scopeField);
            _moduleRow = FieldRow(card, "目录 / 点位过滤", _moduleFilter, out _moduleField);
            _moduleRow.Add(XYUIToolkit.SecondaryButton("用当前选中", () =>
            {
                string oldModule = _moduleFilter, oldPrefab = _prefabFilter;
                UseSelectedFolderOrPrefab();
                if (oldModule != _moduleFilter || oldPrefab != _prefabFilter) _report = null;
                UpdateView();
            }));
            _moduleRow.Add(XYUIToolkit.MiniButton("清空", () => _moduleField.value = ""));
            _prefabRow = FieldRow(card, "指定单个 Prefab（可选）", _prefabFilter, out _prefabField);
            _prefabRow.Add(XYUIToolkit.MiniButton("清空", () => _prefabField.value = ""));
            _scopeField.RegisterValueChangedCallback(e => {
                _scopeIndex = _scopeField.index; EditorPrefs.SetInt(PrefScope, _scopeIndex); Invalidate();
            });
            _moduleField.RegisterValueChangedCallback(e => {
                _moduleFilter = e.newValue; EditorPrefs.SetString(PrefModule, _moduleFilter ?? ""); Invalidate();
            });
            _prefabField.RegisterValueChangedCallback(e => { _prefabFilter = e.newValue; Invalidate(); });
            var actions = XYUIToolkit.Row();
            actions.style.flexWrap = Wrap.Wrap;
            actions.Add(XYUIToolkit.PrimaryButton("开始一键体检", RunAudit));
            _copy = XYUIToolkit.SecondaryButton("复制 AI 修复上下文", () => { CopyAiContext(); UpdateNotice(); });
            actions.Add(_copy); card.Add(actions);
            _notice = XYUIToolkit.HelpBox("");
            page.Add(_notice);
            _results = new VisualElement();
            page.Add(_results);
            UpdateView();
            return root;
        }

        private static VisualElement FieldRow(VisualElement parent, string label, string value, out TextField field)
        {
            var row = XYUIToolkit.Row();
            row.style.flexWrap = Wrap.Wrap;
            field = new TextField(label) { value = value };
            field.AddToClassList("xy-input");
            field.style.flexGrow = 1;
            row.Add(field); parent.Add(row);
            return row;
        }

        private void Invalidate()
        {
            _report = null;
            _status = "";
            UpdateView();
        }

        private void UpdateNotice()
        {
            _notice.text = _status ?? "";
            _notice.messageType = _statusIsError ? HelpBoxMessageType.Error : HelpBoxMessageType.Info;
            _notice.style.display = string.IsNullOrEmpty(_status) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void UpdateView()
        {
            if (_results == null) return;
            _scopeField.SetValueWithoutNotify(ScopeLabels[_scopeIndex]);
            _moduleField.SetValueWithoutNotify(_moduleFilter);
            _prefabField.SetValueWithoutNotify(_prefabFilter);
            string scope = ScopeValues[_scopeIndex];
            _moduleRow.style.display = scope == "scene" ? DisplayStyle.None : DisplayStyle.Flex;
            _prefabRow.style.display = scope == "prefab" || scope == "rokid" ? DisplayStyle.Flex : DisplayStyle.None;
            _copy.SetEnabled(_report != null && _report.Findings.Count > 0);
            UpdateNotice();
            RenderResults();
        }

        private void RenderResults()
        {
            _results.Clear();
            _selectAll = null;
            if (_report == null) return;
            int errors = _report.Findings.Count(f => f.Severity == "error");
            int warnings = _report.Findings.Count - errors;
            var header = XYUIToolkit.Card("体检结果");
            header.Add(XYUIToolkit.Text($"范围：{_report.Scope}　目标：{_report.TargetCount}　规则：{_report.RulesEvaluated}"));
            string[] filters = { "all", "error", "warning" };
            header.Add(XYUIToolkit.TabBar(new[] { "全部", $"错误 ({errors})", $"警告 ({warnings})" },
                Array.IndexOf(filters, _severityFilter), i => { _severityFilter = filters[i]; RenderResults(); }));
            _results.Add(header);
            foreach (string w in _report.Warnings) _results.Add(XYUIToolkit.HelpBox(w, HelpBoxMessageType.Warning));
            if (_report.Findings.Count == 0)
            {
                _results.Add(XYUIToolkit.HelpBox($"未发现规则命中项（已评估规则数：{_report.RulesEvaluated}，检查对象/资产：{_report.TargetCount}）。"));
                return;
            }
            _selectAll = XYUIToolkit.MiniButton("", () =>
            {
                bool next = _report.Findings.Any(f => !f.Selected);
                foreach (var f in _report.Findings) f.Selected = next;
                RenderResults();
            });
            header.Add(_selectAll);
            UpdateSelectAll();
            foreach (var item in _report.Findings)
            {
                if (_severityFilter != "all" && !string.Equals(item.Severity, _severityFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                var result = XYUIToolkit.Card();
                var line = XYUIToolkit.Row();
                line.style.flexWrap = Wrap.Wrap;
                var toggle = new Toggle { value = item.Selected, tooltip = "包含在 AI 修复上下文中" };
                toggle.RegisterValueChangedCallback(e => { item.Selected = e.newValue; UpdateSelectAll(); });
                line.Add(toggle);
                bool error = string.Equals(item.Severity, "error", StringComparison.OrdinalIgnoreCase);
                line.Add(XYUIToolkit.StatusBadge(error ? "错误" : "警告", error ? "error" : "warning"));
                var title = XYUIToolkit.Text(item.Title + "  (" + item.RuleId + ")");
                title.style.flexGrow = 1;
                line.Add(title);
                line.Add(XYUIToolkit.MiniButton("定位", () => PingTarget(item)));
                result.Add(line);
                result.Add(XYUIToolkit.Text("目标：" + item.TargetPath, "xy-description"));
                if (!string.IsNullOrEmpty(item.EvidenceText)) result.Add(XYUIToolkit.Text("证据：" + item.EvidenceText));
                if (!string.IsNullOrEmpty(item.FixHint)) result.Add(XYUIToolkit.Text("建议：" + item.FixHint));
                _results.Add(result);
            }
        }

        private void UpdateSelectAll()
        {
            if (_selectAll != null) _selectAll.text = _report.Findings.All(f => f.Selected) ? "全不选" : "全选";
        }

        private void UseSelectedFolderOrPrefab()
        {
            var obj = Selection.activeObject;
            if (obj == null)
            {
                _status = "请先在 Project 窗口选择一个目录或 Prefab。";
                _statusIsError = true;
                return;
            }
            string path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path)) return;
            if (AssetDatabase.IsValidFolder(path))
            {
                _moduleFilter = path;
                _prefabFilter = "";
            }
            else if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                _prefabFilter = path;
                _moduleFilter = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
            }
            else
            {
                _moduleFilter = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
            }
            EditorPrefs.SetString(PrefModule, _moduleFilter ?? "");
            _status = "已填入选中路径：" + (string.IsNullOrEmpty(_prefabFilter) ? _moduleFilter : _prefabFilter);
            _statusIsError = false;
        }

        private void RunAudit()
        {
            try
            {
                string scope = ScopeValues[_scopeIndex];
                _report = null;
                _report = XYAuditRuleEvaluator.Run(scope, _moduleFilter, _prefabFilter);
                _status = !_report.Complete ? $"体检未完成，已检查 {_report.TargetCount}/{_report.CandidateCount}" : $"体检完成（{_report.ExecutedAt}）：共命中 {_report.Findings.Count} 项问题。";
                _statusIsError = !_report.Complete;
            }
            catch (Exception ex)
            {
                _status = "体检失败：" + ex.Message;
                _statusIsError = true;
                Debug.LogException(ex);
            }
            UpdateView();
            _repaint();
        }

        private void CopyAiContext()
        {
            string md = XYAuditRuleEvaluator.BuildAiRepairContext(_report);
            EditorGUIUtility.systemCopyBuffer = md;
            int selected = _report.Findings.Count(f => f.Selected);
            _status = $"已复制 {selected} 项问题的 AI 修复上下文到剪贴板，可直接粘贴到 Codex/AI 对话中处理。";
            _statusIsError = false;
        }

        private static void PingTarget(AuditFindingItem item)
        {
            if (item == null) return;
            if (!string.IsNullOrEmpty(item.ScenePath))
            {
                var scene = SceneManager.GetActiveScene();
                foreach (var root in scene.GetRootGameObjects())
                {
                    var found = FindByHierarchyPath(root.transform, item.ScenePath);
                    if (found != null)
                    {
                        Selection.activeGameObject = found.gameObject;
                        EditorGUIUtility.PingObject(found.gameObject);
                        return;
                    }
                }
            }
            if (!string.IsNullOrEmpty(item.TargetPath) && item.TargetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(item.TargetPath);
                if (asset != null)
                {
                    Selection.activeObject = asset;
                    EditorGUIUtility.PingObject(asset);
                }
            }
        }

        private static Transform FindByHierarchyPath(Transform root, string path)
        {
            if (root.name == path) return root;
            if (!path.StartsWith(root.name + "/", StringComparison.Ordinal)) return null;
            string rest = path.Substring(root.name.Length + 1);
            return root.Find(rest);
        }
    }
}
