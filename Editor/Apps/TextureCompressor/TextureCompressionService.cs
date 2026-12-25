using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.PackageManager;
using UnityEngine;

namespace Framework.XYEditor.TextureCompressor
{
    public sealed class TextureCompressionService
    {
        private const int MaxErrorCharacters = 16000;
        private const int PngquantExitSkippedLarger = 98;
        private const int PngquantExitQualityBelowMin = 99;

        public string OxipngPath { get; }
        public string PngquantPath { get; }
        public string JpegoptimPath { get; }
        public string FfmpegPath { get; }

        public TextureCompressionService(
            string oxipngPath = null,
            string pngquantPath = null,
            string jpegoptimPath = null,
            string ffmpegPath = null
        )
        {
            OxipngPath = string.IsNullOrEmpty(oxipngPath) ? ResolveOxipngPath() : oxipngPath;
            PngquantPath = string.IsNullOrEmpty(pngquantPath) ? ResolvePngquantPath() : pngquantPath;
            JpegoptimPath = string.IsNullOrEmpty(jpegoptimPath) ? ResolveJpegoptimPath() : jpegoptimPath;
            FfmpegPath = string.IsNullOrEmpty(ffmpegPath) ? ResolveFfmpegPath() : ffmpegPath;
        }

        public static string ResolvePackageRoot()
        {
            var package = PackageInfo.FindForAssembly(typeof(TextureCompressionService).Assembly);
            return package != null && !string.IsNullOrEmpty(package.resolvedPath)
                ? package.resolvedPath
                : Path.Combine(Application.dataPath, "XYHubTools");
        }

        public static string ResolveToolDirectory()
        {
            return Path.Combine(ResolvePackageRoot(), "TextureCompressor~", "Windows");
        }

        public static string ResolveFfmpegPath()
        {
            return Framework.XYEditor.VideoCompressor.FFmpegDownloader.ResolveExecutablePath(ResolvePackageRoot());
        }

        public static string ResolveOxipngPath()
        {
            return Path.Combine(ResolveToolDirectory(), "oxipng.exe");
        }

        public static string ResolvePngquantPath()
        {
            return Path.Combine(ResolveToolDirectory(), "pngquant.exe");
        }

        public static string ResolveJpegoptimPath()
        {
            return Path.Combine(ResolveToolDirectory(), "jpegoptim.exe");
        }

        public Task<TextureCompressionResult> CompressAsync(
            TextureCompressionRequest request,
            IProgress<TextureCompressionProgress> progress,
            CancellationToken cancellationToken
        )
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!File.Exists(request.InputPath))
                throw new FileNotFoundException("源贴图文件不存在。", request.InputPath);
            if (!TextureCompressionCore.TryGetSourceFormat(request.InputPath, out TextureSourceFormat format))
                throw new IOException("仅支持 PNG / JPG / TGA / TIFF / BMP 贴图：" + request.InputPath);

            if (format == TextureSourceFormat.Jpeg)
            {
                if (!File.Exists(JpegoptimPath))
                    throw new FileNotFoundException("未找到插件内置的 Windows jpegoptim。", JpegoptimPath);
            }
            else if (format == TextureSourceFormat.Png)
            {
                if (!File.Exists(OxipngPath))
                    throw new FileNotFoundException("未找到插件内置的 Windows oxipng。", OxipngPath);
                if (request.Mode == TextureCompressionMode.Lossy && !File.Exists(PngquantPath))
                    throw new FileNotFoundException("未找到插件内置的 Windows pngquant。", PngquantPath);
            }
            else
            {
                if (!File.Exists(FfmpegPath))
                    throw new FileNotFoundException("未找到插件内置的 Windows FFmpeg。", FfmpegPath);
            }

