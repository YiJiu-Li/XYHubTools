using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Framework.XYEditor.TextureCompressor
{
    public sealed class TextureCompressionBatchItem
    {
        public string InputPath;
        public string DisplayName;
    }

    public sealed class TextureCompressionBatchItemResult
    {
        public TextureCompressionBatchItem Item;
        public string OutputPath;
        public TextureCompressionResult Result;
        public string Error;

        public bool Succeeded => Result != null && string.IsNullOrEmpty(Error);
    }

    public sealed class TextureCompressionBatchProgress
    {
        public int Index;
        public int Total;
        public string DisplayName;
        public float ItemFraction;
        public float OverallFraction;
        public string Status;
    }

    public sealed class TextureCompressionBatchResult
    {
        public readonly List<TextureCompressionBatchItemResult> Items =
            new List<TextureCompressionBatchItemResult>();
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

    public sealed class TextureCompressionBatchRunner
    {
        private readonly TextureCompressionService _service;

        public TextureCompressionBatchRunner(TextureCompressionService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        public async Task<TextureCompressionBatchResult> RunAsync(
            IReadOnlyList<TextureCompressionBatchItem> items,
            TextureCompressionRequest template,
            bool overwrite,
            bool overwriteSource,
            IProgress<TextureCompressionBatchProgress> progress,
            CancellationToken cancellationToken
        )
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (template == null) throw new ArgumentNullException(nameof(template));

            var result = new TextureCompressionBatchResult();
            int total = items.Count;
            for (int index = 0; index < total; index++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    result.Canceled = true;
                    break;
                }

                TextureCompressionBatchItem item = items[index];
                string displayName = item == null || string.IsNullOrEmpty(item.DisplayName)
                    ? (item == null ? "未知贴图" : Path.GetFileName(item.InputPath))
                    : item.DisplayName;
                var itemResult = new TextureCompressionBatchItemResult { Item = item };

                try
                {
                    if (item == null || string.IsNullOrEmpty(item.InputPath))
                        throw new ArgumentException("贴图路径不能为空。");

                    string outputPath = TextureCompressionCore.CreateOutputPath(
                        item.InputPath,
                        overwrite,
                        overwriteSource
                    );
                    itemResult.OutputPath = outputPath;
                    TextureCompressionRequest request = CreateRequest(
                        template,
                        item,
                        outputPath,
                        overwrite,
                        overwriteSource
                    );

                    int itemIndex = index;
                    Report(
                        progress,
                        itemIndex,
                        total,
                        displayName,
                        0f,
                        itemIndex / (float)total,
                        "准备压缩…"
                    );
                    var itemProgress = new Progress<TextureCompressionProgress>(value =>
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

        private static TextureCompressionRequest CreateRequest(
            TextureCompressionRequest template,
            TextureCompressionBatchItem item,
            string outputPath,
            bool overwrite,
            bool overwriteSource
        )
        {
            return new TextureCompressionRequest
            {
                InputPath = item.InputPath,
                OutputPath = outputPath,
                Overwrite = overwrite,
                OverwriteSource = overwriteSource,
                BackupSource = template.BackupSource,
                BackupDirectory = template.BackupDirectory,
                Mode = template.Mode,
                Level = template.Level,
                LossyQuality = template.LossyQuality,
                LossyQualityMin = template.LossyQualityMin,
                LossyQualityMax = template.LossyQualityMax,
            };
        }

        private static void Report(
            IProgress<TextureCompressionBatchProgress> progress,
            int index,
            int total,
            string displayName,
            float itemFraction,
            float overallFraction,
            string status
        )
        {
            progress?.Report(new TextureCompressionBatchProgress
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
