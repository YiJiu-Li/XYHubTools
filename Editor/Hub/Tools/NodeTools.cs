using System.Linq;
using Framework.XYEditor;
using UnityEngine.UIElements;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    [XYTool(tags: new[] { "AI", "Hierarchy", "Transform", "点位", "路径" })]
    public sealed class NodeTools : IXYUIToolkitTool
    {
        public string ToolName => "节点路径与点位调整";
        public string Category => "Rokid";
        public string Description => "复制节点位置给 AI，在 Transform 检查器调整点位。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("Transform Icon");
        public void OnEnable() { }
        public void OnDisable() { }
        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var root = new ScrollView();
            var paths = XYUIToolkit.Card("节点路径");
            paths.Add(XYUIToolkit.HelpBox("在 Hierarchy 中选中一个或多个节点，右键选择「XY Tools > 导出节点路径」。每个节点复制一行，包含所属场景或 Prefab 路径和完整层级路径。把策划发给 AI 时，可右键点位根节点，选择「XY Tools > 复制点位上下文给 AI」，再在末尾贴入策划原文。"));
            root.Add(paths);
            var adjust = XYUIToolkit.Card("调整点位");
            adjust.Add(XYUIToolkit.Text("在 Transform 检查器中，Copy 复制源点位。选择目标后用 PPos 粘贴位置、PRot 粘贴旋转。Local / Global 切换坐标系。"));
            root.Add(adjust);
            root.Add(YZJ.PlayTransformKeeper.BuildRetainedView());
            return root;
        }
    }
}

namespace YZJ
{
    internal static partial class PlayTransformKeeper
    {
        internal static VisualElement BuildRetainedView()
        {
            var card = XYUIToolkit.Card("保留运行时点位");
            var list = new VisualElement();
            card.Add(list);
            var play = EditorApplication.isPlaying;
            Entry[] shown = null;
            Button capture = null;
            Toggle rotation = null, scale = null;
            Label count = null;
            void Sync()
            {
                bool nowPlaying = EditorApplication.isPlaying;
                if (shown == null || nowPlaying != play || !queue.entries.SequenceEqual(shown))
                {
                    play = nowPlaying;
                    shown = queue.entries.ToArray();
                    list.Clear();
                    if (play)
                    {
                        rotation = RokidFields.Check("同时保留旋转", SessionState.GetBool(Prefix + "rotation", false),
                            v => SessionState.SetBool(Prefix + "rotation", v));
                        scale = RokidFields.Check("同时保留缩放", SessionState.GetBool(Prefix + "scale", false),
                            v => SessionState.SetBool(Prefix + "scale", v));
                        list.Add(rotation);
                        list.Add(scale);
                        capture = XYUIToolkit.PrimaryButton("", () => {
                            Capture(Selection.gameObjects.Select(g => g.transform), rotation.value, scale.value);
                            Sync();
                        });
                        list.Add(capture);
                        count = XYUIToolkit.StatusBadge("");
                        list.Add(count);
                    }
                    else
                    {
                        if (shown.Length == 0)
                            list.Add(XYUIToolkit.EmptyState("还没有待应用的点位", "运行时可多选并分批记录，停止后应用到原场景对象。"));
                        else
                            list.Add(XYUIToolkit.HelpBox("请选择场景或 Prefab 编辑模式中的目标。位置按目标父节点的本地坐标应用。"));
                        foreach (var item in shown)
                        {
                            var row = XYUIToolkit.Card("待应用：" + item.label);
                            list.Add(row);
                            row.Add(XYUIToolkit.Text("本地位置 " + item.position.ToString("G6")));
                            targets.TryGetValue(item.key, out var selected);
                            var apply = XYUIToolkit.PrimaryButton("应用到指定目标", () => {
                                if (targets.TryGetValue(item.key, out var t) && t && !EditorUtility.IsPersistent(t))
                                    ApplyPending(item, t);
                                Sync();
                            });
                            var target = XYUIToolkit.CreateObjectField<Transform>("编辑目标", selected, t => {
                                targets[item.key] = t; apply.SetEnabled(t && !EditorUtility.IsPersistent(t));
                            }, true);
                            row.Add(target);
                            apply.SetEnabled(selected && !EditorUtility.IsPersistent(selected));
                            row.Add(apply);
                            row.Add(XYUIToolkit.DangerButton("丢弃此记录", () => { Remove(item); Sync(); }));
                        }
                    }
                }
                if (play)
                {
                    var valid = Selection.gameObjects.Count(g => g && !EditorUtility.IsPersistent(g) && g.scene.IsValid());
                    capture.text = "保留所选本地位置（" + valid + "）";
                    capture.SetEnabled(valid > 0);
                    rotation.SetValueWithoutNotify(SessionState.GetBool(Prefix + "rotation", false));
                    scale.SetValueWithoutNotify(SessionState.GetBool(Prefix + "scale", false));
                    count.text = "已记录 " + queue.entries.Count + " 个点位";
                }
            }
            Sync();
            card.schedule.Execute(Sync).Every(350);
            return card;
        }
    }
}
