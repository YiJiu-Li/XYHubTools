using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Video;

namespace Framework.XYEditor.VideoCompressor
{
    public sealed class VideoCompressorPanel : IXYPanel
    {
        private const string PrefPrefix = "XYHubTools.VideoCompressor.";
        private static string Prefix => PrefPrefix;
        private static readonly string[] CodecLabels =
        {
            "H.264（AVC）",
            "H.265（HEVC）",
        };

        private static readonly string[] ResolutionLabels =
        {
            "原始分辨率",
            "1080p",
            "720p",
            "480p",
        };

        private static readonly string[] FrameRateLabels =
        {
            "原始帧率",
            "24 fps",
            "25 fps",
            "30 fps",
            "50 fps",
            "60 fps",
        };

        private static readonly string[] QualityLabels =
        {
            "默认 CRF 23",
            "高质量 CRF 20",
            "小体积 CRF 26",
        };

        private static readonly string[] AudioCodecLabels =
        {
            "AAC",
            "MP3",
        };

        private static readonly int[] AudioSampleRates = { 22050, 32000, 44100, 48000 };
        private static readonly string[] AudioSampleRateLabels =
        {
            "22050 Hz",
            "32000 Hz",
            "44100 Hz",
            "48000 Hz",
        };

        private static readonly int[] AudioBitRates = { 64, 96, 128, 192 };
        private static readonly string[] AudioBitRateLabels =
        {
            "64 kbps",
            "96 kbps",
            "128 kbps",
            "192 kbps",
        };

        private static readonly string[] AudioChannelLabels =
        {
            "保持原始",
            "单声道",
            "立体声",
        };

        private readonly Action _repaint;
        private readonly List<VideoClip> _sources = new List<VideoClip>();
        private readonly List<string> _outputPaths = new List<string>();
        private VideoCompressionService _service;
        private CancellationTokenSource _cancellation;
        private VideoCodecKind _codec = VideoCompressionDefaults.Codec;
        private VideoResolutionLimit _resolution = VideoCompressionDefaults.Resolution;
        private VideoFrameRate _frameRate = VideoCompressionDefaults.FrameRate;
        private VideoQuality _quality = VideoCompressionDefaults.Quality;
        private AudioCodecKind _audioCodec = VideoCompressionDefaults.AudioCodec;
        private int _audioSampleRate = VideoCompressionDefaults.AudioSampleRate;
        private int _audioBitRateKbps = VideoCompressionDefaults.AudioBitRateKbps;
        private int _audioChannels = VideoCompressionDefaults.AudioChannels;
        private bool _overwrite;
        private bool _overwriteSource;
        private Vector2 _scroll;
        private bool _isProcessing;
        private int _activeBatchCount;
        private float _progress;
        private string _status = "在 Project 窗口多选 VideoClip，然后点击“添加当前选中的 VideoClip”。";
        private string _ffmpegPath;
        private double _nextRepaint;
        // FFmpeg 可用性缓存（避免每帧 OnGUI 做 File.Exists）
        private bool _ffmpegChecked;
        private bool _ffmpegAvailable;
        private double _nextFfmpegCheck;

        public VideoCompressorPanel(Action repaint)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _codec = LoadEnum("VideoCodecV3", VideoCompressionDefaults.Codec);
            _resolution = LoadEnum("ResolutionV3", VideoCompressionDefaults.Resolution);
            _frameRate = LoadEnum("FrameRateV3", VideoCompressionDefaults.FrameRate);
            _quality = LoadEnum("QualityV3", VideoCompressionDefaults.Quality);
            _audioCodec = LoadEnum("AudioCodecV3", VideoCompressionDefaults.AudioCodec);
            _audioSampleRate = LoadChoice(
                "AudioSampleRateV3",
                AudioSampleRates,
                VideoCompressionDefaults.AudioSampleRate
            );
            _audioBitRateKbps = LoadChoice(
                "AudioBitRateV3",
                AudioBitRates,
                VideoCompressionDefaults.AudioBitRateKbps
            );
            _audioChannels = Mathf.Clamp(
                EditorPrefs.GetInt(Prefix + "AudioChannelsV3", VideoCompressionDefaults.AudioChannels),
                0,
                2
            );
            _overwrite = EditorPrefs.GetBool(Prefix + "OverwriteV1", false);
            _overwriteSource = EditorPrefs.GetBool(Prefix + "OverwriteSourceV1", false);
            if (_overwriteSource)
                _overwrite = false;
            if (_sources.Count == 0)
                AddSelectedClips(false);

