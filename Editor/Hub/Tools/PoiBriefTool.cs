using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "文案", "AI", "点位", "资源" })]
    public sealed class PoiBriefTool : IXYUIToolkitTool
    {
        public string ToolName => "点位策划助手";
        public string Category => "Rokid";
        public string Description => "整理文案、点位节点和资源，复制给 AI。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("TextAsset Icon");
        private bool showPreview;
        public void OnEnable() { }
        public void OnDisable() { }
        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var draft = PoiBriefDraft.instance;
            if (draft.MigrateResources()) draft.Store();
            var root = new ScrollView();
            var general = XYUIToolkit.Card("点位与节点");
            root.Add(general);
            var copy = XYUIToolkit.PrimaryButton("复制完整 AI 输入", null);
            var preview = new TextField { multiline = true, isReadOnly = true };
            preview.AddToClassList("xy-multiline");
            preview.style.whiteSpace = WhiteSpace.Normal;
            preview.AddToClassList("xy-input");
            void Changed()
            {
                draft.Store();
                copy.text = "复制完整 AI 输入";
                copy.SetEnabled(!string.IsNullOrWhiteSpace(draft.script));
                if (showPreview) preview.SetValueWithoutNotify(draft.Build());
            }

            general.Add(RokidFields.Input("点位名称", draft.title, v => { draft.title = v; Changed(); }));
            var unresolved = XYUIToolkit.Card();
            var recordedPath = XYUIToolkit.Text("");
            unresolved.Add(recordedPath);
            void UpdateReference()
            {
                recordedPath.text = draft.root.path;
                unresolved.style.display = !draft.root.Resolve() && !string.IsNullOrEmpty(draft.root.path)
                    ? DisplayStyle.Flex : DisplayStyle.None;
            }
            general.Add(XYUIToolkit.CreateObjectField<GameObject>("点位根节点", draft.root.Resolve() as GameObject,
                v => { draft.root.Set(v); Changed(); UpdateReference(); }, true));
            unresolved.Add(XYUIToolkit.SecondaryButton("清除已记录路径", () => { draft.root.Set(null); Changed(); UpdateReference(); }));
            general.Add(unresolved);
            UpdateReference();
            general.Add(RokidFields.Check("附上节点树和绑定", draft.includeTree, v => { draft.includeTree = v; Changed(); }));

            var input = XYUIToolkit.Card("策划内容");
            root.Add(input);
            void LongField(VisualElement parent, string title, string value, Action<string> change, int height)
            {
                parent.Add(XYUIToolkit.Text(title));
                parent.Add(RokidFields.Input("", value, v => { change(v); Changed(); }, height));
            }
            LongField(input, "本次需求（AI 先出可编辑 HTML 审核稿，通过后执行）", draft.requirements, v => draft.requirements = v, 50);
            LongField(input, "策划原文", draft.script, v => draft.script = v, 110);
            var resources = XYUIToolkit.Card("资源路径（每行一条）");
            root.Add(resources);
            LongField(resources, "音频", draft.audioPaths, v => draft.audioPaths = v, 34);
            LongField(resources, "UI", draft.uiPaths, v => draft.uiPaths = v, 34);
            LongField(resources, "视频", draft.videoPaths, v => draft.videoPaths = v, 34);
            LongField(resources, "模板脚本", draft.templateScriptPaths, v => draft.templateScriptPaths = v, 34);
            if (!string.IsNullOrEmpty(draft.resourceNotes))
                LongField(resources, "旧草稿资源备注", draft.resourceNotes, v => draft.resourceNotes = v, 44);

            var output = XYUIToolkit.Card("AI 输入");
            root.Add(output);
            copy.clicked += () => { var full = draft.Build(); EditorGUIUtility.systemCopyBuffer = full;
                preview.SetValueWithoutNotify(full); copy.text = "已复制 · 再次复制完整输入"; };
            copy.SetEnabled(!string.IsNullOrWhiteSpace(draft.script));
            output.Add(copy);
            var fold = new Foldout { text = "查看完整输入", value = showPreview };
            fold.RegisterValueChangedCallback(e => {
                if (e.target != fold) return;
                showPreview = e.newValue;
                if (showPreview) preview.SetValueWithoutNotify(draft.Build());
            });
            fold.Add(XYUIToolkit.SecondaryButton("刷新工程信息", () => preview.SetValueWithoutNotify(draft.Build())));
            fold.Add(preview);
            output.Add(fold);
            if (showPreview) preview.SetValueWithoutNotify(draft.Build());
            return root;
        }
    }
}
