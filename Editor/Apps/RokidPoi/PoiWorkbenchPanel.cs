using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Framework.XYEditor.AssetPipeline;
using Framework.XYEditor.Audit;
using Framework.XYEditor.Bridge;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.RokidPoi
{
    public sealed class PoiWorkbenchPanel : IXYPanel
    {
        private static readonly string[] Tabs = { "点位脚手架", "交付自检 (规范 + 预算)" };

        private int _tab;
        private string _modulesRoot = "Assets/Modules";
        private string _poiIdent = "1001";
        private string _namespacePrefix = "XY.Modules";
        private bool _createPrefab = true;
        private bool _createEntryScript = true;

        private string _inspectModulePath = "Assets/Modules/1001";
        private List<string> _discoveredModules = new List<string>();
        private int _selectedModuleIdx = -1;
        private AuditRunReport _auditReport;
        private AssetBudgetScanResult _budgetReport;

        private Vector2 _scroll;
        private string _status = "";
        private bool _statusIsError;
        private readonly Action _repaint;

        public PoiWorkbenchPanel(Action repaint)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            RefreshModules();
        }

        public void Cleanup() { }

        private void RefreshModules()
        {
            _discoveredModules = AuditService.DiscoverModuleRoots();
            if (_discoveredModules.Count > 0)
            {
                _selectedModuleIdx = Mathf.Clamp(_selectedModuleIdx, 0, _discoveredModules.Count - 1);
                if (string.IsNullOrEmpty(_inspectModulePath) || _inspectModulePath == "Assets/Modules/1001")
                    _inspectModulePath = _discoveredModules[_selectedModuleIdx];
            }
        }

        public void Draw(float containerWidth)
        {
            GUILayout.Space(8);
            EditorGUILayout.LabelField("Rokid 点位工作台", XYEditorStyles.HeaderTitle);
            GUILayout.Space(4);
            _tab = GUILayout.Toolbar(_tab, Tabs, GUILayout.Height(26));
            GUILayout.Space(6);

            if (!string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, _statusIsError ? MessageType.Error : MessageType.Info);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_tab == 0) DrawScaffoldTab();
            else DrawInspectTab();
            EditorGUILayout.EndScrollView();
        }

        private void DrawScaffoldTab()
        {
            EditorGUILayout.HelpBox(
                "一键生成标准点位目录闭包：预建不含业务脚本的交付 Prefab 节点层级，以及带受控会话与 Android 宏保护的运行时挂载入口脚本骨架。",
                MessageType.Info
            );

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                _modulesRoot = EditorGUILayout.TextField("点位根目录", _modulesRoot);
                _poiIdent = EditorGUILayout.TextField("点位标识 (Ident)", _poiIdent);
                _namespacePrefix = EditorGUILayout.TextField("命名空间前缀", _namespacePrefix);
                _createPrefab = EditorGUILayout.Toggle("生成预建交付 Prefab", _createPrefab);
                _createEntryScript = EditorGUILayout.Toggle("生成运行时入口脚本", _createEntryScript);

                string safeIdent = SanitizeIdent(_poiIdent);
                string previewDir = (_modulesRoot ?? "Assets/Modules").TrimEnd('/') + "/" + safeIdent;
                EditorGUILayout.LabelField("将生成目录：" + previewDir, EditorStyles.miniLabel);

                GUILayout.Space(6);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(safeIdent)))
                {
                    if (GUILayout.Button("一键创建点位骨架", GUILayout.Height(30)))
                        CreatePoiScaffold(previewDir, safeIdent);
                }
            }
        }

        private void DrawInspectTab()
        {
            string previous = _inspectModulePath;
            EditorGUILayout.HelpBox(
                "对指定点位目录同时运行：Rokid 规范体检（丢失脚本/业务脚本误挂/跨点位引用/Android 宏保护）+ 资产预算扫描（超标贴图/视频/模型材质）。",
                MessageType.Info
            );

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (_discoveredModules.Count > 0)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        int next = EditorGUILayout.Popup("已发现点位", Mathf.Max(0, _selectedModuleIdx), _discoveredModules.ToArray());
                        if (next != _selectedModuleIdx)
                        {
                            _selectedModuleIdx = next;
                            _inspectModulePath = _discoveredModules[_selectedModuleIdx];
                        }
                        if (GUILayout.Button("刷新", GUILayout.Width(52)))
                            RefreshModules();
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    _inspectModulePath = EditorGUILayout.TextField("目标点位目录", _inspectModulePath);
                    if (GUILayout.Button("用当前选中", GUILayout.Width(86)))
                    {
                        var obj = Selection.activeObject;
                        if (obj != null)
                        {
                            string p = AssetDatabase.GetAssetPath(obj);
                            if (!string.IsNullOrEmpty(p))
                                _inspectModulePath = AssetDatabase.IsValidFolder(p) ? p : (Path.GetDirectoryName(p)?.Replace('\\', '/') ?? p);
                        }
                    }
                }

                if (previous != _inspectModulePath || (_auditReport != null &&
                    _auditReport.ModuleFilter != _inspectModulePath.Trim().TrimEnd('/')))
                {
                    _auditReport = null;
                    _budgetReport = null;
                    _status = "";
                }
                GUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("运行交付自检", GUILayout.Height(28)))
                        RunDeliveryInspection();

                    using (new EditorGUI.DisabledScope(_auditReport == null && _budgetReport == null))
                    {
                        if (GUILayout.Button("复制自检报告", GUILayout.Height(28), GUILayout.Width(120)))
                            CopyDeliveryReport();
                    }
                    using (new EditorGUI.DisabledScope(_auditReport == null || _auditReport.Findings.Count == 0))
                    {
                        if (GUILayout.Button("复制 AI 修复上下文", GUILayout.Height(28), GUILayout.Width(145)))
                        {
                            EditorGUIUtility.systemCopyBuffer = XYAuditRuleEvaluator.BuildAiRepairContext(_auditReport);
                            _status = "已复制 AI 修复上下文到剪贴板。";
                            _statusIsError = false;
                        }
                    }
                }
            }

            if (_auditReport != null)
            {
                GUILayout.Space(6);
                EditorGUILayout.LabelField($"Rokid 规范体检：命中 {_auditReport.Findings.Count} 项（检查对象/脚本 {_auditReport.TargetCount}）", EditorStyles.boldLabel);
                if (!_auditReport.Complete)
                    EditorGUILayout.HelpBox("检查未完成 " + string.Join("\n", _auditReport.Warnings), MessageType.Warning);
                if (_auditReport.Complete && _auditReport.Findings.Count == 0)
                    EditorGUILayout.HelpBox("规范检查全部通过（无丢失脚本、业务脚本误挂、跨点位引用或宏保护问题）。", MessageType.Info);
                else
                {
                    foreach (var f in _auditReport.Findings)
                    {
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                string tag = f.Severity == "error" ? "[ERROR]" : "[WARN]";
                                EditorGUILayout.LabelField($"{tag} {f.Title}", EditorStyles.boldLabel);
                                if (GUILayout.Button("定位", GUILayout.Width(48)))
                                    PingAsset(f.TargetPath);
                            }
                            EditorGUILayout.LabelField(f.TargetPath + (string.IsNullOrEmpty(f.EvidenceText) ? "" : " | " + f.EvidenceText), EditorStyles.wordWrappedMiniLabel);
                        }
                    }
                }
            }

            if (_budgetReport != null)
            {
                GUILayout.Space(6);
                EditorGUILayout.LabelField($"资产预算检查：超标 {_budgetReport.Issues.Count} 项（合计 {AssetBudgetScanner.FormatBytes(_budgetReport.TotalOverBudgetBytes)}）", EditorStyles.boldLabel);
                if (_budgetReport.Issues.Count == 0)
                    EditorGUILayout.HelpBox("点位内贴图、视频及模型材质均符合预算阈值。", MessageType.Info);
                else
                {
                    foreach (var issue in _budgetReport.Issues)
                    {
                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                EditorGUILayout.LabelField($"[{issue.Kind}] {Path.GetFileName(issue.AssetPath)}", EditorStyles.boldLabel);
                                if (GUILayout.Button("定位", GUILayout.Width(48)))
                                    PingAsset(issue.AssetPath);
                            }
                            EditorGUILayout.LabelField($"{issue.AssetPath}\n{issue.Summary}", EditorStyles.wordWrappedMiniLabel);
                        }
                    }
                }
            }
        }

        private void CreatePoiScaffold(string moduleDir, string ident)
        {
            if (!moduleDir.StartsWith("Assets/", StringComparison.Ordinal) || moduleDir.Contains(".."))
            {
                _status = "点位目录必须位于 Assets/ 下且不包含 ..";
                _statusIsError = true;
                return;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string[] subDirs =
            {
                "Main/Scripts",
                "Main/Res/Pfbs",
                "Main/Res/Audio",
                "Main/Res/Video",
                "Main/Res/Textures",
            };
            foreach (string sub in subDirs)
                Directory.CreateDirectory(Path.Combine(projectRoot, moduleDir, sub));
            AssetDatabase.Refresh();

            string createdSummary = $"目录: {moduleDir}";

            if (_createPrefab)
            {
                string prefabRel = $"{moduleDir}/Main/Res/Pfbs/Poi{ident}_Main.prefab";
                string prefabDisk = Path.Combine(projectRoot, prefabRel);
                if (!File.Exists(prefabDisk))
                {
                    var root = new GameObject($"Poi{ident}_Root");
                    try
                    {
                        new GameObject("UI_Canvas").transform.SetParent(root.transform, false);
                        new GameObject("Media_Player").transform.SetParent(root.transform, false);
                        new GameObject("Interact_Anchor").transform.SetParent(root.transform, false);
                        new GameObject("Effects").transform.SetParent(root.transform, false);
                        PrefabUtility.SaveAsPrefabAsset(root, prefabRel);
                        createdSummary += $"\nPrefab: {prefabRel}（已预建基础节点，未挂业务脚本）";
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(root);
                    }
                }
                else
                {
                    createdSummary += $"\nPrefab 已存在（跳过）: {prefabRel}";
                }
            }

            if (_createEntryScript)
            {
                string scriptRel = $"{moduleDir}/Main/Scripts/Poi{ident}Controller.cs";
                string scriptDisk = Path.Combine(projectRoot, scriptRel);
                if (!File.Exists(scriptDisk))
                {
                    string ns = string.IsNullOrWhiteSpace(_namespacePrefix) ? $"XY.Modules.Poi{ident}" : $"{_namespacePrefix.Trim()}.Poi{ident}";
                    File.WriteAllText(scriptDisk, BuildEntryTemplate(ns, ident), new UTF8Encoding(false));
                    createdSummary += $"\n入口脚本: {scriptRel}";
                }
                else
                {
                    createdSummary += $"\n入口脚本已存在（跳过）: {scriptRel}";
                }
            }

            AssetDatabase.Refresh();
            RefreshModules();
            _inspectModulePath = moduleDir;
            _status = "点位骨架生成完成：\n" + createdSummary;
            _statusIsError = false;
            var folderObj = AssetDatabase.LoadMainAssetAtPath(moduleDir);
            if (folderObj != null) EditorGUIUtility.PingObject(folderObj);
            _repaint();
        }

        private void RunDeliveryInspection()
        {
            string target = (_inspectModulePath ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(target) || !AssetDatabase.IsValidFolder(target))
            {
                _status = "请指定存在的点位目录（位于 Assets/ 下）。";
                _statusIsError = true;
                return;
            }
            _auditReport = null;
            _budgetReport = null;
            try
            {
                target = AssetBudgetScanner.ResolveFolder(target);
                var audit = XYAuditRuleEvaluator.Run("rokid", target, null);
                _budgetReport = AssetBudgetScanner.Scan(target);
                _auditReport = audit;
            }
            catch (Exception ex) { _status = "自检失败 " + ex.Message; _statusIsError = true; return; }
            int totalIssues = _auditReport.Findings.Count + _budgetReport.Issues.Count;
            _status = $"交付自检完成：规范问题 {_auditReport.Findings.Count} 项，预算超标 {_budgetReport.Issues.Count} 项（共 {totalIssues} 项）。";
            if (!_auditReport.Complete) _status = $"交付自检未完成，已检查 {_auditReport.TargetCount}/{_auditReport.CandidateCount}。";
            _statusIsError = !_auditReport.Complete || _auditReport.Findings.Any(f => f.Severity == "error");
            _repaint();
        }

        private void CopyDeliveryReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Rokid 点位交付自检报告 — `{_auditReport?.ModuleFilter}`");
            sb.AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (_auditReport != null)
            {
                sb.AppendLine($"- 检查覆盖 {_auditReport.TargetCount}/{_auditReport.CandidateCount}，{(_auditReport.Complete ? "完整" : "未完成")}");
                foreach (var warning in _auditReport.Warnings) sb.AppendLine("- " + warning);
                sb.AppendLine($"- 规范检查：命中 {_auditReport.Findings.Count} 项（扫描目标 {_auditReport.TargetCount}）");
                foreach (var f in _auditReport.Findings)
                    sb.AppendLine($"  - [{f.Severity.ToUpperInvariant()}] `{f.RuleId}` @ `{f.TargetPath}` — {f.Title} ({f.EvidenceText})");
            }
            if (_budgetReport != null)
            {
                sb.AppendLine($"- 资产预算：超标 {_budgetReport.Issues.Count} 项（合计 {AssetBudgetScanner.FormatBytes(_budgetReport.TotalOverBudgetBytes)}）");
                foreach (var b in _budgetReport.Issues)
                    sb.AppendLine($"  - [{b.Kind}] `{b.AssetPath}` — {b.Summary}");
            }
            EditorGUIUtility.systemCopyBuffer = sb.ToString();
            _status = "已复制交付自检报告到剪贴板。";
            _statusIsError = false;
        }

        private static void PingAsset(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            var obj = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (obj != null)
            {
                Selection.activeObject = obj;
                EditorGUIUtility.PingObject(obj);
            }
        }

        private static string SanitizeIdent(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            return Regex.Replace(raw.Trim(), @"[^A-Za-z0-9_]", "");
        }

        private static string BuildEntryTemplate(string ns, string ident)
        {
            return
$@"using System.Threading;
using UnityEngine;

namespace {ns}
{{
    /// <summary>
    /// 点位 {ident} 运行时控制器。
    /// 按 Rokid 点位规范由模块入口在运行时挂载并初始化，避免直接序列化在交付 Prefab 上。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Poi{ident}Controller : MonoBehaviour
    {{
        private int _sessionEpoch;
        private CancellationTokenSource _sessionCts;
        private Transform _uiRoot;
        private Transform _mediaRoot;
        private Transform _interactRoot;

        public static Poi{ident}Controller EnsureAttached(GameObject root)
        {{
            if (root == null) return null;
            var ctrl = root.GetComponent<Poi{ident}Controller>();
            return ctrl != null ? ctrl : root.AddComponent<Poi{ident}Controller>();
        }}

        public void OnEnter()
        {{
            CleanupSession();
            int epoch = ++_sessionEpoch;
            _sessionCts = new CancellationTokenSource();
            CacheNodes();
            BindPlatformEvents();
            _ = epoch;
        }}

        public void OnExit()
        {{
            _sessionEpoch++;
            CleanupSession();
        }}

        private void OnDestroy()
        {{
            _sessionEpoch++;
            CleanupSession();
        }}

        private void CacheNodes()
        {{
            if (_uiRoot == null) _uiRoot = transform.Find(""UI_Canvas"");
            if (_mediaRoot == null) _mediaRoot = transform.Find(""Media_Player"");
            if (_interactRoot == null) _interactRoot = transform.Find(""Interact_Anchor"");
        }}

        private void CleanupSession()
        {{
            UnbindPlatformEvents();
            if (_sessionCts != null)
            {{
                _sessionCts.Cancel();
                _sessionCts.Dispose();
                _sessionCts = null;
            }}
        }}

        private void BindPlatformEvents()
        {{
#if UNITY_ANDROID && !UNITY_EDITOR
            // TODO: 在此处订阅 Rokid SDK / 手势事件（与 UnbindPlatformEvents 保持相同宏条件）
#elif UNITY_EDITOR
            // TODO: Editor 模拟输入路径
#endif
        }}

        private void UnbindPlatformEvents()
        {{
#if UNITY_ANDROID && !UNITY_EDITOR
            // TODO: 在此处解绑 Rokid SDK / 手势事件
#elif UNITY_EDITOR
            // TODO: Editor 模拟清理
#endif
        }}
    }}
}}
";
        }
    }
}
