using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Framework.XYEditor.TextureCompressor;
using Framework.XYEditor.VideoCompressor;
using UnityEditor;
using UnityEngine;
using YZJ;

namespace Framework.XYEditor.AssetPipeline
{
    public sealed class AssetBudgetPanel : IXYPanel
    {
        private const string PrefFolder = "XYAssetBudget_ScanFolder";

        private string _scanFolder = "Assets";
        private bool _overwriteSourceOnCompress = false;
        private TextureCompressionMode _texMode = TextureCompressionMode.Lossy;
        private VideoResolutionLimit _videoRes = VideoResolutionLimit.LongEdge1280;
        private AssetBudgetScanResult _result;
        private (int, int, int, int, bool) _settings;
        private static (int, int, int, int, bool) Settings => (AssetBudgetSettings.MaxTextureDimension,
            AssetBudgetSettings.MaxTextureSizeKB, AssetBudgetSettings.MaxVideoDimension,
            AssetBudgetSettings.MaxVideoSizeMB, AssetBudgetSettings.CheckModelMaterials);
        private bool Current => _result != null && _result.RootFolder == _scanFolder && _settings == Settings;
        private AssetBudgetKind? _filterKind;
        private Vector2 _scroll;
        private string _status = "";
        private bool _statusIsError;
        private bool _isRunning;
        private float _progressFraction;
        private string _progressText = "";
        private CancellationTokenSource _cts;
        private readonly Queue<Action> _mainThreadQueue = new Queue<Action>();
        private readonly Action _repaint;
        private bool _ffmpegChecked;
        private bool _ffmpegAvailable;
        private double _nextFfmpegCheck;

        public AssetBudgetPanel(Action repaint)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _scanFolder = EditorPrefs.GetString(PrefFolder, "Assets");
            EditorApplication.update += DrainQueue;
        }

        public void ScanForFolder(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            _scanFolder = AssetDatabase.IsValidFolder(assetPath)
                ? assetPath
                : (Path.GetDirectoryName(assetPath)?.Replace('\\', '/') ?? "Assets");
            EditorPrefs.SetString(PrefFolder, _scanFolder);
            RunScan();
        }

        public void Cleanup()
        {
            EditorApplication.update -= DrainQueue;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            EditorPrefs.SetString(PrefFolder, _scanFolder ?? "Assets");
        }

        private void DrainQueue()
        {
            bool ran = false;
            lock (_mainThreadQueue)
            {
                while (_mainThreadQueue.Count > 0)
                {
                    _mainThreadQueue.Dequeue()?.Invoke();
                    ran = true;
                }
            }
            if (ran) _repaint();
        }

        private void Enqueue(Action act)
        {
            lock (_mainThreadQueue) _mainThreadQueue.Enqueue(act);
        }

        public void Draw(float containerWidth)
        {
            GUILayout.Space(8);
            EditorGUILayout.LabelField("资产预算扫描 & 批处理联动", XYEditorStyles.HeaderTitle);
            EditorGUILayout.HelpBox(
                "统一扫描贴图、视频体积/分辨率及模型材质提取状态，支持按预设规则一键派发给贴图压缩、视频压缩与模型材质导入管线。",
                MessageType.Info
            );

            using (new EditorGUI.DisabledScope(_isRunning))
            {
                DrawBudgetSettings();
                GUILayout.Space(4);
                DrawScanBar();
            }
            if (_result != null && !Current)
            {
                _result = null;
                _status = "目录或阈值已更改，请重新扫描。";
                _statusIsError = false;
            }

            if (!string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, _statusIsError ? MessageType.Error : MessageType.Info);

            if (_isRunning)
            {
                Rect r = EditorGUILayout.GetControlRect(false, 20);
                EditorGUI.ProgressBar(r, _progressFraction, _progressText);
                if (GUILayout.Button("取消当前批处理", GUILayout.Height(24)))
                    _cts?.Cancel();
            }

            if (_result == null) return;

            GUILayout.Space(6);
            EditorGUILayout.LabelField($"本批范围 {_result.RootFolder} · " +
                (_overwriteSourceOnCompress ? "压缩后替换源文件" : "保留源文件，新建输出"), EditorStyles.miniLabel);
            DrawActionBar();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawIssueList();
            EditorGUILayout.EndScrollView();
        }

