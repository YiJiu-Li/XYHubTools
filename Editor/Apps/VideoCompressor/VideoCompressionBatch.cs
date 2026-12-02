using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Framework.XYEditor.VideoCompressor
{
    public sealed class VideoCompressionBatchItem
    {
        public string InputPath;
        public string DisplayName;
        public double DurationSeconds;
    }

    public sealed class VideoCompressionBatchItemResult
    {
        public VideoCompressionBatchItem Item;
        public string OutputPath;
        public VideoCompressionResult Result;
        public string Error;

        public bool Succeeded => Result != null && string.IsNullOrEmpty(Error);
    }

    public sealed class VideoCompressionBatchProgress
    {
        public int Index;
        public int Total;
        public string DisplayName;
        public float ItemFraction;
        public float OverallFraction;
        public string Status;
    }

    public sealed class VideoCompressionBatchResult
    {
        public readonly List<VideoCompressionBatchItemResult> Items =
            new List<VideoCompressionBatchItemResult>();
        public bool Canceled;

        public int SucceededCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Succeeded)
                        count++;
                }
                return count;
            }
        }

        public int FailedCount => Items.Count - SucceededCount;
    }

    public sealed class VideoCompressionBatchRunner
    {
        private readonly VideoCompressionService _service;

        public VideoCompressionBatchRunner(VideoCompressionService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        public async Task<VideoCompressionBatchResult> RunAsync(
            IReadOnlyList<VideoCompressionBatchItem> items,
            VideoCompressionRequest template,
            bool overwrite,
            bool overwriteSource,
            IProgress<VideoCompressionBatchProgress> progress,
            CancellationToken cancellationToken
        )
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (template == null) throw new ArgumentNullException(nameof(template));

            var result = new VideoCompressionBatchResult();
            int total = items.Count;
            for (int index = 0; index < total; index++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    result.Canceled = true;
                    break;
                }

                VideoCompressionBatchItem item = items[index];
                string displayName = item == null || string.IsNullOrEmpty(item.DisplayName)
                    ? (item == null ? "未知视频" : Path.GetFileName(item.InputPath))
                    : item.DisplayName;
                var itemResult = new VideoCompressionBatchItemResult { Item = item };

                try
                {
                    if (item == null || string.IsNullOrEmpty(item.InputPath))
                        throw new ArgumentException("视频路径不能为空。");

                    string outputPath = VideoCompressionCore.CreateOutputPath(
                        item.InputPath,
                        overwrite,
                        overwriteSource
                    );
                    itemResult.OutputPath = outputPath;
                    VideoCompressionRequest request = CreateRequest(
                        template,
                        item,
                        outputPath,
                        overwrite,
                        overwriteSource
                    );

                    int itemIndex = index;
                    Report(progress, itemIndex, total, displayName, 0f, itemIndex / (float)total, "准备输出文件…");
                    var itemProgress = new Progress<VideoCompressionProgress>(value =>
                    {
                        float fraction = Math.Max(0f, Math.Min(0.99f, value.Fraction));
                        float overall = total == 0 ? 0f : (itemIndex + fraction) / total;
                        Report(
                            progress,
                            itemIndex,
                            total,
                            displayName,
                            fraction,
                            overall,
                            value.Status
                        );
                    });

                    itemResult.Result = await _service.CompressAsync(
                        request,
                        itemProgress,
                        cancellationToken
                    ).ConfigureAwait(false);
                    itemResult.OutputPath = itemResult.Result.OutputPath;
                    result.Items.Add(itemResult);
                    Report(
                        progress,
                        index,
                        total,
                        displayName,
                        1f,
                        (index + 1f) / total,
                        "完成"
                    );
                }
                catch (OperationCanceledException)
                {
                    result.Canceled = true;
                    break;
                }
                catch (Exception exception)
                {
                    itemResult.Error = exception.Message;
                    result.Items.Add(itemResult);
                    Report(
                        progress,
                        index,
                        total,
                        displayName,
                        1f,
                        (index + 1f) / total,
                        "失败：" + exception.Message
                    );
                }
            }

            return result;
        }

        private static VideoCompressionRequest CreateRequest(
            VideoCompressionRequest template,
            VideoCompressionBatchItem item,
            string outputPath,
            bool overwrite,
            bool overwriteSource
        )
        {
            return new VideoCompressionRequest
            {
                InputPath = item.InputPath,
                OutputPath = outputPath,
                Overwrite = overwrite,
                OverwriteSource = overwriteSource,
                DurationSeconds = item.DurationSeconds,
                VideoCodec = template.VideoCodec,
                Resolution = template.Resolution,
                FrameRate = template.FrameRate,
                Quality = template.Quality,
                AudioCodec = template.AudioCodec,
                AudioSampleRate = template.AudioSampleRate,
                AudioBitRateKbps = template.AudioBitRateKbps,
                AudioChannels = template.AudioChannels,
            };
        }

        private static void Report(
            IProgress<VideoCompressionBatchProgress> progress,
            int index,
            int total,
            string displayName,
            float itemFraction,
            float overallFraction,
            string status
        )
        {
            progress?.Report(new VideoCompressionBatchProgress
            {
                Index = index + 1,
                Total = total,
                DisplayName = displayName,
                ItemFraction = itemFraction,
                OverallFraction = overallFraction,
                Status = status,
            });
        }
    }
}
