using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.GitPushWatcher
{
    // Read-only non-modal notification: never fetch, pull or merge from this window.
    internal class GitPushWatcherNotifier : EditorWindow
    {
        const float Width = 420f;
        static GitPushWatcherNotifier s_current;
        PushEvent _event;
        string _project, _repo;
        double _shownAt;

        public static void ShowEvent(PushEvent evt)
        {
            if (evt == null || GitPushWatcherSettings.NotifyStyle == NotifyStyle.LogOnly) return;
            bool open = s_current != null;
            var win = open ? s_current : CreateInstance<GitPushWatcherNotifier>();
            win._event = evt;
            win._shownAt = EditorApplication.timeSinceStartup;
            win._project = GitPushWatcherSettings.ProjectName;
            win._repo = string.IsNullOrEmpty(evt.RepoRoot) ? GitPushWatcherService.ResolvedRepoRoot : evt.RepoRoot;
            win.titleContent = new GUIContent("Git 推送通知");
            if (!open)
            {
                s_current = win;
                win.minSize = new Vector2(320, 230);
                win.maxSize = new Vector2(850, 850);
                var main = EditorGUIUtility.GetMainWindowPosition();
                float h = Mathf.Clamp(240 + 62 * Mathf.Min(evt.CommitCount, 5), 320, 550);
                win.position = new Rect(Mathf.Max(main.x, main.xMax - Width - 12), main.y + 42, Width, h);
                win.ShowUtility();
            }
            else { win.CreateGUI(); win.Focus(); }
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            if (_event == null) { rootVisualElement.schedule.Execute(() => { if (this && _event == null) Close(); }); return; }
            var root = XYUIToolkit.CreateRoot();
            root.focusable = true;
            rootVisualElement.Add(root);
            root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.Escape) return;
                e.StopPropagation();
                Close();
            }, TrickleDown.TrickleDown);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.style.minHeight = 0;
            scroll.contentContainer.AddToClassList("xy-panel-padding");
            root.Add(scroll);
            var context = XYUIToolkit.Card();
            scroll.Add(context);
            context.Add(XYUIToolkit.Text("检测到远程推送 · " + _project, "xy-notice-title"));
            context.Add(XYUIToolkit.Text("仓库：" + (string.IsNullOrEmpty(_repo) ? "未解析" : _repo)));
            context.Add(XYUIToolkit.Text("分支：" + _event.Remote + "/" + _event.Branch));
            context.Add(XYUIToolkit.Text($"领先本地 {_event.CommitCount} 个提交 · {_event.ShortHash}", "xy-description"));
            context.Add(XYUIToolkit.Text("检出时间：" + _event.DetectedAt.ToString("yyyy-MM-dd HH:mm:ss")
                + (string.IsNullOrEmpty(_event.PrimaryAuthor) ? "" : " · " + _event.PrimaryAuthor), "xy-description"));

            if (_event.Commits != null && _event.Commits.Count != 0)
            {
                var list = XYUIToolkit.Card("提交记录");
                scroll.Add(list);
                for (int i = 0; i < _event.Commits.Count; i++)
                {
                    var c = _event.Commits[i];
                    if (i > 0) list.Add(XYUIToolkit.Divider());
                    list.Add(XYUIToolkit.Text(c.Subject ?? ""));
                    list.Add(XYUIToolkit.Text(c.ShortHash + " · " + c.DisplayTime + " · " + c.DisplayAuthor
                        + (string.IsNullOrEmpty(c.AuthorEmail) ? "" : " <" + c.AuthorEmail + ">"), "xy-description"));
                }
                if (_event.CommitCount > _event.Commits.Count)
                    list.Add(XYUIToolkit.Text($"还有 {_event.CommitCount - _event.Commits.Count} 个提交未显示。", "xy-description"));
            }
            else if (!string.IsNullOrWhiteSpace(_event.Summary))
            {
                var details = XYUIToolkit.Card("提交摘要");
                details.Add(XYUIToolkit.Text(_event.Summary));
                scroll.Add(details);
            }
            else scroll.Add(XYUIToolkit.EmptyState("没有可显示的提交摘要"));
            var footer = XYUIToolkit.Row();
            footer.AddToClassList("xy-notice-footer");
            footer.Add(XYUIToolkit.SecondaryButton("稍后处理", Close));
            footer.Add(XYUIToolkit.PrimaryButton("知道了", () => { GitPushWatcherService.Acknowledge(_event); Close(); }));
            root.Add(footer);
            root.Focus();
            // Retained timers run without mouse movement or repaint; no polling OnGUI.
            root.schedule.Execute(() =>
            {
                int seconds = GitPushWatcherSettings.NotifyAutoDismissSec;
                if (seconds > 0 && EditorApplication.timeSinceStartup - _shownAt >= seconds) Close();
            }).Every(250);
        }

        void OnDisable() { if (s_current == this) s_current = null; }
    }
}
