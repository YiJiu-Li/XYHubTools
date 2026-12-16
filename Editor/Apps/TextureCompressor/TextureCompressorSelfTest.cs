using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Framework.XYEditor.TextureCompressor
{
    public static class TextureCompressorSelfTest
    {
        public static void Run()
        {
            int passed = 0;
            RunCase("输出路径与防覆盖", TestOutputPaths, ref passed);
            RunCase("命令行参数", TestArguments, ref passed);
            RunCase("内置工具", TestBundledTools, ref passed);
            RunCase("无损压缩服务", TestLosslessService, ref passed);
            RunCase("有损压缩服务", TestLossyService, ref passed);
            RunCase("有损回退无损", TestLossyFallback, ref passed);
            RunCase("覆盖输出与覆盖源文件", TestOverwrite, ref passed);
            RunCase("JPG 压缩服务", TestJpegService, ref passed);
            RunCase("未减小保留原件", TestNotSmallerKeepsOriginal, ref passed);
            RunCase("覆盖边界", TestOverwriteBoundaries, ref passed);
            RunCase("损坏输入判失败", TestCorruptInput, ref passed);
            RunCase("目标占用与回滚", TestLockedTarget, ref passed);
            RunCase("透明像素无损", TestTransparentPixelsLossless, ref passed);
            RunCase("备份选项与目录", TestBackupOption, ref passed);
            RunCase("TGA 压缩服务", TestTgaService, ref passed);
            RunCase("TIFF 压缩服务", TestTiffService, ref passed);
            RunCase("BMP 压缩服务", TestBmpService, ref passed);
            RunCase("批量压缩", TestBatchRunner, ref passed);
            RunCase("取消与清理", TestCancellation, ref passed);
            UnityEngine.Debug.Log("[XY TextureCompressor] SelfTest passed: " + passed + "/19");
        }

        private static void TestOutputPaths()
        {
            string root = CreateTestRoot();
            try
            {
                string input = Path.Combine(root, "source texture.png");
                File.WriteAllBytes(input, new byte[] { 1, 2, 3 });
                string first = TextureCompressionCore.CreateOutputPath(input);
                Assert(first != input, "输出路径不能等于源路径");
                Assert(first.EndsWith("source texture.compressed.png", StringComparison.Ordinal), "默认输出名错误");
                Assert(first.Contains("Compressed"), "输出应位于 Compressed 子目录");

                File.WriteAllBytes(first, new byte[] { 1 });
                string overwrite = TextureCompressionCore.CreateOutputPath(input, true);
                Assert(overwrite == first, "覆盖模式应返回固定目标");
                string second = TextureCompressionCore.CreateOutputPath(input);
                Assert(second.EndsWith("source texture.compressed-2.png", StringComparison.Ordinal), "重名输出未递增");
                Assert(File.ReadAllBytes(input).Length == 3, "源文件被修改");

                string sourceOverwrite = TextureCompressionCore.CreateOutputPath(input, false, true);
                Assert(sourceOverwrite == input, "覆盖源文件应返回源路径");

                bool bothRejected = false;
                try
                {
                    TextureCompressionCore.CreateOutputPath(input, true, true);
                }
                catch (ArgumentException)
                {
                    bothRejected = true;
                }
                Assert(bothRejected, "同时覆盖源文件和输出文件应被拒绝");

                string nonImage = Path.Combine(root, "source.psd");
                File.WriteAllBytes(nonImage, new byte[] { 1 });
                bool nonImageRejected = false;
                try
                {
                    TextureCompressionCore.CreateOutputPath(nonImage);
                }
                catch (IOException)
                {
                    nonImageRejected = true;
                }
                Assert(nonImageRejected, "不支持的格式（PSD）应被拒绝");

                string tgaInput = Path.Combine(root, "tex.TGA");
                File.WriteAllBytes(tgaInput, new byte[] { 1, 2, 3 });
                string tgaOutput = TextureCompressionCore.CreateOutputPath(tgaInput);
                Assert(
                    tgaOutput.EndsWith("tex.compressed.tga", StringComparison.Ordinal),
                    "TGA 默认输出名或扩展名错误：" + tgaOutput
                );

                string jpegInput = Path.Combine(root, "photo.JPG");
                File.WriteAllBytes(jpegInput, new byte[] { 1, 2, 3 });
                string jpegOutput = TextureCompressionCore.CreateOutputPath(jpegInput);
                Assert(
                    jpegOutput.EndsWith("photo.compressed.jpg", StringComparison.Ordinal),
                    "JPG 默认输出名或扩展名错误：" + jpegOutput
                );
                string jpegOverwriteSource = TextureCompressionCore.CreateOutputPath(jpegInput, false, true);
                Assert(jpegOverwriteSource == jpegInput, "JPG 覆盖源文件应返回源路径");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestArguments()
        {
            string oxi = TextureCompressionCore.BuildOxipngArguments(
                "C:\\tex source\\a.png",
                "C:\\tex source\\Compressed\\a.compressed.png",
                TextureOptimizationLevel.Fast
            );
            Contains(oxi, "-o 2");
            Contains(oxi, "--strip safe");
            Contains(oxi, "--out \"C:\\tex source\\Compressed\\a.compressed.png\"");
            Contains(oxi, "-- \"C:\\tex source\\a.png\"");
            Assert(oxi.StartsWith("-o 2", StringComparison.Ordinal), "oxipng 参数顺序错误");

            string extreme = TextureCompressionCore.BuildOxipngArguments("in.png", "out.png", TextureOptimizationLevel.Extreme);
            Contains(extreme, "-o 6");
            string standard = TextureCompressionCore.BuildOxipngArguments("in.png", "out.png", TextureOptimizationLevel.Standard);
            Contains(standard, "-o 4");

            string quant = TextureCompressionCore.BuildPngquantArguments(
                "C:\\tex source\\a.png",
                "C:\\temp\\lossy.png",
                0,
                85,
                3
            );
            Contains(quant, "--force");
            Contains(quant, "--strip");
            Contains(quant, "--skip-if-larger");
            Contains(quant, "--quality 0-85");
            Contains(quant, "--speed 3");
            Contains(quant, "--output \"C:\\temp\\lossy.png\"");
            Contains(quant, "-- \"C:\\tex source\\a.png\"");

            TextureCompressionCore.GetLossyQualityRange(TextureLossyQuality.High, out int min, out int max);
            Assert(min == 0 && max == 95, "高质量预设错误");
            TextureCompressionCore.GetLossyQualityRange(TextureLossyQuality.Balanced, out min, out max);
            Assert(min == 0 && max == 85, "平衡预设错误");
            TextureCompressionCore.GetLossyQualityRange(TextureLossyQuality.Small, out min, out max);
            Assert(min == 0 && max == 70, "小体积预设错误");

            bool invalidQualityRejected = false;
            try
            {
                TextureCompressionCore.BuildPngquantArguments("in.png", "out.png", 90, 80, 3);
            }
            catch (ArgumentException)
            {
                invalidQualityRejected = true;
            }
            Assert(invalidQualityRejected, "质量下限大于上限应被拒绝");

            Assert(TextureCompressionCore.GetJpegQuality(TextureLossyQuality.High) == 90, "JPG 高质量预设错误");
            Assert(TextureCompressionCore.GetJpegQuality(TextureLossyQuality.Balanced) == 82, "JPG 平衡预设错误");
            Assert(TextureCompressionCore.GetJpegQuality(TextureLossyQuality.Small) == 70, "JPG 小体积预设错误");

            string jpegLossless = TextureCompressionCore.BuildJpegoptimArguments(
                "C:\\tex source\\a.jpg",
                false,
                82
            );
            Contains(jpegLossless, "--quiet");
            Contains(jpegLossless, "--strip-all");
            Contains(jpegLossless, "--auto-mode");
            Contains(jpegLossless, "\"C:\\tex source\\a.jpg\"");
            Assert(!jpegLossless.Contains(" --max="), "JPG 无损模式不应写入 --max");

            string jpegLossy = TextureCompressionCore.BuildJpegoptimArguments(
                "C:\\tex source\\a.jpg",
                true,
                82
            );
            Contains(jpegLossy, "--max=82");

            string tgaLossless = TextureCompressionCore.BuildFfmpegArguments(
                TextureSourceFormat.Tga, "C:\\tex source\\a.tga", "C:\\temp\\a.tga", false, TextureLossyQuality.Balanced
            );
            Contains(tgaLossless, "-c:v targa -rle 1");
            Contains(tgaLossless, "-frames:v 1");
            Contains(tgaLossless, "\"C:\\tex source\\a.tga\"");
            Assert(!tgaLossless.Contains("palettegen"), "TGA 无损不应使用调色板滤镜");

            string tgaLossy = TextureCompressionCore.BuildFfmpegArguments(
                TextureSourceFormat.Tga, "in.tga", "out.tga", true, TextureLossyQuality.Small
            );
            Contains(tgaLossy, "palettegen=max_colors=128");
            Contains(tgaLossy, "-c:v targa -pix_fmt pal8");

            string tiffLossless = TextureCompressionCore.BuildFfmpegArguments(
                TextureSourceFormat.Tiff, "in.tif", "out.tif", false, TextureLossyQuality.Balanced
            );
            Contains(tiffLossless, "-c:v tiff -compression_algo deflate");

            string bmpLossy = TextureCompressionCore.BuildFfmpegArguments(
                TextureSourceFormat.Bmp, "in.bmp", "out.bmp", true, TextureLossyQuality.Balanced
            );
            Contains(bmpLossy, "palettegen=max_colors=256");
            Contains(bmpLossy, "-c:v bmp -pix_fmt pal8");

            bool bmpLosslessRejected = false;
            try
            {
                TextureCompressionCore.BuildFfmpegArguments(
                    TextureSourceFormat.Bmp, "in.bmp", "out.bmp", false, TextureLossyQuality.Balanced
                );
            }
            catch (ArgumentException)
            {
                bmpLosslessRejected = true;
            }
            Assert(bmpLosslessRejected, "BMP 无损参数应被拒绝");

            string frameHash = TextureCompressionCore.BuildFfmpegFrameHashArguments("C:\\tex source\\a.tif");
            Contains(frameHash, "-pix_fmt rgba64le -f framemd5 -");
        }

        private static void TestBundledTools()
        {
            string oxipng = TextureCompressionService.ResolveOxipngPath();
            string pngquant = TextureCompressionService.ResolvePngquantPath();
            string jpegoptim = TextureCompressionService.ResolveJpegoptimPath();
            string ffmpeg = TextureCompressionService.ResolveFfmpegPath();
            Assert(File.Exists(oxipng), "内置 oxipng 不存在：" + oxipng);
            Assert(File.Exists(pngquant), "内置 pngquant 不存在：" + pngquant);
            Assert(File.Exists(jpegoptim), "内置 jpegoptim 不存在：" + jpegoptim);
            Assert(File.Exists(ffmpeg), "内置 ffmpeg 不存在：" + ffmpeg);
            Assert(
                string.Equals(Path.GetFileName(oxipng), "oxipng.exe", StringComparison.OrdinalIgnoreCase),
                "内置 oxipng 文件名错误"
            );
            Assert(
                string.Equals(Path.GetFileName(pngquant), "pngquant.exe", StringComparison.OrdinalIgnoreCase),
                "内置 pngquant 文件名错误"
            );
            Assert(
                string.Equals(Path.GetFileName(jpegoptim), "jpegoptim.exe", StringComparison.OrdinalIgnoreCase),
                "内置 jpegoptim 文件名错误"
            );
        }

        private static void TestLosslessService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "noise texture.png");
                CreateNoisePng(input, 192, 192);
                long inputBytes = new FileInfo(input).Length;
                string output = TextureCompressionCore.CreateOutputPath(input);

                var result = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Mode = TextureCompressionMode.Lossless,
                        Level = TextureOptimizationLevel.Fast,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(output), "无损压缩未生成输出文件");
                Assert(result.OutputBytes == new FileInfo(output).Length, "结果大小与实际文件不符");
                Assert(result.OutputBytes <= inputBytes, "无损压缩后文件不应变大");
                Assert(result.OutputBytes < inputBytes, "无损压缩未减小文件");
                Assert(!result.UsedLossy && !result.FellBackToLossless, "无损模式不应使用有损");
                AssertSamePixels(input, output, "无损压缩改变了像素");
                AssertNoStagingFiles(root, "无损压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestLossyService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "photo.png");
                CreatePhotoPng(input, 256, 256);
                long inputBytes = new FileInfo(input).Length;
                string output = TextureCompressionCore.CreateOutputPath(input);

                var result = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Mode = TextureCompressionMode.Lossy,
                        Level = TextureOptimizationLevel.Fast,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(output), "有损压缩未生成输出文件");
                Assert(result.OutputBytes == new FileInfo(output).Length, "结果大小与实际文件不符");
                Assert(result.OutputBytes < inputBytes, "有损压缩未减小文件");
                Assert(
                    result.UsedLossy,
                    "有损模式应使用 pngquant（" + result.InputBytes + " → " + result.OutputBytes
                        + "；" + (result.Note ?? "无说明") + "）"
                );
                Assert(!result.FellBackToLossless, "有损模式不应回退无损");
                Assert(CountDistinctColors(output) <= 256, "有损输出应不超过 256 色");
                AssertNoStagingFiles(root, "有损压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestLossyFallback()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "fallback.png");
                CreateNoisePng(input, 192, 192);
                string output = TextureCompressionCore.CreateOutputPath(input);

                var result = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Mode = TextureCompressionMode.Lossy,
                        Level = TextureOptimizationLevel.Fast,
                        LossyQualityMin = 100,
                        LossyQualityMax = 100,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(output), "回退无损未生成输出文件");
                Assert(result.FellBackToLossless, "质量不达标时应回退无损");
                Assert(!result.UsedLossy, "回退后不应标记为有损");
                Assert(!string.IsNullOrEmpty(result.Note), "回退应给出说明");
                AssertSamePixels(input, output, "回退无损改变了像素");
                AssertNoStagingFiles(root, "回退压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestOverwrite()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "overwrite.png");
                CreateNoisePng(input, 128, 128);
                string output = TextureCompressionCore.CreateOutputPath(input);

                var first = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(output), "首次压缩未生成输出文件");

                var overwrite = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Overwrite = true,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(overwrite.OutputBytes == new FileInfo(output).Length, "覆盖输出后大小不符");

                bool existingRejected = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest
                        {
                            InputPath = input,
                            OutputPath = output,
                        },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (IOException)
                {
                    existingRejected = true;
                }
                Assert(existingRejected, "未勾选覆盖时不应覆盖已有输出");

                string sourceInput = Path.Combine(root, "source overwrite.png");
                CreateNoisePng(sourceInput, 128, 128);
                long sourceBytes = new FileInfo(sourceInput).Length;
                var sourceResult = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = sourceInput,
                        OutputPath = sourceInput,
                        OverwriteSource = true,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(sourceInput), "覆盖源文件后源文件不存在");
                Assert(sourceResult.OutputPath == Path.GetFullPath(sourceInput), "覆盖源文件输出路径错误");
                Assert(sourceResult.InputBytes == sourceBytes, "覆盖源文件前大小未记录");
                Assert(sourceResult.OutputBytes == new FileInfo(sourceInput).Length, "覆盖源文件后大小不符");
                Assert(sourceResult.OutputBytes < sourceBytes, "覆盖源文件后未变小");
                AssertSamePixels(first.OutputPath, sourceInput, "覆盖源文件改变了像素");
                AssertNoStagingFiles(root, "覆盖源文件后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestJpegService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "photo.jpg");
                CreatePhotoJpeg(input, 256, 256, 95);
                long inputBytes = new FileInfo(input).Length;

                string losslessOutput = TextureCompressionCore.CreateOutputPath(input);
                var losslessResult = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = losslessOutput,
                        Mode = TextureCompressionMode.Lossless,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(losslessOutput), "JPG 无损压缩未生成输出文件");
                Assert(losslessResult.OutputBytes == new FileInfo(losslessOutput).Length, "JPG 无损结果大小不符");
                Assert(losslessResult.OutputBytes <= inputBytes, "JPG 无损压缩后文件不应变大");
                Assert(!losslessResult.UsedLossy, "JPG 无损模式不应标记为有损");
                AssertSamePixels(input, losslessOutput, "JPG 无损压缩改变了像素");

                string lossyOutput = Path.Combine(root, "photo.lossy.jpg");
                var lossyResult = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = lossyOutput,
                        Mode = TextureCompressionMode.Lossy,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(lossyOutput), "JPG 有损压缩未生成输出文件");
                Assert(lossyResult.OutputBytes == new FileInfo(lossyOutput).Length, "JPG 有损结果大小不符");
                Assert(lossyResult.OutputBytes < inputBytes, "JPG 有损压缩未减小文件");
                Assert(lossyResult.UsedLossy, "JPG 有损模式应标记为有损");
                AssertSameDimensions(input, lossyOutput, "JPG 有损压缩改变了尺寸");
                AssertNoStagingFiles(root, "JPG 压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestNotSmallerKeepsOriginal()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "optimized.png");
                CreateNoisePng(input, 128, 128);
                string firstOutput = TextureCompressionCore.CreateOutputPath(input);
                service.CompressAsync(
                    new TextureCompressionRequest { InputPath = input, OutputPath = firstOutput },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(firstOutput), "首次压缩未生成输出文件");
                long firstBytes = new FileInfo(firstOutput).Length;

                string secondOutput = TextureCompressionCore.CreateOutputPath(firstOutput);
                var second = service.CompressAsync(
                    new TextureCompressionRequest { InputPath = firstOutput, OutputPath = secondOutput },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(second.PreservedOriginal, "已优化文件再次压缩应保留原件");
                Assert(!File.Exists(secondOutput), "未减小时不应写出新文件");
                Assert(second.OutputBytes == firstBytes, "保留原件时输出大小应等于输入");
                Assert(!string.IsNullOrEmpty(second.Note) && second.Note.Contains("未变小"), "应说明未变小");
                Assert(second.OutputBytes <= second.InputBytes, "结果不应出现负节省");

                long beforeBytes = new FileInfo(firstOutput).Length;
                var sourceKeep = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = firstOutput,
                        OutputPath = firstOutput,
                        OverwriteSource = true,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(sourceKeep.PreservedOriginal, "覆盖源文件未减小时应保留原文件");
                Assert(new FileInfo(firstOutput).Length == beforeBytes, "未减小时源文件不应被改写");
                Assert(string.IsNullOrEmpty(sourceKeep.BackupPath), "未写入时不应创建备份");

                string jpegInput = Path.Combine(root, "optimized.jpg");
                CreatePhotoJpeg(jpegInput, 192, 192, 95);
                string jpegOutput = TextureCompressionCore.CreateOutputPath(jpegInput);
                service.CompressAsync(
                    new TextureCompressionRequest { InputPath = jpegInput, OutputPath = jpegOutput },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(jpegOutput), "JPG 首次压缩未生成输出文件");
                string jpegSecondOutput = TextureCompressionCore.CreateOutputPath(jpegOutput);
                var jpegSecond = service.CompressAsync(
                    new TextureCompressionRequest { InputPath = jpegOutput, OutputPath = jpegSecondOutput },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(jpegSecond.PreservedOriginal, "已优化 JPG 再次压缩应保留原件");
                Assert(!File.Exists(jpegSecondOutput), "JPG 未减小时不应写出新文件");
                AssertNoStagingFiles(root, "未减小场景后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestOverwriteBoundaries()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "boundary.png");
                CreateNoisePng(input, 128, 128);
                string arbitraryOutput = Path.Combine(root, "arbitrary.png");
                File.Copy(input, arbitraryOutput, true);
                byte[] arbitraryBytes = File.ReadAllBytes(arbitraryOutput);

                bool arbitraryRejected = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest
                        {
                            InputPath = input,
                            OutputPath = arbitraryOutput,
                            Overwrite = true,
                        },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (ArgumentException)
                {
                    arbitraryRejected = true;
                }
                Assert(arbitraryRejected, "覆盖模式不应允许替换任意已有文件");
                Assert(BytesEqual(arbitraryBytes, File.ReadAllBytes(arbitraryOutput)), "任意已有文件被修改");

                bool sourceMismatchRejected = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest
                        {
                            InputPath = input,
                            OutputPath = arbitraryOutput,
                            OverwriteSource = true,
                        },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (ArgumentException)
                {
                    sourceMismatchRejected = true;
                }
                Assert(sourceMismatchRejected, "覆盖源文件时输出路径不等于输入应被拒绝");

                string canonicalOutput = TextureCompressionCore.CreateOutputPath(input);
                service.CompressAsync(
                    new TextureCompressionRequest { InputPath = input, OutputPath = canonicalOutput },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(canonicalOutput), "固定输出未生成");

                var overwriteCanonical = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = canonicalOutput,
                        Overwrite = true,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(
                    overwriteCanonical.OutputBytes == new FileInfo(canonicalOutput).Length,
                    "固定输出覆盖后大小不符"
                );
                Assert(File.Exists(canonicalOutput), "固定输出覆盖后不存在");
                AssertNoStagingFiles(root, "覆盖边界测试后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestCorruptInput()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string badPng = Path.Combine(root, "broken.png");
                File.WriteAllText(badPng, "not a png file");
                string pngOutput = Path.Combine(root, "broken.out.png");
                bool pngFailed = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest { InputPath = badPng, OutputPath = pngOutput },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (IOException)
                {
                    pngFailed = true;
                }
                Assert(pngFailed, "损坏的 PNG 输入应判失败");
                Assert(!File.Exists(pngOutput), "损坏 PNG 不应生成输出文件");

                string badJpeg = Path.Combine(root, "broken.jpg");
                File.WriteAllText(badJpeg, "not a jpeg file");
                string jpegOutput = Path.Combine(root, "broken.out.jpg");
                bool jpegFailed = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest { InputPath = badJpeg, OutputPath = jpegOutput },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (IOException)
                {
                    jpegFailed = true;
                }
                Assert(jpegFailed, "损坏的 JPG 输入应判失败");
                Assert(!File.Exists(jpegOutput), "损坏 JPG 不应生成输出文件");
                AssertNoStagingFiles(root, "损坏输入测试后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestLockedTarget()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "locked.png");
                CreateNoisePng(input, 128, 128);
                string output = TextureCompressionCore.CreateOutputPath(input);
                service.CompressAsync(
                    new TextureCompressionRequest { InputPath = input, OutputPath = output },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                byte[] originalOutput = File.ReadAllBytes(output);

                bool failed = false;
                string message = null;
                using (new FileStream(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    try
                    {
                        service.CompressAsync(
                            new TextureCompressionRequest
                            {
                                InputPath = input,
                                OutputPath = output,
                                Overwrite = true,
                            },
                            null,
                            CancellationToken.None
                        ).GetAwaiter().GetResult();
                    }
                    catch (IOException exception)
                    {
                        failed = true;
                        message = exception.Message;
                    }
                }
                Assert(failed, "目标被占用时覆盖应失败");
                Assert(
                    !string.IsNullOrEmpty(message) && message.Contains("原文件未被修改"),
                    "占用失败提示应说明原文件未被修改：" + message
                );
                Assert(BytesEqual(originalOutput, File.ReadAllBytes(output)), "替换失败后原输出被破坏");

                string sourceInput = Path.Combine(root, "locked-source.png");
                CreateNoisePng(sourceInput, 128, 128);
                byte[] originalSource = File.ReadAllBytes(sourceInput);
                bool sourceFailed = false;
                using (new FileStream(sourceInput, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    try
                    {
                        service.CompressAsync(
                            new TextureCompressionRequest
                            {
                                InputPath = sourceInput,
                                OutputPath = sourceInput,
                                OverwriteSource = true,
                            },
                            null,
                            CancellationToken.None
                        ).GetAwaiter().GetResult();
                    }
                    catch (IOException)
                    {
                        sourceFailed = true;
                    }
                }
                Assert(sourceFailed, "源文件被占用时覆盖应失败");
                Assert(BytesEqual(originalSource, File.ReadAllBytes(sourceInput)), "覆盖失败后源文件被破坏");
                AssertNoStagingFiles(root, "目标占用测试后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestTransparentPixelsLossless()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "alpha.png");
                CreateAlphaPng(input, 128, 128);
                string output = TextureCompressionCore.CreateOutputPath(input);
                var result = service.CompressAsync(
                    new TextureCompressionRequest { InputPath = input, OutputPath = output },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(output), "透明贴图无损压缩未生成输出文件");
                Assert(!result.PreservedOriginal, "透明噪声贴图应能被无损优化");
                AssertSamePixels(input, output, "无损压缩改变了透明像素的隐藏 RGB 或 Alpha");
                AssertNoStagingFiles(root, "透明贴图测试后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestBackupOption()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();

                string input = Path.Combine(root, "backup-source.png");
                CreateNoisePng(input, 128, 128);
                byte[] original = File.ReadAllBytes(input);
                string customDir = Path.Combine(root, "my backups");
                var withBackup = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = input,
                        OverwriteSource = true,
                        BackupSource = true,
                        BackupDirectory = customDir,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(!withBackup.PreservedOriginal, "备份测试应实际替换源文件");
                Assert(!string.IsNullOrEmpty(withBackup.BackupPath) && File.Exists(withBackup.BackupPath), "开启备份时应生成备份文件");
                Assert(
                    Path.GetFullPath(withBackup.BackupPath).StartsWith(
                        Path.GetFullPath(customDir) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase
                    ),
                    "备份未写入指定目录：" + withBackup.BackupPath
                );
                Assert(BytesEqual(original, File.ReadAllBytes(withBackup.BackupPath)), "备份内容与原文件不一致");

                string input2 = Path.Combine(root, "default-backup.png");
                CreateNoisePng(input2, 128, 128);
                byte[] original2 = File.ReadAllBytes(input2);
                var defaultBackup = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input2,
                        OutputPath = input2,
                        OverwriteSource = true,
                        BackupSource = true,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                string expectedDefault = Path.Combine(root, ".xy-texture-compressor-backups");
                Assert(!string.IsNullOrEmpty(defaultBackup.BackupPath) && File.Exists(defaultBackup.BackupPath), "默认备份未生成");
                Assert(
                    Path.GetFullPath(defaultBackup.BackupPath).StartsWith(
                        Path.GetFullPath(expectedDefault) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase
                    ),
                    "默认备份目录错误：" + defaultBackup.BackupPath
                );
                Assert(BytesEqual(original2, File.ReadAllBytes(defaultBackup.BackupPath)), "默认备份内容不一致");

                string input3 = Path.Combine(root, "no-backup.png");
                CreateNoisePng(input3, 128, 128);
                var noBackup = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input3,
                        OutputPath = input3,
                        OverwriteSource = true,
                        BackupSource = false,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(!noBackup.PreservedOriginal, "无备份测试应实际替换源文件");
                Assert(string.IsNullOrEmpty(noBackup.BackupPath), "关闭备份时不应生成备份");
                Assert(
                    !Directory.Exists(expectedDefault)
                        || Directory.GetFiles(expectedDefault, "no-backup.*").Length == 0,
                    "关闭备份时不应写入备份文件"
                );

                string input4 = Path.Combine(root, "assets-backup.png");
                CreateNoisePng(input4, 128, 128);
                byte[] original4 = File.ReadAllBytes(input4);
                string badDirectory = Path.Combine(Application.dataPath, "XYTextureCompressorTestBackups");
                bool rejected = false;
                try
                {
                    service.CompressAsync(
                        new TextureCompressionRequest
                        {
                            InputPath = input4,
                            OutputPath = input4,
                            OverwriteSource = true,
                            BackupSource = true,
                            BackupDirectory = badDirectory,
                        },
                        null,
                        CancellationToken.None
                    ).GetAwaiter().GetResult();
                }
                catch (IOException)
                {
                    rejected = true;
                }
                Assert(rejected, "备份目录位于 Assets 内应被拒绝");
                Assert(!Directory.Exists(badDirectory), "被拒绝的备份目录不应被创建");
                Assert(BytesEqual(original4, File.ReadAllBytes(input4)), "备份目录非法时源文件不应被修改");
                AssertNoStagingFiles(root, "备份测试后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestTgaService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();

                string input = Path.Combine(root, "blocks.tga");
                WriteTga(input, 128, 128, CreateBlockPixels(128, 128, false));
                long inputBytes = new FileInfo(input).Length;
                string output = TextureCompressionCore.CreateOutputPath(input);
                var lossless = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Mode = TextureCompressionMode.Lossless,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(output), "TGA 无损压缩未生成输出文件");
                Assert(!lossless.PreservedOriginal, "TGA 无损应能减小文件");
                Assert(lossless.OutputBytes < inputBytes, "TGA 无损未减小文件");
                AssertTgaPixelsEqual(input, output, "TGA 无损压缩改变了像素");

                string gradient = Path.Combine(root, "gradient.tga");
                WriteTga(gradient, 128, 128, CreateGradientPixels(128, 128, false));
                long gradientBytes = new FileInfo(gradient).Length;
                string paletteOutput = TextureCompressionCore.CreateOutputPath(gradient);
                var palette = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = gradient,
                        OutputPath = paletteOutput,
                        Mode = TextureCompressionMode.Lossy,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(paletteOutput), "TGA 有损压缩未生成输出文件");
                Assert(palette.UsedLossy && !palette.FellBackToLossless, "不透明 TGA 应使用调色板有损");
                Assert(palette.OutputBytes < gradientBytes, "TGA 有损未减小文件");
                Assert(TextureCompressionCore.TryDecodeTga(paletteOutput, out TgaImage decoded), "TGA 有损输出无法解码");
                Assert(decoded.Width == 128 && decoded.Height == 128, "TGA 有损输出尺寸错误");
                Assert(CountDistinctTgaColors(decoded) <= 256, "TGA 有损输出应不超过 256 色");

                string alphaInput = Path.Combine(root, "alpha-blocks.tga");
                WriteTga(alphaInput, 128, 128, CreateBlockPixels(128, 128, true));
                long alphaBytes = new FileInfo(alphaInput).Length;
                string alphaOutput = TextureCompressionCore.CreateOutputPath(alphaInput);
                var alphaResult = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = alphaInput,
                        OutputPath = alphaOutput,
                        Mode = TextureCompressionMode.Lossy,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(alphaResult.FellBackToLossless && !alphaResult.UsedLossy, "含透明通道的 TGA 应回退无损");
                Assert(alphaResult.OutputBytes < alphaBytes, "TGA 回退无损未减小文件");
                AssertTgaPixelsEqual(alphaInput, alphaOutput, "TGA 回退无损改变了透明像素");
                AssertNoStagingFiles(root, "TGA 压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestTiffService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();

                string input = Path.Combine(root, "blocks.tif");
                WriteTiff24(input, 128, 128, CreateBlockPixels(128, 128, false));
                long inputBytes = new FileInfo(input).Length;
                string output = TextureCompressionCore.CreateOutputPath(input);
                var lossless = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Mode = TextureCompressionMode.Lossless,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(output), "TIFF 无损压缩未生成输出文件");
                Assert(!lossless.PreservedOriginal, "TIFF 无损应能减小文件");
                Assert(lossless.OutputBytes < inputBytes, "TIFF 无损未减小文件");
                Assert(
                    TextureCompressionCore.TryReadRasterInfo(output, TextureSourceFormat.Tiff, out RasterInfo outInfo)
                        && outInfo.Width == 128 && outInfo.Height == 128,
                    "TIFF 无损输出结构或尺寸错误"
                );

                string gradient = Path.Combine(root, "gradient.tif");
                WriteTiff24(gradient, 128, 128, CreateGradientPixels(128, 128, false));
                long gradientBytes = new FileInfo(gradient).Length;
                string lossyOutput = TextureCompressionCore.CreateOutputPath(gradient);
                var lossy = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = gradient,
                        OutputPath = lossyOutput,
                        Mode = TextureCompressionMode.Lossy,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(lossyOutput), "TIFF 有损压缩未生成输出文件");
                Assert(lossy.UsedLossy && !lossy.FellBackToLossless, "不透明 TIFF 应使用调色板有损");
                Assert(lossy.OutputBytes < gradientBytes, "TIFF 有损未减小文件");
                Assert(
                    TextureCompressionCore.TryReadRasterInfo(lossyOutput, TextureSourceFormat.Tiff, out RasterInfo lossyInfo)
                        && lossyInfo.Width == 128 && lossyInfo.Height == 128,
                    "TIFF 有损输出结构或尺寸错误"
                );
                AssertNoStagingFiles(root, "TIFF 压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestBmpService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "gradient.bmp");
                WriteBmp24(input, 128, 128, CreateGradientPixels(128, 128, false));
                long inputBytes = new FileInfo(input).Length;

                string losslessOutput = TextureCompressionCore.CreateOutputPath(input);
                var lossless = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = losslessOutput,
                        Mode = TextureCompressionMode.Lossless,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(lossless.PreservedOriginal, "BMP 无损应保留原件");
                Assert(!File.Exists(losslessOutput), "BMP 无损不应写出文件");
                Assert(
                    !string.IsNullOrEmpty(lossless.Note) && lossless.Note.Contains("BMP"),
                    "BMP 无损应给出说明"
                );

                string lossyOutput = TextureCompressionCore.CreateOutputPath(input);
                var lossy = service.CompressAsync(
                    new TextureCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = lossyOutput,
                        Mode = TextureCompressionMode.Lossy,
                        LossyQuality = TextureLossyQuality.Balanced,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(lossyOutput), "BMP 有损压缩未生成输出文件");
                Assert(lossy.UsedLossy && !lossy.FellBackToLossless, "BMP 有损应使用调色板");
                Assert(lossy.OutputBytes < inputBytes, "BMP 有损未减小文件");
                Assert(
                    TextureCompressionCore.TryReadRasterInfo(lossyOutput, TextureSourceFormat.Bmp, out RasterInfo info)
                        && info.Width == 128 && info.Height == 128,
                    "BMP 有损输出结构或尺寸错误"
                );
                AssertNoStagingFiles(root, "BMP 压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestBatchRunner()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string firstDirectory = Path.Combine(root, "first dir");
                string secondDirectory = Path.Combine(root, "second dir");
                Directory.CreateDirectory(firstDirectory);
                Directory.CreateDirectory(secondDirectory);
                string firstInput = Path.Combine(firstDirectory, "first.png");
                string secondInput = Path.Combine(secondDirectory, "second.png");
                CreateNoisePng(firstInput, 96, 96);
                CreateNoisePng(secondInput, 96, 96);

                var items = new List<TextureCompressionBatchItem>
                {
                    new TextureCompressionBatchItem { InputPath = firstInput, DisplayName = "first" },
                    new TextureCompressionBatchItem { InputPath = secondInput, DisplayName = "second" },
                };
                var runner = new TextureCompressionBatchRunner(service);
                TextureCompressionBatchResult result = runner.RunAsync(
                    items,
                    new TextureCompressionRequest(),
                    false,
                    false,
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(!result.Canceled, "批量压缩不应被取消");
                Assert(result.SucceededCount == 2, "批量成功数错误");
                Assert(result.FailedCount == 0, "批量失败数错误");
                Assert(result.Items.Count == 2, "批量结果数量错误");
                for (int i = 0; i < result.Items.Count; i++)
                {
                    TextureCompressionBatchItemResult item = result.Items[i];
                    Assert(item.Succeeded, "批量项失败：" + item.Error);
                    Assert(File.Exists(item.OutputPath), "批量输出不存在：" + item.OutputPath);
                    Assert(
                        item.OutputPath.EndsWith(".compressed.png", StringComparison.Ordinal),
                        "批量输出名称错误"
                    );
                }

                var overwriteItems = new List<TextureCompressionBatchItem>();
                for (int i = 0; i < result.Items.Count; i++)
                {
                    TextureCompressionBatchItemResult item = result.Items[i];
                    overwriteItems.Add(new TextureCompressionBatchItem
                    {
                        InputPath = item.OutputPath,
                        DisplayName = "overwrite-" + i,
                    });
                }

                TextureCompressionBatchResult overwriteResult = runner.RunAsync(
                    overwriteItems,
                    new TextureCompressionRequest(),
                    false,
                    true,
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(!overwriteResult.Canceled, "批量覆盖源文件不应被取消");
                Assert(overwriteResult.SucceededCount == 2, "批量覆盖源文件成功数错误");
                for (int i = 0; i < overwriteResult.Items.Count; i++)
                {
                    TextureCompressionBatchItemResult item = overwriteResult.Items[i];
                    Assert(item.Succeeded, "批量覆盖源文件失败：" + item.Error);
                    Assert(item.OutputPath == item.Item.InputPath, "批量覆盖源文件路径错误");
                    Assert(File.Exists(item.Item.InputPath), "批量覆盖源文件后文件不存在");
                }
                AssertNoStagingFiles(root, "批量压缩后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestCancellation()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new TextureCompressionService();
                string input = Path.Combine(root, "cancel.png");
                CreateNoisePng(input, 128, 128);
                string output = TextureCompressionCore.CreateOutputPath(input);
                bool canceled = false;
                using (var cancellation = new CancellationTokenSource())
                {
                    var progress = new InlineProgress(value => cancellation.Cancel());
                    try
                    {
                        service.CompressAsync(
                            new TextureCompressionRequest
                            {
                                InputPath = input,
                                OutputPath = output,
                            },
                            progress,
                            cancellation.Token
                        ).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        canceled = true;
                    }
                }

                Assert(canceled, "取消令牌未终止压缩任务");
                Assert(!File.Exists(output), "取消后不应生成正式输出文件");
                AssertNoStagingFiles(root, "取消后临时文件未清理");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static Color32[] CreateBlockPixels(int width, int height, bool withAlpha)
        {
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int bx = x / 16;
                    int by = y / 16;
                    byte r = (byte)((bx * 73) % 256);
                    byte g = (byte)((by * 97) % 256);
                    byte b = (byte)(((bx + by) * 41) % 256);
                    byte a = 255;
                    if (withAlpha)
                    {
                        int m = (bx + by) % 3;
                        a = m == 0 ? (byte)0 : (m == 1 ? (byte)128 : (byte)255);
                    }
                    pixels[y * width + x] = new Color32(r, g, b, a);
                }
            }
            return pixels;
        }

        private static Color32[] CreateGradientPixels(int width, int height, bool withAlpha)
        {
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = new Color32(
                        (byte)(x * 2),
                        (byte)(y * 2),
                        (byte)((x * 3 + y * 5) % 256),
                        withAlpha ? (byte)((x + y) % 256) : (byte)255
                    );
                }
            }
            return pixels;
        }

        private static void WriteTga(string path, int width, int height, Color32[] pixels)
        {
            bool hasAlpha = false;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a != 255)
                {
                    hasAlpha = true;
                    break;
                }
            }
            int bpp = hasAlpha ? 32 : 24;
            var data = new byte[18 + pixels.Length * (bpp / 8)];
            data[2] = 2; // uncompressed true-color
            data[12] = (byte)(width & 0xFF);
            data[13] = (byte)((width >> 8) & 0xFF);
            data[14] = (byte)(height & 0xFF);
            data[15] = (byte)((height >> 8) & 0xFF);
            data[16] = (byte)bpp;
            data[17] = (byte)(0x20 | (hasAlpha ? 8 : 0)); // top-left origin
            int offset = 18;
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                data[offset++] = c.b;
                data[offset++] = c.g;
                data[offset++] = c.r;
                if (hasAlpha)
                    data[offset++] = c.a;
            }
            File.WriteAllBytes(path, data);
        }

        private static void WriteBmp24(string path, int width, int height, Color32[] pixels)
        {
            int rowStride = ((width * 3 + 3) / 4) * 4;
            int dataSize = rowStride * height;
            var data = new byte[54 + dataSize];
            data[0] = (byte)'B';
            data[1] = (byte)'M';
            WriteInt32(data, 2, 54 + dataSize);
            WriteInt32(data, 10, 54);
            WriteInt32(data, 14, 40);
            WriteInt32(data, 18, width);
            WriteInt32(data, 22, height);
            data[26] = 1;
            data[28] = 24;
            WriteInt32(data, 34, dataSize);
            int offset = 54;
            for (int y = height - 1; y >= 0; y--)
            {
                int rowStart = offset;
                for (int x = 0; x < width; x++)
                {
                    Color32 c = pixels[y * width + x];
                    data[offset++] = c.b;
                    data[offset++] = c.g;
                    data[offset++] = c.r;
                }
                while (offset - rowStart < rowStride)
                    data[offset++] = 0;
            }
            File.WriteAllBytes(path, data);
        }

        private static void WriteTiff24(string path, int width, int height, Color32[] pixels)
        {
            const int entryCount = 9;
            int ifdOffset = 8;
            int bitsOffset = ifdOffset + 2 + entryCount * 12 + 4;
            int dataOffset = bitsOffset + 6;
            int dataLength = width * height * 3;
            var data = new byte[dataOffset + dataLength];
            data[0] = (byte)'I';
            data[1] = (byte)'I';
            WriteUInt16(data, 2, 42);
            WriteInt32(data, 4, ifdOffset);
            WriteUInt16(data, ifdOffset, entryCount);

            int entry = ifdOffset + 2;
            WriteTiffEntry(data, entry, 256, 3, 1, width, false);
            entry += 12;
            WriteTiffEntry(data, entry, 257, 3, 1, height, false);
            entry += 12;
            WriteTiffEntry(data, entry, 258, 3, 3, bitsOffset, true);
            entry += 12;
            WriteTiffEntry(data, entry, 259, 3, 1, 1, false);
            entry += 12;
            WriteTiffEntry(data, entry, 262, 3, 1, 2, false);
            entry += 12;
            WriteTiffEntry(data, entry, 273, 4, 1, dataOffset, false);
            entry += 12;
            WriteTiffEntry(data, entry, 277, 3, 1, 3, false);
            entry += 12;
            WriteTiffEntry(data, entry, 278, 3, 1, height, false);
            entry += 12;
            WriteTiffEntry(data, entry, 279, 4, 1, dataLength, false);
            entry += 12;
            WriteInt32(data, entry, 0);

            WriteUInt16(data, bitsOffset, 8);
            WriteUInt16(data, bitsOffset + 2, 8);
            WriteUInt16(data, bitsOffset + 4, 8);

            int offset = dataOffset;
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                data[offset++] = c.r;
                data[offset++] = c.g;
                data[offset++] = c.b;
            }
            File.WriteAllBytes(path, data);
        }

        private static void WriteTiffEntry(
            byte[] data,
            int offset,
            int tag,
            int type,
            int count,
            int value,
            bool offsetValue
        )
        {
            WriteUInt16(data, offset, tag);
            WriteUInt16(data, offset + 2, type);
            WriteInt32(data, offset + 4, count);
            if (offsetValue)
            {
                WriteInt32(data, offset + 8, value);
            }
            else if (type == 3)
            {
                WriteUInt16(data, offset + 8, value);
                WriteUInt16(data, offset + 10, 0);
            }
            else
            {
                WriteInt32(data, offset + 8, value);
            }
        }

        private static void WriteUInt16(byte[] data, int offset, int value)
        {
            data[offset] = (byte)(value & 0xFF);
            data[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static void WriteInt32(byte[] data, int offset, int value)
        {
            data[offset] = (byte)(value & 0xFF);
            data[offset + 1] = (byte)((value >> 8) & 0xFF);
            data[offset + 2] = (byte)((value >> 16) & 0xFF);
            data[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void AssertTgaPixelsEqual(string firstPath, string secondPath, string message)
        {
            Assert(TextureCompressionCore.TryDecodeTga(firstPath, out TgaImage first), "无法解码 TGA：" + firstPath);
            Assert(TextureCompressionCore.TryDecodeTga(secondPath, out TgaImage second), "无法解码 TGA：" + secondPath);
            Assert(first.Width == second.Width && first.Height == second.Height, message + "（尺寸不同）");
            Assert(BytesEqual(first.Rgba, second.Rgba), message);
        }

        private static int CountDistinctTgaColors(TgaImage image)
        {
            var colors = new HashSet<uint>();
            byte[] rgba = image.Rgba;
            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                uint key = ((uint)rgba[i] << 24) | ((uint)rgba[i + 1] << 16)
                    | ((uint)rgba[i + 2] << 8) | rgba[i + 3];
                colors.Add(key);
            }
            return colors.Count;
        }

        private static void CreatePhotoPng(string path, int width, int height)
        {
            var pixels = new Color32[width * height];
            uint state = 0x9E3779B9u;
            int widthDivisor = Math.Max(1, width - 1);
            int heightDivisor = Math.Max(1, height - 1);
            int diagonalDivisor = Math.Max(1, width + height - 2);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    state = state * 1664525u + 1013904223u;
                    int noiseR = (int)((state >> 24) % 25u) - 12;
                    state = state * 1664525u + 1013904223u;
                    int noiseG = (int)((state >> 24) % 25u) - 12;
                    state = state * 1664525u + 1013904223u;
                    int noiseB = (int)((state >> 24) % 25u) - 12;
                    byte r = (byte)Mathf.Clamp((x * 255) / widthDivisor + noiseR, 0, 255);
                    byte g = (byte)Mathf.Clamp((y * 255) / heightDivisor + noiseG, 0, 255);
                    byte b = (byte)Mathf.Clamp(((x + y) * 255) / diagonalDivisor + noiseB, 0, 255);
                    pixels[y * width + x] = new Color32(r, g, b, 255);
                }
            }
            WritePng(path, width, height, pixels);
        }

        private static void CreateAlphaPng(string path, int width, int height)
        {
            var pixels = new Color32[width * height];
            uint state = 0xCAFEBABEu;
            for (int i = 0; i < pixels.Length; i++)
            {
                state = state * 1664525u + 1013904223u;
                byte r = (byte)(state >> 24);
                state = state * 1664525u + 1013904223u;
                byte g = (byte)(state >> 24);
                state = state * 1664525u + 1013904223u;
                byte b = (byte)(state >> 24);
                state = state * 1664525u + 1013904223u;
                byte a = (byte)(state >> 24);
                if ((i % 5) == 0)
                    a = 0;
                pixels[i] = new Color32(r, g, b, a);
            }
            WritePng(path, width, height, pixels);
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

        private static void CreateNoisePng(string path, int width, int height)
        {
            var pixels = new Color32[width * height];
            uint state = 0x12345678u;
            for (int i = 0; i < pixels.Length; i++)
            {
                state = state * 1664525u + 1013904223u;
                byte r = (byte)(state >> 24);
                state = state * 1664525u + 1013904223u;
                byte g = (byte)(state >> 24);
                state = state * 1664525u + 1013904223u;
                byte b = (byte)(state >> 24);
                pixels[i] = new Color32(r, g, b, 255);
            }
            WritePng(path, width, height, pixels);
        }

        private static void WritePng(string path, int width, int height, Color32[] pixels)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, false);
                byte[] bytes = texture.EncodeToPNG();
                Assert(bytes != null && bytes.Length > 0, "测试 PNG 生成失败");
                File.WriteAllBytes(path, bytes);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void CreatePhotoJpeg(string path, int width, int height, int quality)
        {
            var pixels = new Color32[width * height];
            uint state = 0x9E3779B9u;
            int widthDivisor = Math.Max(1, width - 1);
            int heightDivisor = Math.Max(1, height - 1);
            int diagonalDivisor = Math.Max(1, width + height - 2);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    state = state * 1664525u + 1013904223u;
                    int noiseR = (int)((state >> 24) % 25u) - 12;
                    state = state * 1664525u + 1013904223u;
                    int noiseG = (int)((state >> 24) % 25u) - 12;
                    state = state * 1664525u + 1013904223u;
                    int noiseB = (int)((state >> 24) % 25u) - 12;
                    byte r = (byte)Mathf.Clamp((x * 255) / widthDivisor + noiseR, 0, 255);
                    byte g = (byte)Mathf.Clamp((y * 255) / heightDivisor + noiseG, 0, 255);
                    byte b = (byte)Mathf.Clamp(((x + y) * 255) / diagonalDivisor + noiseB, 0, 255);
                    pixels[y * width + x] = new Color32(r, g, b, 255);
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, false);
                byte[] bytes = texture.EncodeToJPG(quality);
                Assert(bytes != null && bytes.Length > 0, "测试 JPG 生成失败");
                File.WriteAllBytes(path, bytes);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void AssertSameDimensions(string firstPath, string secondPath, string message)
        {
            ReadPixels(firstPath, out int firstWidth, out int firstHeight);
            ReadPixels(secondPath, out int secondWidth, out int secondHeight);
            Assert(firstWidth == secondWidth && firstHeight == secondHeight, message);
        }

        private static void AssertSamePixels(string firstPath, string secondPath, string message)
        {
            Color32[] first = ReadPixels(firstPath, out int firstWidth, out int firstHeight);
            Color32[] second = ReadPixels(secondPath, out int secondWidth, out int secondHeight);
            Assert(firstWidth == secondWidth && firstHeight == secondHeight, message + "（尺寸不同）");
            Assert(first.Length == second.Length, message + "（像素数量不同）");
            for (int i = 0; i < first.Length; i++)
            {
                Color32 a = first[i];
                Color32 b = second[i];
                if (a.r != b.r || a.g != b.g || a.b != b.b || a.a != b.a)
                    throw new Exception(message + "（第 " + i + " 个像素不同）");
            }
        }

        private static int CountDistinctColors(string path)
        {
            Color32[] pixels = ReadPixels(path, out _, out _);
            var colors = new HashSet<uint>();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                uint key = ((uint)c.r << 24) | ((uint)c.g << 16) | ((uint)c.b << 8) | c.a;
                colors.Add(key);
            }
            return colors.Count;
        }

        private static Color32[] ReadPixels(string path, out int width, out int height)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert(texture.LoadImage(bytes, false), "无法解码贴图：" + path);
                width = texture.width;
                height = texture.height;
                return texture.GetPixels32();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void AssertNoStagingFiles(string root, string message)
        {
            string stagingRoot = Path.Combine(root, ".xy-texture-compressor-temp");
            if (!Directory.Exists(stagingRoot))
                return;
            string[] entries = Directory.GetFileSystemEntries(stagingRoot, "*", SearchOption.AllDirectories);
            Assert(entries.Length == 0, message + "：" + string.Join(", ", entries));
        }

        private static string CreateTestRoot()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "XY Texture Compressor-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(root);
            return root;
        }

        private sealed class InlineProgress : IProgress<TextureCompressionProgress>
        {
            private readonly Action<TextureCompressionProgress> _callback;

            public InlineProgress(Action<TextureCompressionProgress> callback)
            {
                _callback = callback;
            }

            public void Report(TextureCompressionProgress value) => _callback(value);
        }

        private static void RunCase(string name, Action test, ref int passed)
        {
            test();
            passed++;
            UnityEngine.Debug.Log("[XY TextureCompressor] PASS " + name);
        }

        private static void Contains(string value, string expected)
        {
            Assert(value.Contains(expected), "缺少参数：" + expected + "\n实际：" + value);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}
