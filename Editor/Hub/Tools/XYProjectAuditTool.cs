using System;
using Framework.XYEditor.Audit;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    [XYTool(order: 1, tags: new[] { "体检", "Audit", "Prefab", "Rokid", "AI", "修复", "规范" })]
    public sealed class XYProjectAuditTool : XYUIToolkitToolBase<XYProjectAuditPanel>
    {
        public override string ToolName => "工程与点位体检";
        public override string Category => "AI";
        public override string Description => "一键运行 scene / prefab / rokid / project 体检，定位对象并复制 AI 修复上下文。";
        public override string DocumentPath => null;
        public override Texture2D Icon => EditorGUIUtility.FindTexture("d_FilterByType");

        protected override XYProjectAuditPanel CreatePanel(Action repaint)
            => new XYProjectAuditPanel(repaint);
    }
}
