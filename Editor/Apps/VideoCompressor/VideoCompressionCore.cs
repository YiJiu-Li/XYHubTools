using System;
using System.Globalization;
using System.IO;

namespace Framework.XYEditor.VideoCompressor
{
    public enum VideoCodecKind
    {
        H264,
        H265,
    }

    public enum VideoFrameRate
    {
        Source,
        Fps24,
        Fps25,
        Fps30,
        Fps50,
        Fps60,
    }

    public enum VideoQuality
    {
        Default,
        High,
        Small,
    }

    public enum AudioCodecKind
    {
        Aac,
        Mp3,
    }

    public enum VideoResolutionLimit
    {
        Original,
        LongEdge1920,
        LongEdge1280,
        LongEdge854,
    }

    public static class VideoCompressionDefaults
    {
        public const VideoCodecKind Codec = VideoCodecKind.H264;
        public const VideoResolutionLimit Resolution = VideoResolutionLimit.LongEdge1280;
        public const VideoFrameRate FrameRate = VideoFrameRate.Fps24;
        public const VideoQuality Quality = VideoQuality.Default;
        public const AudioCodecKind AudioCodec = AudioCodecKind.Aac;
        public const int AudioSampleRate = 22050;
        public const int AudioBitRateKbps = 64;
        public const int AudioChannels = 2;
    }

    public sealed class VideoCompressionRequest
    {
        public string InputPath;
        public string OutputPath;
        public bool Overwrite;
        public bool OverwriteSource;
        public double DurationSeconds;
        public VideoCodecKind VideoCodec = VideoCompressionDefaults.Codec;
        public VideoResolutionLimit Resolution = VideoCompressionDefaults.Resolution;
        public VideoFrameRate FrameRate = VideoCompressionDefaults.FrameRate;
        public VideoQuality Quality = VideoCompressionDefaults.Quality;
        public AudioCodecKind AudioCodec = VideoCompressionDefaults.AudioCodec;
        public int AudioSampleRate = VideoCompressionDefaults.AudioSampleRate;
        public int AudioBitRateKbps = VideoCompressionDefaults.AudioBitRateKbps;
        public int AudioChannels = VideoCompressionDefaults.AudioChannels;
    }

    public struct VideoCompressionProgress
    {
        public float Fraction;
        public string Status;

        public VideoCompressionProgress(float fraction, string status)
        {
            Fraction = fraction;
            Status = status;
        }
    }

    public sealed class VideoCompressionResult
    {
        public string OutputPath;
        public long InputBytes;
        public long OutputBytes;

        /// <summary>输出文件不小于源文件时为 true（视频重编码可能变大，仅提示，不阻止写入）。</summary>
        public bool LargerThanInput;

        public string Note;
    }

