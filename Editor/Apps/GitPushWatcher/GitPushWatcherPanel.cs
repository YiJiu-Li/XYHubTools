// Git 推送监听：UI 只读取服务状态；实际命令仍由既有服务执行。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.GitPushWatcher
{
    public class GitPushWatcherPanel : IXYUIToolkitPanel
    {
        private readonly List<(DateTime time, string text, GitPushWatcherService.LogLevel level)> logs = new();
        private int revision;
        private bool showAll;

        public void Init()
        {
            GitPushWatcherService.OnTick += OnTick;
            GitPushWatcherService.OnLog += OnLog;
        }
        public void Cleanup()
        {
            GitPushWatcherService.OnTick -= OnTick;
            GitPushWatcherService.OnLog -= OnLog;
        }
        private void OnTick(GitStatusSnapshot _) => revision++;
        private void OnLog(string text, GitPushWatcherService.LogLevel level)
        {
            logs.Add((DateTime.Now, text, level));
            if (logs.Count > 100) logs.RemoveAt(0);
            revision++;
        }
        private static string Abbrev(string hash) => string.IsNullOrEmpty(hash) ? "—" : hash.Substring(0, Math.Min(7, hash.Length));
        private static VisualElement Actions(VisualElement parent)
        {
            var row = XYUIToolkit.Row(); row.style.flexWrap = Wrap.Wrap; parent.Add(row); return row;
        }

        public VisualElement CreateGUI()
        {
            var root = XYUIToolkit.CreateRoot();
            var page = new ScrollView(); root.Add(page);
            var state = XYUIToolkit.Card("当前状态"); page.Add(state);
            state.Add(XYUIToolkit.Text($"当前工程：{GitPushWatcherSettings.ProjectName}"));
            var scope = XYUIToolkit.Text($"隔离标识：{GitPushWatcherSettings.ProjectHash}");
            scope.tooltip = GitPushWatcherSettings.ProjectRoot; state.Add(scope);
            var source = XYUIToolkit.StatusBadge(""); state.Add(source);
            var paths = new TextField("实际仓库根目录") { isReadOnly = true }; state.Add(paths);
            var dotGit = new TextField(".git 路径") { isReadOnly = true }; state.Add(dotGit);
            var configRepo = new TextField("手动仓库路径") { isDelayed = true };
            void Repo(string path)
            {
                GitPushWatcherSettings.RepoPathOverride = path;
                configRepo.SetValueWithoutNotify(GitPushWatcherSettings.RepoPathOverride);
                GitPushWatcherService.RefreshPaths(); revision++;
            }
            void Browse(bool gitOnly)
            {
                string path = EditorUtility.OpenFolderPanel(gitOnly ? "选择 .git 目录" : "选择仓库根目录",
                    string.IsNullOrEmpty(configRepo.value) ? Application.dataPath : configRepo.value, "");
                if (string.IsNullOrEmpty(path)) return;
                if (gitOnly && !string.Equals(Path.GetFileName(path), ".git", StringComparison.Ordinal))
                {
                    EditorUtility.DisplayDialog("路径无效", "请选择名为 .git 的目录，或改用「浏览仓库根目录」。", "确定"); return;
                }
                Repo(path);
            }
            var pathActions = Actions(state);
            pathActions.Add(XYUIToolkit.SecondaryButton("重新检测", () => { GitPushWatcherService.RefreshPaths(); revision++; }));
            var restore = XYUIToolkit.SecondaryButton("恢复自动检测本工程", () => Repo(""));
            pathActions.Add(restore);
            var fix = XYUIToolkit.Card();
            var hint = XYUIToolkit.HelpBox("", HelpBoxMessageType.Warning); fix.Add(hint);
            var fixRow = Actions(fix);
            fixRow.Add(XYUIToolkit.SecondaryButton("浏览仓库根目录", () => Browse(false)));
            fixRow.Add(XYUIToolkit.SecondaryButton("浏览 .git 目录", () => Browse(true))); state.Add(fix);
            var snapshot = new VisualElement(); state.Add(snapshot);
            var control = XYUIToolkit.Card("监听控制"); page.Add(control);
            var enabled = new Toggle("启用监听"); control.Add(enabled);
            enabled.RegisterValueChangedCallback(e => { GitPushWatcherSettings.Enabled = e.newValue; });
            var buttons = Actions(control);
            var fetch = XYUIToolkit.PrimaryButton("立即 fetch", GitPushWatcherService.FetchAsync);
            var check = XYUIToolkit.SecondaryButton("立即检查", GitPushWatcherService.CheckAsync);
            var busy = XYUIToolkit.StatusBadge("");
            buttons.Add(fetch); buttons.Add(check); buttons.Add(busy);

            Foldout Section(string title)
            {
                var card = XYUIToolkit.Card(); var f = new Foldout { text = title, value = true };
                card.Add(f); page.Add(card); return f;
            }
            var settings = Section("设置");
            var interval = new IntegerField("轮询间隔（秒）") { isDelayed = true, tooltip = "10–3600 秒，建议 60 秒" };
            interval.RegisterValueChangedCallback(e => { GitPushWatcherSettings.IntervalSec = e.newValue; interval.SetValueWithoutNotify(GitPushWatcherSettings.IntervalSec); });
            settings.Add(interval);
            var remote = new TextField("远程名") { isDelayed = true, tooltip = "默认 origin" };
            remote.RegisterValueChangedCallback(e => { GitPushWatcherSettings.Remote = e.newValue; remote.SetValueWithoutNotify(GitPushWatcherSettings.Remote); });
            settings.Add(remote);
            var branch = new TextField("追踪分支") { isDelayed = true, tooltip = "留空跟随当前 HEAD" };
            branch.RegisterValueChangedCallback(e => { GitPushWatcherSettings.Branch = e.newValue; GitPushWatcherSettings.ResetSeenState(); });
            settings.Add(branch);
            var auto = new Toggle("自动 fetch"); auto.RegisterValueChangedCallback(e => GitPushWatcherSettings.AutoFetch = e.newValue); settings.Add(auto);
            var style = new EnumField("通知方式", GitPushWatcherSettings.NotifyStyle);
            style.RegisterValueChangedCallback(e => GitPushWatcherSettings.NotifyStyle = (NotifyStyle)e.newValue); settings.Add(style);
            var dismiss = new IntegerField("通知停留（秒）") { isDelayed = true, tooltip = "0 = 不自动消失" };
            dismiss.RegisterValueChangedCallback(e => { GitPushWatcherSettings.NotifyAutoDismissSec = e.newValue; dismiss.SetValueWithoutNotify(GitPushWatcherSettings.NotifyAutoDismissSec); }); settings.Add(dismiss);
            configRepo.RegisterValueChangedCallback(e => Repo(e.newValue));
            settings.Add(configRepo);
            var preset = Actions(settings);
            preset.Add(XYUIToolkit.SecondaryButton("浏览仓库根目录", () => Browse(false)));
            settings.Add(XYUIToolkit.Text("留空自动检测本工程的 .git；若工程根无仓库，则在 Assets 内查找唯一仓库。"));
            void LoadSettings()
            {
                interval.SetValueWithoutNotify(GitPushWatcherSettings.IntervalSec);
                remote.SetValueWithoutNotify(GitPushWatcherSettings.Remote);
                branch.SetValueWithoutNotify(GitPushWatcherSettings.Branch);
                auto.SetValueWithoutNotify(GitPushWatcherSettings.AutoFetch);
                style.SetValueWithoutNotify(GitPushWatcherSettings.NotifyStyle);
                dismiss.SetValueWithoutNotify(GitPushWatcherSettings.NotifyAutoDismissSec);
                configRepo.SetValueWithoutNotify(GitPushWatcherSettings.RepoPathOverride);
            }
            var settingsActions = Actions(settings);
            settingsActions.Add(XYUIToolkit.SecondaryButton("重置 last-seen", GitPushWatcherSettings.ResetSeenState));
            settingsActions.Add(XYUIToolkit.SecondaryButton("测试通知", () => GitPushWatcherNotifier.ShowEvent(new PushEvent {
                IsPreview = true, RepoRoot = GitPushWatcherService.ResolvedRepoRoot,
                Branch = "main", Remote = "origin", RemoteHash = "deadbeef1234567", LocalHash = "cafebabe0000000",
                CommitCount = 3, DetectedAt = DateTime.Now, Summary = "abc1234 测试通知\ndef5678 Add feature\nghi9012 Fix bug"
            })));
            settingsActions.Add(XYUIToolkit.DangerButton("重置本工程设置", () => {
                if (!EditorUtility.DisplayDialog("重置本工程 Git 监听",
                    $"仅重置「{GitPushWatcherSettings.ProjectName}」的监听设置与已读记录，并恢复自动检测。其他工程不受影响。", "重置", "取消")) return;
                GitPushWatcherSettings.ResetAll(); GitPushWatcherService.RefreshPaths(); LoadSettings(); revision++;
            }));
            LoadSettings();
            var history = Section("推送历史");
            history.Add(XYUIToolkit.SecondaryButton("清空历史", () => { GitPushWatcherService.ClearHistory(); revision++; }));
            var entries = new VisualElement(); history.Add(entries);
            var expand = XYUIToolkit.SecondaryButton("展开全部", () => { showAll = !showAll; revision++; });
            history.Add(expand);
            var log = Section("操作日志");
            log.Add(XYUIToolkit.Text("保留最近 100 条，显示最新 30 条。"));
            log.Add(XYUIToolkit.SecondaryButton("清空日志", () => { logs.Clear(); revision++; }));
            var lines = new VisualElement(); log.Add(lines);
            int seen = -1;
            void Sync()
            {
                bool running = GitPushWatcherService.IsBusy;
                enabled.SetValueWithoutNotify(GitPushWatcherSettings.Enabled);
                fetch.SetEnabled(!running); check.SetEnabled(!running);
                busy.text = running ? "正在执行 Git 命令" : "空闲";
                if (seen == revision) return;
                seen = revision;
                var dir = GitPushWatcherService.ResolvedGitDir;
                bool manual = !string.IsNullOrEmpty(GitPushWatcherSettings.RepoPathOverride);
                source.text = manual ? "手动覆盖" : "自动检测本工程";
                restore.SetEnabled(manual);
                string actual = GitPushWatcherService.ResolvedRepoRoot;
                paths.tooltip = actual;
                paths.SetValueWithoutNotify(string.IsNullOrEmpty(actual) ? "未找到仓库" : actual);
                dotGit.tooltip = dir;
                dotGit.SetValueWithoutNotify(string.IsNullOrEmpty(dir) ? "—" : dir);
                hint.text = GitPushWatcherService.PathHint;
                fix.style.display = string.IsNullOrEmpty(dir) ? DisplayStyle.Flex : DisplayStyle.None;
                var snap = GitPushWatcherService.LastSnapshot;
                snapshot.Clear();
                if (!string.IsNullOrEmpty(GitPushWatcherService.LastError)) snapshot.Add(XYUIToolkit.HelpBox(GitPushWatcherService.LastError, HelpBoxMessageType.Error));
                if (!string.IsNullOrEmpty(dir))
                {
                    if (snap == null) snapshot.Add(XYUIToolkit.StatusBadge("等待首次检查"));
                    else
                    {
                        string status = snap.InSync ? "与远程同步" : snap.IsBehind && snap.IsAhead ? $"分叉：领先 {snap.Ahead}，落后 {snap.Behind}" :
                            snap.IsBehind ? $"落后 {snap.Behind} 个提交" : snap.IsAhead ? $"领先 {snap.Ahead} 个提交" : "未知";
                        snapshot.Add(XYUIToolkit.StatusBadge(status, snap.InSync ? "success" : "warning"));
                        snapshot.Add(XYUIToolkit.Text($"分支 {snap.Branch} · 远程 {snap.Remote}\n本地 {Abbrev(snap.LocalHash)} · 远程 {Abbrev(snap.RemoteHash)}\n上次 fetch：{snap.LastFetchTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—"}"));
                    }
                }
                var events = GitPushWatcherService.History;
                history.text = $"推送历史（{events.Count}）"; entries.Clear();
                if (events.Count == 0) entries.Add(XYUIToolkit.EmptyState("暂无推送记录"));
                foreach (var item in events.Take(showAll ? events.Count : 10))
                {
                    var card = XYUIToolkit.Card($"{item.Remote}/{item.Branch} · +{item.CommitCount} commit");
                    card.Add(XYUIToolkit.Text($"{item.DetectedAt:yyyy-MM-dd HH:mm:ss}  ·  {item.ShortHash}"));
                    if (!string.IsNullOrWhiteSpace(item.Summary))
                    {
                        var summary = item.Summary.Split('\n');
                        card.Add(XYUIToolkit.Text(string.Join("\n", summary.Take(5)) + (summary.Length > 5 ? $"\n… 还有 {summary.Length - 5} 条" : "")));
                    }
                    card.Add(XYUIToolkit.MiniButton("重新显示通知", () => GitPushWatcherNotifier.ShowEvent(item))); entries.Add(card);
                }
                expand.style.display = events.Count > 10 ? DisplayStyle.Flex : DisplayStyle.None;
                expand.text = showAll ? "收起" : $"展开其余 {Math.Max(0,events.Count - 10)} 条";
                log.text = $"操作日志（{logs.Count}）"; lines.Clear();
                if (logs.Count == 0) lines.Add(XYUIToolkit.EmptyState("暂无日志"));
                foreach (var item in logs.Skip(Math.Max(0, logs.Count - 30)))
                    lines.Add(XYUIToolkit.Text($"[{item.time:HH:mm:ss}] [{item.level}] {item.text}"));
            }
            Sync(); root.schedule.Execute(Sync).Every(250); return root;
        }
    }
}
