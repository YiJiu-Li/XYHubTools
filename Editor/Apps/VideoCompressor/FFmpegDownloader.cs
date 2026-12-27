using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.VideoCompressor
{
    /// <summary>
    /// 按需下载并校验 Windows FFmpeg 运行时，缓存至 ~/.xybridge/tools/ffmpeg/Windows/，
    /// 一次下载全工程共用，避免将 >200 MB 二进制文件随包分发。
    /// </summary>
    public static class FFmpegDownloader
    {
        public const string ArchiveSha256 = "b270d446cdd7814c371d687a3c8a6acec719a0e9fef09989cafdbc9bfda3003a";

        private static readonly string[] DownloadUrls =
        {
            "https://cnb.cool/yijiu-2026/XYHubTools/-/releases/download/tools-ffmpeg-v9.1/ffmpeg-windows-x64.zip",
            "https://github.com/YiJiu-Li/XYHubTools/releases/download/tools-ffmpeg-v9.1/ffmpeg-windows-x64.zip",
        };

        private static readonly object StateLock = new object();
        private static bool _isDownloading;
        private static float _progress;
        private static string _status = "";
        private static string _error = "";
        private static CancellationTokenSource _cts;
        private static Action _pendingCallback;
        private static Action _progressRepaint;
        private static bool _completionPending;
        private static bool _updateHooked;
        private static double _nextUiRepaint;

        public static bool IsDownloading { get { lock (StateLock) return _isDownloading; } }
        public static float Progress { get { lock (StateLock) return _progress; } }
        public static string Status { get { lock (StateLock) return _status; } }
        public static string LastError { get { lock (StateLock) return _error; } }

        public static string SharedExecutablePath
        {
            get
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, ".xybridge", "tools", "ffmpeg", "Windows", "ffmpeg.exe");
            }
        }

        public static string ResolveExecutablePath(string packageRoot)
        {
            if (!string.IsNullOrEmpty(packageRoot))
            {
                string local = Path.Combine(packageRoot, "FFmpeg~", "Windows", "ffmpeg.exe");
                if (File.Exists(local))
                    return local;
            }
            return SharedExecutablePath;
        }

        public static void StartDownload(Action onCompleted = null)
        {
            lock (StateLock)
            {
                if (_isDownloading) return;
                _isDownloading = true;
                _progress = 0f;
                _status = "正在连接下载源…";
                _error = "";
                _completionPending = false;
                _pendingCallback = onCompleted;
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
            }

            EnsureMainThreadHook();

            CancellationToken ct = _cts.Token;
            Task.Run(async () =>
            {
                try
                {
                    await DownloadAndInstallAsync(ct).ConfigureAwait(false);
                    lock (StateLock)
                    {
                        _isDownloading = false;
                        _progress = 1f;
                        _status = "FFmpeg 下载并校验完成";
                        _error = "";
                        _completionPending = true;
                    }
                }
                catch (OperationCanceledException)
                {
                    lock (StateLock)
                    {
                        _isDownloading = false;
                        _status = "已取消下载";
                        _completionPending = true;
                    }
                }
                catch (Exception ex)
                {
                    lock (StateLock)
                    {
                        _isDownloading = false;
                        _error = ex.Message;
                        _status = "下载失败";
                        _completionPending = true;
                    }
                }
            });
        }

        private static void EnsureMainThreadHook()
        {
            if (_updateHooked) return;
            _updateHooked = true;
            EditorApplication.update += PollDownloadCompletion;
        }

        private static void PollDownloadCompletion()
        {
            Action callback = null;
            bool stillDownloading;
            lock (StateLock)
            {
                stillDownloading = _isDownloading;
                if (_completionPending)
                {
                    _completionPending = false;
                    callback = _pendingCallback;
                    _pendingCallback = null;
                }
            }

            if (stillDownloading)
            {
                double now = EditorApplication.timeSinceStartup;
                if (now >= _nextUiRepaint)
                {
                    _nextUiRepaint = now + 0.1;
                    _progressRepaint?.Invoke();
                }
                return;
            }

            if (_updateHooked)
            {
                _updateHooked = false;
                _progressRepaint = null;
                EditorApplication.update -= PollDownloadCompletion;
            }
            callback?.Invoke();
        }

        public static void CancelDownload()
        {
            lock (StateLock) _cts?.Cancel();
        }

        public static void DrawStatusOrDownloadBox(Action onInstalled, Action repaint = null)
        {
            if (IsDownloading)
            {
                if (repaint != null)
                {
                    _progressRepaint = repaint;
                    EnsureMainThreadHook();
                }
                float p = Progress;
                string s = Status;
                EditorGUILayout.HelpBox(s, MessageType.Info);
                Rect r = EditorGUILayout.GetControlRect(false, 18f);
                EditorGUI.ProgressBar(r, p, $"{Mathf.RoundToInt(p * 100f)}%  {s}");
                if (GUILayout.Button("取消下载", GUILayout.Height(24f)))
                    CancelDownload();
                return;
            }

            string err = LastError;
            if (!string.IsNullOrEmpty(err))
                EditorGUILayout.HelpBox("FFmpeg 下载失败：" + err, MessageType.Error);
            else
                EditorGUILayout.HelpBox("未检测到 FFmpeg（已从包内剥离以加速拉取）。点击下方按钮从国内镜像按需下载（约 95 MB，跨工程共用）。", MessageType.Warning);

            if (GUILayout.Button("一键下载 FFmpeg（国内高速源 · 约 95 MB）", GUILayout.Height(28f)))
            {
                _progressRepaint = repaint;
                StartDownload(onInstalled);
            }
        }

        private static async Task DownloadAndInstallAsync(CancellationToken ct)
        {
            string targetExe = SharedExecutablePath;
            string targetDir = Path.GetDirectoryName(targetExe);
            string stagingRoot = Path.Combine(
                Path.GetDirectoryName(targetDir),
                "_staging_" + Guid.NewGuid().ToString("N")
            );
            string backupDir = Path.Combine(
                Path.GetDirectoryName(targetDir),
                "_backup_" + Guid.NewGuid().ToString("N")
            );
            string zipPath = stagingRoot + ".zip";

            Directory.CreateDirectory(Path.GetDirectoryName(targetDir));

            try
            {
                Exception lastEx = null;
                bool downloaded = false;
                using (var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                {
                    foreach (string url in DownloadUrls)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            SetState(0.02f, "正在从镜像下载 FFmpeg…");
                            await DownloadFileAsync(client, url, zipPath, ct).ConfigureAwait(false);
                            downloaded = true;
                            break;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                        }
                    }
                }

                if (!downloaded)
                    throw lastEx ?? new IOException("所有下载源均不可用");

                SetState(0.92f, "正在校验 SHA256…");
                string actualSha = ComputeSha256(zipPath);
                if (!string.Equals(actualSha, ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"压缩包 SHA256 校验失败：{actualSha}");

                SetState(0.96f, "正在解压 FFmpeg…");
                if (Directory.Exists(stagingRoot))
                    Directory.Delete(stagingRoot, true);
                ZipFile.ExtractToDirectory(zipPath, stagingRoot);

                string stagedExe = Path.Combine(stagingRoot, "ffmpeg.exe");
                if (!File.Exists(stagedExe))
                    throw new FileNotFoundException("解压后未找到 ffmpeg.exe", stagedExe);

                bool movedOld = false;
                try
                {
                    if (Directory.Exists(targetDir))
                    {
                        Directory.Move(targetDir, backupDir);
                        movedOld = true;
                    }
                    Directory.Move(stagingRoot, targetDir);
                }
                catch
                {
                    if (movedOld && !Directory.Exists(targetDir) && Directory.Exists(backupDir))
                    {
                        try { Directory.Move(backupDir, targetDir); } catch { }
                    }
                    throw;
                }
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, true); } catch { }
                try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
            }
        }

        private static async Task DownloadFileAsync(HttpClient client, string url, string destPath, CancellationToken ct)
        {
            using (var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                idleCts.CancelAfter(TimeSpan.FromSeconds(25));
                using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, idleCts.Token).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1L;
                    using (var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        long readTotal = 0;
                        int read;
                        while (true)
                        {
                            idleCts.CancelAfter(TimeSpan.FromSeconds(25));
                            read = await input.ReadAsync(buffer, 0, buffer.Length, idleCts.Token).ConfigureAwait(false);
                            if (read <= 0) break;
                            await output.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                            readTotal += read;
                            if (total > 0)
                            {
                                float frac = Mathf.Clamp(readTotal / (float)total, 0f, 1f) * 0.90f;
                                SetState(frac, $"正在下载 FFmpeg… {readTotal / (1024 * 1024)} / {total / (1024 * 1024)} MB");
                            }
                        }
                    }
                }
            }
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void SetState(float progress, string status)
        {
            lock (StateLock)
            {
                _progress = progress;
                _status = status;
            }
        }
    }
}
