using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.Audit
{
    public sealed class XYProjectAuditPanel : IXYPanel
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
        private Vector2 _scroll;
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
            EditorPrefs.SetInt(PrefScope, _scopeIndex);
            EditorPrefs.SetString(PrefModule, _moduleFilter ?? "");
        }

        public void Draw(float containerWidth)
        {
            GUILayout.Space(8);
            EditorGUILayout.LabelField("一键体检 & AI 修复上下文", XYEditorStyles.HeaderTitle);
            EditorGUILayout.HelpBox(
                "共用 Agent~/rules/<pack>/rules.json 规则包进行只读检查。发现问题后可点击「定位」跳转到对象/资源，或勾选问题一键复制结构化修复上下文给 AI。",
                MessageType.Info
            );

            GUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                var before = (_scopeIndex, _moduleFilter, _prefabFilter);
                _scopeIndex = EditorGUILayout.Popup("体检范围", _scopeIndex, ScopeLabels);
                if (EditorGUI.EndChangeCheck())
                    EditorPrefs.SetInt(PrefScope, _scopeIndex);

                string scope = ScopeValues[_scopeIndex];
                if (scope != "scene")
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck();
                        _moduleFilter = EditorGUILayout.TextField("目录 / 点位过滤", _moduleFilter);
                        if (EditorGUI.EndChangeCheck())
                            EditorPrefs.SetString(PrefModule, _moduleFilter ?? "");

                        if (GUILayout.Button("用当前选中", GUILayout.Width(86)))
                            UseSelectedFolderOrPrefab();
                        if (!string.IsNullOrEmpty(_moduleFilter) && GUILayout.Button("清空", GUILayout.Width(48)))
                        {
                            _moduleFilter = "";
                            EditorPrefs.SetString(PrefModule, "");
                        }
                    }
                }

                if (scope == "prefab" || scope == "rokid")
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        _prefabFilter = EditorGUILayout.TextField("指定单个 Prefab (可选)", _prefabFilter);
                        if (!string.IsNullOrEmpty(_prefabFilter) && GUILayout.Button("清空", GUILayout.Width(48)))
                            _prefabFilter = "";
                    }
                }

                if (before != (_scopeIndex, _moduleFilter, _prefabFilter))
                {
                    _report = null;
                    _status = "";
                }
                GUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("开始一键体检", GUILayout.Height(28)))
                        RunAudit();

                    using (new EditorGUI.DisabledScope(_report == null || _report.Findings.Count == 0))
                    {
                        if (GUILayout.Button("复制 AI 修复上下文", GUILayout.Height(28), GUILayout.Width(160)))
                            CopyAiContext();
                    }
                }
            }

            if (!string.IsNullOrEmpty(_status))
            {
                EditorGUILayout.HelpBox(_status, _statusIsError ? MessageType.Error : MessageType.Info);
            }

            if (_report == null) return;

            GUILayout.Space(6);
            DrawSummaryBar();

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (string w in _report.Warnings)
                EditorGUILayout.HelpBox(w, MessageType.Warning);

            if (_report.Findings.Count == 0)
            {
                EditorGUILayout.HelpBox("未发现规则命中项（已评估规则数：" + _report.RulesEvaluated + "，检查对象/资产：" + _report.TargetCount + "）。", MessageType.Info);
            }
            else
            {
                for (int i = 0; i < _report.Findings.Count; i++)
                {
                    var item = _report.Findings[i];
                    if (_severityFilter != "all" && !string.Equals(item.Severity, _severityFilter, StringComparison.OrdinalIgnoreCase))
                        continue;
                    DrawFindingCard(item);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawSummaryBar()
        {
            int errors = _report.Findings.Count(f => f.Severity == "error");
            int warnings = _report.Findings.Count(f => f.Severity != "error");
            int selected = _report.Findings.Count(f => f.Selected);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label($"范围: {_report.Scope} | 目标: {_report.TargetCount} | 规则: {_report.RulesEvaluated} | 错误: {errors} | 警告: {warnings}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Toggle(_severityFilter == "all", "全部", EditorStyles.toolbarButton)) _severityFilter = "all";
                if (GUILayout.Toggle(_severityFilter == "error", $"错误({errors})", EditorStyles.toolbarButton)) _severityFilter = "error";
                if (GUILayout.Toggle(_severityFilter == "warning", $"警告({warnings})", EditorStyles.toolbarButton)) _severityFilter = "warning";
                if (_report.Findings.Count > 0)
                {
                    if (GUILayout.Button(selected == _report.Findings.Count ? "全不选" : "全选", EditorStyles.toolbarButton))
                    {
                        bool next = selected != _report.Findings.Count;
                        foreach (var f in _report.Findings) f.Selected = next;
                    }
                }
            }
        }

        private void DrawFindingCard(AuditFindingItem item)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    item.Selected = EditorGUILayout.Toggle(item.Selected, GUILayout.Width(18));
                    string tag = item.Severity == "error" ? "[ERROR]" : "[WARN]";
                    EditorGUILayout.LabelField($"{tag} {item.Title}  ({item.RuleId})", EditorStyles.boldLabel);
                    if (GUILayout.Button("定位", GUILayout.Width(48)))
                        PingTarget(item);
                }

                EditorGUILayout.LabelField("目标: " + item.TargetPath, EditorStyles.miniLabel);
                if (!string.IsNullOrEmpty(item.EvidenceText))
                    EditorGUILayout.LabelField("证据: " + item.EvidenceText, EditorStyles.wordWrappedMiniLabel);
                if (!string.IsNullOrEmpty(item.FixHint))
                    EditorGUILayout.LabelField("建议: " + item.FixHint, EditorStyles.wordWrappedMiniLabel);
            }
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