            return Task.Run(
                () => Compress(request, progress, cancellationToken),
                cancellationToken
            );
        }

        private TextureCompressionResult Compress(
            TextureCompressionRequest request,
            IProgress<TextureCompressionProgress> progress,
            CancellationToken cancellationToken
        )
        {
            if (request.Overwrite && request.OverwriteSource)
                throw new ArgumentException("不能同时覆盖源文件和输出文件。", nameof(request));
            if (!TextureCompressionCore.TryGetSourceFormat(request.InputPath, out TextureSourceFormat format))
                throw new IOException("仅支持 PNG / JPG / TGA / TIFF / BMP 贴图：" + request.InputPath);
            if (string.IsNullOrWhiteSpace(request.OutputPath))
                throw new ArgumentException("输出贴图路径不能为空。", nameof(request));
            if (!TextureCompressionCore.TryGetSourceFormat(request.OutputPath, out TextureSourceFormat outputFormat)
                || outputFormat != format)
            {
                throw new IOException("输出文件格式必须与源贴图一致：" + request.OutputPath);
            }

            string fullInputPath = Path.GetFullPath(request.InputPath);
            string fullOutputPath = Path.GetFullPath(request.OutputPath);
            if (request.OverwriteSource)
            {
                if (!string.Equals(fullInputPath, fullOutputPath, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("覆盖源文件时输出路径必须等于输入路径。", nameof(request));
            }
            else
            {
                if (string.Equals(fullInputPath, fullOutputPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("输出路径不能等于源贴图路径。");

                if (request.Overwrite)
                {
                    string canonicalOutput = Path.GetFullPath(
                        TextureCompressionCore.CreateOutputPath(fullInputPath, true, false)
                    );
                    if (!string.Equals(canonicalOutput, fullOutputPath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException(
                            "覆盖已有输出只允许替换本工具生成的固定输出文件：" + canonicalOutput,
                            nameof(request)
                        );
                    }
                }
            }

            // 输入完整性校验可能很重（TGA 需要整图解码），必须留在后台线程里做，
            // 不能放在 CompressAsync 返回 Task 之前的同步段，否则会卡住调用方（主线程）。
            ValidateInputOrThrow(fullInputPath, format, out TgaImage decodedTga);

            bool overwritingOutput = request.Overwrite || request.OverwriteSource;
            long inputBytes = new FileInfo(fullInputPath).Length;
            string stagingDirectory = CreateStagingDirectory(fullInputPath);
            string extension = Path.GetExtension(fullInputPath).ToLowerInvariant();
            string candidatePath = Path.Combine(stagingDirectory, "candidate" + extension);
            string replaceBackupPath = Path.Combine(stagingDirectory, "backup" + extension);
            try
            {
                if (!overwritingOutput && File.Exists(fullOutputPath))
                    throw new IOException("输出文件已存在，已停止以避免覆盖。");

                string outputDirectory = Path.GetDirectoryName(fullOutputPath);
                if (!string.IsNullOrEmpty(outputDirectory))
                    Directory.CreateDirectory(outputDirectory);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new TextureCompressionProgress(0.05f, "准备压缩…"));

                bool usedLossy = false;
                bool fellBackToLossless = false;
                bool warning = false;
                string note = null;

                if (format == TextureSourceFormat.Jpeg)
                {
                    ProduceJpegCandidate(
                        request,
                        fullInputPath,
                        candidatePath,
                        progress,
                        cancellationToken,
                        out usedLossy,
                        out note
                    );
                }
                else if (format == TextureSourceFormat.Png)
                {
                    ProducePngCandidate(
                        request,
                        fullInputPath,
                        candidatePath,
                        stagingDirectory,
                        progress,
                        cancellationToken,
                        out usedLossy,
                        out fellBackToLossless,
                        out warning,
                        out note
                    );
                }
                else
                {
                    ProduceRasterCandidate(
                        request,
                        fullInputPath,
                        candidatePath,
                        format,
                        decodedTga,
                        progress,
                        cancellationToken,
                        out usedLossy,
                        out fellBackToLossless,
                        out warning,
                        out note
                    );
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (!TextureCompressionCore.IsValidImageFile(candidatePath, format))
                {
                    throw new InvalidOperationException(
                        "压缩工具未生成有效的 " + TextureCompressionCore.GetFormatDisplayName(format)
                        + " 输出文件，已保留原文件。"
                    );
                }

                long candidateBytes = new FileInfo(candidatePath).Length;
                if (candidateBytes >= inputBytes)
                {
                    // 不写出更大或同样大的文件：保留原件，避免负优化。
                    if (request.OverwriteSource)
                        note = AppendNote(note, "压缩后未变小，已保留原文件。");
                    else if (overwritingOutput && File.Exists(fullOutputPath))
                        note = AppendNote(note, "压缩后未变小，未覆盖已有输出文件。");
                    else
                        note = AppendNote(note, "压缩后未变小，未写入；已保留原文件。");

                    progress?.Report(new TextureCompressionProgress(1f, "未减小，保留原件"));
                    return new TextureCompressionResult
                    {
                        OutputPath = fullOutputPath,
                        InputBytes = inputBytes,
                        OutputBytes = inputBytes,
                        UsedLossy = usedLossy,
                        FellBackToLossless = fellBackToLossless,
                        PreservedOriginal = true,
                        Warning = warning,
                        Note = note,
                    };
                }

                progress?.Report(new TextureCompressionProgress(0.9f, "校验并写入输出文件…"));
                cancellationToken.ThrowIfCancellationRequested();
                if (!overwritingOutput && File.Exists(fullOutputPath))
                    throw new IOException("目标文件在压缩期间被创建，已停止以避免覆盖。");

                string backupPath = null;
                if (request.OverwriteSource && request.BackupSource)
                    backupPath = CreatePersistentBackup(fullInputPath, request.BackupDirectory);
                CommitFile(candidatePath, fullOutputPath, overwritingOutput, replaceBackupPath);

                long outputBytes = new FileInfo(fullOutputPath).Length;
                progress?.Report(new TextureCompressionProgress(1f, "压缩完成"));
                return new TextureCompressionResult
                {
                    OutputPath = fullOutputPath,
                    InputBytes = inputBytes,
                    OutputBytes = outputBytes,
                    UsedLossy = usedLossy,
                    FellBackToLossless = fellBackToLossless,
                    Warning = warning,
                    Note = note,
                    BackupPath = backupPath,
                };
            }
            finally
            {
                DeleteDirectoryQuietly(stagingDirectory);
            }
        }

        private static void ValidateInputOrThrow(
            string fullInputPath,
            TextureSourceFormat format,
            out TgaImage decodedTga
        )
        {
            decodedTga = null;
            bool valid = format == TextureSourceFormat.Tga
                ? TextureCompressionCore.TryDecodeTga(fullInputPath, out decodedTga)
                : TextureCompressionCore.IsValidImageFile(fullInputPath, format);
            if (valid)
                return;

            try
            {
                using (new FileStream(
                    fullInputPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                ))
                {
                }
            }
            catch (IOException exception)
            {
                throw new IOException(
                    "无法读取源贴图（可能被其他程序占用）：" + fullInputPath,
                    exception
                );
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new IOException("没有权限读取源贴图：" + fullInputPath, exception);
            }

            throw new IOException(
                "源贴图不是有效的 " + TextureCompressionCore.GetFormatDisplayName(format)
                + " 文件：" + fullInputPath
            );
        }

        private void ProducePngCandidate(
            TextureCompressionRequest request,
            string fullInputPath,
            string candidatePath,
            string stagingDirectory,
            IProgress<TextureCompressionProgress> progress,
            CancellationToken cancellationToken,
            out bool usedLossy,
            out bool fellBackToLossless,
            out bool warning,
            out string note
        )
        {
            usedLossy = false;
            fellBackToLossless = false;
            warning = false;
            note = null;

            string lossyTemp = Path.Combine(stagingDirectory, "lossy.png");
            string oxipngInputPath = fullInputPath;

            if (request.Mode == TextureCompressionMode.Lossy)
            {
                progress?.Report(new TextureCompressionProgress(0.2f, "正在有损量化…"));
                GetQualityRange(request, out int qualityMin, out int qualityMax);
                string pngquantArguments = TextureCompressionCore.BuildPngquantArguments(
                    fullInputPath,
                    lossyTemp,
                    qualityMin,
                    qualityMax,
                    TextureCompressionDefaults.PngquantSpeed
                );
                int pngquantExitCode = RunTool(
                    PngquantPath,
                    pngquantArguments,
                    cancellationToken,
                    out string pngquantError
                );
                cancellationToken.ThrowIfCancellationRequested();

                if (pngquantExitCode == 0
                    && TextureCompressionCore.IsValidImageFile(lossyTemp, TextureSourceFormat.Png))
                {
                    usedLossy = true;
                    oxipngInputPath = lossyTemp;
                }
                else
                {
                    DeleteFileQuietly(lossyTemp);
                    fellBackToLossless = true;
                    note = DescribePngquantFallback(pngquantExitCode, pngquantError);
                }
            }

            progress?.Report(new TextureCompressionProgress(0.55f, "正在无损优化…"));
            string oxipngArguments = TextureCompressionCore.BuildOxipngArguments(
                oxipngInputPath,
                candidatePath,
                request.Level
            );
            int oxipngExitCode = RunTool(
                OxipngPath,
                oxipngArguments,
                cancellationToken,
                out string oxipngError
            );
            cancellationToken.ThrowIfCancellationRequested();

            if (oxipngExitCode == 0
                && TextureCompressionCore.IsValidImageFile(candidatePath, TextureSourceFormat.Png))
            {
                return;
            }

            if (usedLossy
                && TextureCompressionCore.IsValidImageFile(lossyTemp, TextureSourceFormat.Png))
            {
                DeleteFileQuietly(candidatePath);
                File.Copy(lossyTemp, candidatePath, true);
                warning = true;
                note = AppendNote(
                    note,
                    "警告：无损优化步骤失败（退出码 " + oxipngExitCode + "），已保留有损量化结果。"
                );
                return;
            }

            string detail = "oxipng 压缩失败，退出码 " + oxipngExitCode + "。" + FormatError(oxipngError);
            if (!string.IsNullOrEmpty(note))
                detail += "\n" + note;
            throw new InvalidOperationException(detail);
        }

        private void ProduceJpegCandidate(
            TextureCompressionRequest request,
            string fullInputPath,
            string candidatePath,
            IProgress<TextureCompressionProgress> progress,
            CancellationToken cancellationToken,
            out bool usedLossy,
            out string note
        )
        {
            note = null;
            File.Copy(fullInputPath, candidatePath, true);
            bool lossy = request.Mode == TextureCompressionMode.Lossy;
            usedLossy = lossy;
            int quality = GetJpegQuality(request);

            progress?.Report(new TextureCompressionProgress(
                0.2f,
                lossy ? "正在重新编码…" : "正在优化…"
            ));
            string arguments = TextureCompressionCore.BuildJpegoptimArguments(
                candidatePath,
                lossy,
                quality
            );
            int exitCode = RunTool(
                JpegoptimPath,
                arguments,
                cancellationToken,
                out string error
            );
            cancellationToken.ThrowIfCancellationRequested();
            if (exitCode != 0
                || !TextureCompressionCore.IsValidImageFile(candidatePath, TextureSourceFormat.Jpeg))
            {
                throw new InvalidOperationException(
                    "jpegoptim 压缩失败，退出码 " + exitCode + "。" + FormatError(error)
                );
            }
        }

        private void ProduceRasterCandidate(
            TextureCompressionRequest request,
            string fullInputPath,
            string candidatePath,
            TextureSourceFormat format,
            TgaImage decodedOriginal,
            IProgress<TextureCompressionProgress> progress,
            CancellationToken cancellationToken,
            out bool usedLossy,
            out bool fellBackToLossless,
            out bool warning,
            out string note
        )
        {
            usedLossy = false;
            fellBackToLossless = false;
            warning = false;
            note = null;

            RasterInfo info;
            if (format == TextureSourceFormat.Tga && decodedOriginal != null)
            {
                info = new RasterInfo
                {
                    Width = decodedOriginal.Width,
                    Height = decodedOriginal.Height,
                    BitsPerPixel = decodedOriginal.HasTransparency ? 32 : 24,
                    SamplesPerPixel = decodedOriginal.HasTransparency ? 4 : 3,
                    HasAlpha = decodedOriginal.HasTransparency,
                };
            }
            else if (!TextureCompressionCore.TryReadRasterInfo(fullInputPath, format, out info))
                throw new IOException("无法解析贴图文件：" + fullInputPath);

            if (format == TextureSourceFormat.Bmp && request.Mode == TextureCompressionMode.Lossless)
            {
                File.Copy(fullInputPath, candidatePath, true);
                note = "BMP 没有无损压缩格式；请改用有损模式（8 位调色板）或改存为 PNG / TGA。";
                return;
            }

            bool wantLossy = request.Mode == TextureCompressionMode.Lossy;
            if (wantLossy && info.HasAlpha)
            {
                wantLossy = false;
                fellBackToLossless = true;
                note = "贴图含透明通道，8 位调色板有损压缩会丢失半透明信息，已改用无损优化。";
            }

            if (wantLossy)
            {
                progress?.Report(new TextureCompressionProgress(0.25f, "正在调色板量化…"));
                string lossyArguments = TextureCompressionCore.BuildFfmpegArguments(
                    format,
                    fullInputPath,
                    candidatePath,
                    true,
                    request.LossyQuality
                );
                int lossyExitCode = RunTool(
                    FfmpegPath,
                    lossyArguments,
                    cancellationToken,
                    out string lossyError
                );
                cancellationToken.ThrowIfCancellationRequested();
                if (lossyExitCode != 0
                    || !TextureCompressionCore.IsValidImageFile(candidatePath, format))
                {
                    DeleteFileQuietly(candidatePath);
                    throw new InvalidOperationException(
                        "ffmpeg 有损压缩失败，退出码 " + lossyExitCode + "。" + FormatError(lossyError)
                    );
                }

                if (!TextureCompressionCore.TryReadRasterInfo(candidatePath, format, out RasterInfo outputInfo)
                    || outputInfo.Width != info.Width
                    || outputInfo.Height != info.Height)
                {
                    DeleteFileQuietly(candidatePath);
                    throw new IOException("ffmpeg 输出尺寸与源贴图不一致，已保留原文件。");
                }

                usedLossy = true;
                return;
            }

            if (format == TextureSourceFormat.Bmp)
            {
                File.Copy(fullInputPath, candidatePath, true);
                if (string.IsNullOrEmpty(note))
                    note = "32 位 BMP 不支持 8 位调色板压缩，且 BMP 无无损压缩格式，已保留原文件。";
                return;
            }

            progress?.Report(new TextureCompressionProgress(0.35f, "正在无损优化…"));
            string losslessArguments = TextureCompressionCore.BuildFfmpegArguments(
                format,
                fullInputPath,
                candidatePath,
                false,
                request.LossyQuality
            );
            int losslessExitCode = RunTool(
                FfmpegPath,
                losslessArguments,
                cancellationToken,
                out string losslessError
            );
            cancellationToken.ThrowIfCancellationRequested();
            if (losslessExitCode != 0
                || !TextureCompressionCore.IsValidImageFile(candidatePath, format))
            {
                throw new InvalidOperationException(
                    "ffmpeg 无损优化失败，退出码 " + losslessExitCode + "。" + FormatError(losslessError)
                );
            }

            if (!TextureCompressionCore.TryReadRasterInfo(candidatePath, format, out RasterInfo losslessInfo)
                || losslessInfo.Width != info.Width
                || losslessInfo.Height != info.Height)
            {
                DeleteFileQuietly(candidatePath);
                throw new IOException("ffmpeg 无损输出尺寸与源贴图不一致，已保留原文件。");
            }

            progress?.Report(new TextureCompressionProgress(0.7f, "正在校验像素一致性…"));
            if (!VerifyLosslessRaster(
                fullInputPath,
                candidatePath,
                format,
                decodedOriginal,
                cancellationToken,
                out string verifyError
            ))
            {
                DeleteFileQuietly(candidatePath);
                throw new IOException("无损压缩像素校验失败，已保留原文件：" + verifyError);
            }
        }

        private bool VerifyLosslessRaster(
            string inputPath,
            string outputPath,
            TextureSourceFormat format,
            TgaImage decodedOriginal,
            CancellationToken cancellationToken,
            out string error
        )
        {
            error = null;
            if (format == TextureSourceFormat.Tga)
            {
                TgaImage original = decodedOriginal;
                if (original == null
                    && !TextureCompressionCore.TryDecodeTga(inputPath, out original))
                {
                    error = "无法解码 TGA 进行校验。";
                    return false;
                }
                if (!TextureCompressionCore.TryDecodeTga(outputPath, out TgaImage candidate))
                {
                    error = "无法解码 TGA 进行校验。";
                    return false;
                }
                if (original.Width != candidate.Width || original.Height != candidate.Height)
                {
                    error = "TGA 尺寸不一致。";
                    return false;
                }
                if (!BytesEqual(original.Rgba, candidate.Rgba))
                {
                    error = "TGA 像素不一致。";
                    return false;
                }
                return true;
            }

            if (format == TextureSourceFormat.Tiff)
            {
                string originalHash = GetFfmpegFrameHash(inputPath, cancellationToken, out string inputError);
                if (string.IsNullOrEmpty(originalHash))
                {
                    error = "无法计算源 TIFF 像素哈希：" + inputError;
                    return false;
                }
                string outputHash = GetFfmpegFrameHash(outputPath, cancellationToken, out string outputError);
                if (string.IsNullOrEmpty(outputHash))
                {
                    error = "无法计算输出 TIFF 像素哈希：" + outputError;
                    return false;
                }
                if (!string.Equals(originalHash, outputHash, StringComparison.Ordinal))
                {
                    error = "TIFF 像素不一致。";
                    return false;
                }
                return true;
            }

            error = "该格式没有可用的像素校验方式。";
            return false;
        }

        private string GetFfmpegFrameHash(string path, CancellationToken cancellationToken, out string error)
        {
            error = null;
            string arguments = TextureCompressionCore.BuildFfmpegFrameHashArguments(path);
            int exitCode = RunTool(FfmpegPath, arguments, cancellationToken, out string output);
            if (exitCode != 0)
            {
                error = string.IsNullOrEmpty(output) ? "退出码 " + exitCode : output;
                return null;
            }

            string hash = null;
            string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#' || line.IndexOf(',') < 0)
                    continue;
                string[] parts = line.Split(',');
                if (parts.Length >= 2)
                    hash = parts[parts.Length - 1].Trim();
            }
            if (string.IsNullOrEmpty(hash))
                error = "无法解析 framemd5 输出。";
            return hash;
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
                return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                    return false;
            }
            return true;
        }

        private static int GetJpegQuality(TextureCompressionRequest request)
        {
            if (request.LossyQualityMin >= 0 || request.LossyQualityMax >= 0)
            {
                int custom = request.LossyQualityMax >= 0
                    ? request.LossyQualityMax
                    : request.LossyQualityMin;
                return Math.Max(0, Math.Min(100, custom));
            }
            return TextureCompressionCore.GetJpegQuality(request.LossyQuality);
        }

        private static void GetQualityRange(
            TextureCompressionRequest request,
            out int qualityMin,
            out int qualityMax
        )
        {
            if (request.LossyQualityMin >= 0 || request.LossyQualityMax >= 0)
            {
                qualityMin = Math.Max(0, Math.Min(100, request.LossyQualityMin < 0 ? 0 : request.LossyQualityMin));
                qualityMax = Math.Max(qualityMin, Math.Min(100, request.LossyQualityMax < 0 ? 100 : request.LossyQualityMax));
                return;
            }

            TextureCompressionCore.GetLossyQualityRange(
                request.LossyQuality,
                out qualityMin,
                out qualityMax
            );
        }

        private static string GetProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string CreateStagingDirectory(string inputPath)
        {
            string fullInputPath = Path.GetFullPath(inputPath);
            string projectRoot = GetProjectRoot();
            string projectPrefix = projectRoot + Path.DirectorySeparatorChar;
            string root;
            if (fullInputPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase))
            {
                root = Path.Combine(projectRoot, "Library", "XYTextureCompressor");
            }
            else
            {
                string inputDirectory = Path.GetDirectoryName(fullInputPath);
                if (string.IsNullOrEmpty(inputDirectory))
                    throw new IOException("无法确定源贴图所在目录。");
                root = Path.Combine(inputDirectory, ".xy-texture-compressor-temp");
            }

            string directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        public static string GetDefaultBackupDirectory(string inputPath)
        {
            string fullInputPath = Path.GetFullPath(inputPath);
            string projectRoot = GetProjectRoot();
            string projectPrefix = projectRoot + Path.DirectorySeparatorChar;
            if (fullInputPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(projectRoot, "TextureBackups");

            string inputDirectory = Path.GetDirectoryName(fullInputPath);
            return string.IsNullOrEmpty(inputDirectory)
                ? Path.Combine(projectRoot, "TextureBackups")
                : Path.Combine(inputDirectory, ".xy-texture-compressor-backups");
        }

        public static string ResolveBackupDirectory(string configuredDirectory, string inputPath)
        {
            if (!string.IsNullOrWhiteSpace(configuredDirectory))
                return Path.GetFullPath(configuredDirectory);
            return GetDefaultBackupDirectory(inputPath);
        }

        public static bool IsInsideProjectAssets(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return false;
            try
            {
                string full = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string assets = Path.GetFullPath(Path.Combine(GetProjectRoot(), "Assets"))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(full, assets, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool HasBackupHistory(string inputPath, string backupDirectory = null)
        {
            try
            {
                if (string.IsNullOrEmpty(inputPath))
                    return false;
                string fullInputPath = Path.GetFullPath(inputPath);
                string directory = ResolveBackupDirectory(backupDirectory, fullInputPath);
                if (!Directory.Exists(directory))
                    return false;

                // 备份文件名固定为 <源名>.<yyyyMMdd-HHmmss-fff>-<6位hex><扩展名>，
                // 精确匹配，避免 a.b.png 的备份被误判为 a.png 的历史。
                string baseName = Path.GetFileNameWithoutExtension(fullInputPath);
                string extension = Path.GetExtension(fullInputPath);
                var pattern = new Regex(
                    "^"
                        + Regex.Escape(baseName)
                        + @"\.\d{8}-\d{6}-\d{3}-[0-9a-f]{6}"
                        + Regex.Escape(extension)
                        + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                );
                string[] files = Directory.GetFiles(directory);
                for (int i = 0; i < files.Length; i++)
                {
                    if (pattern.IsMatch(Path.GetFileName(files[i])))
                        return true;
                }
                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string CreatePersistentBackup(string inputPath, string configuredDirectory)
        {
            string fullInputPath = Path.GetFullPath(inputPath);
            string backupDirectory = ResolveBackupDirectory(configuredDirectory, fullInputPath);
            if (IsInsideProjectAssets(backupDirectory))
            {
                throw new IOException(
                    "备份目录不能位于 Assets 内，否则 Unity 会把备份当作资源导入："
                    + backupDirectory
                );
            }

            Directory.CreateDirectory(backupDirectory);
            string backupName = Path.GetFileNameWithoutExtension(fullInputPath)
                + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")
                + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)
                + Path.GetExtension(fullInputPath).ToLowerInvariant();
            string backupPath = Path.Combine(backupDirectory, backupName);
            File.Copy(fullInputPath, backupPath, true);
            return backupPath;
        }

        private static void CommitFile(
            string candidatePath,
            string destinationPath,
            bool overwrite,
            string replaceBackupPath
        )
        {
            string destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDirectory))
                Directory.CreateDirectory(destinationDirectory);

            if (!File.Exists(destinationPath))
            {
                try
                {
                    File.Move(candidatePath, destinationPath);
                }
                catch (IOException exception)
                {
                    throw new IOException(
                        "无法写入输出文件：" + destinationPath
                        + "。请确认目标未被占用且磁盘空间充足；原文件未被修改。",
                        exception
                    );
                }
                catch (UnauthorizedAccessException exception)
                {
                    throw new IOException(
                        "没有权限写入输出文件：" + destinationPath + "；原文件未被修改。",
                        exception
                    );
                }
                return;
            }

            if (!overwrite)
                throw new IOException("输出文件已存在，已停止以避免覆盖。");

            try
            {
                File.Replace(candidatePath, destinationPath, replaceBackupPath);
            }
            catch (IOException exception)
            {
                throw new IOException(
                    "无法替换目标文件：" + destinationPath
                    + "。目标可能被其他程序占用或磁盘空间不足；原文件未被修改。",
                    exception
                );
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new IOException(
                    "没有权限替换目标文件：" + destinationPath + "；原文件未被修改。",
                    exception
                );
            }

            if (!File.Exists(destinationPath) || new FileInfo(destinationPath).Length == 0L)
            {
                bool restored = false;
                try
                {
                    if (File.Exists(replaceBackupPath))
                    {
                        if (File.Exists(destinationPath))
                            File.Replace(replaceBackupPath, destinationPath, null);
                        else
                            File.Move(replaceBackupPath, destinationPath);
                        restored = true;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                throw new IOException(
                    "替换后校验失败，目标文件可能不完整；"
                    + (restored
                        ? "已恢复原文件。"
                        : "原文件备份保留在：" + replaceBackupPath)
                );
            }
        }

        private static int RunTool(
            string executablePath,
            string arguments,
            CancellationToken cancellationToken,
            out string errorText
        )
        {
            var messages = new StringBuilder();
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(executablePath),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
            };

            using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
            {
                process.OutputDataReceived += (sender, args) => AppendMessage(messages, args.Data);
                process.ErrorDataReceived += (sender, args) => AppendMessage(messages, args.Data);

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!process.Start())
                        throw new InvalidOperationException("无法启动压缩进程：" + executablePath);
                }
                catch (Win32Exception exception)
                {
                    throw new InvalidOperationException(
                        "无法启动压缩进程：" + executablePath + "（" + exception.Message + "）",
                        exception
                    );
                }

                using (cancellationToken.Register(() => Kill(process)))
                {
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.WaitForExit();
                }

                cancellationToken.ThrowIfCancellationRequested();
                errorText = ReadMessages(messages);
                return process.ExitCode;
            }
        }

        private static string DescribePngquantFallback(int exitCode, string error)
        {
            if (exitCode == PngquantExitSkippedLarger)
                return "有损量化未生成更小的文件，已改用无损优化。";
            if (exitCode == PngquantExitQualityBelowMin)
                return "有损量化未达到质量下限，已改用无损优化。";

            string detail = FirstLine(error);
            return "有损量化未生效（pngquant 退出码 " + exitCode
                + (string.IsNullOrEmpty(detail) ? "" : "：" + detail)
                + "），已改用无损优化。";
        }

        private static string AppendNote(string existing, string addition)
        {
            if (string.IsNullOrEmpty(existing))
                return addition;
            if (string.IsNullOrEmpty(addition))
                return existing;
            return existing + "\n" + addition;
        }

        private static string FormatError(string error)
        {
            return string.IsNullOrEmpty(error) ? "" : "\n" + error;
        }

        private static string FirstLine(string value)
        {
            if (string.IsNullOrEmpty(value))
                return null;
            string trimmed = value.Trim();
            int index = trimmed.IndexOfAny(new[] { '\r', '\n' });
            string line = index >= 0 ? trimmed.Substring(0, index) : trimmed;
            return line.Length <= 200 ? line : line.Substring(0, 200) + "…";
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

        private static void AppendMessage(StringBuilder messages, string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (messages)
            {
                messages.AppendLine(line);
                if (messages.Length > MaxErrorCharacters)
                    messages.Remove(0, messages.Length - MaxErrorCharacters);
            }
        }

        private static string ReadMessages(StringBuilder messages)
        {
            lock (messages)
                return messages.ToString().Trim();
        }

        private static void DeleteFileQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void DeleteDirectoryQuietly(string directory)
        {
            try
            {
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                    return;
                Directory.Delete(directory, true);
                string parent = Path.GetDirectoryName(directory);
                if (!string.IsNullOrEmpty(parent)
                    && Directory.Exists(parent)
                    && Directory.GetFileSystemEntries(parent).Length == 0)
                {
                    Directory.Delete(parent, false);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
