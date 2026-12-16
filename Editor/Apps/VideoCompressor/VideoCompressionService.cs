using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.PackageManager;
using UnityEngine;

namespace Framework.XYEditor.VideoCompressor
{
    public sealed class VideoCompressionService
    {
        private const int MaxErrorCharacters = 16000;

        public string FFmpegPath { get; }

        public VideoCompressionService(string ffmpegPath = null)
        {
            FFmpegPath = string.IsNullOrEmpty(ffmpegPath) ? ResolveFFmpegPath() : ffmpegPath;
        }

        public static string ResolveFFmpegPath()
        {
            var package = PackageInfo.FindForAssembly(typeof(VideoCompressionService).Assembly);
            string packageRoot = package != null && !string.IsNullOrEmpty(package.resolvedPath)
                ? package.resolvedPath
                : Path.Combine(Application.dataPath, "XYHubTools");
            return Path.Combine(packageRoot, "FFmpeg~", "Windows", "ffmpeg.exe");
        }

        public Task<VideoCompressionResult> CompressAsync(
            VideoCompressionRequest request,
            IProgress<VideoCompressionProgress> progress,
            CancellationToken cancellationToken
        )
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!File.Exists(FFmpegPath))
                throw new FileNotFoundException("未找到插件内置的 Windows FFmpeg。", FFmpegPath);
            if (!File.Exists(request.InputPath))
                throw new FileNotFoundException("源视频文件不存在。", request.InputPath);