            _ffmpegPath = VideoCompressionService.ResolveFFmpegPath();
            _ffmpegChecked = false;
            _service = new VideoCompressionService(_ffmpegPath);
            EditorApplication.update += OnEditorUpdate;
        }

        public void Cleanup()
        {
            EditorPrefs.SetInt(Prefix + "VideoCodecV3", (int)_codec);
            EditorPrefs.SetInt(Prefix + "ResolutionV3", (int)_resolution);
            EditorPrefs.SetInt(Prefix + "FrameRateV3", (int)_frameRate);
            EditorPrefs.SetInt(Prefix + "QualityV3", (int)_quality);
            EditorPrefs.SetInt(Prefix + "AudioCodecV3", (int)_audioCodec);
            EditorPrefs.SetInt(Prefix + "AudioSampleRateV3", _audioSampleRate);
            EditorPrefs.SetInt(Prefix + "AudioBitRateV3", _audioBitRateKbps);
            EditorPrefs.SetInt(Prefix + "AudioChannelsV3", _audioChannels);
            EditorPrefs.SetBool(Prefix + "OverwriteV1", _overwrite);
            EditorPrefs.SetBool(Prefix + "OverwriteSourceV1", _overwriteSource);
            EditorApplication.update -= OnEditorUpdate;
            _cancellation?.Cancel();
        }

        public void Draw(float containerWidth)
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            GUILayout.Label("视频压缩", XYEditorStyles.CenteredBoldTitle);
            EditorGUILayout.HelpBox(
                "默认：H.264 / 720p / 24 fps / CRF 23，音频 AAC / 22050 Hz / 64 kbps / 立体声。"
                + "可加入多个 VideoClip 批量压缩；默认输出到各自源目录的 Compressed 子目录。"
                + "勾选“覆盖源文件”时直接用压缩结果替换源视频，操作不可恢复；切换工具会取消任务。",
                MessageType.Info
            );

