using UnityEngine.UIElements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.TextureCompressor
{
    public sealed class TextureCompressorPanel : IXYUIToolkitPanel
    {
        private const string PrefPrefix = "XYHubTools.TextureCompressor.";
        private static string Prefix => PrefPrefix;
        private static readonly string[] ModeLabels =
        {
            "无损优化（PNG/JPG/TGA/TIFF/BMP，像素不变）",
            "有损压缩（PNG/JPG/TGA/TIFF/BMP）",
        };

        private static readonly string[] LevelLabels =
        {
            "快速（oxipng -o 2）",
            "标准（oxipng -o 4）",
            "极致（oxipng -o 6，较慢）",
        };

        private static readonly string[] LossyQualityLabels =
        {
            "高质量（PNG 0-95 / JPG 90 / 调色板 256 色）",
            "平衡（推荐，PNG 0-85 / JPG 82 / 调色板 256 色）",
            "小体积（PNG 0-70 / JPG 70 / 调色板 128 色）",
        };

        private readonly Action _repaint;
        private readonly List<string> _sourcePaths = new List<string>();
        private readonly List<TextureCompressionBatchItemResult> _results =
            new List<TextureCompressionBatchItemResult>();
        private readonly object _progressLock = new object();
        private TextureCompressionService _service;
        private CancellationTokenSource _cancellation;
        private Task<TextureCompressionBatchResult> _runningTask;
        private TextureCompressionBatchProgress _pendingProgress;
        private bool _hasPendingProgress;
        private int _session;
        private TextureCompressionMode _mode = TextureCompressionDefaults.Mode;
        private TextureOptimizationLevel _level = TextureCompressionDefaults.Level;
        private TextureLossyQuality _lossyQuality = TextureCompressionDefaults.LossyQuality;
        private bool _overwrite;
        private bool _overwriteSource;
        private bool _backupSource = true;
        private string _backupDirectory = "";

        private bool _isProcessing;
        private int _activeBatchCount;
        private float _progress;
        private string _status = "在 Project 窗口多选 PNG / JPG / TGA / TIFF / BMP 贴图，然后点击“添加当前选中的贴图”。";
        private string _oxipngPath;
        private string _pngquantPath;
        private string _jpegoptimPath;
        private string _ffmpegPath;
        private double _nextRepaint;
        // 引擎可用性缓存（避免每帧 OnGUI 做 4 次 File.Exists）
        private bool _enginesChecked;
        private bool _oxipngReady;
        private bool _pngquantReady;
        private bool _jpegoptimReady;
        private bool _ffmpegReady;
        private double _nextEngineCheck;

        public TextureCompressorPanel(Action repaint)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _session++;
            _results.Clear();
            _mode = LoadEnum("ModeV1", TextureCompressionDefaults.Mode);
            _level = LoadEnum("LevelV1", TextureCompressionDefaults.Level);
            _lossyQuality = LoadEnum("LossyQualityV1", TextureCompressionDefaults.LossyQuality);
            _overwrite = EditorPrefs.GetBool(Prefix + "OverwriteV1", false);
            _overwriteSource = EditorPrefs.GetBool(Prefix + "OverwriteSourceV1", false);
            _backupSource = EditorPrefs.GetBool(Prefix + "BackupSourceV1", true);
            _backupDirectory = EditorPrefs.GetString(Prefix + "BackupDirectoryV1", "");
            if (_overwriteSource)
                _overwrite = false;
            if (_sourcePaths.Count == 0)
                AddSelectedTextures(false);

            _oxipngPath = TextureCompressionService.ResolveOxipngPath();
            _pngquantPath = TextureCompressionService.ResolvePngquantPath();
            _jpegoptimPath = TextureCompressionService.ResolveJpegoptimPath();
            _ffmpegPath = TextureCompressionService.ResolveFfmpegPath();
            _enginesChecked = false;
            _service = new TextureCompressionService(
                _oxipngPath,
                _pngquantPath,
                _jpegoptimPath,
                _ffmpegPath
            );
            EditorApplication.update += OnEditorUpdate;
            Selection.selectionChanged += OnSelectionChanged;
        }

        public void Cleanup()
        {
            _session++;
            _isProcessing = false;
            EditorPrefs.SetInt(Prefix + "ModeV1", (int)_mode);
            EditorPrefs.SetInt(Prefix + "LevelV1", (int)_level);
            EditorPrefs.SetInt(Prefix + "LossyQualityV1", (int)_lossyQuality);
            EditorPrefs.SetBool(Prefix + "OverwriteV1", _overwrite);
            EditorPrefs.SetBool(Prefix + "OverwriteSourceV1", _overwriteSource);
            EditorPrefs.SetBool(Prefix + "BackupSourceV1", _backupSource);
            EditorPrefs.SetString(Prefix + "BackupDirectoryV1", _backupDirectory ?? "");
            EditorApplication.update -= OnEditorUpdate;
            Selection.selectionChanged -= OnSelectionChanged;

            CancellationTokenSource cancellation = _cancellation;
            _cancellation = null;
            Task<TextureCompressionBatchResult> task = _runningTask;
            _runningTask = null;
            if (cancellation != null)
                cancellation.Cancel();
            if (task != null)
            {
                task.ContinueWith(
                    t =>
                    {
                        var ignored = t.Exception;
                        cancellation?.Dispose();
                    },
                    TaskScheduler.Default
                );
            }
            else
            {
                cancellation?.Dispose();
            }
        }

        private void OnSelectionChanged()
        {
            _repaint();
        }

        public VisualElement CreateGUI()
        {
            var page = MediaForm.Page();
            MediaForm.Help(page, "支持 PNG / JPG / TGA / TIFF / BMP。仅在文件更小且有效时写入，不调整像素尺寸及导入设置；默认新建 Compressed/ 输出。");
            bool windows = Application.platform == RuntimePlatform.WindowsEditor;
            var engines = MediaForm.Card(page, "压缩引擎");
            var engineState = MediaForm.Note(engines, "");
            var download = MediaForm.FFmpeg(engines, () =>
            {
                _enginesChecked = false;
                _ffmpegPath = TextureCompressionService.ResolveFfmpegPath();
                _service = new TextureCompressionService(_oxipngPath, _pngquantPath, _jpegoptimPath, _ffmpegPath);
            });
            var source = MediaForm.Card(page, "源贴图");
            var entries = new VisualElement();
            source.Add(entries);
            var sourceActions = MediaForm.Row(source);
            var parameters = MediaForm.Card(page, "压缩参数");
            var run = MediaForm.Card(page, "执行");
            var outputs = MediaForm.Card(page, "压缩结果");
            int pastOutputs = -1;
            bool pastBusy = false;
            void Sources()
            {
                entries.Clear();
                var missing = new List<string>();
                foreach (var path in _sourcePaths)
                {
                    var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                    if (!texture)
                    {
                        missing.Add(path);
                        continue;
                    }

                    var row = MediaForm.Row(entries);
                    long bytes = 0;
                    try
                    {
                        var file = new FileInfo(Path.Combine(ProjectRoot, path));
                        if (file.Exists)
                            bytes = file.Length;
                    }
                    catch (IOException)
                    {
                    }

                    var label = MediaForm.Note(row, $"{texture.name} · {texture.width} × {texture.height} · {FormatBytes(bytes)}");
                    label.tooltip = path;
                    label.style.flexGrow = 1;
                    MediaForm.Button(row, "移除", () =>
                    {
                        _sourcePaths.Remove(path);
                        Sources();
                        Parameters();
                    });
                }

                foreach (var path in missing)
                    _sourcePaths.Remove(path);
                if (_sourcePaths.Count == 0)
                    entries.Add(XYUIToolkit.EmptyState("还没有待压缩贴图", "从 Project 添加贴图或整个文件夹。"));
            }

            void Parameters()
            {
                parameters.Clear();
                parameters.Add(XYUIToolkit.SectionHeader("输出与备份"));
                MediaForm.Check(parameters, "覆盖源文件（保留 .meta / GUID）", _overwriteSource, v =>
                {
                    _overwriteSource = v;
                    if (v)
                        _overwrite = false;
                    Parameters();
                });
                if (_overwriteSource)
                {
                    MediaForm.Help(parameters, "将替换源贴图。再次压缩前建议先恢复原件。", HelpBoxMessageType.Warning);
                    MediaForm.Check(parameters, "覆盖前备份原件（推荐）", _backupSource, v =>
                    {
                        _backupSource = v;
                        Parameters();
                    });
                    if (_backupSource)
                    {
                        var dir = MediaForm.Field(parameters, new TextField("备份目录") { isDelayed = true }, _backupDirectory ?? "", v =>
                        {
                            _backupDirectory = v;
                            Parameters();
                        });
                        var row = MediaForm.Row(parameters);
                        MediaForm.Button(row, "浏览", () =>
                        {
                            var path = EditorUtility.OpenFolderPanel("选择原件备份目录", ResolveBackupDirectory(), "");
                            if (!string.IsNullOrEmpty(path))
                                dir.value = path;
                        });
                        MediaForm.Button(row, "默认", () => dir.value = "");
                        string resolved = ResolveBackupDirectory();
                        if (TextureCompressionService.IsInsideProjectAssets(resolved))
                            MediaForm.Help(parameters, "备份目录不能位于 Assets 内。", HelpBoxMessageType.Error);
                        else
                            MediaForm.Note(parameters, "实际备份路径：" + resolved);
                    }
                    else
                        MediaForm.Help(parameters, "未备份原件，替换后本工具无法恢复。", HelpBoxMessageType.Warning);
                }

                MediaForm.Check(parameters, "覆盖已有输出文件", _overwrite, v =>
                {
                    _overwrite = v;
                    Parameters();
                }).SetEnabled(!_overwriteSource);
                if (_overwrite)
                    MediaForm.Help(parameters, "仅替换本工具的 <源名>.compressed.*。重复有损压缩会降低画质。", HelpBoxMessageType.Warning);
                parameters.Add(XYUIToolkit.SectionHeader("编码参数"));
                CountSourceFormats(out int png, out int jpg, out int tga, out int tif, out int bmp);
                MediaForm.Note(parameters, $"当前列表：PNG {png} / JPG {jpg} / TGA {tga} / TIFF {tif} / BMP {bmp}");
                MediaForm.Choice(parameters, "压缩模式", (int)_mode, ModeLabels, i =>
                {
                    _mode = (TextureCompressionMode)i;
                    Parameters();
                });
                MediaForm.Choice(parameters, "PNG 优化强度", (int)_level, LevelLabels, i => _level = (TextureOptimizationLevel)i).SetEnabled(png > 0);
                if (_mode == TextureCompressionMode.Lossy)
                {
                    MediaForm.Choice(parameters, "有损质量", (int)_lossyQuality, LossyQualityLabels, i => _lossyQuality = (TextureLossyQuality)i);
                    MediaForm.Help(parameters, "PNG 量化可能改变透明像素 RGB；JPG 按质量重新编码。调色板 TGA/TIFF/BMP 仅适用于不透明贴图，有透明通道时改用无损或保留 BMP。", HelpBoxMessageType.Warning);
                }

                MediaForm.Button(parameters, "恢复默认参数", () =>
                {
                    ResetDefaults();
                    Parameters();
                });
            }

            void Outputs()
            {
                outputs.Clear();
                pastOutputs = _results.Count;
                outputs.Add(XYUIToolkit.SectionHeader($"压缩结果（{pastOutputs}）"));
                foreach (var item in _results)
                {
                    var row = MediaForm.Card(outputs, DisplayName(item.Item));
                    if (!item.Succeeded)
                    {
                        MediaForm.Help(row, Clip(item.Error, 600), HelpBoxMessageType.Error);
                        continue;
                    }

                    if (item.Result.PreservedOriginal)
                        MediaForm.Note(row, "未写入，保留原件。");
                    else if (!string.IsNullOrEmpty(item.OutputPath))
                    {
                        MediaForm.Note(row, $"{ToDisplayPath(item.OutputPath)} · {FormatBytes(item.Result.InputBytes)} → {FormatBytes(item.Result.OutputBytes)}（{FormatSaving(item.Result)}）");
                        var before = ResolveCompareSource(item);
                        var actions = MediaForm.Row(row);
                        bool comparable = !string.IsNullOrEmpty(before) && File.Exists(before) && File.Exists(item.OutputPath) && !string.Equals(Path.GetFullPath(before), Path.GetFullPath(item.OutputPath), StringComparison.OrdinalIgnoreCase);
                        MediaForm.Button(actions, "对比", () => TextureCompareWindow.Open(before, item.OutputPath)).SetEnabled(comparable);
                        MediaForm.Button(actions, "显示", () => EditorUtility.RevealInFinder(item.OutputPath));
                    }

                    if (!string.IsNullOrEmpty(item.Result.Note))
                        MediaForm.Help(row, item.Result.Note, item.Result.Warning ? HelpBoxMessageType.Warning : HelpBoxMessageType.Info);
                    if (!string.IsNullOrEmpty(item.Result.BackupPath))
                        MediaForm.Note(row, "原文件备份：" + ToDisplayPath(item.Result.BackupPath));
                }
            }

            var add = MediaForm.Button(sourceActions, "添加当前选中的贴图", () =>
            {
                AddSelectedTextures(true);
                Sources();
                Parameters();
            });
            var clear = MediaForm.Button(sourceActions, "清空列表", () =>
            {
                _sourcePaths.Clear();
                _results.Clear();
                _status = "列表已清空。";
                Sources();
                Parameters();
                Outputs();
            });
            var start = MediaForm.Button(run, "开始压缩", StartCompression, true);
            var cancel = MediaForm.Button(run, "取消压缩", () => _cancellation?.Cancel());
            var bar = MediaForm.Progress(run);
            var status = MediaForm.Note(run, "");
            void Sync()
            {
                RefreshEngineAvailability(windows);
                string Ready(bool value) => value ? "就绪" : "缺失";
                engineState.text = windows ? $"oxipng {Ready(_oxipngReady)} · pngquant {Ready(_pngquantReady)} · jpegoptim {Ready(_jpegoptimReady)} · FFmpeg {Ready(_ffmpegReady)}" : "仅支持 Windows x64 编辑器。";
                engineState.tooltip = string.Join("\n", new[] { _oxipngPath, _pngquantPath, _jpegoptimPath, _ffmpegPath });
                MediaForm.Visible(download, windows && !_ffmpegReady);
                add.SetEnabled(!_isProcessing && HasSelectedCandidate());
                clear.SetEnabled(!_isProcessing && _sourcePaths.Count > 0);
                entries.SetEnabled(!_isProcessing);
                parameters.SetEnabled(!_isProcessing);
                start.text = _sourcePaths.Count > 1 ? $"开始批量压缩（{_sourcePaths.Count} 张）" : "开始压缩";
                start.SetEnabled(windows && _sourcePaths.Count > 0 && NeededEnginesReady(_oxipngReady, _pngquantReady, _jpegoptimReady, _ffmpegReady));
                MediaForm.Visible(start, !_isProcessing);
                MediaForm.Visible(cancel, _isProcessing);
                MediaForm.Visible(bar, _isProcessing);
                if (_isProcessing)
                {
                    bar.value = _progress;
                    bar.title = Mathf.RoundToInt(_progress * 100) + "%";
                }

                status.text = _status;
                if (!_isProcessing && (pastOutputs != _results.Count || pastBusy))
                    Outputs();
                pastBusy = _isProcessing;
                MediaForm.Visible(outputs, !_isProcessing && _results.Count > 0);
            }

            Sources();
            Parameters();
            Sync();
            page.schedule.Execute(Sync).Every(200);
            return page;
        }
        /// <summary>每 2 秒检查一次内置引擎文件是否存在（结果缓存，不在每帧 OnGUI 里做磁盘 I/O）。</summary>
        private void RefreshEngineAvailability(bool windowsEditor)
        {
            double now = EditorApplication.timeSinceStartup;
            if (_enginesChecked && now < _nextEngineCheck)
                return;
            _enginesChecked = true;
            _nextEngineCheck = now + 2.0;
            _oxipngReady = windowsEditor && !string.IsNullOrEmpty(_oxipngPath) && File.Exists(_oxipngPath);
            _pngquantReady = windowsEditor && !string.IsNullOrEmpty(_pngquantPath) && File.Exists(_pngquantPath);
            _jpegoptimReady = windowsEditor && !string.IsNullOrEmpty(_jpegoptimPath) && File.Exists(_jpegoptimPath);
            _ffmpegReady = windowsEditor && !string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath);
        }

        private bool NeededEnginesReady(
            bool oxipngReady,
            bool pngquantReady,
            bool jpegoptimReady,
            bool ffmpegReady
        )
        {
            bool needOxipng = false;
            bool needPngquant = false;
            bool needJpeg = false;
            bool needFfmpeg = false;
            for (int i = 0; i < _sourcePaths.Count; i++)
            {
                if (!TextureCompressionCore.TryGetSourceFormat(_sourcePaths[i], out TextureSourceFormat format))
                    continue;
                if (format == TextureSourceFormat.Jpeg)
                {
                    needJpeg = true;
                }
                else if (format == TextureSourceFormat.Png)
                {
                    needOxipng = true;
                    if (_mode == TextureCompressionMode.Lossy)
                        needPngquant = true;
                }
                else
                {
                    needFfmpeg = true;
                }
            }
            return (!needOxipng || oxipngReady)
                && (!needPngquant || pngquantReady)
                && (!needJpeg || jpegoptimReady)
                && (!needFfmpeg || ffmpegReady);
        }

        private void CountSourceFormats(
            out int pngCount,
            out int jpegCount,
            out int tgaCount,
            out int tiffCount,
            out int bmpCount
        )
        {
            pngCount = 0;
            jpegCount = 0;
            tgaCount = 0;
            tiffCount = 0;
            bmpCount = 0;
            for (int i = 0; i < _sourcePaths.Count; i++)
            {
                if (!TextureCompressionCore.TryGetSourceFormat(_sourcePaths[i], out TextureSourceFormat format))
                    continue;
                switch (format)
                {
                    case TextureSourceFormat.Png:
                        pngCount++;
                        break;
                    case TextureSourceFormat.Jpeg:
                        jpegCount++;
                        break;
                    case TextureSourceFormat.Tga:
                        tgaCount++;
                        break;
                    case TextureSourceFormat.Tiff:
                        tiffCount++;
                        break;
                    case TextureSourceFormat.Bmp:
                        bmpCount++;
                        break;
                }
            }
        }


        private static string ResolveCompareSource(TextureCompressionBatchItemResult item)
        {
            if (!string.IsNullOrEmpty(item.Result.BackupPath) && File.Exists(item.Result.BackupPath))
                return item.Result.BackupPath;
            return item.Item != null ? item.Item.InputPath : null;
        }

        private void AddSelectedTextures(bool reportStatus)
        {
            UnityEngine.Object[] selected = Selection.objects;
            int added = 0;
            int skipped = 0;
            bool addedCompressed = false;
            bool addedHasHistory = false;
            for (int i = 0; i < selected.Length; i++)
            {
                string assetPath = AssetDatabase.GetAssetPath(selected[i]);
                if (string.IsNullOrEmpty(assetPath)
                    || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    continue;
                }

                if (AssetDatabase.IsValidFolder(assetPath))
                {
                    string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { assetPath });
                    for (int j = 0; j < guids.Length; j++)
                    {
                        string nestedPath = AssetDatabase.GUIDToAssetPath(guids[j]);
                        if (TryAddTexturePath(nestedPath, ref skipped))
                        {
                            added++;
                            if (IsLikelyCompressedOutput(nestedPath))
                                addedCompressed = true;
                            if (TextureCompressionService.HasBackupHistory(
                                Path.Combine(ProjectRoot, nestedPath),
                                ResolveBackupDirectory()
                            ))
                                addedHasHistory = true;
                        }
                    }
                    continue;
                }

                if (TryAddTexturePath(assetPath, ref skipped))
                {
                    added++;
                    if (IsLikelyCompressedOutput(assetPath))
                        addedCompressed = true;
                    if (TextureCompressionService.HasBackupHistory(
                        Path.Combine(ProjectRoot, assetPath),
                        ResolveBackupDirectory()
                    ))
                        addedHasHistory = true;
                }
            }

            if (!reportStatus)
            {
                if (added > 0)
                    _status = "已从当前选择添加 " + added + " 张贴图。";
                return;
            }

            if (added > 0)
            {
                _status = skipped > 0
                    ? "已添加 " + added + " 张贴图，跳过 " + skipped + " 个不支持格式的资源。"
                    : "已添加 " + added + " 张贴图。";
                if (addedCompressed)
                {
                    _status += "\n注意：选中的贴图看起来已是压缩输出（Compressed/ 目录或 .compressed 命名），"
                        + "再次有损压缩会继续降低画质。";
                }
                if (addedHasHistory)
                {
                    _status += "\n注意：有贴图之前已被本工具覆盖压缩过（备份目录中留有原件备份）；"
                        + "再次压缩会以当前已压缩文件为输入，如需重压请先从备份恢复原件。";
                }
            }
            else if (skipped > 0)
            {
                _status = "当前选择中没有可压缩的 PNG / JPG / TGA / TIFF / BMP 贴图（跳过 " + skipped + " 个不支持格式的资源）。";
            }
            else
            {
                _status = "请在 Project 窗口选中一个或多个 PNG / JPG / TGA / TIFF / BMP 贴图。";
            }
        }

        private bool TryAddTexturePath(string assetPath, ref int skipped)
        {
            if (string.IsNullOrEmpty(assetPath)
                || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                return false;
            }
            if (!TextureCompressionCore.IsSupportedInput(assetPath))
            {
                skipped++;
                return false;
            }
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath) == null)
            {
                skipped++;
                return false;
            }
            if (_sourcePaths.Contains(assetPath))
                return false;

            _sourcePaths.Add(assetPath);
            return true;
        }

        private static bool IsLikelyCompressedOutput(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return false;
            string fileName = Path.GetFileNameWithoutExtension(assetPath);
            if (fileName.IndexOf(".compressed", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string normalized = assetPath.Replace('\\', '/');
            return normalized.IndexOf("/Compressed/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasSelectedCandidate()
        {
            UnityEngine.Object[] selected = Selection.objects;
            for (int i = 0; i < selected.Length; i++)
            {
                string assetPath = AssetDatabase.GetAssetPath(selected[i]);
                if (!string.IsNullOrEmpty(assetPath)
                    && assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private void StartCompression()
        {
            int session = _session;
            if (_isProcessing)
                return;

            var items = new List<TextureCompressionBatchItem>(_sourcePaths.Count);
            for (int i = 0; i < _sourcePaths.Count; i++)
            {
                string assetPath = _sourcePaths[i];
                if (string.IsNullOrEmpty(assetPath)
                    || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    EditorUtility.DisplayDialog(
                        "贴图压缩",
                        "请选择 Assets 目录内的 PNG / JPG / TGA / TIFF / BMP 贴图：" + assetPath,
                        "确定"
                    );
                    return;
                }

                string inputPath = Path.GetFullPath(Path.Combine(ProjectRoot, assetPath));
                if (!File.Exists(inputPath))
                {
                    EditorUtility.DisplayDialog("贴图压缩", "源贴图文件不存在：" + inputPath, "确定");
                    return;
                }

                if (!TextureCompressionCore.IsSupportedInput(inputPath))
                {
                    EditorUtility.DisplayDialog("贴图压缩", "仅支持 PNG / JPG / TGA / TIFF / BMP 贴图：" + assetPath, "确定");
                    return;
                }

                items.Add(new TextureCompressionBatchItem
                {
                    InputPath = inputPath,
                    DisplayName = Path.GetFileNameWithoutExtension(assetPath),
                });
            }

            if (items.Count == 0)
            {
                EditorUtility.DisplayDialog("贴图压缩", "请先添加至少一张 PNG / JPG / TGA / TIFF / BMP 贴图。", "确定");
                return;
            }

            if (_overwriteSource && _backupSource
                && TextureCompressionService.IsInsideProjectAssets(ResolveBackupDirectory()))
            {
                EditorUtility.DisplayDialog(
                    "贴图压缩",
                    "备份目录不能位于 Assets 内：" + ResolveBackupDirectory()
                    + "\n\n请在面板中更改备份目录，或关闭原件备份。",
                    "确定"
                );
                return;
            }

            if (_overwriteSource
                && !EditorUtility.DisplayDialog(
                    "覆盖源文件",
                    "将提交 " + items.Count + " 张源贴图，只有比原文件更小且结构有效时才会替换。\n"
                    + (_backupSource
                        ? "替换前会把原件备份到：" + ResolveBackupDirectory()
                        : "未开启原件备份：替换后无法通过本工具恢复原文件。")
                    + "\n\n确定继续？",
                    "提交压缩",
                    "取消"
                ))
            {
                return;
            }

            _isProcessing = true;
            _progress = 0f;
            _status = items.Count > 1 ? "正在准备批量压缩…" : "正在准备压缩…";
            _results.Clear();
            _activeBatchCount = items.Count;
            lock (_progressLock)
            {
                _pendingProgress = null;
                _hasPendingProgress = false;
            }

            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            _repaint();

            var template = new TextureCompressionRequest
            {
                Mode = _mode,
                Level = _level,
                LossyQuality = _lossyQuality,
                BackupSource = _backupSource,
                BackupDirectory = _backupSource ? ResolveBackupDirectory() : null,
            };
            var runner = new TextureCompressionBatchRunner(_service);
            try
            {
                _runningTask = runner.RunAsync(
                    items,
                    template,
                    _overwrite,
                    _overwriteSource,
                    new InlineProgress(QueueProgress),
                    cancellation.Token
                );
            }
            catch (Exception exception)
            {
                _isProcessing = false;
                _cancellation = null;
                cancellation.Dispose();
                CompleteFailure(session, exception);
            }
        }

        private void QueueProgress(TextureCompressionBatchProgress progress)
        {
            if (progress == null)
                return;
            lock (_progressLock)
            {
                _pendingProgress = progress;
                _hasPendingProgress = true;
            }
        }

        private void ApplyPendingProgress()
        {
            TextureCompressionBatchProgress progress;
            lock (_progressLock)
            {
                if (!_hasPendingProgress)
                    return;
                progress = _pendingProgress;
                _pendingProgress = null;
                _hasPendingProgress = false;
            }
            if (progress == null)
                return;

            _progress = Mathf.Clamp01(progress.OverallFraction);
            string prefix = progress.Total > 1
                ? "[" + progress.Index + "/" + progress.Total + "] " + progress.DisplayName + "\n"
                : "";
            _status = prefix + progress.Status;
        }

        private void CompleteCompression(int session, Task<TextureCompressionBatchResult> task)
        {
            if (session != _session)
                return;
            try
            {
                if (task.IsFaulted)
                {
                    Exception inner = task.Exception != null ? task.Exception.GetBaseException() : null;
                    throw inner ?? new Exception("未知错误");
                }
                if (task.IsCanceled)
                {
                    _progress = 0f;
                    _status = "压缩已取消。";
                    return;
                }

                TextureCompressionBatchResult result = task.Result;
                if (session != _session)
                    return;
                ImportOutputs(result);
                if (session != _session)
                    return;
                _results.Clear();
                _results.AddRange(result.Items);
                _progress = 1f;
                _status = BuildResultStatus(result, _activeBatchCount);
                Debug.Log("[XY Texture Compressor] " + _status);
            }
            catch (Exception exception)
            {
                if (session == _session)
                {
                    _progress = 0f;
                    _status = "压缩失败：" + exception.Message;
                    Debug.LogException(exception);
                    EditorUtility.DisplayDialog("贴图压缩失败", Clip(exception.Message, 1200), "确定");
                }
            }
            finally
            {
                if (session == _session)
                {
                    _isProcessing = false;
                    _cancellation?.Dispose();
                    _cancellation = null;
                    lock (_progressLock)
                    {
                        _pendingProgress = null;
                        _hasPendingProgress = false;
                    }
                    _repaint();
                }
            }
        }

        private void CompleteFailure(int session, Exception exception)
        {
            if (session != _session)
                return;
            _progress = 0f;
            _status = "压缩失败：" + exception.Message;
            Debug.LogException(exception);
            EditorUtility.DisplayDialog("贴图压缩失败", Clip(exception.Message, 1200), "确定");
            _repaint();
        }

        private void ImportOutputs(TextureCompressionBatchResult result)
        {
            if (result.SucceededCount == 0)
                return;

            AssetDatabase.Refresh();
            Texture2D lastTexture = null;
            for (int i = 0; i < result.Items.Count; i++)
            {
                TextureCompressionBatchItemResult item = result.Items[i];
                if (!item.Succeeded || item.Result.PreservedOriginal
                    || string.IsNullOrEmpty(item.OutputPath)
                    || !File.Exists(item.OutputPath))
                {
                    continue;
                }

                string assetPath;
                try
                {
                    assetPath = ToAssetPath(item.OutputPath);
                }
                catch (Exception)
                {
                    continue;
                }

                try
                {
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                    Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                    if (texture != null)
                        lastTexture = texture;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[XY Texture Compressor] 输出导入失败：" + assetPath + "\n" + exception.Message);
                }
            }

            if (lastTexture != null)
                EditorGUIUtility.PingObject(lastTexture);
        }

        private static string BuildResultStatus(TextureCompressionBatchResult result, int total)
        {
            var lines = new List<string>();
            if (result.Canceled)
            {
                lines.Add(
                    "压缩已取消：成功 " + result.SucceededCount + "，失败 "
                    + result.FailedCount + "，共 " + total + " 张。"
                );
            }
            else if (total > 1)
            {
                long inputBytes = 0L;
                long outputBytes = 0L;
                for (int i = 0; i < result.Items.Count; i++)
                {
                    if (!result.Items[i].Succeeded)
                        continue;
                    inputBytes += result.Items[i].Result.InputBytes;
                    outputBytes += result.Items[i].Result.OutputBytes;
                }
                lines.Add(
                    "批量压缩完成：成功 " + result.SucceededCount + "，失败 "
                    + result.FailedCount + "，共 " + total + " 张。"
                );
                if (result.SucceededCount > 0)
                {
                    lines.Add(
                        "合计：" + FormatBytes(inputBytes) + " → " + FormatBytes(outputBytes)
                        + "（" + FormatSaving(inputBytes, outputBytes) + "）"
                    );
                }
            }
            else if (result.SucceededCount == 1)
            {
                TextureCompressionBatchItemResult item = result.Items[0];
                if (item.Result.PreservedOriginal)
                {
                    lines.Add("压缩完成：结果未变小，未写入（已保留原件）");
                }
                else
                {
                    lines.Add(
                        "压缩完成：" + FormatBytes(item.Result.InputBytes) + " → "
                        + FormatBytes(item.Result.OutputBytes)
                        + "（" + FormatSaving(item.Result) + "）"
                    );
                }
                if (!string.IsNullOrEmpty(item.Result.Note))
                    lines.Add(item.Result.Note);
                if (!string.IsNullOrEmpty(item.Result.BackupPath))
                    lines.Add("原文件备份：" + ToDisplayPath(item.Result.BackupPath));
                if (item.Result.PreservedOriginal && item.Item != null)
                    lines.Add(ToDisplayPath(item.Item.InputPath));
                else if (!string.IsNullOrEmpty(item.OutputPath))
                    lines.Add(ToDisplayPath(item.OutputPath));
            }
            else
            {
                string error = result.Items.Count > 0 ? result.Items[0].Error : null;
                lines.Add("压缩失败：" + (string.IsNullOrEmpty(error) ? "未知错误" : error));
            }

            int failureLimit = total > 1 ? 6 : 0;
            int failures = 0;
            for (int i = 0; i < result.Items.Count && failures < failureLimit; i++)
            {
                TextureCompressionBatchItemResult item = result.Items[i];
                if (item.Succeeded)
                    continue;

                failures++;
                lines.Add("失败：" + DisplayName(item.Item) + " — " + Clip(item.Error, 300));
            }

            return string.Join("\n", lines.ToArray());
        }

        private static string DisplayName(TextureCompressionBatchItem item)
        {
            if (item == null)
                return "未知贴图";
            if (!string.IsNullOrEmpty(item.DisplayName))
                return item.DisplayName;
            return Path.GetFileName(item.InputPath);
        }

        private void OnEditorUpdate()
        {
            if (!_isProcessing)
                return;

            ApplyPendingProgress();

            Task<TextureCompressionBatchResult> task = _runningTask;
            if (task != null && task.IsCompleted)
            {
                _runningTask = null;
                CompleteCompression(_session, task);
                return;
            }

            if (EditorApplication.timeSinceStartup < _nextRepaint)
                return;
            _nextRepaint = EditorApplication.timeSinceStartup + 0.1d;
            _repaint();
        }

        private void ResetDefaults()
        {
            _mode = TextureCompressionDefaults.Mode;
            _level = TextureCompressionDefaults.Level;
            _lossyQuality = TextureCompressionDefaults.LossyQuality;
            _status = "已恢复默认参数。";
        }

        private static T LoadEnum<T>(string key, T fallback) where T : struct, Enum
        {
            int stored = EditorPrefs.GetInt(Prefix + key, Convert.ToInt32(fallback));
            return Enum.IsDefined(typeof(T), stored) ? (T)(object)stored : fallback;
        }

        private string ResolveBackupDirectory()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_backupDirectory))
                    return Path.GetFullPath(_backupDirectory);
                return Path.Combine(ProjectRoot, "TextureBackups");
            }
            catch (Exception)
            {
                return Path.Combine(ProjectRoot, "TextureBackups");
            }
        }

        private static string ProjectRoot =>
            Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        private static string ToAssetPath(string fullPath)
        {
            string full = Path.GetFullPath(fullPath);
            string root = ProjectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string prefix = root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("输出文件不在当前 Unity 项目内：" + full);
            return full.Substring(prefix.Length).Replace('\\', '/');
        }

        private static string ToDisplayPath(string fullPath)
        {
            try
            {
                return ToAssetPath(fullPath);
            }
            catch (Exception)
            {
                return fullPath;
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L)
                return (bytes / (1024d * 1024d)).ToString("F2") + " MB";
            if (bytes >= 1024L)
                return (bytes / 1024d).ToString("F1") + " KB";
            return bytes + " B";
        }

        private static string FormatSaving(TextureCompressionResult result)
        {
            if (result.PreservedOriginal)
                return "未减小";
            return FormatSaving(result.InputBytes, result.OutputBytes);
        }

        private static string FormatSaving(long inputBytes, long outputBytes)
        {
            if (inputBytes <= 0L || outputBytes >= inputBytes)
                return "未减小";
            double percent = (1d - outputBytes / (double)inputBytes) * 100d;
            return "节省 " + percent.ToString("F1") + "%";
        }

        private static string Clip(string value, int maximum) =>
            string.IsNullOrEmpty(value) || value.Length <= maximum
                ? value
                : value.Substring(0, maximum) + "…";

        private sealed class InlineProgress : IProgress<TextureCompressionBatchProgress>
        {
            private readonly Action<TextureCompressionBatchProgress> _callback;

            public InlineProgress(Action<TextureCompressionBatchProgress> callback)
            {
                _callback = callback;
            }

            public void Report(TextureCompressionBatchProgress value) => _callback(value);
        }
    }
}
