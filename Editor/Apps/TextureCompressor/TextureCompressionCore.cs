using System;
using System.IO;
using System.Text;

namespace Framework.XYEditor.TextureCompressor
{
    public enum TextureCompressionMode
    {
        Lossless,
        Lossy,
    }

    public enum TextureOptimizationLevel
    {
        Fast,
        Standard,
        Extreme,
    }

    public enum TextureLossyQuality
    {
        High,
        Balanced,
        Small,
    }

    public static class TextureCompressionDefaults
    {
        public const TextureCompressionMode Mode = TextureCompressionMode.Lossless;
        public const TextureOptimizationLevel Level = TextureOptimizationLevel.Fast;
        public const TextureLossyQuality LossyQuality = TextureLossyQuality.Balanced;
        public const int PngquantSpeed = 3;
    }

    public sealed class TextureCompressionRequest
    {
        public string InputPath;
        public string OutputPath;
        public bool Overwrite;
        public bool OverwriteSource;

        /// <summary>覆盖源文件前是否备份原件。</summary>
        public bool BackupSource = true;

        /// <summary>备份目录；为空时使用默认目录（工程根目录 TextureBackups/，工程外文件用源目录下的 .xy-texture-compressor-backups/）。</summary>
        public string BackupDirectory;

        public TextureCompressionMode Mode = TextureCompressionDefaults.Mode;
        public TextureOptimizationLevel Level = TextureCompressionDefaults.Level;
        public TextureLossyQuality LossyQuality = TextureCompressionDefaults.LossyQuality;

        /// <summary>可选：覆盖有损质量区间（0-100），负数表示使用预设。</summary>
        public int LossyQualityMin = -1;
        public int LossyQualityMax = -1;
    }

    public struct TextureCompressionProgress
    {
        public float Fraction;
        public string Status;

        public TextureCompressionProgress(float fraction, string status)
        {
            Fraction = fraction;
            Status = status;
        }
    }

    public sealed class TextureCompressionResult
    {
        public string OutputPath;
        public long InputBytes;
        public long OutputBytes;
        public bool UsedLossy;
        public bool FellBackToLossless;

        /// <summary>压缩结果没有比输入更小，未写入任何文件，原文件保持不变。</summary>
        public bool PreservedOriginal;

        /// <summary>有降级或需要用户注意的警告（例如无损后处理失败但保留了有损结果）。</summary>
        public bool Warning;

        public string Note;

        /// <summary>覆盖源文件前保留的原件备份路径。</summary>
        public string BackupPath;
    }

    public enum TextureSourceFormat
    {
        Png,
        Jpeg,
        Tga,
        Tiff,
        Bmp,
    }

    public sealed class TgaImage
    {
        public int Width;
        public int Height;
        public byte[] Rgba;
        public bool HasTransparency;
    }

    public sealed class RasterInfo
    {
        public int Width;
        public int Height;
        public int BitsPerPixel;
        public int SamplesPerPixel;
        public bool HasAlpha;
    }

    public static class TextureCompressionCore
    {
        public static bool IsSupportedInput(string path)
        {
            return TryGetSourceFormat(path, out _);
        }

        public static bool IsFfmpegFormat(TextureSourceFormat format)
        {
            return format == TextureSourceFormat.Tga
                || format == TextureSourceFormat.Tiff
                || format == TextureSourceFormat.Bmp;
        }

        public static string GetFormatDisplayName(TextureSourceFormat format)
        {
            switch (format)
            {
                case TextureSourceFormat.Png:
                    return "PNG";
                case TextureSourceFormat.Jpeg:
                    return "JPG";
                case TextureSourceFormat.Tga:
                    return "TGA";
                case TextureSourceFormat.Tiff:
                    return "TIFF";
                case TextureSourceFormat.Bmp:
                    return "BMP";
                default:
                    return format.ToString().ToUpperInvariant();
            }
        }

