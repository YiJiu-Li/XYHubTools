using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Framework.XYEditor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YiJiu.UnityCopyApp
{
    /// <summary>
    /// 资源复制面板 —— 独立渲染逻辑，可嵌入任意 GUILayout.BeginArea 区域，
    /// 也可由 CopyAppWindow 作为独立窗口使用。
    /// </summary>
    public class CopyAppPanel : IXYPanel
    {
        // ── 枚举 ──────────────────────────────────────────────────────────
        private enum CopyMode
        {
            Directory,
            SingleFile,
        }

        // ── 路径 / 状态 ───────────────────────────────────────────────────
        private string sourcePath = "";
        private string destinationPath = "";
        private bool isProcessing = false;
        private float progress = 0f;
        private string currentStatus = "";
        private CancellationTokenSource cancellationTokenSource;
        private bool showDetailedLogs = false;
        private Vector2 logScrollPosition;
        private List<LogEntry> logEntries = new();
        private int maxLogEntries = 100;
        private CopyMode currentMode = CopyMode.Directory;
        private Object sourceAsset = null;
        private string singleFileDestinationPath = "";
        private bool includeCodes = false;
        private bool includePackages = false;
        private bool includeDependencies = true;
        private bool overwriteExisting = false;

        // ── 重绘回调 / 主线程队列 ─────────────────────────────────────────
        private readonly Action _repaint;
        private readonly Queue<Action> _mainThreadQueue = new Queue<Action>();
        private readonly object _queueLock = new object();
        private readonly object _progressLock = new object();
        private bool _updateHooked;
        private bool _progressDirty;
        private float _pendingProgress;
        private string _pendingStatus;
        private volatile bool _wroteAnyFile;
        private static UnityEditor.PackageManager.PackageInfo[] s_cachedPackages;
        private static double s_packagesCacheTime;

        // ── 日志条目 ──────────────────────────────────────────────────────
        private class LogEntry
        {
            public string message;
            public Color color = Color.white;
            public DateTime timestamp = DateTime.Now;
        }

        /// <summary>一个待复制的文件（源路径与目标路径均为绝对路径）。</summary>
        private sealed class CopyEntry
        {
            public string SourcePath;
            public string DestPath;
            public bool IsMeta;
            public bool FromDependency;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  公共 API
        // ═══════════════════════════════════════════════════════════════════

        public CopyAppPanel(Action repaint = null)
        {
            _repaint = repaint ?? (() => { });
        }

        /// <summary>激活时调用：读取 EditorPrefs</summary>
        public void Init()
        {
            if (string.IsNullOrEmpty(sourcePath))
                sourcePath = EditorPrefs.GetString("UnityCopyApp_SourcePath", "");
            if (string.IsNullOrEmpty(destinationPath))
                destinationPath = EditorPrefs.GetString("UnityCopyApp_DestPath", "");
            if (string.IsNullOrEmpty(singleFileDestinationPath))
                singleFileDestinationPath = EditorPrefs.GetString(
                    "UnityCopyApp_SingleFileDestPath",
                    ""
                );
            includeCodes = EditorPrefs.GetBool("UnityCopyApp_IncludeCodes", false);
            includePackages = EditorPrefs.GetBool("UnityCopyApp_IncludePackages", false);
            includeDependencies = EditorPrefs.GetBool("UnityCopyApp_IncludeDependencies", true);
            overwriteExisting = EditorPrefs.GetBool("UnityCopyApp_OverwriteExisting", false);

            // 主线程每帧消费后台线程投递的日志/进度（线程安全队列，替代 SynchronizationContext）
            if (!_updateHooked)
            {
                _updateHooked = true;
                EditorApplication.update += DrainMainThreadQueue;
            }
        }

        /// <summary>停用时调用：保存 EditorPrefs 并取消任务</summary>
        public void Cleanup()
        {
            EditorPrefs.SetString("UnityCopyApp_SourcePath", sourcePath);
            EditorPrefs.SetString("UnityCopyApp_DestPath", destinationPath);
            EditorPrefs.SetString("UnityCopyApp_SingleFileDestPath", singleFileDestinationPath);
            EditorPrefs.SetBool("UnityCopyApp_IncludeCodes", includeCodes);
            EditorPrefs.SetBool("UnityCopyApp_IncludePackages", includePackages);
            EditorPrefs.SetBool("UnityCopyApp_IncludeDependencies", includeDependencies);
            EditorPrefs.SetBool("UnityCopyApp_OverwriteExisting", overwriteExisting);

            cancellationTokenSource?.Cancel();
            cancellationTokenSource = null;

            if (_updateHooked)
            {
                _updateHooked = false;
                EditorApplication.update -= DrainMainThreadQueue;
            }
        }

        /// <summary>
        /// 主绘制方法：在调用前需已进入 GUILayout.BeginArea(rect)。
        /// </summary>
        /// <param name="containerWidth">当前容器可用宽度（px），供内部布局参考</param>
        public void Draw(float containerWidth)
        {
            GUILayout.Label("资源复制工具", XYEditorStyles.CenteredBoldTitle);

            currentMode = (CopyMode)EditorGUILayout.EnumPopup("复制模式:", currentMode);

            EditorGUI.BeginDisabledGroup(isProcessing);
            if (currentMode == CopyMode.Directory)
                DrawDirectoryModeGUI();
            else
                DrawSingleFileModeGUI();
            EditorGUI.EndDisabledGroup();

            showDetailedLogs = EditorGUILayout.Toggle("显示详细日志", showDetailedLogs);

            GUILayout.Space(10);

            if (isProcessing)
            {
                XYEditorGUI.DrawProgressBar(progress, currentStatus);
                if (GUILayout.Button("取消操作"))
                    cancellationTokenSource?.Cancel();
            }
            else
            {
                if (GUILayout.Button("开始复制"))
                {
                    if (currentMode == CopyMode.Directory)
                    {
                        if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(destinationPath))
                        {
                            EditorUtility.DisplayDialog("错误", "请选择源目录和目标目录", "确定");
                            return;
                        }
                        string srcAbs = ResolvePath(sourcePath);
                        string dstAbs = ResolvePath(destinationPath);
                        if (!Directory.Exists(srcAbs))
                        {
                            EditorUtility.DisplayDialog("错误", "源目录不存在：" + srcAbs, "确定");
                            return;
                        }
                        if (IsSameOrInside(srcAbs, dstAbs) || IsSameOrInside(dstAbs, srcAbs))
                        {
                            EditorUtility.DisplayDialog(
                                "错误",
                                "源目录和目标目录不能相同或互相包含：\n" + srcAbs + "\n" + dstAbs,
                                "确定"
                            );
                            return;
                        }
                        logEntries.Clear();
                        StartCopyOperation(srcAbs, dstAbs);
                    }
                    else
                    {
                        if (sourceAsset == null || string.IsNullOrEmpty(singleFileDestinationPath))
                        {
                            EditorUtility.DisplayDialog("错误", "请选择源文件和目标目录", "确定");
                            return;
                        }
                        string assetPath = AssetDatabase.GetAssetPath(sourceAsset);
                        if (string.IsNullOrEmpty(assetPath))
                        {
                            EditorUtility.DisplayDialog("错误", "无法获取所选资源的路径", "确定");
                            return;
                        }
                        if (AssetDatabase.IsValidFolder(assetPath))
                        {
                            EditorUtility.DisplayDialog(
                                "错误",
                                "单文件模式请选择具体的资源文件，而不是文件夹；复制整个文件夹请使用目录模式。",
                                "确定"
                            );
                            return;
                        }
                        logEntries.Clear();
                        StartSingleFileCopyOperation(assetPath);
                    }
                }
            }

            GUILayout.Space(10);
            DrawLogArea(containerWidth);

            XYEditorGUI.DrawFooter(
                "作者: 依旧 | GitHub: https://github.com/YiJiu-Li",
                "https://github.com/YiJiu-Li"
            );
        }

        // ═══════════════════════════════════════════════════════════════════
        //  绘制子区域
        // ═══════════════════════════════════════════════════════════════════

        private void DrawDirectoryModeGUI()
        {
            sourcePath = XYEditorGUI.FolderPathField("源目录:", sourcePath, "选择源目录");
            destinationPath = XYEditorGUI.FolderPathField(
                "目标目录:",
                destinationPath,
                "选择目标目录"
            );

            includeDependencies = EditorGUILayout.Toggle(
                new GUIContent(
                    "包含外部依赖",
                    "复制被引用的文件夹外资源（材质、贴图、预制体等），使副本成为独立的新资源；关闭后副本仍会引用原资源"
                ),
                includeDependencies
            );
            if (includeDependencies)
            {
                includePackages = EditorGUILayout.Toggle(
                    "包含Packages依赖",
                    includePackages
                );
                if (!includePackages)
                    EditorGUILayout.HelpBox(
                        "不包含Packages依赖：以 'Packages/' 开头的依赖不会复制，副本仍引用包内资源。",
                        MessageType.Info
                    );
            }
            else
            {
                EditorGUILayout.HelpBox(
                    "未包含外部依赖：副本中指向源目录外资源的引用仍指向原资源，只有源目录内的资源会被复制并重新分配 GUID。",
                    MessageType.Warning
                );
            }

            includeCodes = EditorGUILayout.Toggle("包含代码文件", includeCodes);
            overwriteExisting = EditorGUILayout.Toggle(
                new GUIContent(
                    "覆盖目标已存在的文件",
                    "目标位置已存在同名文件时：不勾选则跳过（保留目标原文件）；勾选则覆盖并生成新 GUID"
                ),
                overwriteExisting
            );

            XYEditorGUI.DrawSection(
                "代码文件过滤项（不勾选时将排除以下文件类型）：",
                () =>
                {
                    GUI.enabled = false;
                    foreach (var ext in GetCodeExtensions())
                        EditorGUILayout.Toggle(ext, true);
                    GUI.enabled = true;
                }
            );

            if (includeCodes)
                EditorGUILayout.HelpBox(
                    "包含代码文件选项将复制脚本(.cs)和其他代码相关文件。",
                    MessageType.Info
                );
            else
                EditorGUILayout.HelpBox(
                    "未勾选包含代码文件：脚本不会复制，副本中的脚本引用仍指向原脚本。",
                    MessageType.Info
                );
        }

        private void DrawSingleFileModeGUI()
        {
            EditorGUILayout.BeginHorizontal();
            sourceAsset = EditorGUILayout.ObjectField(
                "源资源文件:",
                sourceAsset,
                typeof(Object),
                false
            );
            EditorGUILayout.EndHorizontal();

            singleFileDestinationPath = XYEditorGUI.FolderPathField(
                "目标目录:",
                singleFileDestinationPath,
                "选择目标目录"
            );

            XYEditorGUI.DrawSection(
                "复制选项：",
                () =>
                {
                    includeCodes = EditorGUILayout.Toggle("包含代码文件", includeCodes);
                    includePackages = EditorGUILayout.Toggle("包含Packages依赖", includePackages);
                    overwriteExisting = EditorGUILayout.Toggle(
                        new GUIContent(
                            "覆盖目标已存在的文件",
                            "目标位置已存在同名文件时：不勾选则跳过（保留目标原文件）；勾选则覆盖并生成新 GUID"
                        ),
                        overwriteExisting
                    );
                    if (!includePackages)
                        EditorGUILayout.HelpBox(
                            "不包含Packages依赖选项将排除所有以 'Packages/' 开头的依赖文件。",
                            MessageType.Info
                        );
                }
            );

            XYEditorGUI.DrawSection(
                "代码文件过滤项（不勾选时将排除以下文件类型）：",
                () =>
                {
                    GUI.enabled = false;
                    foreach (var ext in GetCodeExtensions())
                        EditorGUILayout.Toggle(ext, true);
                    GUI.enabled = true;
                }
            );

            if (includeCodes)
                EditorGUILayout.HelpBox(
                    "包含代码文件选项将复制脚本(.cs)和其他代码相关文件。",
                    MessageType.Info
                );
            else
                EditorGUILayout.HelpBox(
                    "未勾选包含代码文件：脚本不会复制，副本中的脚本引用仍指向原脚本。",
                    MessageType.Info
                );
        }

        private void DrawLogArea(float containerWidth)
        {
            GUILayout.Label("日志输出:", XYEditorStyles.LogTitle);

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            logScrollPosition = EditorGUILayout.BeginScrollView(
                logScrollPosition,
                GUILayout.Height(200)
            );

            foreach (var log in logEntries)
            {
                Rect logRect = EditorGUILayout.GetControlRect(
                    false,
                    XYEditorStyles.LogEntry.CalcHeight(
                        new GUIContent(log.message),
                        containerWidth - 30
                    )
                );
                Color bg = Color.clear;
                if (log.message.Contains("❌"))
                    bg = new Color(0.6f, 0.1f, 0.1f, 0.1f);
                else if (log.message.Contains("⚠️"))
                    bg = new Color(0.6f, 0.6f, 0.1f, 0.1f);
                else if (log.message.Contains("✅"))
                    bg = new Color(0.1f, 0.5f, 0.1f, 0.1f);
                else
                    bg = new Color(0.2f, 0.2f, 0.2f, 0.05f);
                EditorGUI.DrawRect(logRect, bg);
                GUI.contentColor = log.color;
                EditorGUI.LabelField(logRect, log.message, XYEditorStyles.LogEntry);
            }
            GUI.contentColor = Color.white;

            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        // ═══════════════════════════════════════════════════════════════════
        //  复制操作
        // ═══════════════════════════════════════════════════════════════════

        private void StartCopyOperation(string srcAbs, string dstAbs)
        {
            isProcessing = true;
            progress = 0f;
            currentStatus = "正在分析目录与依赖...";
            _wroteAnyFile = false;
            cancellationTokenSource = new CancellationTokenSource();
            CancellationToken token = cancellationTokenSource.Token;

            // 依赖分析需要 AssetDatabase，必须在主线程完成
            int excludedCode = 0;
            int skippedPackages = 0;
            List<CopyEntry> plan;
            try
            {
                plan = BuildDirectoryPlan(srcAbs, dstAbs, out excludedCode, out skippedPackages);
            }
            catch (Exception ex)
            {
                isProcessing = false;
                AddLog($"分析复制计划失败: {ex.Message}", LogType.Error);
                Debug.LogException(ex);
                return;
            }

            if (excludedCode > 0)
                AddLog($"已过滤 {excludedCode} 个代码文件（副本中的脚本引用仍指向原脚本）", LogType.Warning, true);
            if (skippedPackages > 0)
                AddLog($"已排除 {skippedPackages} 个Packages目录中的依赖文件", LogType.Warning, true);
            if (!includeDependencies)
                AddLog(
                    "未包含外部依赖：副本中指向源目录外资源的引用仍指向原资源。",
                    LogType.Warning,
                    true
                );

            Task.Run(async () =>
            {
                try
                {
                    await ExecutePlanAsync(
                        plan,
                        $"资源目录复制: {srcAbs} -> {dstAbs}",
                        token
                    );
                }
                catch (OperationCanceledException)
                {
                    AddLog("操作已取消", LogType.Warning);
                }
                catch (Exception ex)
                {
                    AddLog($"发生错误: {ex.Message}", LogType.Error);
                    Debug.LogException(ex);
                }
                finally
                {
                    FinishOnMainThread();
                }
            });
        }

        private void StartSingleFileCopyOperation(string assetPath)
        {
            isProcessing = true;
            progress = 0f;
            currentStatus = "正在分析依赖...";
            _wroteAnyFile = false;
            cancellationTokenSource = new CancellationTokenSource();
            CancellationToken token = cancellationTokenSource.Token;

            string dstAbs = ResolvePath(singleFileDestinationPath);
            int skippedPackages = 0;
            int excludedCode = 0;
            List<CopyEntry> plan;
            try
            {
                plan = BuildSingleFilePlan(assetPath, dstAbs, out skippedPackages, out excludedCode);
            }
            catch (Exception ex)
            {
                isProcessing = false;
                AddLog($"分析依赖失败: {ex.Message}", LogType.Error);
                Debug.LogException(ex);
                return;
            }

            if (excludedCode > 0)
                AddLog($"已过滤 {excludedCode} 个代码文件（副本中的脚本引用仍指向原脚本）", LogType.Warning, true);
            if (skippedPackages > 0)
                AddLog($"已排除 {skippedPackages} 个Packages目录中的依赖文件", LogType.Warning, true);

            AddLog($"总共需要复制 {plan.Count(e => !e.IsMeta)} 个文件", LogType.Log, true);

            Task.Run(async () =>
            {
                try
                {
                    await ExecutePlanAsync(
                        plan,
                        $"单文件复制: {assetPath} -> {dstAbs}",
                        token
                    );
                }
                catch (OperationCanceledException)
                {
                    AddLog("操作已取消", LogType.Warning);
                }
                catch (Exception ex)
                {
                    AddLog($"发生错误: {ex.Message}", LogType.Error);
                    Debug.LogException(ex);
                }
                finally
                {
                    FinishOnMainThread();
                }
            });
        }

        private void FinishOnMainThread()
        {
            bool wrote = _wroteAnyFile;
            PostToMain(() =>
            {
                isProcessing = false;
                progress = 1.0f;
                currentStatus = "完成";
                if (wrote)
                    AssetDatabase.Refresh();
                _repaint();
            });
        }

        // ═══════════════════════════════════════════════════════════════════
        //  复制计划（主线程）
        // ═══════════════════════════════════════════════════════════════════

        private List<CopyEntry> BuildDirectoryPlan(
            string srcAbs,
            string dstAbs,
            out int excludedCodeCount,
            out int skippedPackagesCount
        )
        {
            excludedCodeCount = 0;
            skippedPackagesCount = 0;
            var entries = new List<CopyEntry>();
            var destOwner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sourceAssetPaths = new List<string>();

            string srcFull = NormalizeFull(srcAbs);
            List<string> files = GetAllFiles(srcFull);
            foreach (string file in files)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!includeCodes && ext == ".cs")
                {
                    excludedCodeCount++;
                    continue;
                }
                if (!includeCodes && ext == ".meta")
                {
                    string inner = file.Substring(0, file.Length - 5);
                    if (Path.GetExtension(inner).ToLowerInvariant() == ".cs")
                        continue;
                }

                string relative = GetRelativePath(srcFull, file);
                string dest = Path.Combine(dstAbs, relative);
                if (destOwner.ContainsKey(dest))
                    continue;
                destOwner[dest] = file;
                bool isMeta = ext == ".meta";
                entries.Add(new CopyEntry { SourcePath = file, DestPath = dest, IsMeta = isMeta });
                if (!isMeta)
                    sourceAssetPaths.Add(file);
            }

            if (includeDependencies)
            {
                var processedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string assetAbs in sourceAssetPaths)
                {
                    string assetPath = ToProjectRelative(assetAbs);
                    if (string.IsNullOrEmpty(assetPath)
                        || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!processedAssets.Add(assetPath))
                        continue;

                    string[] deps;
                    try
                    {
                        deps = AssetDatabase.GetDependencies(assetPath, true);
                    }
                    catch (Exception ex)
                    {
                        AddLog($"分析依赖失败 {assetPath}: {ex.Message}", LogType.Warning);
                        continue;
                    }

                    foreach (string dep in deps)
                    {
                        if (string.IsNullOrEmpty(dep)
                            || string.Equals(dep, assetPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        bool isPackage = dep.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase);
                        if (!dep.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !isPackage)
                            continue;
                        string depExt = Path.GetExtension(dep).ToLowerInvariant();
                        if (!includeCodes && depExt == ".cs")
                        {
                            excludedCodeCount++;
                            continue;
                        }
                        if (isPackage && !includePackages)
                        {
                            skippedPackagesCount++;
                            continue;
                        }

                        string depAbs = ResolveAssetOrPackagePath(dep);
                        if (string.IsNullOrEmpty(depAbs) || !File.Exists(depAbs))
                            continue;
                        if (IsSameOrInside(srcFull, depAbs))
                            continue; // 源目录内资源已经包含在复制计划中

                        string relFromAssets = dep.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                            ? dep.Substring("Assets/".Length)
                            : dep;
                        string dest = Path.Combine(
                            dstAbs,
                            relFromAssets.Replace('/', Path.DirectorySeparatorChar)
                        );
                        if (destOwner.TryGetValue(dest, out string owner))
                        {
                            if (string.Equals(owner, depAbs, StringComparison.OrdinalIgnoreCase))
                                continue;
                            // 与源目录内文件重名：放到独立目录避免互相覆盖
                            dest = Path.Combine(
                                dstAbs,
                                "__ExternalDependencies",
                                relFromAssets.Replace('/', Path.DirectorySeparatorChar)
                            );
                            if (destOwner.TryGetValue(dest, out owner))
                            {
                                if (string.Equals(owner, depAbs, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                AddLog($"跳过重复依赖: {dep}", LogType.Warning);
                                continue;
                            }
                        }
                        destOwner[dest] = depAbs;
                        entries.Add(
                            new CopyEntry
                            {
                                SourcePath = depAbs,
                                DestPath = dest,
                                IsMeta = false,
                                FromDependency = true,
                            }
                        );
                        string depMeta = depAbs + ".meta";
                        if (File.Exists(depMeta))
                        {
                            string destMeta = dest + ".meta";
                            if (!destOwner.ContainsKey(destMeta))
                            {
                                destOwner[destMeta] = depMeta;
                                entries.Add(
                                    new CopyEntry
                                    {
                                        SourcePath = depMeta,
                                        DestPath = destMeta,
                                        IsMeta = true,
                                        FromDependency = true,
                                    }
                                );
                            }
                        }
                    }
                }
            }

            return entries;
        }

        private List<CopyEntry> BuildSingleFilePlan(
            string assetPath,
            string dstAbs,
            out int skippedPackagesCount,
            out int excludedCodeCount
        )
        {
            skippedPackagesCount = 0;
            excludedCodeCount = 0;
            var entries = new List<CopyEntry>();
            var destOwner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string[] dependencies = AssetDatabase.GetDependencies(assetPath, true);
            var allFiles = new List<string>(dependencies);
            if (!allFiles.Contains(assetPath))
                allFiles.Add(assetPath);

            foreach (string file in allFiles)
            {
                if (string.IsNullOrEmpty(file))
                    continue;
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!includeCodes && ext == ".cs")
                {
                    excludedCodeCount++;
                    continue;
                }
                if (file.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!includePackages)
                    {
                        skippedPackagesCount++;
                        continue;
                    }
                }

                string abs = ResolveAssetOrPackagePath(file);
                if (string.IsNullOrEmpty(abs) || !File.Exists(abs))
                    continue;
                string relative = file.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                    ? file.Substring("Assets/".Length)
                    : file;
                string dest = Path.Combine(
                    dstAbs,
                    relative.Replace('/', Path.DirectorySeparatorChar)
                );
                if (!destOwner.ContainsKey(dest))
                {
                    destOwner[dest] = abs;
                    entries.Add(new CopyEntry { SourcePath = abs, DestPath = dest, IsMeta = false });
                }
                string metaAbs = abs + ".meta";
                if (File.Exists(metaAbs))
                {
                    string destMeta = dest + ".meta";
                    if (!destOwner.ContainsKey(destMeta))
                    {
                        destOwner[destMeta] = metaAbs;
                        entries.Add(new CopyEntry { SourcePath = metaAbs, DestPath = destMeta, IsMeta = true });
                    }
                }
            }

            return entries;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  执行复制（后台线程）
        // ═══════════════════════════════════════════════════════════════════

        private async Task ExecutePlanAsync(List<CopyEntry> plan, string header, CancellationToken ct)
        {
            AddLog(header + " 开始", LogType.Log, true);
            if (plan.Count == 0)
            {
                AddLog("没有需要复制的文件。", LogType.Warning, true);
                return;
            }

            await Task.Run(() => ExecutePlanCore(plan, ct), ct);
        }

        private void ExecutePlanCore(List<CopyEntry> plan, CancellationToken ct)
        {
            int total = plan.Count;
            int copiedAssets = 0;
            int copiedMeta = 0;
            int copiedDeps = 0;
            int skippedExisting = 0;
            int copyFailed = 0;
            var copied = new List<CopyEntry>(total);
            var skippedMetas = new List<CopyEntry>();

            // ── 1. 复制文件 ──────────────────────────────────────────────
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                CopyEntry entry = plan[i];

                if (!overwriteExisting && File.Exists(entry.DestPath))
                {
                    skippedExisting++;
                    if (entry.IsMeta)
                        skippedMetas.Add(entry);
                    else
                        AddLog($"跳过已存在文件: {entry.DestPath}", LogType.Warning);
                    continue;
                }

                try
                {
                    string destDir = Path.GetDirectoryName(entry.DestPath);
                    if (!string.IsNullOrEmpty(destDir))
                        Directory.CreateDirectory(destDir);
                    File.Copy(entry.SourcePath, entry.DestPath, true);
                    _wroteAnyFile = true;
                    copied.Add(entry);
                    if (entry.IsMeta)
                        copiedMeta++;
                    else
                    {
                        copiedAssets++;
                        if (entry.FromDependency)
                            copiedDeps++;
                    }
                    UpdateProgressAndStatus(
                        0.05f + 0.55f * ((i + 1) / (float)total),
                        $"复制文件 {i + 1}/{total}: {Path.GetFileName(entry.DestPath)}"
                    );
                }
                catch (Exception ex)
                {
                    copyFailed++;
                    AddLog($"复制文件失败: {entry.SourcePath} -> {entry.DestPath} - {ex.Message}", LogType.Error);
                }
            }

            // ── 2. 为复制过来的 .meta 生成新 GUID 映射 ──────────────────
            // 新复制出来的 .meta 分配新 GUID；被跳过的 .meta（目标已存在）保留目标现有 GUID，
            // 并把源 GUID 映射到目标现有 GUID —— 否则本次新复制的文件仍引用源 GUID，
            // 而目标里同名资源用的是另一次复制生成的新 GUID，会形成悬空引用。
            UpdateProgressAndStatus(0.62f, "生成新的 GUID 映射...");
            var guidMap = new Dictionary<string, string>(StringComparer.Ordinal);
            int metaWithoutGuid = 0;
            foreach (CopyEntry entry in copied)
            {
                ct.ThrowIfCancellationRequested();
                if (!entry.IsMeta)
                    continue;
                string origGuid = ReadMetaGuid(entry.SourcePath);
                if (string.IsNullOrEmpty(origGuid))
                {
                    metaWithoutGuid++;
                    continue;
                }
                if (!guidMap.ContainsKey(origGuid))
                    guidMap[origGuid] = Guid.NewGuid().ToString("N");
            }
            int keptExistingGuid = 0;
            foreach (CopyEntry entry in skippedMetas)
            {
                ct.ThrowIfCancellationRequested();
                string origGuid = ReadMetaGuid(entry.SourcePath);
                string existingGuid = ReadMetaGuid(entry.DestPath);
                if (string.IsNullOrEmpty(origGuid) || string.IsNullOrEmpty(existingGuid))
                {
                    metaWithoutGuid++;
                    continue;
                }
                if (string.Equals(origGuid, existingGuid, StringComparison.Ordinal))
                    continue;
                if (!guidMap.ContainsKey(origGuid))
                {
                    guidMap[origGuid] = existingGuid;
                    keptExistingGuid++;
                }
            }
            if (metaWithoutGuid > 0)
                AddLog($"有 {metaWithoutGuid} 个 .meta 未找到 guid 行，无法重新映射。", LogType.Warning);
            AddLog(
                $"需要重映射的 GUID 数量: {guidMap.Count}"
                + (keptExistingGuid > 0 ? $"（其中 {keptExistingGuid} 个沿用目标已有 GUID）" : ""),
                LogType.Log,
                true
            );

            // ── 3. 只在本次复制出的文件里替换 GUID 引用 ──────────────────
            UpdateProgressAndStatus(0.65f, "更新 GUID 引用...");
            int remappedFiles = 0;
            int binarySkipped = 0;
            int nonUtf8Skipped = 0;
            for (int i = 0; i < copied.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                CopyEntry entry = copied[i];
                if (guidMap.Count == 0)
                    break;
                try
                {
                    if (IsBinaryFile(entry.DestPath))
                    {
                        binarySkipped++;
                        AddLog($"跳过二进制文件（无法改写其中的 GUID）: {Path.GetFileName(entry.DestPath)}");
                        continue;
                    }
                    if (!TryReadUtf8Text(entry.DestPath, out string content, out bool hadBom))
                    {
                        nonUtf8Skipped++;
                        AddLog(
                            $"跳过非 UTF-8 文本文件（避免改写编码导致乱码）: {Path.GetFileName(entry.DestPath)}",
                            LogType.Warning
                        );
                        continue;
                    }
                    string updated = content;
                    foreach (var kv in guidMap)
                    {
                        if (updated.IndexOf(kv.Key, StringComparison.Ordinal) >= 0)
                            updated = updated.Replace(kv.Key, kv.Value);
                    }
                    if (!string.Equals(updated, content, StringComparison.Ordinal))
                    {
                        File.WriteAllText(entry.DestPath, updated, new UTF8Encoding(hadBom));
                        _wroteAnyFile = true;
                        remappedFiles++;
                        AddLog($"更新 GUID 引用: {Path.GetFileName(entry.DestPath)}");
                    }
                }
                catch (Exception ex)
                {
                    AddLog($"处理文件时出错 {Path.GetFileName(entry.DestPath)}: {ex.Message}", LogType.Error);
                }
                UpdateProgressAndStatus(
                    0.65f + 0.3f * ((i + 1) / (float)copied.Count),
                    $"更新 GUID 引用 ({i + 1}/{copied.Count}): {Path.GetFileName(entry.DestPath)}"
                );
            }

            AddLog("-----------------------------------", LogType.Log, true);
            AddLog(
                $"复制完成：资源 {copiedAssets} 个（其中外部依赖 {copiedDeps} 个），meta {copiedMeta} 个，"
                + $"更新 GUID 引用文件 {remappedFiles} 个，重映射 GUID {guidMap.Count} 个"
                + (skippedExisting > 0 ? $"，跳过已存在 {skippedExisting} 个" : "")
                + (copyFailed > 0 ? $"，失败 {copyFailed} 个" : "")
                + (binarySkipped > 0 ? $"，二进制跳过 {binarySkipped} 个" : "")
                + (nonUtf8Skipped > 0 ? $"，非 UTF-8 跳过 {nonUtf8Skipped} 个" : ""),
                LogType.Log,
                true
            );
        }

        // ═══════════════════════════════════════════════════════════════════
        //  日志 / 进度（线程安全地回到主线程）
        // ═══════════════════════════════════════════════════════════════════

        private void AddLog(string message, LogType logType = LogType.Log, bool forceShow = false)
        {
            Color color;
            string formattedMessage = message;

            switch (logType)
            {
                case LogType.Warning:
                    color = new Color(1f, 0.9f, 0.2f);
                    formattedMessage = $"<color=#FFD700>⚠️ {message}</color>";
                    break;
                case LogType.Error:
                    color = new Color(1f, 0.3f, 0.3f);
                    formattedMessage = $"<color=#FF4500>❌ {message}</color>";
                    break;
                default:
                    if (message.Contains("完成") || message.Contains("成功"))
                    {
                        color = new Color(0.3f, 1f, 0.6f);
                        formattedMessage = $"<color=#00FF7F>✅ {message}</color>";
                    }
                    else if (message.Contains("复制文件:"))
                    {
                        color = new Color(0.7f, 0.7f, 1f);
                        formattedMessage = $"<color=#B0C4DE>📄 {message}</color>";
                    }
                    else if (message.Contains("---"))
                    {
                        color = new Color(0.7f, 0.7f, 0.7f);
                    }
                    else
                    {
                        color = new Color(0.9f, 0.9f, 0.9f);
                    }
                    break;
            }

            PostToMain(() =>
            {
                if (forceShow || showDetailedLogs || logType != LogType.Log)
                {
                    logEntries.Add(
                        new LogEntry
                        {
                            message = formattedMessage,
                            color = color,
                            timestamp = DateTime.Now,
                        }
                    );
                    if (logEntries.Count > maxLogEntries)
                        logEntries.RemoveAt(0);
                }
                switch (logType)
                {
                    case LogType.Warning:
                        Debug.LogWarning(message);
                        break;
                    case LogType.Error:
                        Debug.LogError(message);
                        break;
                    default:
                        // 逐文件明细日志在未勾选「显示详细日志」时不再刷 Unity Console
                        if (showDetailedLogs || forceShow)
                            Debug.Log(message);
                        break;
                }
                _repaint();
            });
        }

        private void UpdateProgressAndStatus(float p, string s)
        {
            // 后台线程只写 pending 值，由主线程每帧合并消费一次，避免逐文件刷队列/重绘
            lock (_progressLock)
            {
                _pendingProgress = p;
                _pendingStatus = s;
                _progressDirty = true;
            }
        }

        private void PostToMain(Action action)
        {
            if (action == null)
                return;
            lock (_queueLock)
            {
                _mainThreadQueue.Enqueue(action);
            }
        }

        private void DrainMainThreadQueue()
        {
            while (true)
            {
                Action action = null;
                lock (_queueLock)
                {
                    if (_mainThreadQueue.Count == 0)
                        break;
                    action = _mainThreadQueue.Dequeue();
                }
                try
                {
                    action?.Invoke();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            bool dirty;
            float p;
            string s;
            lock (_progressLock)
            {
                dirty = _progressDirty;
                _progressDirty = false;
                p = _pendingProgress;
                s = _pendingStatus;
            }
            if (dirty)
            {
                progress = p;
                currentStatus = s;
                _repaint();
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        //  辅助方法
        // ═══════════════════════════════════════════════════════════════════

        private static string[] GetCodeExtensions() => new[] { ".cs" };

        private static string ProjectRoot =>
            Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            string trimmed = path.Trim();
            return Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(ProjectRoot, trimmed));
        }

        private static string NormalizeFull(string path)
        {
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsSameOrInside(string parent, string child)
        {
            string p = NormalizeFull(parent);
            string c = NormalizeFull(child);
            if (string.Equals(p, c, StringComparison.OrdinalIgnoreCase))
                return true;
            return c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string ToProjectRelative(string fullPath)
        {
            string root = NormalizeFull(ProjectRoot);
            string full = Path.GetFullPath(fullPath);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return null;
            return full.Substring(root.Length + 1).Replace('\\', '/');
        }

        private static string GetRelativePath(string baseDir, string fullPath)
        {
            string baseFull = NormalizeFull(baseDir);
            string full = Path.GetFullPath(fullPath);
            if (full.StartsWith(baseFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return full.Substring(baseFull.Length + 1);
            return Path.GetFileName(full);
        }

        private static List<string> GetAllFiles(string root)
        {
            var files = new List<string>();
            CollectFiles(root, files);
            return files;
        }

        private static void CollectFiles(string directory, List<string> files)
        {
            try
            {
                files.AddRange(Directory.GetFiles(directory));
            }
            catch (Exception ex)
            {
                Debug.LogError($"获取文件列表时出错: {directory}, {ex.Message}");
            }
            try
            {
                foreach (string sub in Directory.GetDirectories(directory))
                    CollectFiles(sub, files);
            }
            catch (Exception ex)
            {
                Debug.LogError($"获取子目录时出错: {directory}, {ex.Message}");
            }
        }

        private static string ReadMetaGuid(string metaPath)
        {
            try
            {
                using (var reader = new StreamReader(metaPath))
                {
                    string line;
                    int lineIndex = 0;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.StartsWith("guid:", StringComparison.Ordinal))
                            return line.Substring(5).Trim();
                        lineIndex++;
                        if (lineIndex > 8)
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"读取 .meta 时出错: {metaPath}, {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// 把 "Assets/..." 或 "Packages/<包名>/..." 资源路径解析为磁盘绝对路径。
        /// 注册表包的物理位置在 Library/PackageCache/...，不在工程根 Packages/ 下，
        /// 必须通过 PackageInfo.resolvedPath 解析，否则会被误判为文件不存在而跳过。
        /// </summary>
        private static string ResolveAssetOrPackagePath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return null;
            if (assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = assetPath.Substring("Packages/".Length);
                int slash = rest.IndexOf('/');
                string packageName = slash > 0 ? rest.Substring(0, slash) : rest;
                string inner = slash > 0 ? rest.Substring(slash + 1) : "";
                try
                {
                    foreach (
                        var package in GetRegisteredPackagesCached()
                    )
                    {
                        if (
                            package == null
                            || !string.Equals(
                                package.name,
                                packageName,
                                StringComparison.OrdinalIgnoreCase
                            )
                            || string.IsNullOrEmpty(package.resolvedPath)
                        )
                        {
                            continue;
                        }
                        return Path.GetFullPath(
                            Path.Combine(
                                package.resolvedPath,
                                inner.Replace('/', Path.DirectorySeparatorChar)
                            )
                        );
                    }
                }
                catch (Exception)
                {
                    // 解析失败时回退到工程根下的 Packages/（嵌入式包）
                }
            }
            return Path.GetFullPath(
                Path.Combine(ProjectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar))
            );
        }

        /// <summary>缓存已注册包列表（30 秒 TTL），避免为每个依赖都调用 GetAllRegisteredPackages()。</summary>
        private static UnityEditor.PackageManager.PackageInfo[] GetRegisteredPackagesCached()
        {
            double now = EditorApplication.timeSinceStartup;
            if (
                s_cachedPackages == null
                || now - s_packagesCacheTime > 30.0
                || now < s_packagesCacheTime
            )
            {
                try
                {
                    s_cachedPackages =
                        UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                        ?? Array.Empty<UnityEditor.PackageManager.PackageInfo>();
                }
                catch
                {
                    s_cachedPackages = Array.Empty<UnityEditor.PackageManager.PackageInfo>();
                }
                s_packagesCacheTime = now;
            }
            return s_cachedPackages;
        }

        /// <summary>
        /// 按 UTF-8 严格解码读取文本（保留 BOM 信息）。非合法 UTF-8（例如 GBK 文本）返回 false，
        /// 调用方应跳过改写，避免用 UTF-8 重写后把原文件编码破坏成乱码。
        /// </summary>
        private static bool TryReadUtf8Text(string filePath, out string text, out bool hadBom)
        {
            text = null;
            hadBom = false;
            byte[] bytes = File.ReadAllBytes(filePath);
            int offset = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                hadBom = true;
                offset = 3;
            }
            try
            {
                text = new UTF8Encoding(false, true).GetString(
                    bytes,
                    offset,
                    bytes.Length - offset
                );
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        /// <summary>
        /// 判断文件是否为二进制。按 NUL 字节与控制字符比例判断，
        /// 允许 UTF-8 / 本地编码文本（中文等非 ASCII 字节不再被误判为二进制）。
        /// </summary>
        private static bool IsBinaryFile(string filePath)
        {
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var buffer = new byte[8192];
                    int bytesRead = stream.Read(buffer, 0, buffer.Length);
                    if (bytesRead <= 0)
                        return false;
                    int control = 0;
                    for (int i = 0; i < bytesRead; i++)
                    {
                        byte b = buffer[i];
                        if (b == 0)
                            return true;
                        if (b < 0x09 || (b > 0x0D && b < 0x20) || b == 0x7F)
                            control++;
                    }
                    return control * 10 > bytesRead;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"检查文件类型时出错: {filePath}, {ex.Message}");
                return true;
            }
        }
    }
}
