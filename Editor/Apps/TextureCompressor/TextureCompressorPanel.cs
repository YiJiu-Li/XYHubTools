using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.TextureCompressor
{
    public sealed class TextureCompressorPanel : IXYPanel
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
        private Vector2 _scroll;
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

        public void Draw(float containerWidth)
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            GUILayout.Label("贴图压缩", XYEditorStyles.CenteredBoldTitle);
            EditorGUILayout.HelpBox(
                "支持项目内的 PNG / JPG / TGA / TIFF / BMP 贴图（PSD、EXR 等暂不支持）。"
                + "无损模式只优化文件编码、像素不变；有损模式：PNG 用 pngquant 量化颜色（可能改变全透明像素的 RGB），"
                + "JPG 用 jpegoptim 重新编码，TGA/TIFF/BMP 用 ffmpeg 转为 8 位调色板（仅限不透明贴图，含透明通道会自动改用无损；BMP 无无损格式）。"
                + "本工具不缩放贴图、不修改 TextureImporter 导入设置（显存由导入设置决定）。"
                + "默认输出到各自源目录的 Compressed 子目录，只有比源文件更小且结构有效才写入；"
                + "勾选“覆盖源文件”会替换源贴图（保留 .meta / GUID），可在下方控制是否备份原件及备份目录。",
                MessageType.Info
            );

            bool windowsEditor = Application.platform == RuntimePlatform.WindowsEditor;
            RefreshEngineAvailability(windowsEditor);
            bool oxipngReady = _oxipngReady;
            bool pngquantReady = _pngquantReady;
            bool jpegoptimReady = _jpegoptimReady;
            bool ffmpegReady = _ffmpegReady;
            if (!windowsEditor)
            {
                EditorGUILayout.HelpBox(
                    "贴图压缩仅随包提供 Windows x64 引擎，当前平台（" + Application.platform + "）不可用。",
                    MessageType.Error
                );
            }
            else if (oxipngReady && pngquantReady && jpegoptimReady && ffmpegReady)
            {
                EditorGUILayout.HelpBox(
                    "内置压缩引擎：oxipng 10.2.1（PNG 无损）+ pngquant 2.17.0（PNG 有损）"
                    + " + jpegoptim 1.5.7（JPG，内置 MozJPEG 库）"
                    + " + FFmpeg 9.1（TGA / TIFF / BMP）已就绪",
                    MessageType.None
                );
            }
            else
            {
                var missing = new List<string>();
                if (!oxipngReady) missing.Add("oxipng：" + _oxipngPath);
                if (!pngquantReady) missing.Add("pngquant：" + _pngquantPath);
                if (!jpegoptimReady) missing.Add("jpegoptim：" + _jpegoptimPath);
                if (!ffmpegReady) missing.Add("ffmpeg：" + _ffmpegPath);
                EditorGUILayout.HelpBox(
                    "未找到压缩引擎：" + string.Join("；", missing.ToArray()),
                    oxipngReady && pngquantReady && jpegoptimReady ? MessageType.Warning : MessageType.Error
                );
                if (!ffmpegReady)
                {
                    Framework.XYEditor.VideoCompressor.FFmpegDownloader.DrawStatusOrDownloadBox(() =>
                    {
                        _enginesChecked = false;
                        _ffmpegPath = TextureCompressionService.ResolveFfmpegPath();
                        _service = new TextureCompressionService(_oxipngPath, _pngquantPath, _jpegoptimPath, _ffmpegPath);
                        _repaint?.Invoke();
                    });
                    if (Framework.XYEditor.VideoCompressor.FFmpegDownloader.IsDownloading)
                        _repaint?.Invoke();
                }
            }

            DrawSourceList();
            DrawParameters();

            GUILayout.Space(6f);
            bool canStart = windowsEditor && _sourcePaths.Count > 0
                && NeededEnginesReady(oxipngReady, pngquantReady, jpegoptimReady, ffmpegReady);
            if (_isProcessing)
            {
                XYEditorGUI.DrawProgressBar(_progress, _status);
                if (GUILayout.Button(
                    _activeBatchCount > 1 ? "取消批量压缩" : "取消压缩",
                    GUILayout.Height(28f)
                ))
                {
                    _cancellation?.Cancel();
                }
            }
            else
            {
                int count = _sourcePaths.Count;
                EditorGUI.BeginDisabledGroup(!canStart);
                string startLabel = count > 1
                    ? "开始批量压缩（" + count + " 张）"
                    : "开始压缩";
                if (GUILayout.Button(startLabel, GUILayout.Height(32f)))
                    StartCompression();
                EditorGUI.EndDisabledGroup();
            }

            if (!_isProcessing && !string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, MessageType.None);

            DrawOutputs();
            EditorGUILayout.EndScrollView();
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

        private void DrawSourceList()
        {
            EditorGUILayout.LabelField("源贴图（" + _sourcePaths.Count + "）", EditorStyles.boldLabel);
            if (_sourcePaths.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "在 Project 窗口选中一个或多个 PNG / JPG / TGA / TIFF / BMP 贴图（或包含贴图的文件夹），再点击下面的添加按钮。",
                    MessageType.None
                );
            }

            int removeIndex = -1;
            for (int i = 0; i < _sourcePaths.Count; i++)
            {
                string assetPath = _sourcePaths[i];
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (texture == null)
                {
                    removeIndex = i;
                    continue;
                }

                long bytes = 0L;
                string fullPath = Path.Combine(ProjectRoot, assetPath);
                try
                {
                    if (File.Exists(fullPath))
                        bytes = new FileInfo(fullPath).Length;
                }
                catch (IOException) { }

                var content = new GUIContent(
                    texture.name + "  " + texture.width + " × " + texture.height + "    " + FormatBytes(bytes),
                    assetPath
                );
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(content, GUILayout.ExpandWidth(true));
                EditorGUI.BeginDisabledGroup(_isProcessing);
                if (GUILayout.Button("移除", GUILayout.Width(48f)))
                    removeIndex = i;
                EditorGUI.EndDisabledGroup();
                EditorGUILayout.EndHorizontal();
            }

            if (removeIndex >= 0 && removeIndex < _sourcePaths.Count)
                _sourcePaths.RemoveAt(removeIndex);

            bool hasSelection = HasSelectedCandidate();
            EditorGUI.BeginDisabledGroup(_isProcessing || !hasSelection);
            if (GUILayout.Button("添加当前选中的贴图"))
                AddSelectedTextures(true);
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(_isProcessing || _sourcePaths.Count == 0);
            if (GUILayout.Button("清空列表"))
            {
                _sourcePaths.Clear();
                _results.Clear();
                _status = "列表已清空。";
            }
            EditorGUI.EndDisabledGroup();
        }

        private void DrawParameters()
        {
            EditorGUI.BeginDisabledGroup(_isProcessing);
            _overwriteSource = EditorGUILayout.ToggleLeft(
                "覆盖源文件（仅替换更小的结果，保留 .meta / GUID）",
                _overwriteSource
            );
            if (_overwriteSource)
            {
                _overwrite = false;
                EditorGUILayout.HelpBox(
                    "将替换源贴图文件，Unity 会保留原 .meta 与 GUID。"
                    + "若该贴图之前已被本工具覆盖压缩过，再次压缩会以当前文件为输入，请先恢复原件再重压。",
                    MessageType.Warning
                );

                _backupSource = EditorGUILayout.ToggleLeft("覆盖前备份原件（推荐）", _backupSource);
                if (_backupSource)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField("备份目录", GUILayout.Width(60f));
                    _backupDirectory = EditorGUILayout.TextField(_backupDirectory ?? "");
                    if (GUILayout.Button("浏览", GUILayout.Width(48f)))
                    {
                        string start = ResolveBackupDirectory();
                        string picked = EditorUtility.OpenFolderPanel("选择原件备份目录", start, "");
                        if (!string.IsNullOrEmpty(picked))
                            _backupDirectory = picked;
                    }
                    if (GUILayout.Button("默认", GUILayout.Width(48f)))
                        _backupDirectory = "";
                    EditorGUILayout.EndHorizontal();

                    string resolvedBackupDirectory = ResolveBackupDirectory();
                    EditorGUILayout.LabelField(
                        "实际备份路径：" + resolvedBackupDirectory,
                        EditorStyles.miniLabel
                    );
                    if (TextureCompressionService.IsInsideProjectAssets(resolvedBackupDirectory))
                    {
                        EditorGUILayout.HelpBox(
                            "备份目录不能位于 Assets 内，否则 Unity 会把备份当作资源导入；请改到工程根目录或工程外。",
                            MessageType.Error
                        );
                    }
                    else
                    {
                        EditorGUILayout.LabelField(
                            "留空使用工程根目录下的 TextureBackups/；备份文件不在 Assets 内，不会产生 .meta。",
                            EditorStyles.miniLabel
                        );
                    }
                }
                else
                {
                    EditorGUILayout.HelpBox(
                        "未开启原件备份：替换后无法通过本工具恢复原文件。",
                        MessageType.Warning
                    );
                }
            }

            EditorGUI.BeginDisabledGroup(_overwriteSource);
            _overwrite = EditorGUILayout.ToggleLeft("覆盖已有输出文件（仅本工具生成的 <源名>.compressed.*）", _overwrite);
            EditorGUI.EndDisabledGroup();
            if (_overwrite)
            {
                EditorGUILayout.HelpBox(
                    "仅替换本工具生成的固定输出文件；其他文件与源贴图不会修改。"
                    + "若选中的贴图本身已是压缩输出，再次有损压缩会继续降低画质。",
                    MessageType.Warning
                );
            }

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("压缩参数", EditorStyles.boldLabel);
            CountSourceFormats(out int pngCount, out int jpegCount, out int tgaCount, out int tiffCount, out int bmpCount);
            if (_sourcePaths.Count > 0)
            {
                var parts = new List<string>();
                if (pngCount > 0) parts.Add(pngCount + " 张 PNG");
                if (jpegCount > 0) parts.Add(jpegCount + " 张 JPG");
                if (tgaCount > 0) parts.Add(tgaCount + " 张 TGA");
                if (tiffCount > 0) parts.Add(tiffCount + " 张 TIFF");
                if (bmpCount > 0) parts.Add(bmpCount + " 张 BMP");
                EditorGUILayout.LabelField("当前列表：" + string.Join(" / ", parts.ToArray()), EditorStyles.miniLabel);
            }
            _mode = (TextureCompressionMode)EditorGUILayout.Popup(
                "压缩模式",
                (int)_mode,
                ModeLabels
            );
            EditorGUI.BeginDisabledGroup(pngCount == 0);
            _level = (TextureOptimizationLevel)EditorGUILayout.Popup(
                "PNG 优化强度",
                (int)_level,
                LevelLabels
            );
            EditorGUI.EndDisabledGroup();
            if (pngCount == 0 && _sourcePaths.Count > 0)
            {
                EditorGUILayout.HelpBox(
                    "当前列表没有 PNG，PNG 优化强度不生效。JPG 使用 jpegoptim；TGA/TIFF/BMP 使用 ffmpeg："
                    + "无损 = TGA RLE / TIFF Deflate（像素不变）；有损 = 8 位调色板量化（仅不透明贴图）。",
                    MessageType.None
                );
            }
            else if (pngCount > 0 && _sourcePaths.Count > pngCount)
            {
                EditorGUILayout.HelpBox(
                    "PNG 优化强度只作用于 PNG（oxipng -o 2/4/6）；JPG 使用 jpegoptim，TGA/TIFF/BMP 使用 ffmpeg"
                    + "（无损：TGA RLE / TIFF Deflate；有损：8 位调色板量化，仅不透明贴图），不使用该档位。",
                    MessageType.None
                );
            }
            if (_mode == TextureCompressionMode.Lossy)
            {
                _lossyQuality = (TextureLossyQuality)EditorGUILayout.Popup(
                    "有损质量",
                    (int)_lossyQuality,
                    LossyQualityLabels
                );
                EditorGUILayout.HelpBox(
                    "PNG 有损用 pngquant 量化为最多 256 色的调色板（可能改变全透明像素的 RGB）；"
                    + "JPG 有损按质量上限重新编码；TGA/TIFF/BMP 有损用 ffmpeg 转为 8 位调色板（高质量/平衡 256 色、小体积 128 色），"
                    + "仅适用于不透明贴图，含透明通道的 TGA/TIFF 会自动改用无损，32 位 BMP 会保留原文件。"
                    + "任何模式都不会写入比原文件更大的结果。",
                    MessageType.Warning
                );
            }

            if (GUILayout.Button("恢复默认参数"))
                ResetDefaults();
            EditorGUI.EndDisabledGroup();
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

        private void DrawOutputs()
        {
            if (_isProcessing || _results.Count == 0)
                return;

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("压缩结果（" + _results.Count + "）", EditorStyles.boldLabel);
            for (int i = 0; i < _results.Count; i++)
            {
                TextureCompressionBatchItemResult item = _results[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();

                string summary;
                if (item.Succeeded)
                {
                    if (item.Result.PreservedOriginal)
                    {
                        summary = "未写入（保留原件）："
                            + (item.Item != null ? ToDisplayPath(item.Item.InputPath) : "");
                    }
                    else
                    {
                        summary = ToDisplayPath(item.OutputPath) + "    "
                            + FormatBytes(item.Result.InputBytes) + " → "
                            + FormatBytes(item.Result.OutputBytes)
                            + "（" + FormatSaving(item.Result) + "）";
                    }
                }
                else
                {
                    summary = "失败：" + DisplayName(item.Item);
                }
                EditorGUILayout.LabelField(summary, EditorStyles.miniLabel, GUILayout.ExpandWidth(true));

                if (item.Succeeded && !item.Result.PreservedOriginal && !string.IsNullOrEmpty(item.OutputPath))
                {
                    string compareSource = ResolveCompareSource(item);
                    bool canCompare = !string.IsNullOrEmpty(compareSource)
                        && File.Exists(compareSource)
                        && File.Exists(item.OutputPath)
                        && !string.Equals(
                            Path.GetFullPath(compareSource),
                            Path.GetFullPath(item.OutputPath),
                            StringComparison.OrdinalIgnoreCase
                        );
                    EditorGUI.BeginDisabledGroup(!canCompare);
                    if (GUILayout.Button("对比", GUILayout.Width(48f)))
                        TextureCompareWindow.Open(compareSource, item.OutputPath);
                    EditorGUI.EndDisabledGroup();
                    if (GUILayout.Button("显示", GUILayout.Width(48f)))
                        EditorUtility.RevealInFinder(item.OutputPath);
                }
                EditorGUILayout.EndHorizontal();

                if (item.Succeeded)
                {
                    if (!string.IsNullOrEmpty(item.Result.Note))
                    {
                        if (item.Result.Warning)
                            EditorGUILayout.HelpBox(item.Result.Note, MessageType.Warning);
                        else
                            EditorGUILayout.LabelField(item.Result.Note, EditorStyles.miniLabel);
                    }
                    if (!string.IsNullOrEmpty(item.Result.BackupPath))
                    {
                        EditorGUILayout.LabelField(
                            "原文件备份：" + ToDisplayPath(item.Result.BackupPath),
                            EditorStyles.miniLabel
                        );
                    }
                }
                else
                {
                    EditorGUILayout.HelpBox(Clip(item.Error, 600), MessageType.Error);
                }
                EditorGUILayout.EndVertical();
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
