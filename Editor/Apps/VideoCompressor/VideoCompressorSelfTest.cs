using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Framework.XYEditor.VideoCompressor
{
    public static class VideoCompressorSelfTest
    {
        public static void Run()
        {
            int passed = 0;
            int failed = 0;
            RunCase("输出路径与防覆盖", TestOutputPaths, ref passed, ref failed);
            RunCase("FFmpeg 参数", TestArguments, ref passed, ref failed);
            RunCase("进度解析", TestProgressParsing, ref passed, ref failed);
            RunCase("内置 FFmpeg", TestBundledFFmpeg, ref passed, ref failed);
            RunCase("压缩服务", TestCompressionService, ref passed, ref failed);
            RunCase("取消与清理", TestCancellation, ref passed, ref failed);
            RunCase("批量压缩", TestBatchRunner, ref passed, ref failed);
            RunCase("覆盖源文件", TestSourceOverwrite, ref passed, ref failed);
            if (failed > 0)
                UnityEngine.Debug.LogError(
                    "[XY VideoCompressor] SelfTest failed: " + failed + "/8"
                );
            UnityEngine.Debug.Log(
                "[XY VideoCompressor] SelfTest passed: " + passed + "/8"
            );
        }

        private static void TestOutputPaths()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                "XYVideoCompressor-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(root);
            try
            {
                string input = Path.Combine(root, "source.mp4");
                File.WriteAllBytes(input, new byte[] { 1, 2, 3 });
                string first = VideoCompressionCore.CreateOutputPath(input);
                Assert(first != input, "输出路径不能等于源路径");
                Assert(first.EndsWith("source.compressed.mp4", StringComparison.Ordinal), "默认输出名错误");
                Assert(first.Contains("Compressed"), "输出应位于 Compressed 子目录");

                File.WriteAllBytes(first, new byte[] { 1 });
                string overwrite = VideoCompressionCore.CreateOutputPath(input, true);
                Assert(overwrite == first, "覆盖模式应返回固定目标");
                string second = VideoCompressionCore.CreateOutputPath(input);
                Assert(second.EndsWith("source.compressed-2.mp4", StringComparison.Ordinal), "重名输出未递增");
                Assert(File.ReadAllBytes(input).Length == 3, "源文件被修改");

                string sourceOverwrite = VideoCompressionCore.CreateOutputPath(input, false, true);
                Assert(sourceOverwrite == input, "覆盖源文件应返回源路径");

                bool bothRejected = false;
                try
                {
                    VideoCompressionCore.CreateOutputPath(input, true, true);
                }
                catch (ArgumentException)
                {
                    bothRejected = true;
                }
                Assert(bothRejected, "同时覆盖源文件和输出文件应被拒绝");

                string nonMp4 = Path.Combine(root, "source.mov");
                File.WriteAllBytes(nonMp4, new byte[] { 1 });
                bool nonMp4Rejected = false;
                try
                {
                    VideoCompressionCore.CreateOutputPath(nonMp4, false, true);
                }
                catch (IOException)
                {
                    nonMp4Rejected = true;
                }
                Assert(nonMp4Rejected, "覆盖源文件应拒绝非 mp4 输入");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestArguments()
        {
            var request = new VideoCompressionRequest
            {
                InputPath = "C:\\video source\\input.mp4",
                OutputPath = "C:\\video source\\Compressed\\output.mp4",
                DurationSeconds = 10d,
            };
            string arguments = VideoCompressionCore.BuildArguments(request);
            Contains(arguments, "\"C:\\video source\\input.mp4\"");
            Contains(arguments, "-map 0:a:0?");
            Contains(arguments, "-c:v libx264");
            Contains(arguments, "-preset medium");
            Contains(arguments, "-crf 23");
            Contains(arguments, "-r 24");
            Contains(arguments, "-c:a aac -b:a 64k -ar 22050 -ac 2");
            Contains(arguments, "min(iw,1280)");
            Contains(arguments, "force_original_aspect_ratio=decrease");
            Contains(arguments, "force_divisible_by=2");
            Contains(arguments, "-movflags +faststart");
            Contains(arguments, "-progress pipe:1");
            Assert(!arguments.Contains(" -tag:v hvc1"), "H.264 不应写入 HEVC 标签");
            Assert(!arguments.Contains(" -b:v "), "默认质量不应指定固定视频码率");

            request.VideoCodec = VideoCodecKind.H265;
            request.Resolution = VideoResolutionLimit.Original;
            request.FrameRate = VideoFrameRate.Source;
            request.Quality = VideoQuality.High;
            request.AudioCodec = AudioCodecKind.Mp3;
            request.AudioSampleRate = 44100;
            request.AudioBitRateKbps = 192;
            request.AudioChannels = 0;
            string custom = VideoCompressionCore.BuildArguments(request);
            Contains(custom, "-c:v libx265");
            Contains(custom, "-crf 20");
            Contains(custom, "-tag:v hvc1");
            Contains(custom, "-c:a libmp3lame -b:a 192k -ar 44100");
            Assert(!custom.Contains(" -r "), "原始帧率不应强制输出帧率");
            Assert(!custom.Contains(" -ac "), "保持原始声道时不应重设声道数");
            Assert(!custom.Contains(" -vf "), "原始分辨率不应添加缩放滤镜");
        }

        private static void TestProgressParsing()
        {
            bool parsed = VideoCompressionCore.TryParseProgress(
                "out_time_us=5000000",
                10d,
                out float fraction,
                out double seconds
            );
            Assert(parsed, "无法解析 out_time_us");
            Assert(Math.Abs(fraction - 0.5f) < 0.001f, "进度比例错误");
            Assert(Math.Abs(seconds - 5d) < 0.001d, "已处理秒数错误");
            Assert(
                !VideoCompressionCore.TryParseProgress("out_time_us=N/A", 10d, out _, out _),
                "N/A 不应被解析为进度"
            );
            VideoCompressionCore.TryParseProgress("out_time_us=20000000", 10d, out float capped, out _);
            Assert(capped <= 0.99f, "完成前应保留完成处理所需的进度余量");
        }

        private static void TestBundledFFmpeg()
        {
            string path = VideoCompressionService.ResolveFFmpegPath();
            Assert(File.Exists(path), "内置 FFmpeg 不存在：" + path);
            Assert(
                string.Equals(Path.GetFileName(path), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase),
                "内置编码器文件名错误"
            );
        }

        private static void TestCompressionService()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new VideoCompressionService();
                string input = CreateTestVideo(service.FFmpegPath, root, 2);
                string output = VideoCompressionCore.CreateOutputPath(input);
                var result = service.CompressAsync(
                    new VideoCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        DurationSeconds = 2d,
                        Resolution = VideoResolutionLimit.Original,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(output), "压缩服务未生成输出文件");
                Assert(result.InputBytes > 0L && result.OutputBytes > 0L, "压缩结果大小无效");
                Assert(result.OutputBytes == new FileInfo(output).Length, "压缩结果大小与实际文件不符");

                var overwriteResult = service.CompressAsync(
                    new VideoCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        Overwrite = true,
                        DurationSeconds = 2d,
                        Resolution = VideoResolutionLimit.Original,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();
                Assert(File.Exists(output), "覆盖压缩后输出文件不存在");
                Assert(
                    overwriteResult.OutputBytes == new FileInfo(output).Length,
                    "覆盖压缩结果大小与实际文件不符"
                );
                Assert(
                    !File.Exists(VideoCompressionCore.GetPartialPath(output)),
                    "覆盖压缩后临时文件未清理"
                );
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
                var service = new VideoCompressionService();
                string input = CreateTestVideo(service.FFmpegPath, root, 10);
                string output = VideoCompressionCore.CreateOutputPath(input);
                bool canceled = false;
                using (var cancellation = new CancellationTokenSource())
                {
                    var progress = new InlineProgress(value => cancellation.Cancel());
                    try
                    {
                        service.CompressAsync(
                            new VideoCompressionRequest
                            {
                                InputPath = input,
                                OutputPath = output,
                                DurationSeconds = 10d,
                                Resolution = VideoResolutionLimit.Original,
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
                Assert(!File.Exists(VideoCompressionCore.GetPartialPath(output)), "取消后临时文件未清理");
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
                var service = new VideoCompressionService();
                string firstDirectory = Path.Combine(root, "first");
                string secondDirectory = Path.Combine(root, "second");
                Directory.CreateDirectory(firstDirectory);
                Directory.CreateDirectory(secondDirectory);

                var items = new List<VideoCompressionBatchItem>
                {
                    new VideoCompressionBatchItem
                    {
                        InputPath = CreateTestVideo(service.FFmpegPath, firstDirectory, 1),
                        DisplayName = "first",
                        DurationSeconds = 1d,
                    },
                    new VideoCompressionBatchItem
                    {
                        InputPath = CreateTestVideo(service.FFmpegPath, secondDirectory, 1),
                        DisplayName = "second",
                        DurationSeconds = 1d,
                    },
                };
                var runner = new VideoCompressionBatchRunner(service);
                VideoCompressionBatchResult result = runner.RunAsync(
                    items,
                    new VideoCompressionRequest { Resolution = VideoResolutionLimit.Original },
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
                    VideoCompressionBatchItemResult item = result.Items[i];
                    Assert(item.Succeeded, "批量项失败：" + item.Error);
                    Assert(File.Exists(item.OutputPath), "批量输出不存在：" + item.OutputPath);
                    Assert(
                        item.OutputPath.EndsWith(".compressed.mp4", StringComparison.Ordinal),
                        "批量输出名称错误"
                    );
                }

                var overwriteItems = new List<VideoCompressionBatchItem>();
                for (int i = 0; i < result.Items.Count; i++)
                {
                    VideoCompressionBatchItemResult item = result.Items[i];
                    overwriteItems.Add(
                        new VideoCompressionBatchItem
                        {
                            InputPath = item.OutputPath,
                            DisplayName = "overwrite-" + i,
                            DurationSeconds = 1d,
                        }
                    );
                }

                VideoCompressionBatchResult overwriteResult = runner.RunAsync(
                    overwriteItems,
                    new VideoCompressionRequest { Resolution = VideoResolutionLimit.Original },
                    false,
                    true,
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(!overwriteResult.Canceled, "批量覆盖源文件不应被取消");
                Assert(overwriteResult.SucceededCount == 2, "批量覆盖源文件成功数错误");
                for (int i = 0; i < overwriteResult.Items.Count; i++)
                {
                    VideoCompressionBatchItemResult item = overwriteResult.Items[i];
                    Assert(item.Succeeded, "批量覆盖源文件失败：" + item.Error);
                    Assert(item.OutputPath == item.Item.InputPath, "批量覆盖源文件路径错误");
                    Assert(File.Exists(item.Item.InputPath), "批量覆盖源文件后文件不存在");
                    Assert(
                        !File.Exists(VideoCompressionCore.GetPartialPath(item.Item.InputPath)),
                        "批量覆盖源文件后临时文件未清理"
                    );
                }
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static void TestSourceOverwrite()
        {
            string root = CreateTestRoot();
            try
            {
                var service = new VideoCompressionService();
                string input = CreateTestVideo(service.FFmpegPath, root, 2);
                long originalBytes = new FileInfo(input).Length;
                string output = VideoCompressionCore.CreateOutputPath(input, false, true);
                var result = service.CompressAsync(
                    new VideoCompressionRequest
                    {
                        InputPath = input,
                        OutputPath = output,
                        OverwriteSource = true,
                        DurationSeconds = 2d,
                        Resolution = VideoResolutionLimit.Original,
                    },
                    null,
                    CancellationToken.None
                ).GetAwaiter().GetResult();

                Assert(File.Exists(input), "覆盖源文件后源文件不存在");
                Assert(result.OutputPath == input, "覆盖源文件的输出路径错误");
                Assert(result.InputBytes == originalBytes, "覆盖源文件前的输入大小未记录");
                Assert(
                    result.OutputBytes == new FileInfo(input).Length,
                    "覆盖源文件的输出大小与实际文件不符"
                );
                Assert(
                    !File.Exists(VideoCompressionCore.GetPartialPath(input)),
                    "覆盖源文件后临时文件未清理"
                );
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static string CreateTestRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "XYVideoCompressor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static string CreateTestVideo(string ffmpegPath, string directory, int durationSeconds)
        {
            string input = Path.Combine(directory, "fixture.mp4");
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = "-hide_banner -loglevel error -f lavfi -i testsrc2=size=320x240:rate=30"
                    + " -f lavfi -i sine=frequency=1000:sample_rate=22050 -t " + durationSeconds
                    + " -c:v libx264 -preset ultrafast -c:a aac -shortest -y \"" + input + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using (var process = new Process { StartInfo = startInfo })
            {
                Assert(process.Start(), "无法启动测试视频生成进程");
                string errors = process.StandardError.ReadToEnd();
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert(process.ExitCode == 0, "测试视频生成失败：" + errors);
            }
            return input;
        }

        private sealed class InlineProgress : IProgress<VideoCompressionProgress>
        {
            private readonly Action<VideoCompressionProgress> _callback;

            public InlineProgress(Action<VideoCompressionProgress> callback)
            {
                _callback = callback;
            }

            public void Report(VideoCompressionProgress value) => _callback(value);
        }

        private static void RunCase(
            string name,
            Action test,
            ref int passed,
            ref int failed
        )
        {
            // 单个用例失败不应中断后续用例
            try
            {
                test();
                passed++;
                UnityEngine.Debug.Log("[XY VideoCompressor] PASS " + name);
            }
            catch (Exception e)
            {
                failed++;
                UnityEngine.Debug.LogError(
                    "[XY VideoCompressor] FAIL " + name + ": " + e.Message
                );
            }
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