        public static bool TryGetSourceFormat(string path, out TextureSourceFormat format)
        {
            format = TextureSourceFormat.Png;
            if (string.IsNullOrEmpty(path))
                return false;

            string extension = Path.GetExtension(path);
            if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
            {
                format = TextureSourceFormat.Png;
                return true;
            }
            if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                format = TextureSourceFormat.Jpeg;
                return true;
            }
            if (string.Equals(extension, ".tga", StringComparison.OrdinalIgnoreCase))
            {
                format = TextureSourceFormat.Tga;
                return true;
            }
            if (string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase))
            {
                format = TextureSourceFormat.Tiff;
                return true;
            }
            if (string.Equals(extension, ".bmp", StringComparison.OrdinalIgnoreCase))
            {
                format = TextureSourceFormat.Bmp;
                return true;
            }
            return false;
        }

        public static string CreateOutputPath(
            string inputPath,
            bool overwrite = false,
            bool overwriteSource = false
        )
        {
            if (overwrite && overwriteSource)
                throw new ArgumentException("不能同时覆盖源文件和输出文件。");

            string fullInputPath = Path.GetFullPath(inputPath);
            if (!IsSupportedInput(fullInputPath))
                throw new IOException("仅支持 PNG / JPG / TGA / TIFF / BMP 贴图：" + fullInputPath);

            if (overwriteSource)
                return fullInputPath;

            string inputDirectory = Path.GetDirectoryName(fullInputPath);
            if (string.IsNullOrEmpty(inputDirectory))
                throw new IOException("无法确定源贴图所在目录。");

            string outputDirectory = Path.Combine(inputDirectory, "Compressed");
            Directory.CreateDirectory(outputDirectory);

            string baseName = Path.GetFileNameWithoutExtension(fullInputPath) + ".compressed";
            string extension = Path.GetExtension(fullInputPath).ToLowerInvariant();
            string candidate = Path.Combine(outputDirectory, baseName + extension);
            if (overwrite)
            {
                if (string.Equals(candidate, fullInputPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("输出路径不能等于源贴图路径。");
                return candidate;
            }

            int suffix = 2;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(outputDirectory, baseName + "-" + suffix + extension);
                suffix++;
            }

            return candidate;
        }

        public static string BuildOxipngArguments(
            string inputPath,
            string outputPath,
            TextureOptimizationLevel level
        )
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("输入贴图路径不能为空。", nameof(inputPath));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("输出贴图路径不能为空。", nameof(outputPath));

            return "-o " + GetOxipngLevel(level)
                + " --strip safe --out " + Quote(outputPath)
                + " -- " + Quote(inputPath);
        }

        public static string BuildPngquantArguments(
            string inputPath,
            string outputPath,
            int qualityMin,
            int qualityMax,
            int speed
        )
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("输入贴图路径不能为空。", nameof(inputPath));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("输出贴图路径不能为空。", nameof(outputPath));
            if (qualityMin < 0 || qualityMin > 100)
                throw new ArgumentException("有损质量下限必须在 0-100 之间。", nameof(qualityMin));
            if (qualityMax < 0 || qualityMax > 100)
                throw new ArgumentException("有损质量上限必须在 0-100 之间。", nameof(qualityMax));
            if (qualityMin > qualityMax)
                throw new ArgumentException("有损质量下限不能大于上限。", nameof(qualityMin));
            if (speed < 1 || speed > 11)
                throw new ArgumentException("pngquant 速度必须在 1-11 之间。", nameof(speed));

            return "--force --strip --skip-if-larger"
                + " --quality " + qualityMin + "-" + qualityMax
                + " --speed " + speed
                + " --output " + Quote(outputPath)
                + " -- " + Quote(inputPath);
        }

        public static string BuildJpegoptimArguments(
            string inputPath,
            bool lossy,
            int quality
        )
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("贴图路径不能为空。", nameof(inputPath));
            if (lossy && (quality < 0 || quality > 100))
                throw new ArgumentException("JPG 有损质量必须在 0-100 之间。", nameof(quality));

            string arguments = "--quiet --strip-all --auto-mode";
            if (lossy)
                arguments += " --max=" + quality;
            return arguments + " " + Quote(inputPath);
        }

        public static string BuildFfmpegArguments(
            TextureSourceFormat format,
            string inputPath,
            string outputPath,
            bool lossy,
            TextureLossyQuality quality
        )
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("输入贴图路径不能为空。", nameof(inputPath));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("输出贴图路径不能为空。", nameof(outputPath));
            if (!IsFfmpegFormat(format))
                throw new ArgumentException("仅 TGA / TIFF / BMP 使用 ffmpeg 引擎。", nameof(format));

            string arguments = "-hide_banner -loglevel error -nostdin -y -i "
                + Quote(inputPath)
                + " -frames:v 1 -an";

            if (lossy)
            {
                arguments += " -vf " + Quote(BuildPaletteFilter(quality));
                switch (format)
                {
                    case TextureSourceFormat.Tga:
                        arguments += " -c:v targa -pix_fmt pal8";
                        break;
                    case TextureSourceFormat.Tiff:
                        arguments += " -c:v tiff -compression_algo deflate -pix_fmt pal8";
                        break;
                    default:
                        arguments += " -c:v bmp -pix_fmt pal8";
                        break;
                }
            }
            else
            {
                switch (format)
                {
                    case TextureSourceFormat.Tga:
                        arguments += " -c:v targa -rle 1";
                        break;
                    case TextureSourceFormat.Tiff:
                        arguments += " -c:v tiff -compression_algo deflate";
                        break;
                    default:
                        throw new ArgumentException("BMP 没有无损压缩格式。", nameof(format));
                }
            }

            return arguments + " " + Quote(outputPath);
        }

        public static string BuildFfmpegFrameHashArguments(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("贴图路径不能为空。", nameof(path));
            return "-hide_banner -loglevel error -nostdin -i "
                + Quote(path)
                + " -frames:v 1 -pix_fmt rgba64le -f framemd5 -";
        }

        /// <summary>
        /// 把贴图转成单帧 PNG。编辑器内置的 Texture2D.LoadImage 不支持 BMP / TIFF，
        /// 对比查看时先用包内 FFmpeg 转成临时 PNG 再解码。
        /// </summary>
        public static string BuildFfmpegToPngArguments(string inputPath, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("输入贴图路径不能为空。", nameof(inputPath));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("输出贴图路径不能为空。", nameof(outputPath));
            return "-hide_banner -loglevel error -nostdin -y -i "
                + Quote(inputPath)
                + " -frames:v 1 -an "
                + Quote(outputPath);
        }

        public static void GetLossyQualityRange(
            TextureLossyQuality quality,
            out int qualityMin,
            out int qualityMax
        )
        {
            qualityMin = 0;
            switch (quality)
            {
                case TextureLossyQuality.High:
                    qualityMax = 95;
                    break;
                case TextureLossyQuality.Small:
                    qualityMax = 70;
                    break;
                default:
                    qualityMax = 85;
                    break;
            }
        }

        public static int GetJpegQuality(TextureLossyQuality quality)
        {
            switch (quality)
            {
                case TextureLossyQuality.High:
                    return 90;
                case TextureLossyQuality.Small:
                    return 70;
                default:
                    return 82;
            }
        }

        public static int GetOxipngLevel(TextureOptimizationLevel level)
        {
            switch (level)
            {
                case TextureOptimizationLevel.Standard:
                    return 4;
                case TextureOptimizationLevel.Extreme:
                    return 6;
                default:
                    return 2;
            }
        }

        private static string BuildPaletteFilter(TextureLossyQuality quality)
        {
            switch (quality)
            {
                case TextureLossyQuality.High:
                    return "split[a][b];[a]palettegen=max_colors=256:reserve_transparent=1[p];[b][p]paletteuse=dither=sierra2_4a";
                case TextureLossyQuality.Small:
                    return "split[a][b];[a]palettegen=max_colors=128:reserve_transparent=1[p];[b][p]paletteuse=dither=none";
                default:
                    return "split[a][b];[a]palettegen=max_colors=256:reserve_transparent=1[p];[b][p]paletteuse=dither=bayer:bayer_scale=3";
            }
        }

        /// <summary>
        /// 校验贴图文件结构是否完整有效（PNG 校验签名/IHDR/IDAT/IEND/CRC；JPG 校验 SOI/SOF；
        /// TGA 完整解码；TIFF/BMP 校验文件头与尺寸）。
        /// </summary>
        public static bool IsValidImageFile(string path, TextureSourceFormat format)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return false;
                var info = new FileInfo(path);
                if (info.Length < 8L)
                    return false;

                if (format == TextureSourceFormat.Tga)
                    return TryDecodeTga(path, out _);
                if (format == TextureSourceFormat.Tiff)
                    return TryReadTiffInfo(path, out _);
                if (format == TextureSourceFormat.Bmp)
                    return TryReadBmpInfo(path, out _);

                using (var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                ))
                {
                    return format == TextureSourceFormat.Png
                        ? IsValidPng(stream, info.Length)
                        : IsValidJpeg(stream, info.Length);
                }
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

        public static bool TryReadRasterInfo(string path, TextureSourceFormat format, out RasterInfo info)
        {
            info = null;
            if (format == TextureSourceFormat.Tga)
            {
                if (!TryDecodeTga(path, out TgaImage image))
                    return false;
                info = new RasterInfo
                {
                    Width = image.Width,
                    Height = image.Height,
                    BitsPerPixel = image.HasTransparency ? 32 : 24,
                    SamplesPerPixel = image.HasTransparency ? 4 : 3,
                    HasAlpha = image.HasTransparency,
                };
                return true;
            }
            if (format == TextureSourceFormat.Tiff)
                return TryReadTiffInfo(path, out info);
            if (format == TextureSourceFormat.Bmp)
                return TryReadBmpInfo(path, out info);
            return false;
        }

        public static bool TryDecodeTga(string path, out TgaImage image)
        {
            image = null;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return false;
                var fileInfo = new FileInfo(path);
                if (fileInfo.Length < 18L || fileInfo.Length > 512L * 1024 * 1024)
                    return false;
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < 18)
                    return false;

                int idLength = data[0];
                int colorMapType = data[1];
                int imageType = data[2];
                int colorMapFirst = data[3] | (data[4] << 8);
                int colorMapLength = data[5] | (data[6] << 8);
                int colorMapDepth = data[7];
                int width = data[12] | (data[13] << 8);
                int height = data[14] | (data[15] << 8);
                int pixelDepth = data[16];
                int descriptor = data[17];

                if (width <= 0 || height <= 0 || width > 32768 || height > 32768)
                    return false;
                if ((long)width * height > 64_000_000L)
                    return false;

                bool rle = imageType == 9 || imageType == 10 || imageType == 11;
                int baseType = rle ? imageType - 8 : imageType;
                if (baseType != 1 && baseType != 2 && baseType != 3)
                    return false;

                if (baseType == 1)
                {
                    if (colorMapType != 1 || colorMapLength <= 0)
                        return false;
                    if (pixelDepth != 8 && pixelDepth != 16)
                        return false;
                    if (colorMapDepth != 15 && colorMapDepth != 16
                        && colorMapDepth != 24 && colorMapDepth != 32)
                    {
                        return false;
                    }
                }
                else if (colorMapType != 0)
                {
                    return false;
                }

                if (baseType == 2 && pixelDepth != 15 && pixelDepth != 16
                    && pixelDepth != 24 && pixelDepth != 32)
                {
                    return false;
                }
                if (baseType == 3 && pixelDepth != 8 && pixelDepth != 16)
                    return false;

                int offset = 18 + idLength;
                if (offset > data.Length)
                    return false;

                byte[] palette = null;
                if (baseType == 1)
                {
                    int entryBytes = (colorMapDepth + 7) / 8;
                    long paletteBytes = (long)colorMapLength * entryBytes;
                    if (offset + paletteBytes > data.Length)
                        return false;
                    palette = new byte[colorMapLength * 4];
                    bool paletteAlphaBits = (descriptor & 0x0F) > 0;
                    for (int i = 0; i < colorMapLength; i++)
                    {
                        int p = offset + i * entryBytes;
                        if (!DecodeTgaColor(data, p, colorMapDepth, paletteAlphaBits,
                            out byte pr, out byte pg, out byte pb, out byte pa))
                        {
                            return false;
                        }
                        palette[i * 4] = pr;
                        palette[i * 4 + 1] = pg;
                        palette[i * 4 + 2] = pb;
                        palette[i * 4 + 3] = pa;
                    }
                    offset += (int)paletteBytes;
                }

                int pixelBytes = (pixelDepth + 7) / 8;
                int total = width * height;
                byte[] rgba = new byte[total * 4];
                bool topOrigin = (descriptor & 0x20) != 0;
                bool rightToLeft = (descriptor & 0x10) != 0;
                bool alphaBits = (descriptor & 0x0F) > 0;
                bool hasTransparency = false;
                int decoded = 0;
                int pos = offset;

                while (decoded < total)
                {
                    int count = 1;
                    bool repeat = false;
                    if (rle)
                    {
                        if (pos >= data.Length)
                            return false;
                        int packet = data[pos++];
                        count = (packet & 0x7F) + 1;
                        repeat = (packet & 0x80) != 0;
                        if (decoded + count > total)
                            return false;
                    }

                    if (repeat)
                    {
                        if (!DecodeTgaPixel(data, pos, baseType, pixelDepth, palette,
                            colorMapFirst, colorMapLength, alphaBits,
                            out byte r, out byte g, out byte b, out byte a))
                        {
                            return false;
                        }
                        pos += pixelBytes;
                        for (int k = 0; k < count; k++)
                        {
                            StoreTgaPixel(rgba, width, height, decoded, topOrigin, rightToLeft, r, g, b, a);
                            if (a != 255) hasTransparency = true;
                            decoded++;
                        }
                    }
                    else
                    {
                        if (decoded + count > total)
                            return false;
                        for (int k = 0; k < count; k++)
                        {
                            if (!DecodeTgaPixel(data, pos, baseType, pixelDepth, palette,
                                colorMapFirst, colorMapLength, alphaBits,
                                out byte r, out byte g, out byte b, out byte a))
                            {
                                return false;
                            }
                            pos += pixelBytes;
                            StoreTgaPixel(rgba, width, height, decoded, topOrigin, rightToLeft, r, g, b, a);
                            if (a != 255) hasTransparency = true;
                            decoded++;
                        }
                    }
                }

                image = new TgaImage
                {
                    Width = width,
                    Height = height,
                    Rgba = rgba,
                    HasTransparency = hasTransparency,
                };
                return true;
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

        private static bool DecodeTgaPixel(
            byte[] data,
            int pos,
            int baseType,
            int pixelDepth,
            byte[] palette,
            int colorMapFirst,
            int colorMapLength,
            bool alphaBits,
            out byte r,
            out byte g,
            out byte b,
            out byte a
        )
        {
            r = g = b = 255;
            a = 255;
            int pixelBytes = (pixelDepth + 7) / 8;
            if (pos < 0 || pos + pixelBytes > data.Length)
                return false;

            if (baseType == 1)
            {
                int index = pixelDepth == 8 ? data[pos] : (data[pos] | (data[pos + 1] << 8));
                int paletteIndex = index - colorMapFirst;
                if (palette == null || paletteIndex < 0 || paletteIndex >= colorMapLength)
                    return false;
                r = palette[paletteIndex * 4];
                g = palette[paletteIndex * 4 + 1];
                b = palette[paletteIndex * 4 + 2];
                a = palette[paletteIndex * 4 + 3];
                return true;
            }

            if (baseType == 2)
            {
                if (pixelDepth == 24)
                {
                    b = data[pos];
                    g = data[pos + 1];
                    r = data[pos + 2];
                    a = 255;
                    return true;
                }
                if (pixelDepth == 32)
                {
                    b = data[pos];
                    g = data[pos + 1];
                    r = data[pos + 2];
                    a = data[pos + 3];
                    return true;
                }
                int value = data[pos] | (data[pos + 1] << 8);
                r = Expand5((value >> 10) & 31);
                g = Expand5((value >> 5) & 31);
                b = Expand5(value & 31);
                a = alphaBits ? ((value & 0x8000) != 0 ? (byte)255 : (byte)0) : (byte)255;
                return true;
            }

            if (pixelDepth == 8)
            {
                r = g = b = data[pos];
                a = 255;
                return true;
            }
            r = g = b = data[pos];
            a = data[pos + 1];
            return true;
        }

        private static bool DecodeTgaColor(
            byte[] data,
            int pos,
            int depth,
            bool alphaBits,
            out byte r,
            out byte g,
            out byte b,
            out byte a
        )
        {
            r = g = b = 255;
            a = 255;
            if (depth == 24)
            {
                if (pos + 3 > data.Length) return false;
                b = data[pos];
                g = data[pos + 1];
                r = data[pos + 2];
                a = 255;
                return true;
            }
            if (depth == 32)
            {
                if (pos + 4 > data.Length) return false;
                b = data[pos];
                g = data[pos + 1];
                r = data[pos + 2];
                a = data[pos + 3];
                return true;
            }
            if (depth == 15 || depth == 16)
            {
                if (pos + 2 > data.Length) return false;
                int value = data[pos] | (data[pos + 1] << 8);
                r = Expand5((value >> 10) & 31);
                g = Expand5((value >> 5) & 31);
                b = Expand5(value & 31);
                a = alphaBits ? ((value & 0x8000) != 0 ? (byte)255 : (byte)0) : (byte)255;
                return true;
            }
            return false;
        }

        private static byte Expand5(int value)
        {
            return (byte)((value << 3) | (value >> 2));
        }

        private static void StoreTgaPixel(
            byte[] rgba,
            int width,
            int height,
            int sequentialIndex,
            bool topOrigin,
            bool rightToLeft,
            byte r,
            byte g,
            byte b,
            byte a
        )
        {
            int row = sequentialIndex / width;
            int col = sequentialIndex % width;
            int y = topOrigin ? row : height - 1 - row;
            int x = rightToLeft ? width - 1 - col : col;
            int dest = (y * width + x) * 4;
            rgba[dest] = r;
            rgba[dest + 1] = g;
            rgba[dest + 2] = b;
            rgba[dest + 3] = a;
        }

        private static bool TryReadBmpInfo(string path, out RasterInfo info)
        {
            info = null;
            try
            {
                using (var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                ))
                {
                    if (stream.Length < 26L || stream.Length > 512L * 1024 * 1024)
                        return false;
                    byte[] header = new byte[54];
                    if (!ReadExactly(stream, header, 26))
                        return false;
                    if (header[0] != 'B' || header[1] != 'M')
                        return false;
                    int dibSize = BitConverter.ToInt32(header, 14);
                    if (dibSize < 12)
                        return false;

                    int width;
                    int height;
                    int bpp;
                    if (dibSize == 12)
                    {
                        width = header[18] | (header[19] << 8);
                        height = header[20] | (header[21] << 8);
                        bpp = header[24] | (header[25] << 8);
                    }
                    else
                    {
                        if (stream.Length < 54L || !ReadExactly(stream, header, 26, 28))
                            return false;
                        width = BitConverter.ToInt32(header, 18);
                        height = BitConverter.ToInt32(header, 22);
                        bpp = header[28] | (header[29] << 8);
                    }

                    if (width <= 0 || height == 0)
                        return false;
                    if (height < 0)
                        height = -height;
                    if (width > 32768 || height > 32768 || (long)width * height > 64_000_000L)
                        return false;
                    if (bpp != 1 && bpp != 4 && bpp != 8 && bpp != 16 && bpp != 24 && bpp != 32)
                        return false;

                    info = new RasterInfo
                    {
                        Width = width,
                        Height = height,
                        BitsPerPixel = bpp,
                        SamplesPerPixel = bpp == 32 ? 4 : 3,
                        HasAlpha = bpp == 32,
                    };
                    return true;
                }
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

        private static bool TryReadTiffInfo(string path, out RasterInfo info)
        {
            info = null;
            try
            {
                using (var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                ))
                {
                    if (stream.Length < 8L || stream.Length > 512L * 1024 * 1024)
                        return false;

                    int b0 = stream.ReadByte();
                    int b1 = stream.ReadByte();
                    bool littleEndian;
                    if (b0 == 'I' && b1 == 'I')
                        littleEndian = true;
                    else if (b0 == 'M' && b1 == 'M')
                        littleEndian = false;
                    else
                        return false;

                    byte[] buffer = new byte[12];
                    if (!ReadExactly(stream, buffer, 2))
                        return false;
                    int magic = ReadUInt16(buffer, 0, littleEndian);
                    if (magic != 42)
                        return false;
                    if (!ReadExactly(stream, buffer, 4))
                        return false;
                    long ifdOffset = ReadUInt32(buffer, 0, littleEndian);
                    if (ifdOffset < 8L || ifdOffset > stream.Length - 2L)
                        return false;

                    stream.Position = ifdOffset;
                    if (!ReadExactly(stream, buffer, 2))
                        return false;
                    int entryCount = ReadUInt16(buffer, 0, littleEndian);
                    if (entryCount <= 0 || entryCount > 1024)
                        return false;

                    int width = 0;
                    int height = 0;
                    int bits = 0;
                    int samples = 0;
                    bool hasExtraSamples = false;
                    for (int i = 0; i < entryCount; i++)
                    {
                        if (!ReadExactly(stream, buffer, 12))
                            return false;
                        int tag = ReadUInt16(buffer, 0, littleEndian);
                        int type = ReadUInt16(buffer, 2, littleEndian);
                        uint count = ReadUInt32(buffer, 4, littleEndian);

                        if (tag == 338)
                        {
                            hasExtraSamples = true;
                            continue;
                        }
                        if (tag != 256 && tag != 257 && tag != 258 && tag != 259 && tag != 277)
                            continue;

                        int typeSize = TiffTypeSize(type);
                        if (typeSize <= 0 || count == 0u)
                            continue;
                        long totalSize = (long)typeSize * count;
                        byte[] scalar;
                        if (totalSize <= 4L)
                        {
                            scalar = buffer;
                            ApplyTiffTag(tag, ReadTiffScalar(buffer, 8, type, littleEndian),
                                ref width, ref height, ref bits, ref samples);
                        }
                        else
                        {
                            long valueOffset = ReadUInt32(buffer, 8, littleEndian);
                            if (valueOffset < 0L || valueOffset + totalSize > stream.Length)
                                return false;
                            long restore = stream.Position;
                            stream.Position = valueOffset;
                            scalar = new byte[(int)Math.Min(8L, totalSize)];
                            if (!ReadExactly(stream, scalar, scalar.Length))
                                return false;
                            ApplyTiffTag(tag, ReadTiffScalar(scalar, 0, type, littleEndian),
                                ref width, ref height, ref bits, ref samples);
                            stream.Position = restore;
                        }
                    }

                    if (width <= 0 || height <= 0 || width > 32768 || height > 32768)
                        return false;
                    if ((long)width * height > 64_000_000L)
                        return false;
                    if (samples <= 0)
                        samples = 3;
                    bool isGray = samples <= 2;
                    bool hasAlpha = hasExtraSamples || (isGray ? samples >= 2 : samples >= 4);
                    info = new RasterInfo
                    {
                        Width = width,
                        Height = height,
                        BitsPerPixel = bits,
                        SamplesPerPixel = samples,
                        HasAlpha = hasAlpha,
                    };
                    return true;
                }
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

        private static int TiffTypeSize(int type)
        {
            switch (type)
            {
                case 1:
                case 2:
                case 6:
                case 7:
                    return 1;
                case 3:
                case 8:
                    return 2;
                case 4:
                case 9:
                case 11:
                    return 4;
                case 5:
                case 10:
                case 12:
                case 16:
                case 17:
                case 18:
                    return 8;
                default:
                    return 0;
            }
        }

        private static int ReadTiffScalar(byte[] data, int offset, int type, bool littleEndian)
        {
            if (type == 1 || type == 2 || type == 6 || type == 7)
                return data[offset];
            if (type == 3 || type == 8)
                return ReadUInt16(data, offset, littleEndian);
            if (type == 4 || type == 9 || type == 11)
                return (int)ReadUInt32(data, offset, littleEndian);
            if (type == 16)
                return (int)ReadUInt64(data, offset, littleEndian);
            return 0;
        }

        private static void ApplyTiffTag(
            int tag,
            int value,
            ref int width,
            ref int height,
            ref int bits,
            ref int samples
        )
        {
            switch (tag)
            {
                case 256:
                    width = value;
                    break;
                case 257:
                    height = value;
                    break;
                case 258:
                    bits = value;
                    break;
                case 277:
                    samples = value;
                    break;
            }
        }

        private static int ReadUInt16(byte[] data, int offset, bool littleEndian)
        {
            return littleEndian
                ? data[offset] | (data[offset + 1] << 8)
                : (data[offset] << 8) | data[offset + 1];
        }

        private static uint ReadUInt32(byte[] data, int offset, bool littleEndian)
        {
            if (littleEndian)
            {
                return (uint)(data[offset]
                    | (data[offset + 1] << 8)
                    | (data[offset + 2] << 16)
                    | (data[offset + 3] << 24));
            }
            return ((uint)data[offset] << 24)
                | ((uint)data[offset + 1] << 16)
                | ((uint)data[offset + 2] << 8)
                | data[offset + 3];
        }

        private static ulong ReadUInt64(byte[] data, int offset, bool littleEndian)
        {
            if (littleEndian)
            {
                ulong low = ReadUInt32(data, offset, true);
                ulong high = ReadUInt32(data, offset + 4, true);
                return (high << 32) | low;
            }
            ulong highBig = ReadUInt32(data, offset, false);
            ulong lowBig = ReadUInt32(data, offset + 4, false);
            return (highBig << 32) | lowBig;
        }

        private static bool IsValidPng(Stream stream, long length)
        {
            byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < signature.Length; i++)
            {
                if (stream.ReadByte() != signature[i])
                    return false;
            }

            bool hasIhdr = false;
            bool hasIdat = false;
            long remaining = length - 8L;
            byte[] header = new byte[8];
            byte[] buffer = new byte[4096];
            byte[] ihdrData = new byte[13];
            byte[] crcBytes = new byte[4];
            while (remaining >= 12L)
            {
                if (!ReadExactly(stream, header, 8))
                    return false;
                remaining -= 8L;
                uint chunkLength = ReadUInt32BigEndian(header, 0);
                if (chunkLength > int.MaxValue || chunkLength > remaining - 4L)
                    return false;

                string type = Encoding.ASCII.GetString(header, 4, 4);
                if (!hasIhdr && (type != "IHDR" || chunkLength != 13u))
                    return false;

                uint crc = Crc32Update(0xFFFFFFFFu, header, 4, 4);
                uint left = chunkLength;
                bool firstBlock = true;
                while (left > 0u)
                {
                    int toRead = (int)Math.Min((uint)buffer.Length, left);
                    if (!ReadExactly(stream, buffer, toRead))
                        return false;
                    crc = Crc32Update(crc, buffer, 0, toRead);
                    if (type == "IHDR" && firstBlock)
                    {
                        if (toRead < 13)
                            return false;
                        Array.Copy(buffer, ihdrData, 13);
                    }
                    firstBlock = false;
                    left -= (uint)toRead;
                }

                remaining -= chunkLength;
                if (!ReadExactly(stream, crcBytes, 4))
                    return false;
                remaining -= 4L;
                if ((crc ^ 0xFFFFFFFFu) != ReadUInt32BigEndian(crcBytes, 0))
                    return false;

                if (type == "IHDR")
                {
                    uint width = ReadUInt32BigEndian(ihdrData, 0);
                    uint height = ReadUInt32BigEndian(ihdrData, 4);
                    if (width == 0u || height == 0u || width > 65535u || height > 65535u)
                        return false;
                    hasIhdr = true;
                }
                else if (type == "IDAT")
                {
                    hasIdat = true;
                }
                else if (type == "IEND")
                {
                    return hasIhdr && hasIdat && chunkLength == 0u && remaining == 0L;
                }
            }
            return false;
        }

        private static bool IsValidJpeg(Stream stream, long length)
        {
            if (length < 4L)
                return false;
            if (stream.ReadByte() != 0xFF || stream.ReadByte() != 0xD8)
                return false;

            long position = 2L;
            while (position < length)
            {
                int marker = stream.ReadByte();
                position++;
                if (marker != 0xFF)
                    return false;

                int code;
                do
                {
                    code = stream.ReadByte();
                    position++;
                    if (code < 0)
                        return false;
                } while (code == 0xFF);

                if (code == 0xD9 || code == 0xDA)
                    return false;
                if (code == 0x01 || (code >= 0xD0 && code <= 0xD7))
                    continue;
                if (position + 2L > length)
                    return false;

                int hi = stream.ReadByte();
                int lo = stream.ReadByte();
                position += 2L;
                if (hi < 0 || lo < 0)
                    return false;
                int segmentLength = (hi << 8) | lo;
                if (segmentLength < 2 || position + segmentLength - 2L > length)
                    return false;

                bool isSof = code >= 0xC0 && code <= 0xCF
                    && code != 0xC4 && code != 0xC8 && code != 0xCC;
                if (isSof)
                {
                    if (segmentLength < 8)
                        return false;
                    int precision = stream.ReadByte();
                    int h1 = stream.ReadByte();
                    int h2 = stream.ReadByte();
                    int w1 = stream.ReadByte();
                    int w2 = stream.ReadByte();
                    if (precision < 0 || h1 < 0 || h2 < 0 || w1 < 0 || w2 < 0)
                        return false;
                    int height = (h1 << 8) | h2;
                    int width = (w1 << 8) | w2;
                    return width > 0 && height > 0;
                }

                stream.Seek(segmentLength - 2, SeekOrigin.Current);
                position += segmentLength - 2L;
            }
            return false;
        }

        private static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            return ReadExactly(stream, buffer, 0, count);
        }

        private static bool ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int read = stream.Read(buffer, offset + readTotal, count - readTotal);
                if (read <= 0)
                    return false;
                readTotal += read;
            }
            return true;
        }

        private static uint ReadUInt32BigEndian(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24)
                | ((uint)bytes[offset + 1] << 16)
                | ((uint)bytes[offset + 2] << 8)
                | bytes[offset + 3];
        }

        private static readonly uint[] CrcTable = CreateCrcTable();

        private static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1u) != 0u ? (c >> 1) ^ 0xEDB88320u : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static uint Crc32Update(uint crc, byte[] data, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                crc = CrcTable[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        private static string Quote(string argument)
        {
            if (argument.IndexOf('"') >= 0)
                throw new ArgumentException("路径或参数不能包含双引号。", nameof(argument));
            return "\"" + argument + "\"";
        }
    }
}