            double now = EditorApplication.timeSinceStartup;
            if (!_ffmpegChecked || now >= _nextFfmpegCheck)
            {
                _ffmpegChecked = true;
                _nextFfmpegCheck = now + 2.0;
                _ffmpegPath = VideoCompressionService.ResolveFFmpegPath();
                _ffmpegAvailable =
                    !string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath);
            }
            bool ffmpegAvailable = _ffmpegAvailable;
            if (ffmpegAvailable)
            {
                EditorGUILayout.HelpBox("Windows FFmpeg：已就绪（" + _ffmpegPath + "）", MessageType.None);
            }
            else
            {
                FFmpegDownloader.DrawStatusOrDownloadBox(() =>
                {
                    _ffmpegChecked = false;
                    _ffmpegPath = VideoCompressionService.ResolveFFmpegPath();
                    _service = new VideoCompressionService(_ffmpegPath);
                    _repaint?.Invoke();
                });
                if (FFmpegDownloader.IsDownloading)
                    _repaint?.Invoke();
            }

            DrawSourceList();
            DrawParameters(ffmpegAvailable);

            GUILayout.Space(6f);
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
                int count = _sources.Count;
                EditorGUI.BeginDisabledGroup(count == 0 || !ffmpegAvailable);
                string startLabel = count > 1
                    ? "开始批量压缩（" + count + " 个）"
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

        private void DrawSourceList()
        {
            EditorGUILayout.LabelField("源视频（" + _sources.Count + "）", EditorStyles.boldLabel);
            if (_sources.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "在 Project 窗口选中一个或多个 VideoClip，再点击下面的添加按钮。",
                    MessageType.None
                );
            }

            int removeIndex = -1;
            for (int i = 0; i < _sources.Count; i++)
            {
                VideoClip clip = _sources[i];
                if (clip == null)
                {
                    removeIndex = i;
                    continue;
                }

                string assetPath = AssetDatabase.GetAssetPath(clip);
                var content = new GUIContent(
                    clip.name + "  " + clip.width + " × " + clip.height + "    "
                    + clip.length.ToString("F1") + " 秒",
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

            if (removeIndex >= 0 && removeIndex < _sources.Count)
                _sources.RemoveAt(removeIndex);

            bool hasSelection = HasSelectedClips();
            EditorGUI.BeginDisabledGroup(_isProcessing || !hasSelection);
            if (GUILayout.Button("添加当前选中的 VideoClip"))
                AddSelectedClips(true);
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(_isProcessing || _sources.Count == 0);
            if (GUILayout.Button("清空列表"))
            {
                _sources.Clear();
                _outputPaths.Clear();
                _status = "列表已清空。";
            }
            EditorGUI.EndDisabledGroup();
        }

        private void DrawParameters(bool ffmpegAvailable)
        {
            EditorGUI.BeginDisabledGroup(_isProcessing);
            _overwriteSource = EditorGUILayout.ToggleLeft(
                "覆盖源文件（直接替换输入视频，不可恢复）",
                _overwriteSource
            );
            if (_overwriteSource)
            {
                _overwrite = false;
                EditorGUILayout.HelpBox(
                    "将直接用压缩结果替换源视频，原文件无法恢复，且仅支持 .mp4 源文件。",
                    MessageType.Error
                );
            }

            EditorGUI.BeginDisabledGroup(_overwriteSource);
            _overwrite = EditorGUILayout.ToggleLeft("覆盖已有输出文件", _overwrite);
            EditorGUI.EndDisabledGroup();
            if (_overwrite)
            {
                EditorGUILayout.HelpBox(
                    "仅替换本工具生成的 <源名>.compressed.mp4；源视频不会被修改。",
                    MessageType.Warning
                );
            }

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("视频", EditorStyles.boldLabel);
            _codec = (VideoCodecKind)EditorGUILayout.Popup("视频编码", (int)_codec, CodecLabels);
            _resolution = (VideoResolutionLimit)EditorGUILayout.Popup(
                "分辨率",
                (int)_resolution,
                ResolutionLabels
            );
            _frameRate = (VideoFrameRate)EditorGUILayout.Popup(
                "帧率",
                (int)_frameRate,
                FrameRateLabels
            );
            _quality = (VideoQuality)EditorGUILayout.Popup(
                "质量",
                (int)_quality,
                QualityLabels
            );

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("音频", EditorStyles.boldLabel);
            _audioCodec = (AudioCodecKind)EditorGUILayout.Popup(
                "音频编码",
                (int)_audioCodec,
                AudioCodecLabels
            );
            int sampleRateIndex = Mathf.Max(0, Array.IndexOf(AudioSampleRates, _audioSampleRate));
            sampleRateIndex = EditorGUILayout.Popup("采样率", sampleRateIndex, AudioSampleRateLabels);
            _audioSampleRate = AudioSampleRates[
                Mathf.Clamp(sampleRateIndex, 0, AudioSampleRates.Length - 1)
            ];
            int bitRateIndex = Mathf.Max(0, Array.IndexOf(AudioBitRates, _audioBitRateKbps));
            bitRateIndex = EditorGUILayout.Popup("音频码率", bitRateIndex, AudioBitRateLabels);
            _audioBitRateKbps = AudioBitRates[
                Mathf.Clamp(bitRateIndex, 0, AudioBitRates.Length - 1)
            ];
            _audioChannels = EditorGUILayout.Popup("声道", _audioChannels, AudioChannelLabels);

            if (GUILayout.Button("恢复默认参数"))
                ResetDefaults();
            EditorGUI.EndDisabledGroup();
        }

        private void DrawOutputs()
        {
            if (_isProcessing || _outputPaths.Count == 0)
                return;

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("输出文件（" + _outputPaths.Count + "）", EditorStyles.boldLabel);
            for (int i = 0; i < _outputPaths.Count; i++)
            {
                string outputPath = _outputPaths[i];
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(ToDisplayPath(outputPath), EditorStyles.miniLabel);
                if (GUILayout.Button("显示", GUILayout.Width(48f)))
                    EditorUtility.RevealInFinder(outputPath);
                EditorGUILayout.EndHorizontal();
            }
        }

        private void AddSelectedClips(bool reportStatus)
        {
            UnityEngine.Object[] selected = Selection.objects;
            int added = 0;
            int skipped = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                var clip = selected[i] as VideoClip;
                if (clip == null)
                    continue;

                string assetPath = AssetDatabase.GetAssetPath(clip);
                if (string.IsNullOrEmpty(assetPath)
                    || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    skipped++;
                    continue;
                }

                if (_sources.Contains(clip))
                    continue;

                _sources.Add(clip);
                added++;
            }

            if (!reportStatus)
            {
                if (added > 0)
                    _status = "已从当前选择添加 " + added + " 个视频。";
                return;
            }

            if (added > 0)
                _status = "已添加 " + added + " 个视频。";
            else if (skipped > 0)
                _status = "当前选择中没有 Assets 目录内的 VideoClip。";
            else
                _status = "请在 Project 窗口选中一个或多个 VideoClip。";
        }

        private static bool HasSelectedClips()
        {
            UnityEngine.Object[] selected = Selection.objects;
            for (int i = 0; i < selected.Length; i++)
            {
                var clip = selected[i] as VideoClip;
                if (clip == null)
                    continue;

                string assetPath = AssetDatabase.GetAssetPath(clip);
                if (!string.IsNullOrEmpty(assetPath)
                    && assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private async void StartCompression()
        {
            try
            {
                var items = new List<VideoCompressionBatchItem>(_sources.Count);
                for (int i = 0; i < _sources.Count; i++)
                {
                    VideoClip clip = _sources[i];
                    if (clip == null)
                        continue;

                    string assetPath = AssetDatabase.GetAssetPath(clip);
                    if (string.IsNullOrEmpty(assetPath)
                        || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                    {
                        EditorUtility.DisplayDialog(
                            "视频压缩",
                            "请选择 Assets 目录内的 VideoClip：" + clip.name,
                            "确定"
                        );
                        return;
                    }

                    string inputPath = Path.GetFullPath(Path.Combine(ProjectRoot, assetPath));
                    if (!File.Exists(inputPath))
                    {
                        EditorUtility.DisplayDialog(
                            "视频压缩",
                            "源视频文件不存在：" + inputPath,
                            "确定"
                        );
                        return;
                    }

                    if (_overwriteSource
                        && !string.Equals(
                            Path.GetExtension(inputPath),
                            ".mp4",
                            StringComparison.OrdinalIgnoreCase
                        ))
                    {
                        EditorUtility.DisplayDialog(
                            "视频压缩",
                            "覆盖源文件仅支持 .mp4 视频：" + clip.name,
                            "确定"
                        );
                        return;
                    }

                    items.Add(new VideoCompressionBatchItem
                    {
                        InputPath = inputPath,
                        DisplayName = clip.name,
                        DurationSeconds = clip.length,
                    });
                }

                if (items.Count == 0)
                {
                    EditorUtility.DisplayDialog("视频压缩", "请先添加至少一个 VideoClip。", "确定");
                    return;
                }

                if (_overwriteSource
                    && !EditorUtility.DisplayDialog(
                        "覆盖源文件",
                        "将直接覆盖 " + items.Count + " 个源视频文件，原文件无法恢复。\n\n确定继续？",
                        "覆盖并压缩",
                        "取消"
                    ))
                {
                    return;
                }

                _isProcessing = true;
                _progress = 0f;
                _status = items.Count > 1 ? "正在准备批量压缩…" : "正在准备输出文件…";
                _outputPaths.Clear();
                _activeBatchCount = items.Count;
                _cancellation = new CancellationTokenSource();
                _repaint();

                var template = new VideoCompressionRequest
                {
                    VideoCodec = _codec,
                    Resolution = _resolution,
                    FrameRate = _frameRate,
                    Quality = _quality,
                    AudioCodec = _audioCodec,
                    AudioSampleRate = _audioSampleRate,
                    AudioBitRateKbps = _audioBitRateKbps,
                    AudioChannels = _audioChannels,
                };
                var runner = new VideoCompressionBatchRunner(_service);
                var progress = new Progress<VideoCompressionBatchProgress>(ReportBatchProgress);
                VideoCompressionBatchResult result = await runner.RunAsync(
                    items,
                    template,
                    _overwrite,
                    _overwriteSource,
                    progress,
                    _cancellation.Token
                );

                ImportOutputs(result);
                _progress = 1f;
                _status = BuildResultStatus(result, items.Count);
                Debug.Log("[XY VideoCompressor] " + _status);
            }
            catch (Exception exception)
            {
                _progress = 0f;
                _status = "压缩失败：" + exception.Message;
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("视频压缩失败", Clip(exception.Message, 1200), "确定");
            }
            finally
            {
                _isProcessing = false;
                _cancellation?.Dispose();
                _cancellation = null;
                _repaint();
            }
        }

        private void ImportOutputs(VideoCompressionBatchResult result)
        {
            if (result.SucceededCount == 0)
                return;

            AssetDatabase.Refresh();
            VideoClip lastClip = null;
            for (int i = 0; i < result.Items.Count; i++)
            {
                VideoCompressionBatchItemResult item = result.Items[i];
                if (!item.Succeeded || string.IsNullOrEmpty(item.OutputPath)
                    || !File.Exists(item.OutputPath))
                {
                    continue;
                }

                _outputPaths.Add(item.OutputPath);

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
                    VideoClip clip = AssetDatabase.LoadAssetAtPath<VideoClip>(assetPath);
                    if (clip != null)
                        lastClip = clip;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[XY VideoCompressor] 输出导入失败：" + assetPath + "\n" + exception.Message);
                }
            }

            if (lastClip != null)
                EditorGUIUtility.PingObject(lastClip);
        }

        private void ReportBatchProgress(VideoCompressionBatchProgress progress)
        {
            if (progress == null || !_isProcessing || progress.OverallFraction < _progress)
                return;

            _progress = Mathf.Clamp01(progress.OverallFraction);
            string prefix = progress.Total > 1
                ? "[" + progress.Index + "/" + progress.Total + "] " + progress.DisplayName + "\n"
                : "";
            _status = prefix + progress.Status;
        }

        private static string BuildResultStatus(VideoCompressionBatchResult result, int total)
        {
            var lines = new List<string>();
            if (result.Canceled)
            {
                lines.Add(
                    "压缩已取消：成功 " + result.SucceededCount + "，失败 "
                    + result.FailedCount + "，共 " + total + " 个。"
                );
            }
            else if (total > 1)
            {
                lines.Add(
                    "批量压缩完成：成功 " + result.SucceededCount + "，失败 "
                    + result.FailedCount + "，共 " + total + " 个。"
                );
            }
            else if (result.SucceededCount == 1)
            {
                VideoCompressionBatchItemResult item = result.Items[0];
                lines.Add(
                    "压缩完成：" + FormatBytes(item.Result.InputBytes) + " → "
                    + FormatBytes(item.Result.OutputBytes)
                );
                if (!string.IsNullOrEmpty(item.Result.Note))
                    lines.Add(item.Result.Note);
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
                VideoCompressionBatchItemResult item = result.Items[i];
                if (item.Succeeded)
                    continue;

                failures++;
                lines.Add("失败：" + DisplayName(item.Item) + " — " + Clip(item.Error, 300));
            }

            int largerCount = 0;
            for (int i = 0; i < result.Items.Count; i++)
            {
                if (result.Items[i].Succeeded && result.Items[i].Result.LargerThanInput)
                    largerCount++;
            }
            if (largerCount > 0)
                lines.Add(
                    "注意：" + largerCount + " 个结果没有比源文件更小（视频重编码可能变大），"
                    + "如不需要请删除对应输出文件。"
                );

            return string.Join("\n", lines.ToArray());
        }

        private static string DisplayName(VideoCompressionBatchItem item)
        {
            if (item == null)
                return "未知视频";
            if (!string.IsNullOrEmpty(item.DisplayName))
                return item.DisplayName;
            return Path.GetFileName(item.InputPath);
        }

        private void OnEditorUpdate()
        {
            if (!_isProcessing || EditorApplication.timeSinceStartup < _nextRepaint)
                return;
            _nextRepaint = EditorApplication.timeSinceStartup + 0.1d;
            _repaint();
        }

        private void ResetDefaults()
        {
            _codec = VideoCompressionDefaults.Codec;
            _resolution = VideoCompressionDefaults.Resolution;
            _frameRate = VideoCompressionDefaults.FrameRate;
            _quality = VideoCompressionDefaults.Quality;
            _audioCodec = VideoCompressionDefaults.AudioCodec;
            _audioSampleRate = VideoCompressionDefaults.AudioSampleRate;
            _audioBitRateKbps = VideoCompressionDefaults.AudioBitRateKbps;
            _audioChannels = VideoCompressionDefaults.AudioChannels;
            _status = "已恢复默认参数。";
        }

        private static T LoadEnum<T>(string key, T fallback) where T : struct, Enum
        {
            int stored = EditorPrefs.GetInt(Prefix + key, Convert.ToInt32(fallback));
            return Enum.IsDefined(typeof(T), stored) ? (T)(object)stored : fallback;
        }

        private static int LoadChoice(string key, int[] choices, int fallback)
        {
            int stored = EditorPrefs.GetInt(Prefix + key, fallback);
            return Array.IndexOf(choices, stored) >= 0 ? stored : fallback;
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

        private static string Clip(string value, int maximum) =>
            string.IsNullOrEmpty(value) || value.Length <= maximum
                ? value
                : value.Substring(0, maximum) + "…";
    }
}
