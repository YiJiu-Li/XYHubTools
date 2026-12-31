using UnityEngine.UIElements;
using UnityEditor.UIElements;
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
    public sealed class AssetBudgetPanel : IXYUIToolkitPanel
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

        public VisualElement CreateGUI()
        {
            var page = MediaForm.Page();
            var settings = MediaForm.Card(page, "预算阈值与预设");
            void Limit(string title, int value, Action<int> apply) => MediaForm.Field(settings, new IntegerField(title) { isDelayed = true }, value, apply);
            Limit("贴图最大边长 (px)", AssetBudgetSettings.MaxTextureDimension, v => AssetBudgetSettings.MaxTextureDimension = v);
            Limit("贴图上限 (KB)", AssetBudgetSettings.MaxTextureSizeKB, v => AssetBudgetSettings.MaxTextureSizeKB = v);
            Limit("视频最大边长 (px)", AssetBudgetSettings.MaxVideoDimension, v => AssetBudgetSettings.MaxVideoDimension = v);
            Limit("视频上限 (MB)", AssetBudgetSettings.MaxVideoSizeMB, v => AssetBudgetSettings.MaxVideoSizeMB = v);
            MediaForm.Check(settings, "检查模型未提取或异常材质", AssetBudgetSettings.CheckModelMaterials, v => AssetBudgetSettings.CheckModelMaterials = v);
            MediaForm.Check(settings, "导入超标资源时在 Console 提醒", AssetBudgetSettings.EnableImportWarning, v => AssetBudgetSettings.EnableImportWarning = v);
            MediaForm.Field(settings, new EnumField("贴图压缩预设", _texMode), (Enum)_texMode, v => _texMode = (TextureCompressionMode)v);
            MediaForm.Field(settings, new EnumField("视频分辨率预设", _videoRes), (Enum)_videoRes, v => _videoRes = (VideoResolutionLimit)v);
            MediaForm.Check(settings, "替换源文件（贴图会备份至 TextureBackups/）", _overwriteSourceOnCompress, v => _overwriteSourceOnCompress = v);
            var scan = MediaForm.Card(page, "扫描范围");
            var path = MediaForm.Field(scan, new TextField("扫描目录") { isDelayed = true }, _scanFolder, v =>
            {
                _scanFolder = v;
                EditorPrefs.SetString(PrefFolder, v ?? "Assets");
            });
            var scanActions = MediaForm.Row(scan);
            MediaForm.Button(scanActions, "用当前选中目录", () =>
            {
                var p = AssetDatabase.GetAssetPath(Selection.activeObject);
                if (!string.IsNullOrEmpty(p))
                    path.value = AssetDatabase.IsValidFolder(p) ? p : (Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "Assets");
            });
            MediaForm.Button(scanActions, "扫描超标资产", () => RunScan(), true);
            var state = MediaForm.Card(page, "运行状态");
            var status = XYUIToolkit.HelpBox("");
            state.Add(status);
            var progress = MediaForm.Progress(state);
            var cancel = MediaForm.Button(state, "取消当前批处理", () => _cts?.Cancel());
            var result = MediaForm.Card(page, "扫描结果");
            var summary = MediaForm.Note(result, "");
            var actions = MediaForm.Row(result);
            var textures = MediaForm.Button(actions, "批量压缩贴图", () =>
            {
                if (!_isRunning)
                    RunTextureBatch();
            });
            var videos = MediaForm.Button(actions, "批量转码视频", () =>
            {
                if (!_isRunning)
                    RunVideoBatch();
            });
            var models = MediaForm.Button(actions, "批量提取材质", () =>
            {
                if (!_isRunning)
                    RunModelBatch();
            });
            var download = MediaForm.FFmpeg(result, () => _ffmpegChecked = false);
            var templateWarning = XYUIToolkit.HelpBox("请到模型材质导入器选择含有效 Shader 的模板。", HelpBoxMessageType.Warning);
            result.Add(templateWarning);
            int activePage = 0, texCount = 0, vidCount = 0, modCount = 0;
            const int perPage = 40;
            var issues = new VisualElement();
            AssetBudgetScanResult shown = null;
            AssetBudgetKind? [] kinds =
            {
                null,
                AssetBudgetKind.Texture,
                AssetBudgetKind.Video,
                AssetBudgetKind.ModelMaterial
            };
            result.Add(XYUIToolkit.TabBar(new[] { "全部", "贴图", "视频", "模型材质" }, Array.IndexOf(kinds, _filterKind), i =>
            {
                _filterKind = kinds[i];
                activePage = 0;
                ListIssues();
            }));
            result.Add(issues);
            void Counts()
            {
                texCount = vidCount = modCount = 0;
                if (_result != null)
                    foreach (var issue in _result.Issues)
                    {
                        if (!issue.Selected)
                            continue;
                        if (issue.Kind == AssetBudgetKind.Texture)
                            texCount++;
                        else if (issue.Kind == AssetBudgetKind.Video)
                            vidCount++;
                        else if (issue.Kind == AssetBudgetKind.ModelMaterial)
                            modCount++;
                    }

                textures.text = $"批量压缩贴图 ({texCount})";
                videos.text = $"批量转码视频 ({vidCount})";
                models.text = $"批量提取材质 ({modCount})";
            }

            void ListIssues()
            {
                issues.Clear();
                Counts();
                if (_result == null)
                    return;
                var filtered = _result.Issues.Where(i => !_filterKind.HasValue || i.Kind == _filterKind.Value).ToList();
                if (filtered.Count == 0)
                {
                    issues.Add(XYUIToolkit.EmptyState(_result.Issues.Count == 0 ? "所有扫描资源均符合预算" : "此分类没有超标资源"));
                    return;
                }

                int pages = (filtered.Count + perPage - 1) / perPage;
                activePage = Mathf.Clamp(activePage, 0, pages - 1);
                if (pages > 1)
                {
                    var nav = MediaForm.Row(issues);
                    MediaForm.Button(nav, "上一页", () =>
                    {
                        activePage--;
                        ListIssues();
                    }).SetEnabled(activePage > 0);
                    MediaForm.Note(nav, $"{activePage + 1} / {pages}");
                    MediaForm.Button(nav, "下一页", () =>
                    {
                        activePage++;
                        ListIssues();
                    }).SetEnabled(activePage + 1 < pages);
                }

                foreach (var issue in filtered.Skip(activePage * perPage).Take(perPage))
                {
                    var card = XYUIToolkit.Card();
                    issues.Add(card);
                    var row = MediaForm.Row(card);
                    var kind = issue.Kind == AssetBudgetKind.Texture ? "贴图" : issue.Kind == AssetBudgetKind.Video ? "视频" : "模型材质";
                    row.Add(XYUIToolkit.StatusBadge(kind));
                    MediaForm.Check(row, Path.GetFileName(issue.AssetPath), issue.Selected, v =>
                    {
                        issue.Selected = v;
                        Counts();
                    }).style.flexGrow = 1;
                    MediaForm.Button(row, "定位", () =>
                    {
                        var asset = AssetDatabase.LoadMainAssetAtPath(issue.AssetPath);
                        if (asset)
                        {
                            Selection.activeObject = asset;
                            EditorGUIUtility.PingObject(asset);
                        }
                    });
                    MediaForm.Note(card, issue.AssetPath);
                    MediaForm.Note(card, issue.Summary);
                }
            }

            bool shaderReady = false;
            double templateCheck = 0;
            void Sync()
            {
                if (_result != null && !Current)
                {
                    _result = null;
                    _status = "目录或阈值已更改，请重新扫描。";
                    _statusIsError = false;
                }

                if (shown != _result)
                {
                    shown = _result;
                    activePage = 0;
                    ListIssues();
                    path.SetValueWithoutNotify(_scanFolder);
                }

                settings.SetEnabled(!_isRunning);
                scan.SetEnabled(!_isRunning);
                issues.SetEnabled(!_isRunning);
                status.text = _status;
                status.messageType = _statusIsError ? HelpBoxMessageType.Error : HelpBoxMessageType.Info;
                MediaForm.Visible(status, !string.IsNullOrEmpty(_status));
                MediaForm.Visible(state, _isRunning || !string.IsNullOrEmpty(_status));
                MediaForm.Visible(progress, _isRunning);
                MediaForm.Visible(cancel, _isRunning);
                if (_isRunning)
                {
                    progress.value = _progressFraction;
                    progress.title = _progressText;
                }

                MediaForm.Visible(result, _result != null);
                if (_result == null)
                    return;
                summary.text = $"{_result.RootFolder} · {_result.Issues.Count} 个超标（{AssetBudgetScanner.FormatBytes(_result.TotalOverBudgetBytes)}） · " + (_overwriteSourceOnCompress ? "替换源文件" : "保留源文件");
                var now = EditorApplication.timeSinceStartup;
                if (vidCount > 0 && (!_ffmpegChecked || now >= _nextFfmpegCheck))
                {
                    _ffmpegChecked = true;
                    _nextFfmpegCheck = now + 2;
                    string ff = VideoCompressionService.ResolveFFmpegPath();
                    _ffmpegAvailable = !string.IsNullOrEmpty(ff) && File.Exists(ff);
                }

                if (modCount > 0 && now >= templateCheck)
                {
                    templateCheck = now + 1;
                    shaderReady = ModelMaterialImporter.TemplateShader(ModelMaterialImporterSettings.GetCurrentTemplate()) != null;
                }

                MediaForm.Visible(download, vidCount > 0 && !_ffmpegAvailable);
                MediaForm.Visible(templateWarning, modCount > 0 && !shaderReady);
                textures.SetEnabled(!_isRunning && texCount > 0);
                videos.SetEnabled(!_isRunning && vidCount > 0 && _ffmpegAvailable);
                models.SetEnabled(!_isRunning && modCount > 0 && shaderReady);
            }

            Sync();
            page.schedule.Execute(Sync).Every(200);
            return page;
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