        private void DrawBudgetSettings()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("预算阈值与预设", EditorStyles.boldLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var valueMaxTextureDimension = EditorGUILayout.IntField("贴图最大边长(px)", AssetBudgetSettings.MaxTextureDimension);
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.MaxTextureDimension = valueMaxTextureDimension;
                    EditorGUI.BeginChangeCheck();
                    var valueMaxTextureSizeKB = EditorGUILayout.IntField("贴图上限(KB)", AssetBudgetSettings.MaxTextureSizeKB);
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.MaxTextureSizeKB = valueMaxTextureSizeKB;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var valueMaxVideoDimension = EditorGUILayout.IntField("视频最大边长(px)", AssetBudgetSettings.MaxVideoDimension);
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.MaxVideoDimension = valueMaxVideoDimension;
                    EditorGUI.BeginChangeCheck();
                    var valueMaxVideoSizeMB = EditorGUILayout.IntField("视频上限(MB)", AssetBudgetSettings.MaxVideoSizeMB);
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.MaxVideoSizeMB = valueMaxVideoSizeMB;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var valueCheckModelMaterials = EditorGUILayout.ToggleLeft("检查模型未提取/异常材质", AssetBudgetSettings.CheckModelMaterials, GUILayout.Width(200));
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.CheckModelMaterials = valueCheckModelMaterials;
                    EditorGUI.BeginChangeCheck();
                    var valueEnableImportWarning = EditorGUILayout.ToggleLeft("导入超标资源时 Console 提醒", AssetBudgetSettings.EnableImportWarning);
                    if (EditorGUI.EndChangeCheck()) AssetBudgetSettings.EnableImportWarning = valueEnableImportWarning;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    _texMode = (TextureCompressionMode)EditorGUILayout.EnumPopup("贴图压缩预设", _texMode);
                    _videoRes = (VideoResolutionLimit)EditorGUILayout.EnumPopup("视频分辨率预设", _videoRes);
                }
                _overwriteSourceOnCompress = EditorGUILayout.ToggleLeft("压缩时直接替换源文件（贴图自动备份至 TextureBackups/；不勾选则输出到 Compressed/）", _overwriteSourceOnCompress);
            }
        }

        private void DrawScanBar()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    _scanFolder = EditorGUILayout.TextField("扫描目录", _scanFolder);
                    if (EditorGUI.EndChangeCheck())
                        EditorPrefs.SetString(PrefFolder, _scanFolder ?? "Assets");

                    if (GUILayout.Button("用当前选中目录", GUILayout.Width(110)))
                    {
                        var obj = Selection.activeObject;
                        if (obj != null)
                        {
                            string p = AssetDatabase.GetAssetPath(obj);
                            if (!string.IsNullOrEmpty(p))
                            {
                                _scanFolder = AssetDatabase.IsValidFolder(p)
                                    ? p
                                    : (Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "Assets");
                                EditorPrefs.SetString(PrefFolder, _scanFolder);
                            }
                        }
                    }
                }
                using (new EditorGUI.DisabledScope(_isRunning))
                {
                    if (GUILayout.Button("扫描超标资产", GUILayout.Height(28)))
                        RunScan();
                }
            }
        }

        private void DrawActionBar()
        {
            int texCount = _result.Issues.Count(i => i.Kind == AssetBudgetKind.Texture && i.Selected);
            int vidCount = _result.Issues.Count(i => i.Kind == AssetBudgetKind.Video && i.Selected);
            int modCount = _result.Issues.Count(i => i.Kind == AssetBudgetKind.ModelMaterial && i.Selected);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label($"总超标: {_result.Issues.Count} ({AssetBudgetScanner.FormatBytes(_result.TotalOverBudgetBytes)})", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Toggle(_filterKind == null, "全部", EditorStyles.toolbarButton)) _filterKind = null;
                if (GUILayout.Toggle(_filterKind == AssetBudgetKind.Texture, "贴图", EditorStyles.toolbarButton)) _filterKind = AssetBudgetKind.Texture;
                if (GUILayout.Toggle(_filterKind == AssetBudgetKind.Video, "视频", EditorStyles.toolbarButton)) _filterKind = AssetBudgetKind.Video;
                if (GUILayout.Toggle(_filterKind == AssetBudgetKind.ModelMaterial, "模型材质", EditorStyles.toolbarButton)) _filterKind = AssetBudgetKind.ModelMaterial;
            }

            bool ffmpegAvailable = true;
            if (vidCount > 0)
            {
                double now = EditorApplication.timeSinceStartup;
                if (!_ffmpegChecked || now >= _nextFfmpegCheck)
                {
                    _ffmpegChecked = true;
                    _nextFfmpegCheck = now + 2.0;
                    string ffmpegPath = VideoCompressionService.ResolveFFmpegPath();
                    _ffmpegAvailable = !string.IsNullOrEmpty(ffmpegPath) && File.Exists(ffmpegPath);
                }
                ffmpegAvailable = _ffmpegAvailable;
                if (!ffmpegAvailable)
                {
                    FFmpegDownloader.DrawStatusOrDownloadBox(() =>
                    {
                        _ffmpegChecked = false;
                        _repaint?.Invoke();
                    }, _repaint);
                }
            }

            using (new EditorGUI.DisabledScope(_isRunning))
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(texCount == 0))
                {
                    if (GUILayout.Button($"批量压缩贴图 ({texCount})", GUILayout.Height(26)))
                        RunTextureBatch();
                }
                using (new EditorGUI.DisabledScope(vidCount == 0 || !ffmpegAvailable))
                {
                    if (GUILayout.Button($"批量转码视频 ({vidCount})", GUILayout.Height(26)))
                        RunVideoBatch();
                }
                using (new EditorGUI.DisabledScope(modCount == 0 ||
                    !ModelMaterialImporter.TemplateShader(ModelMaterialImporterSettings.GetCurrentTemplate())))
                {
                    if (GUILayout.Button($"批量提取模型材质 ({modCount})", GUILayout.Height(26)))
                        RunModelBatch();
                }
            }
        }

        private void DrawIssueList()
        {
            if (_result.Issues.Any(i => i.Kind == AssetBudgetKind.ModelMaterial && i.Selected) &&
                !ModelMaterialImporter.TemplateShader(ModelMaterialImporterSettings.GetCurrentTemplate()))
                EditorGUILayout.HelpBox("请到模型材质导入器选择含有效 Shader 的模板。", MessageType.Warning);
            if (_result.Issues.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    $"扫描目录「{_result.RootFolder}」干净：贴图 {_result.ScannedTextures} 张、视频 {_result.ScannedVideos} 个、模型 {_result.ScannedModels} 个均符合预算。",
                    MessageType.Info
                );
                return;
            }

            foreach (var issue in _result.Issues)
            {
                if (_filterKind.HasValue && issue.Kind != _filterKind.Value) continue;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        issue.Selected = EditorGUILayout.Toggle(issue.Selected, GUILayout.Width(18));
                        string badge = issue.Kind == AssetBudgetKind.Texture ? "[贴图]"
                            : issue.Kind == AssetBudgetKind.Video ? "[视频]" : "[模型材质]";
                        EditorGUILayout.LabelField($"{badge} {Path.GetFileName(issue.AssetPath)}", EditorStyles.boldLabel);
                        if (GUILayout.Button("定位", GUILayout.Width(48)))
                        {
                            var asset = AssetDatabase.LoadMainAssetAtPath(issue.AssetPath);
                            if (asset != null)
                            {
                                Selection.activeObject = asset;
                                EditorGUIUtility.PingObject(asset);
                            }
                        }
                    }
                    EditorGUILayout.LabelField(issue.AssetPath, EditorStyles.miniLabel);
                    EditorGUILayout.LabelField(issue.Summary, EditorStyles.wordWrappedMiniLabel);
                }
            }
        }

        private void RunScan(string summary = null, bool failed = false)
        {
            _result = null;
            try
            {
                _result = AssetBudgetScanner.Scan(_scanFolder);
                _scanFolder = _result.RootFolder;
                _settings = Settings;
                _status = (summary == null ? "" : summary + "\n") + $"扫描完成：发现 {_result.Issues.Count} 个超标/待处理资源（贴图 {_result.ScannedTextures}、视频 {_result.ScannedVideos}、模型 {_result.ScannedModels}）。";
                _statusIsError = failed;
            }
            catch (Exception ex)
            {
                _status = (summary == null ? "" : summary + "\n") + "扫描失败：" + ex.Message;
                _statusIsError = true;
            }
            _repaint();
        }

        private bool ValidateBatch(AssetBudgetKind kind)
        {
            if (Current && AssetDatabase.IsValidFolder(_scanFolder) && _result.Issues
                .Where(i => i.Selected && i.Kind == kind).All(i =>
                    i.AssetPath.StartsWith(_scanFolder + "/", StringComparison.Ordinal) &&
                    AssetDatabase.AssetPathToGUID(i.AssetPath) == i.Guid &&
                    File.Exists(i.DiskPath) && Path.GetFullPath(i.AssetPath) == Path.GetFullPath(i.DiskPath)))
                return true;
            _result = null;
            _status = "扫描范围或文件已变化，已停止，请重新扫描。";
            _statusIsError = true;
            return false;
        }

        private void RunTextureBatch()
        {
            if (!ValidateBatch(AssetBudgetKind.Texture)) return;
            bool replaceSource = _overwriteSourceOnCompress;
            var items = _result.Issues
                .Where(i => i.Kind == AssetBudgetKind.Texture && i.Selected)
                .Select(i => new TextureCompressionBatchItem { InputPath = i.DiskPath, DisplayName = Path.GetFileName(i.AssetPath) })
                .ToList();
            if (items.Count == 0) return;

            var service = new TextureCompressionService();
            var runner = new TextureCompressionBatchRunner(service);
            var template = new TextureCompressionRequest
            {
                Mode = _texMode,
                Level = TextureOptimizationLevel.Standard,
                LossyQuality = TextureLossyQuality.Balanced,
                Overwrite = false,
                OverwriteSource = replaceSource,
                BackupSource = true,
            };

            _isRunning = true;
            _progressFraction = 0f;
            _progressText = "准备压缩贴图…";
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var progress = new Progress<TextureCompressionBatchProgress>(p =>
            {
                Enqueue(() =>
                {
                    _progressFraction = p.OverallFraction;
                    _progressText = $"[{p.Index + 1}/{p.Total}] {p.DisplayName}: {p.Status}";
                });
            });

            Task.Run(async () =>
            {
                try
                {
                    var res = await runner.RunAsync(items, template, false, replaceSource, progress, ct);
                    Enqueue(() =>
                    {
                        _isRunning = false;
                        AssetDatabase.Refresh();
                        _status = $"贴图批处理完成：成功 {res.SucceededCount}，失败 {res.FailedCount}" + (res.Canceled ? "（已取消）" : "");
                        _statusIsError = res.FailedCount > 0;
                        RunScan(_status, _statusIsError);
                    });
                }
                catch (Exception ex)
                {
                    Enqueue(() =>
                    {
                        _isRunning = false;
                        _status = "贴图批处理异常：" + ex.Message;
                        _statusIsError = true;
                    });
                }
            });
        }

        private void RunVideoBatch()
        {
            if (!ValidateBatch(AssetBudgetKind.Video)) return;
            bool replaceSource = _overwriteSourceOnCompress;
            var items = _result.Issues
                .Where(i => i.Kind == AssetBudgetKind.Video && i.Selected)
                .Select(i => new VideoCompressionBatchItem { InputPath = i.DiskPath, DisplayName = Path.GetFileName(i.AssetPath) })
                .ToList();
            if (items.Count == 0) return;

            var service = new VideoCompressionService();
            var runner = new VideoCompressionBatchRunner(service);
            var template = new VideoCompressionRequest
            {
                Resolution = _videoRes,
                FrameRate = VideoFrameRate.Fps24,
                Quality = VideoQuality.Default,
                Overwrite = false,
                OverwriteSource = replaceSource,
            };

            _isRunning = true;
            _progressFraction = 0f;
            _progressText = "准备转码视频…";
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var progress = new Progress<VideoCompressionBatchProgress>(p =>
            {
                Enqueue(() =>
                {
                    _progressFraction = p.OverallFraction;
                    _progressText = $"[{p.Index + 1}/{p.Total}] {p.DisplayName}: {p.Status}";
                });
            });

            Task.Run(async () =>
            {
                try
                {
                    var res = await runner.RunAsync(items, template, false, replaceSource, progress, ct);
                    Enqueue(() =>
                    {
                        _isRunning = false;
                        AssetDatabase.Refresh();
                        _status = $"视频批处理完成：成功 {res.SucceededCount}，失败 {res.FailedCount}" + (res.Canceled ? "（已取消）" : "");
                        _statusIsError = res.FailedCount > 0;
                        RunScan(_status, _statusIsError);
                    });
                }
                catch (Exception ex)
                {
                    Enqueue(() =>
                    {
                        _isRunning = false;
                        _status = "视频批处理异常：" + ex.Message;
                        _statusIsError = true;
                    });
                }
            });
        }

        private void RunModelBatch()
        {
            if (!ValidateBatch(AssetBudgetKind.ModelMaterial)) return;
            var paths = _result.Issues.Where(i => i.Kind == AssetBudgetKind.ModelMaterial && i.Selected)
                .Select(i => i.AssetPath).ToArray();
            try { RunScan(ModelMaterialImporter.ProcessModels(paths)); }
            catch (Exception ex) { RunScan(ex.Message, true); }
        }
    }
}