    public static class VideoCompressionCore
    {
        public static string BuildArguments(
            VideoCompressionRequest request,
            string outputPathOverride = null
        )
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.InputPath))
                throw new ArgumentException("输入视频路径不能为空。", nameof(request));

            string outputPath = outputPathOverride ?? request.OutputPath;
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("输出视频路径不能为空。", nameof(request));
            if (request.AudioSampleRate <= 0)
                throw new ArgumentException("音频采样率必须大于 0。", nameof(request));
            if (request.AudioBitRateKbps <= 0)
                throw new ArgumentException("音频码率必须大于 0。", nameof(request));
            if (request.AudioChannels < 0 || request.AudioChannels > 2)
                throw new ArgumentException("音频声道数必须为 0、1 或 2。", nameof(request));

            var arguments =
                "-hide_banner -nostdin -loglevel error -nostats -n"
                + " -i " + Quote(request.InputPath)
                + " -map 0:v:0 -map 0:a:0? -map_metadata 0"
                + " -c:v " + GetVideoEncoder(request.VideoCodec)
                + " -preset medium -crf " + GetCrf(request.Quality)
                + " -pix_fmt yuv420p";

            string frameRate = GetFrameRate(request.FrameRate);
            if (!string.IsNullOrEmpty(frameRate))
                arguments += " -r " + frameRate;
            if (request.VideoCodec == VideoCodecKind.H265)
                arguments += " -tag:v hvc1";

            string scale = GetScaleFilter(request.Resolution);
            if (!string.IsNullOrEmpty(scale))
                arguments += " -vf " + Quote(scale);

            arguments += " -c:a " + GetAudioEncoder(request.AudioCodec)
                + " -b:a " + request.AudioBitRateKbps + "k"
                + " -ar " + request.AudioSampleRate;
            if (request.AudioChannels > 0)
                arguments += " -ac " + request.AudioChannels;

            return arguments
                + " -movflags +faststart -progress pipe:1 "
                + Quote(outputPath);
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
            if (overwriteSource)
            {
                if (!string.Equals(
                    Path.GetExtension(fullInputPath),
                    ".mp4",
                    StringComparison.OrdinalIgnoreCase
                ))
                {
                    throw new IOException("覆盖源文件仅支持 .mp4 视频。");
                }
                return fullInputPath;
            }

            string inputDirectory = Path.GetDirectoryName(fullInputPath);
            if (string.IsNullOrEmpty(inputDirectory))
                throw new IOException("无法确定源视频所在目录。");

            string outputDirectory = Path.Combine(inputDirectory, "Compressed");
            Directory.CreateDirectory(outputDirectory);

            string baseName = Path.GetFileNameWithoutExtension(fullInputPath) + ".compressed";
            string candidate = Path.Combine(outputDirectory, baseName + ".mp4");
            if (overwrite)
            {
                if (string.Equals(candidate, fullInputPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("输出路径不能等于源视频路径。");
                return candidate;
            }

            int suffix = 2;
            while (File.Exists(candidate) || File.Exists(GetPartialPath(candidate)))
            {
                candidate = Path.Combine(outputDirectory, baseName + "-" + suffix + ".mp4");
                suffix++;
            }

            return candidate;
        }

        public static string GetPartialPath(string outputPath) => outputPath + ".partial.mp4";

        public static bool TryParseProgress(
            string line,
            double durationSeconds,
            out float fraction,
            out double processedSeconds
        )
        {
            fraction = 0f;
            processedSeconds = 0d;
            const string prefix = "out_time_us=";
            if (line == null || !line.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            string value = line.Substring(prefix.Length);
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long microseconds))
                return false;

            processedSeconds = Math.Max(0d, microseconds / 1000000d);
            if (durationSeconds > 0d && !double.IsNaN(durationSeconds) && !double.IsInfinity(durationSeconds))
                fraction = (float)Math.Min(0.99d, Math.Max(0d, processedSeconds / durationSeconds));

            return true;
        }

        private static string GetVideoEncoder(VideoCodecKind codec) =>
            codec == VideoCodecKind.H265 ? "libx265" : "libx264";

        private static string GetAudioEncoder(AudioCodecKind codec) =>
            codec == AudioCodecKind.Mp3 ? "libmp3lame" : "aac";

        private static string GetCrf(VideoQuality quality)
        {
            switch (quality)
            {
                case VideoQuality.High:
                    return "20";
                case VideoQuality.Small:
                    return "26";
                default:
                    return "23";
            }
        }

        private static string GetFrameRate(VideoFrameRate frameRate)
        {
            switch (frameRate)
            {
                case VideoFrameRate.Fps24:
                    return "24";
                case VideoFrameRate.Fps25:
                    return "25";
                case VideoFrameRate.Fps30:
                    return "30";
                case VideoFrameRate.Fps50:
                    return "50";
                case VideoFrameRate.Fps60:
                    return "60";
                default:
                    return null;
            }
        }

        private static string GetScaleFilter(VideoResolutionLimit resolution)
        {
            int longEdge;
            switch (resolution)
            {
                case VideoResolutionLimit.LongEdge1920:
                    longEdge = 1920;
                    break;
                case VideoResolutionLimit.LongEdge1280:
                    longEdge = 1280;
                    break;
                case VideoResolutionLimit.LongEdge854:
                    longEdge = 854;
                    break;
                default:
                    return null;
            }

            return "scale=w='min(iw," + longEdge + ")':h='min(ih," + longEdge
                + ")':force_original_aspect_ratio=decrease:force_divisible_by=2";
        }

        private static string Quote(string argument)
        {
            if (argument.IndexOf('"') >= 0)
                throw new ArgumentException("路径或参数不能包含双引号。", nameof(argument));
            return "\"" + argument + "\"";
        }
    }
}
