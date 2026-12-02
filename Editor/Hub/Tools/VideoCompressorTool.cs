using System;
using Framework.XYEditor.VideoCompressor;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    public sealed class VideoCompressorTool : XYEditorToolBase<VideoCompressorPanel>
    {
        public override string ToolName => "视频压缩";
        public override string Category => "项目工具";
        public override string Description =>
            "将项目 VideoClip 单个或批量压缩为 MP4，支持覆盖已有输出或源文件，内置 Windows FFmpeg";
        public override string DocumentPath =>
            "Assets/XYHubTools/Editor/Apps/VideoCompressor/README.md";
        public override Texture2D Icon => EditorGUIUtility.FindTexture("VideoClip Icon");

        protected override VideoCompressorPanel CreatePanel(Action repaint) =>
            new VideoCompressorPanel(repaint);
    }
}
