using System;
using Framework.XYEditor.TextureCompressor;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    public sealed class TextureCompressorTool : XYEditorToolBase<TextureCompressorPanel>
    {
        public override string ToolName => "贴图压缩";
        public override string Category => "项目工具";
        public override string Description =>
            "将项目 PNG / JPG / TGA / TIFF / BMP 贴图批量压缩，支持无损与有损、原图对比、仅写入更小且有效的结果，内置 Windows oxipng、pngquant、jpegoptim、FFmpeg";
        public override string DocumentPath =>
            "Assets/XYHubTools/Editor/Apps/TextureCompressor/README.md";
        public override Texture2D Icon => EditorGUIUtility.FindTexture("Texture2D Icon");

        protected override TextureCompressorPanel CreatePanel(Action repaint) =>
            new TextureCompressorPanel(repaint);
    }
}
