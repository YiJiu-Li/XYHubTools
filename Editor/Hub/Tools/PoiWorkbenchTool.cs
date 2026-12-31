using System;
using Framework.XYEditor.RokidPoi;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    [XYTool(order: 1, tags: new[] { "Rokid", "点位", "脚手架", "交付", "自检", "Prefab" })]
    public sealed class PoiWorkbenchTool : XYUIToolkitToolBase<PoiWorkbenchPanel>
    {
        public override string ToolName => "Rokid 点位工作台";
        public override string Category => "Rokid";
        public override string Description => "一键生成标准点位目录与预建 Prefab，并运行规范 + 资产预算交付自检。";
        public override string DocumentPath => null;
        public override Texture2D Icon => EditorGUIUtility.FindTexture("Prefab Icon");

        protected override PoiWorkbenchPanel CreatePanel(Action repaint)
            => new PoiWorkbenchPanel(repaint);
    }
}