            string temporaryDirectory = request.OverwriteSource
                ? GetTemporaryDirectory(request.InputPath)
                : null;
            return Task.Run(
                () => Compress(request, progress, cancellationToken, temporaryDirectory),
                cancellationToken
            );
        }

        private VideoCompressionResult Compress(
            VideoCompressionRequest request,
            IProgress<VideoCompressionProgress> progress,
            CancellationToken cancellationToken,
            string temporaryDirectory
        )
        {
            if (request.Overwrite && request.OverwriteSource)
                throw new ArgumentException("不能同时覆盖源文件和输出文件。", nameof(request));

            bool overwritingOutput = request.Overwrite || request.OverwriteSource;
            if (request.OverwriteSource)
            {
                if (!string.Equals(
                    Path.GetFullPath(request.InputPath),
                    Path.GetFullPath(request.OutputPath),
                    StringComparison.OrdinalIgnoreCase
                ))
                {
                    throw new ArgumentException("覆盖源文件时输出路径必须等于输入路径。", nameof(request));
                }
                if (!string.Equals(
                    Path.GetExtension(request.InputPath),
                    ".mp4",
                    StringComparison.OrdinalIgnoreCase
                ))
                {
                    throw new IOException("覆盖源文件仅支持 .mp4 视频。");
                }
            }
            else if (string.Equals(
                Path.GetFullPath(request.InputPath),
                Path.GetFullPath(request.OutputPath),
                StringComparison.OrdinalIgnoreCase
            ))
            {
                throw new IOException("输出路径不能等于源视频路径。");
            }

            long inputBytes = new FileInfo(request.InputPath).Length;
            string partialPath = request.OverwriteSource
                ? CreateTemporaryPartialPath(temporaryDirectory)
                : VideoCompressionCore.GetPartialPath(request.OutputPath);
            if (!overwritingOutput && (File.Exists(request.OutputPath) || File.Exists(partialPath)))
                throw new IOException("输出文件已存在，已停止以避免覆盖。");
            if (File.Exists(partialPath))
                File.Delete(partialPath);

            Directory.CreateDirectory(Path.GetDirectoryName(request.OutputPath));
            var errors = new StringBuilder();
            var startInfo = new ProcessStartInfo
            {
                FileName = FFmpegPath,
                Arguments = VideoCompressionCore.BuildArguments(request, partialPath),
                WorkingDirectory = Path.GetDirectoryName(FFmpegPath),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            };

            using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
            {
                process.OutputDataReceived += (sender, args) =>
                {
                    if (VideoCompressionCore.TryParseProgress(
                        args.Data,
                        request.DurationSeconds,
                        out float fraction,
                        out double processedSeconds
                    ))
                    {
                        string status = request.DurationSeconds > 0d
                            ? "正在压缩… " + processedSeconds.ToString("F1") + " / "
                                + request.DurationSeconds.ToString("F1") + " 秒"
                            : "已处理 " + processedSeconds.ToString("F1") + " 秒";
                        progress?.Report(new VideoCompressionProgress(fraction, status));
                    }
                };
                process.ErrorDataReceived += (sender, args) => AppendError(errors, args.Data);

                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!process.Start())
                        throw new InvalidOperationException("无法启动 FFmpeg 进程。");

                    using (cancellationToken.Register(() => Kill(process)))
                    {
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                    {
                        string detail = ReadErrors(errors);
                        throw new InvalidOperationException(
                            "FFmpeg 压缩失败，退出码 " + process.ExitCode + "。"
                            + (string.IsNullOrEmpty(detail) ? "" : "\n" + detail)
                        );
                    }

                    if (!File.Exists(partialPath) || new FileInfo(partialPath).Length == 0L)
                        throw new IOException("FFmpeg 未生成有效的输出文件。");
                    if (!overwritingOutput && File.Exists(request.OutputPath))
                        throw new IOException("目标文件在压缩期间被创建，已停止以避免覆盖。");

                    if (File.Exists(request.OutputPath))
                        File.Replace(partialPath, request.OutputPath, null);
                    else
                        File.Move(partialPath, request.OutputPath);
                    long outputBytes = new FileInfo(request.OutputPath).Length;
                    bool larger = outputBytes >= inputBytes;
                    progress?.Report(new VideoCompressionProgress(1f, "压缩完成"));
                    return new VideoCompressionResult
                    {
                        OutputPath = request.OutputPath,
                        InputBytes = inputBytes,
                        OutputBytes = outputBytes,
                        LargerThanInput = larger,
                        Note = larger
                            ? "压缩后文件没有变小（"
                                + FormatMegabytes(inputBytes) + " → " + FormatMegabytes(outputBytes)
                                + "）。视频重编码结果可能变大，如不需要请删除输出文件"
                                + (request.OverwriteSource ? "（源文件已被替换，无法恢复）" : "")
                                + "。"
                            : null,
                    };
                }
                finally
                {
                    if (File.Exists(partialPath))
                        File.Delete(partialPath);
                }
            }
        }

        private static string FormatMegabytes(long bytes)
        {
            return (bytes / (1024d * 1024d)).ToString("F2") + " MB";
        }

        private static string GetTemporaryDirectory(string inputPath)
        {
            string fullInputPath = Path.GetFullPath(inputPath);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string projectPrefix = projectRoot + Path.DirectorySeparatorChar;
            if (fullInputPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(projectRoot, "Library", "XYVideoCompressor");

            string inputDirectory = Path.GetDirectoryName(fullInputPath);
            if (string.IsNullOrEmpty(inputDirectory))
                throw new IOException("无法确定源视频所在目录。");
            return Path.Combine(inputDirectory, ".xy-video-compressor-temp");
        }

        private static string CreateTemporaryPartialPath(string directory)
        {
            if (string.IsNullOrEmpty(directory))
                throw new InvalidOperationException("覆盖源文件的临时目录不可用。");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".mp4");
        }

        private static void Kill(Process process)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            catch (NotSupportedException) { }
        }

        private static void AppendError(StringBuilder errors, string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (errors)
            {
                errors.AppendLine(line);
                if (errors.Length > MaxErrorCharacters)
                    errors.Remove(0, errors.Length - MaxErrorCharacters);
            }
        }

        private static string ReadErrors(StringBuilder errors)
        {
            lock (errors)
                return errors.ToString().Trim();
        }
    }
}
