using System;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "文案", "AI", "点位", "资源" })]
    public sealed class PoiBriefTool : IXYEditorTool
    {
        public string ToolName => "点位策划助手";
        public string Category => "Rokid";
        public string Description => "整理文案、点位节点和资源，复制给 AI。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("TextAsset Icon");
        private Vector2 scroll, previewScroll;
        private bool showPreview, copied;
        private string preview;
        public void OnEnable() { preview = null; copied = false; }
        public void OnDisable() { }

        public void OnGUI(Rect rect)
        {
            var draft = PoiBriefDraft.instance;
            if (draft.MigrateResources()) draft.Store();
            GUILayout.BeginArea(rect);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUI.BeginChangeCheck();
            draft.title = EditorGUILayout.TextField("点位名称", draft.title);
            DrawReference("点位根节点", draft.root, typeof(GameObject));
            draft.includeTree = EditorGUILayout.Toggle("附上节点树和绑定", draft.includeTree);
            EditorGUILayout.LabelField("本次需求（AI 先出可编辑 HTML 审核稿，通过后执行）", EditorStyles.boldLabel);
            draft.requirements = EditorGUILayout.TextArea(draft.requirements ?? "", EditorStyles.textArea, GUILayout.MinHeight(48));
            EditorGUILayout.LabelField("策划原文", EditorStyles.boldLabel);
            draft.script = EditorGUILayout.TextArea(draft.script ?? "", EditorStyles.textArea, GUILayout.MinHeight(110));
            EditorGUILayout.LabelField("资源路径（每行一条）", EditorStyles.boldLabel);
            draft.audioPaths = DrawPaths("音频", draft.audioPaths);
            draft.uiPaths = DrawPaths("UI", draft.uiPaths);
            draft.videoPaths = DrawPaths("视频", draft.videoPaths);
            draft.templateScriptPaths = DrawPaths("模板脚本", draft.templateScriptPaths);
            if (!string.IsNullOrEmpty(draft.resourceNotes))
            {
                EditorGUILayout.LabelField("旧草稿资源备注", EditorStyles.boldLabel);
                draft.resourceNotes = EditorGUILayout.TextArea(draft.resourceNotes, EditorStyles.textArea, GUILayout.MinHeight(44));
            }
            if (EditorGUI.EndChangeCheck())
            {
                draft.Store();
                preview = null;
                copied = false;
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(draft.script)))
            {
                if (GUILayout.Button(copied ? "已复制 · 再次复制完整输入" : "复制完整 AI 输入", GUILayout.Height(28)))
                {
                    CopyBrief(draft);
                }
            }
            showPreview = EditorGUILayout.Foldout(showPreview, "查看完整输入", true);
            if (showPreview)
            {
                if (GUILayout.Button("刷新工程信息") || preview == null) preview = draft.Build();
                previewScroll = EditorGUILayout.BeginScrollView(previewScroll, GUILayout.Height(180));
                EditorGUILayout.SelectableLabel(preview, EditorStyles.wordWrappedLabel,
                    GUILayout.Height(EditorStyles.wordWrappedLabel.CalcHeight(new GUIContent(preview), Mathf.Max(80, rect.width - 48))));
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void CopyBrief(PoiBriefDraft draft)
        {
            preview = draft.Build();
            EditorGUIUtility.systemCopyBuffer = preview;
            copied = true;
        }

        private static string DrawPaths(string label, string paths)
        {
            EditorGUILayout.LabelField(label);
            return EditorGUILayout.TextArea(paths ?? "", EditorStyles.textArea, GUILayout.MinHeight(34));
        }

        private static void DrawReference(string label, BriefReference reference, Type type)
        {
            var current = reference.Resolve();
            var next = EditorGUILayout.ObjectField(label, current, type, true);
            if (current != next) reference.Set(next);
            if (!current && !next && !string.IsNullOrEmpty(reference.path))
            {
                EditorGUILayout.LabelField(reference.path, EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("清除已记录路径")) { reference.Set(null); GUI.changed = true; }
            }
        }
    }
}
