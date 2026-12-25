using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.TextureCompressor
{
    /// <summary>原图与压缩结果的可视化对比窗口：支持滑动分割与并排两种模式。</summary>
    public sealed class TextureCompareWindow : EditorWindow
    {
        private Texture2D _original;
        private Texture2D _result;
        private string _originalLabel = "";
        private string _resultLabel = "";
        private bool _splitMode = true;
        private float _split = 0.5f;
        private string _error;

        public static void Open(string originalPath, string resultPath)
        {
            var window = GetWindow<TextureCompareWindow>(true, "贴图对比", true);
            window.minSize = new Vector2(560f, 360f);
            window.Load(originalPath, resultPath);
            window.Show();
        }

        private void Load(string originalPath, string resultPath)
        {
            ReleaseTextures();
            _error = null;
            _originalLabel = "";
            _resultLabel = "";
            try
            {
                if (string.IsNullOrEmpty(originalPath) || !File.Exists(originalPath)
                    || string.IsNullOrEmpty(resultPath) || !File.Exists(resultPath))
                {
                    _error = "找不到用于对比的图片文件。";
                    return;
                }

                _original = LoadTexture(originalPath);
                _result = LoadTexture(resultPath);
                if (_original == null || _result == null)
                {
                    _error = "无法解码对比图片。";
                    return;
                }

                long originalBytes = new FileInfo(originalPath).Length;
                long resultBytes = new FileInfo(resultPath).Length;
                _originalLabel = Path.GetFileName(originalPath) + "  "
                    + _original.width + " × " + _original.height + "  " + FormatBytes(originalBytes);
                _resultLabel = Path.GetFileName(resultPath) + "  "
                    + _result.width + " × " + _result.height + "  " + FormatBytes(resultBytes);
            }
            catch (Exception exception)
            {
                _error = exception.Message;
            }
        }

        private static Texture2D LoadTexture(string path)
        {
            string tempPng = null;
            try
            {
                string loadPath = path;
                if (TextureCompressionCore.TryGetSourceFormat(path, out TextureSourceFormat format)
                    && (format == TextureSourceFormat.Bmp || format == TextureSourceFormat.Tiff))
                {
                    // Texture2D.LoadImage 不支持 BMP / TIFF，先用包内 FFmpeg 转成临时 PNG
                    tempPng = Path.Combine(
                        Path.GetTempPath(),
                        "xy_compare_" + Guid.NewGuid().ToString("N") + ".png"
                    );
                    if (!TryConvertToPng(path, tempPng))
                        return null;
                    loadPath = tempPng;
                }

                byte[] bytes = File.ReadAllBytes(loadPath);
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!texture.LoadImage(bytes, false))
                {
                    DestroyImmediate(texture);
                    return null;
                }
                texture.hideFlags = HideFlags.HideAndDontSave;
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Point;
                return texture;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            finally
            {
                if (tempPng != null)
                {
                    try
                    {
                        if (File.Exists(tempPng))
                            File.Delete(tempPng);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static bool TryConvertToPng(string inputPath, string outputPath)
        {
            string ffmpeg = TextureCompressionService.ResolveFfmpegPath();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
                return false;

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = TextureCompressionCore.BuildFfmpegToPngArguments(inputPath, outputPath),
                    WorkingDirectory = Path.GetDirectoryName(ffmpeg),
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var process = Process.Start(startInfo))
                {
                    if (process == null)
                        return false;
                    // 异步读取 stderr，避免先 ReadToEnd 阻塞导致 WaitForExit 的超时失效
                    var stderr = new StringBuilder();
                    process.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data != null)
                            stderr.AppendLine(e.Data);
                    };
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(15000))
                    {
                        try { process.Kill(); } catch { }
                        return false;
                    }
                    process.WaitForExit(); // 等待异步 stderr 读取结束
                    return process.ExitCode == 0 && File.Exists(outputPath);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OnDisable()
        {
            ReleaseTextures();
        }

        private void ReleaseTextures()
        {
            if (_original != null)
            {
                DestroyImmediate(_original);
                _original = null;
            }
            if (_result != null)
            {
                DestroyImmediate(_result);
                _result = null;
            }
        }

        private void OnGUI()
        {
            if (!string.IsNullOrEmpty(_error))
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
                return;
            }
            if (_original == null || _result == null)
            {
                EditorGUILayout.HelpBox("没有可对比的图片。", MessageType.Info);
                return;
            }

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button(
                _splitMode ? "切换：并排对比" : "切换：滑动对比",
                EditorStyles.toolbarButton,
                GUILayout.Width(110f)
            ))
            {
                _splitMode = !_splitMode;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("原图：" + _originalLabel, EditorStyles.miniLabel);
            GUILayout.Label("  →  ", EditorStyles.miniLabel);
            GUILayout.Label("结果：" + _resultLabel, EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            Rect area = GUILayoutUtility.GetRect(
                10f,
                100000f,
                10f,
                100000f,
                GUILayout.ExpandWidth(true),
                GUILayout.ExpandHeight(true)
            );
            EditorGUI.DrawRect(area, new Color(0.15f, 0.15f, 0.15f, 1f));

            if (_splitMode)
            {
                Rect fit = FitRect(area, _original.width, _original.height);
                GUI.DrawTexture(fit, _original, ScaleMode.StretchToFill, true);

                float splitX = Mathf.Clamp(area.x + area.width * _split, area.x, area.xMax);
                float clipWidth = Mathf.Max(0f, area.xMax - splitX);
                if (clipWidth > 1f)
                {
                    Rect clip = new Rect(splitX, area.y, clipWidth, area.height);
                    GUI.BeginClip(clip);
                    GUI.DrawTexture(
                        new Rect(fit.x - splitX, fit.y - area.y, fit.width, fit.height),
                        _result,
                        ScaleMode.StretchToFill,
                        true
                    );
                    GUI.EndClip();
                }
                EditorGUI.DrawRect(new Rect(splitX - 1f, area.y, 2f, area.height), new Color(1f, 1f, 1f, 0.8f));

                GUI.Label(
                    new Rect(area.x + 10f, area.y + 6f, 260f, 18f),
                    "左：原图   右：结果（拖动滑块对比）",
                    EditorStyles.whiteMiniLabel
                );
                Rect sliderRect = new Rect(area.x + 14f, area.yMax - 24f, area.width - 28f, 18f);
                _split = GUI.HorizontalSlider(sliderRect, _split, 0f, 1f);
            }
            else
            {
                float half = area.width * 0.5f;
                Rect left = new Rect(area.x, area.y, half - 1f, area.height);
                Rect right = new Rect(area.x + half + 1f, area.y, half - 1f, area.height);
                GUI.DrawTexture(FitRect(left, _original.width, _original.height), _original, ScaleMode.StretchToFill, true);
                GUI.DrawTexture(FitRect(right, _result.width, _result.height), _result, ScaleMode.StretchToFill, true);
                EditorGUI.DrawRect(new Rect(area.x + half - 1f, area.y, 2f, area.height), new Color(1f, 1f, 1f, 0.5f));
                GUI.Label(new Rect(left.x + 8f, left.y + 6f, 300f, 18f), "原图", EditorStyles.whiteMiniLabel);
                GUI.Label(new Rect(right.x + 8f, right.y + 6f, 300f, 18f), "结果", EditorStyles.whiteMiniLabel);
            }
        }

        private static Rect FitRect(Rect area, int width, int height)
        {
            if (width <= 0 || height <= 0)
                return area;
            const float padding = 8f;
            float availableWidth = Mathf.Max(1f, area.width - padding * 2f);
            float availableHeight = Mathf.Max(1f, area.height - padding * 2f);
            float scale = Mathf.Min(availableWidth / width, availableHeight / height);
            float w = width * scale;
            float h = height * scale;
            return new Rect(
                area.x + (area.width - w) * 0.5f,
                area.y + (area.height - h) * 0.5f,
                w,
                h
            );
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L)
                return (bytes / (1024d * 1024d)).ToString("F2") + " MB";
            if (bytes >= 1024L)
                return (bytes / 1024d).ToString("F1") + " KB";
            return bytes + " B";
        }
    }
}
