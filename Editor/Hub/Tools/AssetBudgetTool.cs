using System;
using Framework.XYEditor.AssetPipeline;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    [XYTool(order: 10, tags: new[] { "资产预算", "贴图压缩", "视频压缩", "模型材质", "超标", "批处理" })]
    public sealed class AssetBudgetTool : XYUIToolkitToolBase<AssetBudgetPanel>
    {
        public override string ToolName => "资产预算与批处理";
        public override string Category => "资源";
        public override string Description => "扫描贴图/视频/模型材质超标资源，并一键派发压缩或材质提取批处理。";
        public override string DocumentPath => null;
        public override Texture2D Icon => EditorGUIUtility.FindTexture("d_Profiler.Memory");

        protected override AssetBudgetPanel CreatePanel(Action repaint)
            => new AssetBudgetPanel(repaint);
    }
}
