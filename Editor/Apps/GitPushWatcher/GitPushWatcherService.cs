// =======================================================================
//  GitPushWatcherService — 后台轮询 + git 命令执行
//  通过 EditorApplication.update 驱动定时器；通过 FileSystemWatcher
//  监听 .git 目录变化（其它工具 fetch 时可即时响应）。
//  所有 git 命令都用 Process 异步执行，CreateNoWindow=true 不闪控制台。
// =======================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Framework.XYEditor.GitPushWatcher
{
    /// <summary>
    /// Git 推送监听服务。单例，整个 Editor 会话共享。
    /// 事件驱动模型：
    ///   OnTick          — 每次 fetch / 检查完成后触发
    ///   OnPushDetected  — 发现新推送时触发
    ///   OnLog           — 日志消息（用于面板显示）
    /// </summary>
    public static class GitPushWatcherService
    {
        // ── 事件 ──────────────────────────────────────────────────────────
        public static event Action<GitStatusSnapshot> OnTick;
        public static event Action<PushEvent> OnPushDetected;
        public static event Action<string, LogLevel> OnLog;

        public enum LogLevel { Info, Warn, Error }

        // ── 状态 ──────────────────────────────────────────────────────────
        private static double s_nextCheckTime;
        private static volatile bool s_isFetching;
        // FileSystemWatcher 回调在后台线程触发，只置标志位，由主线程消费
        private static volatile bool s_pendingRecheck;
        private static FileSystemWatcher s_fsWatcher;
        private static string s_watchedGitDir;
        private static readonly object s_lock = new object();
        private static readonly Queue<Action> s_mainThreadActions = new Queue<Action>();

        public static GitStatusSnapshot LastSnapshot { get; private set; }
        public static string LastError { get; private set; }
        public static DateTime? LastFetchTime { get; private set; }
        public static bool IsBusy => s_isFetching;

        // 通知历史（最近 50 条）
        private const int MAX_HISTORY = 50;
        private static readonly List<PushEvent> s_history = new List<PushEvent>();
        public static IReadOnlyList<PushEvent> History => s_history;

        // ── 解析缓存 ──────────────────────────────────────────────────────
        private static string s_cachedRepoRoot = "";
        private static string s_cachedGitDir = "";
        private static bool s_pathsResolved;
        private static int s_repoRevision;
        public static string PathHint { get; private set; }

        /// <summary>解析后的仓库根目录（可能为空字符串表示未找到）</summary>
        public static string ResolvedRepoRoot
        {
            get { EnsurePathsResolved(); return s_cachedRepoRoot ?? ""; }
        }

        /// <summary>解析后的 .git 目录 / .git 文件路径（空字符串表示未找到）</summary>
        public static string ResolvedGitDir
        {
            get { EnsurePathsResolved(); return s_cachedGitDir ?? ""; }
        }

        /// <summary>手动触发一次路径解析并刷新缓存。修改 override 后调用。</summary>
        public static void RefreshPaths()
        {
            string old = s_cachedRepoRoot;
            s_pathsResolved = false;
            ResetFileSystemWatcher();
            EnsurePathsResolved();
            if (!string.Equals(old, s_cachedRepoRoot, GitPushWatcherSettings.PathComparison))
            {
                // 先前仓库的异步回调、历史和已读标记不能写到新目标。
                s_repoRevision++;
                s_pendingRecheck = false;
                LastSnapshot = null;
                LastFetchTime = null;
                LastError = null;
                ClearHistory();
                GitPushWatcherSettings.ResetSeenState();
            }
            TryAttachFileSystemWatcher();
        }

        // ── 初始化 / 反初始化 ────────────────────────────────────────────
        [InitializeOnLoadMethod]
        private static void Init()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
            s_nextCheckTime = EditorApplication.timeSinceStartup + 3.0;

            TryAttachFileSystemWatcher();

            EditorApplication.quitting -= OnQuitting;
            EditorApplication.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            try
            {
                s_fsWatcher?.Dispose();
                s_fsWatcher = null;
            }
            catch { }
        }

        // ── 主循环 ────────────────────────────────────────────────────────
        private static void OnEditorUpdate()
        {
            DrainMainThreadActions();

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;

            if (!GitPushWatcherSettings.Enabled)
                return;

            if (s_pendingRecheck)
            {
                s_pendingRecheck = false;
                if (!s_isFetching)
                    s_nextCheckTime = EditorApplication.timeSinceStartup;
            }

            if (!s_isFetching && EditorApplication.timeSinceStartup >= s_nextCheckTime)
            {
                int interval = GitPushWatcherSettings.IntervalSec;
                s_nextCheckTime = EditorApplication.timeSinceStartup + interval;
                if (GitPushWatcherSettings.AutoFetch)
                    FetchAsync();
                else
                    CheckAsync();
            }
        }

        // ── FileSystemWatcher ─────────────────────────────────────────────
        private static void TryAttachFileSystemWatcher()
        {
            try
            {
                // 触发路径解析（用户可能在 domain reload 前刚修改了 override）
                EnsurePathsResolved();
                string gitDir = s_cachedGitDir;
                if (string.IsNullOrEmpty(gitDir))
                {
                    ResetFileSystemWatcher();
                    return;
                }

                // Worktree / submodule 场景下 .git 可能是一个文件。
                // FileSystemWatcher 只能监听目录，这里跳过 watcher，轮询仍然可用。
                if (File.Exists(gitDir))
                {
                    ResetFileSystemWatcher();
                    Log(".git 是文件，已跳过 FileSystemWatcher；定时 fetch 仍可正常工作。", LogLevel.Info);
                    return;
                }

                if (s_fsWatcher != null && s_watchedGitDir == gitDir)
                    return;

                ResetFileSystemWatcher();

                s_fsWatcher = new FileSystemWatcher(gitDir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 8192,
                };
                s_fsWatcher.Changed += OnGitDirChanged;
                s_fsWatcher.Created += OnGitDirChanged;
                s_fsWatcher.Renamed += OnGitDirChanged;
                s_fsWatcher.EnableRaisingEvents = true;
                s_watchedGitDir = gitDir;
                Log("已挂载 FileSystemWatcher: " + gitDir, LogLevel.Info);
            }
            catch (Exception ex)
            {
                Log("FileSystemWatcher 挂载失败: " + ex.Message, LogLevel.Warn);
            }
        }

        private static void ResetFileSystemWatcher()
        {
            try
            {
                s_fsWatcher?.Dispose();
            }
            catch { }
            s_fsWatcher = null;
            s_watchedGitDir = "";
        }

        private static void OnGitDirChanged(object sender, FileSystemEventArgs e)
        {
            // ⚠ 该回调运行在 FileSystemWatcher 的后台线程：
            // 不得访问任何 Unity API（EditorApplication / EditorPrefs 等），只置标志位。
            string name = e.Name ?? "";
            if (name.Replace('\\', '/').Contains("refs/") || name.Contains("FETCH_HEAD"))
                s_pendingRecheck = true;
        }

        // ── 公开 API ──────────────────────────────────────────────────────

        /// <summary>立即执行 git fetch（手动触发）</summary>
        public static void FetchAsync()
        {
            if (s_isFetching) return;
            EnsurePathsResolved();
            string gitDir = s_cachedGitDir;
            string repoRoot = s_cachedRepoRoot;
            if (string.IsNullOrEmpty(gitDir))
            {
                LastError = "找不到 .git 目录。请在设置里指定仓库路径。";
                EmitTick();
                return;
            }

            string remote = GitPushWatcherSettings.Remote;
            string configuredBranch = GitPushWatcherSettings.Branch;
            string lastSeenHash = GitPushWatcherSettings.LastSeenRemoteHash;
            string lastSeenBranch = GitPushWatcherSettings.LastSeenBranch;
            int repoRevision = s_repoRevision;

            s_isFetching = true;
            Log($"开始 git fetch {remote} --prune ...", LogLevel.Info);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                // git 子进程全部在后台线程执行，主线程只做状态更新与 UI 事件
                string branch = null;
                GitCommandResult fetchResult = default;
                PushCheckResult detect = null;
                Exception failure = null;
                try
                {
                    branch = ResolveBranchOnBackground(repoRoot, configuredBranch);
                    fetchResult = RunGit(repoRoot, $"fetch {QuoteArg(remote)} --prune");
                    detect = DetectPushOnBackground(
                        repoRoot,
                        branch,
                        remote,
                        lastSeenHash,
                        lastSeenBranch
                    );
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                EnqueueMainThread(() =>
                {
                    s_isFetching = false;
                    if (repoRevision != s_repoRevision) return;
                    if (failure != null)
                    {
                        LastError = failure.Message;
                        Log($"git fetch 异常: {failure.Message}", LogLevel.Error);
                        return;
                    }
                    LastFetchTime = DateTime.Now;
                    if (!fetchResult.Ok)
                    {
                        LastError = fetchResult.Stderr ?? fetchResult.Stdout;
                        Log($"git fetch 失败: {LastError}", LogLevel.Error);
                    }
                    else
                    {
                        LastError = null;
                        Log("git fetch 完成", LogLevel.Info);
                    }
                    if (detect != null)
                        ApplyDetectResult(detect);
                });
            });
        }

        /// <summary>不执行 fetch，仅读取当前 remote ref 并比对</summary>
        public static void CheckAsync()
        {
            if (s_isFetching)
                return;
            EnsurePathsResolved();
            string repoRoot = s_cachedRepoRoot;
            string gitDir = s_cachedGitDir;
            if (string.IsNullOrEmpty(gitDir) || string.IsNullOrEmpty(repoRoot))
            {
                LastError = "找不到 .git 目录。请在设置里指定仓库路径。";
                EmitTick();
                return;
            }

            string remote = GitPushWatcherSettings.Remote;
            string configuredBranch = GitPushWatcherSettings.Branch;
            string lastSeenHash = GitPushWatcherSettings.LastSeenRemoteHash;
            string lastSeenBranch = GitPushWatcherSettings.LastSeenBranch;
            int repoRevision = s_repoRevision;

            s_isFetching = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                PushCheckResult detect = null;
                try
                {
                    string branch = ResolveBranchOnBackground(repoRoot, configuredBranch);
                    detect = DetectPushOnBackground(
                        repoRoot,
                        branch,
                        remote,
                        lastSeenHash,
                        lastSeenBranch
                    );
                }
                finally
                {
                    EnqueueMainThread(() =>
                    {
                        s_isFetching = false;
                        if (repoRevision == s_repoRevision && detect != null)
                            ApplyDetectResult(detect);
                    });
                }
            });
        }

        // ── 检测推送核心逻辑 ──────────────────────────────────────────────
        //  ⚠ 只在后台线程调用：不得访问任何 Unity API（EditorPrefs / Application 等）
        //  与主线程静态状态（LastFetchTime / LastSnapshot / 事件）。
        private static PushCheckResult DetectPushOnBackground(
            string repoRoot,
            string branch,
            string remote,
            string lastSeenHash,
            string lastSeenBranch
        )
        {
            var remoteHashResult = RunGit(repoRoot, $"rev-parse {QuoteArg(remote)}/{QuoteArg(branch)}");
            string remoteHash = remoteHashResult.Ok ? (remoteHashResult.Stdout ?? "").Trim() : "";

            var localHashResult = RunGit(repoRoot, "rev-parse HEAD");
            string localHash = localHashResult.Ok ? (localHashResult.Stdout ?? "").Trim() : "";

            int ahead = 0, behind = 0;
            string logSummary = "";
            if (!string.IsNullOrEmpty(remoteHash) && !string.IsNullOrEmpty(localHash))
            {
                var countResult = RunGit(
                    repoRoot,
                    $"rev-list --left-right --count {QuoteArg(localHash)}...{QuoteArg(remoteHash)}"
                );
                if (countResult.Ok && !string.IsNullOrWhiteSpace(countResult.Stdout))
                {
                    string[] parts = (countResult.Stdout ?? "").Trim().Split('\t');
                    if (parts.Length == 2)
                    {
                        int.TryParse(parts[0], out ahead);
                        int.TryParse(parts[1], out behind);
                    }
                }

                if (behind > 0)
                {
                    var logResult = RunGit(
                        repoRoot,
                        $"log --oneline -10 {QuoteArg(localHash)}..{QuoteArg(remoteHash)}"
                    );
                    if (logResult.Ok)
                        logSummary = (logResult.Stdout ?? "").Trim();
                }
            }

            bool branchChanged = !string.Equals(lastSeenBranch, branch, StringComparison.Ordinal);
            bool isNewPush =
                behind > 0
                && (
                    (!string.IsNullOrEmpty(remoteHash) && remoteHash != lastSeenHash)
                    || branchChanged
                );

            List<CommitEntry> commits = null;
            if (behind > 0)
                commits = FetchCommitDetails(repoRoot, localHash, remoteHash, behind);

            var snapshot = new GitStatusSnapshot
            {
                Branch = branch,
                Remote = remote,
                LocalHash = localHash,
                RemoteHash = remoteHash,
                Ahead = ahead,
                Behind = behind,
                IsRepo = !string.IsNullOrEmpty(repoRoot),
                NewCommitsSummary = logSummary,
            };

            return new PushCheckResult
            {
                Snapshot = snapshot,
                Branch = branch,
                Remote = remote,
                LocalHash = localHash,
                RemoteHash = remoteHash,
                Behind = behind,
                LogSummary = logSummary,
                Commits = commits,
                IsNewPush = isNewPush,
            };
        }

        // ── 把后台检测结果落到主线程状态 / UI 事件 ────────────────────────
        private static void ApplyDetectResult(PushCheckResult res)
        {
            if (res == null || res.Snapshot == null)
                return;

            res.Snapshot.LastFetchTime = LastFetchTime;
            LastSnapshot = res.Snapshot;
            EmitTick();

            if (!res.IsNewPush)
                return;

            var evt = new PushEvent
            {
                RepoRoot = s_cachedRepoRoot,
                Branch = res.Branch,
                Remote = res.Remote,
                RemoteHash = res.RemoteHash,
                LocalHash = res.LocalHash,
                CommitCount = res.Behind,
                DetectedAt = DateTime.Now,
                Summary = res.LogSummary,
                Commits = res.Commits,
                PrimaryAuthor =
                    res.Commits != null && res.Commits.Count > 0 ? res.Commits[0].Author : "",
            };
            lock (s_lock)
            {
                bool exists = s_history.Exists(
                    e =>
                        string.Equals(e.RemoteHash, evt.RemoteHash, StringComparison.Ordinal)
                        && string.Equals(e.Branch, evt.Branch, StringComparison.Ordinal)
                );
                if (!exists)
                    s_history.Insert(0, evt);
                if (s_history.Count > MAX_HISTORY)
                    s_history.RemoveAt(s_history.Count - 1);
            }
            Log($"检测到 {res.Behind} 个新 commit: {res.Branch}", LogLevel.Info);
            GitPushWatcherNotifier.ShowEvent(evt);
            OnPushDetected?.Invoke(evt);
        }

        /// <summary>
        /// 解析 remote 领先 local 的每个 commit 的作者 / 日期 / 标题。
        /// 使用 %x00 作为字段分隔符（commit 信息中几乎不可能出现）。
        /// </summary>
        private static List<CommitEntry> FetchCommitDetails(string repoRoot, string localHash, string remoteHash, int maxCount)
        {
            var list = new List<CommitEntry>();
            if (string.IsNullOrEmpty(repoRoot) || string.IsNullOrEmpty(localHash) || string.IsNullOrEmpty(remoteHash))
                return list;

            int n = Math.Min(maxCount, 20); // 最多 20 条，避免窗口过长
            // 格式: hash\x00author\x00email\x00date(iso)\x00subject
            // --date=iso-strict 给出严格 ISO-8601，跨平台一致
            string fmt = "%H%x00%an%x00%ae%x00%aI%x00%s";
            var result = RunGit(
                repoRoot,
                $"log --pretty=format:\"{fmt}\" -n {n} {QuoteArg(localHash)}..{QuoteArg(remoteHash)}"
            );
            if (!result.Ok || string.IsNullOrWhiteSpace(result.Stdout))
                return list;

            string[] lines = (result.Stdout ?? "").Split('\n');
            foreach (var raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (string.IsNullOrEmpty(line)) continue;
                string[] parts = line.Split(new[] { '\0' }, 5);
                if (parts.Length < 5) continue;

                DateTime dt;
                DateTime.TryParse(parts[3], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal, out dt);

                string hash = parts[0];
                list.Add(new CommitEntry
                {
                    Hash = hash,
                    ShortHash = hash.Length >= 7 ? hash.Substring(0, 7) : hash,
                    Author = parts[1],
                    AuthorEmail = parts[2],
                    Date = dt,
                    Subject = parts[4],
                });
            }
            return list;
        }

        public static void Acknowledge(PushEvent evt)
        {
            if (evt == null || evt.IsPreview ||
                (!string.IsNullOrEmpty(evt.RepoRoot) && !string.Equals(evt.RepoRoot, ResolvedRepoRoot, GitPushWatcherSettings.PathComparison)))
                return;

            GitPushWatcherSettings.LastSeenRemoteHash = evt.RemoteHash;
            GitPushWatcherSettings.LastSeenBranch = evt.Branch;
            Log($"已确认远端推送提醒: {evt.Remote}/{evt.Branch} {evt.ShortHash}", LogLevel.Info);
        }

        private static void EmitTick()
        {
            try { OnTick?.Invoke(LastSnapshot); } catch { }
        }

        // ═══════════════════════════════════════════════════════════════════
        //  路径解析：只检查这个工程的根、或其 Assets 内唯一的实际仓库。
        // ═══════════════════════════════════════════════════════════════════

        private static void EnsurePathsResolved()
        {
            if (s_pathsResolved) return; // 包括未找到：UI 重绘不会反复遍历磁盘
            s_pathsResolved = true;
            DoResolvePaths();
        }

        private static void DoResolvePaths()
        {
            s_cachedRepoRoot = "";
            s_cachedGitDir = "";
            PathHint = "";
            string manual = GitPushWatcherSettings.RepoPathOverride;
            if (!string.IsNullOrWhiteSpace(manual))
            {
                if (GitPushWatcherSettings.TryGetAbsolutePath(manual, out var path))
                {
                    if (string.Equals(Path.GetFileName(path), ".git", GitPushWatcherSettings.PathComparison))
                        path = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(path) && TryGetGitDir(path, out var marker))
                    {
                        s_cachedRepoRoot = path;
                        s_cachedGitDir = marker;
                        return;
                    }
                }
                PathHint = "手动路径不是有效仓库。请选择仓库的绝对路径，或恢复本工程的自动检测。";
                return; // 手动路径无效也不得偷偷切到别的仓库
            }

            string project = GitPushWatcherSettings.ProjectRoot;
            if (TryGetGitDir(project, out var rootMarker))
            {
                s_cachedRepoRoot = project;
                s_cachedGitDir = rootMarker;
                return;
            }

            // 开发工程有时将唯一的独立仓库放在 Assets/插件下。遇多个仓库、不完整扫描
            // 或链接到工程外的目录不猜测；Packages 缓存、父目录和兄弟项目都不作为候选。
            string candidate = "", markerPath = "";
            int count = 0, budget = 512;
            bool complete = ScanAssets(Path.Combine(project, "Assets"), 2, ref budget,
                ref count, ref candidate, ref markerPath);
            if (complete && count == 1)
            {
                s_cachedRepoRoot = candidate;
                s_cachedGitDir = markerPath;
            }
            else if (count > 1) PathHint = "Assets 下有多个仓库，请手动选择实际要监听的仓库。";
            else if (!complete) PathHint = "未能完整检查本工程 Assets 的仓库，请手动选择仓库根目录。";
            else PathHint = "本工程未检测到 .git。可手动指定仓库根目录或 .git 路径。";
        }

        // 返回 .git 标记本身；worktree/submodule 的 gitdir: 可为相对或绝对路径。
        // 检查所指目录的 HEAD 后才算有效。工作树根始终是标记所属目录，而非共享元数据目录。
        private static bool TryGetGitDir(string dir, out string marker)
        {
            marker = "";
            try
            {
                string candidate = Path.Combine(dir, ".git");
                if (Directory.Exists(candidate))
                {
                    if (!File.Exists(Path.Combine(candidate, "HEAD"))) return false;
                }
                else
                {
                    if (!File.Exists(candidate)) return false;
                    var file = new FileInfo(candidate);
                    if (file.Length <= 8 || file.Length > 16 * 1024) return false;
                    string line = File.ReadAllText(candidate).TrimEnd('\r', '\n');
                    const string prefix = "gitdir: ";
                    if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.Length <= prefix.Length) return false;
                    string target = Path.GetFullPath(Path.Combine(dir, line.Substring(prefix.Length)));
                    if (!File.Exists(Path.Combine(target, "HEAD"))) return false;
                }
                marker = candidate;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is ArgumentException || ex is NotSupportedException ||
                                       ex is System.Security.SecurityException) { return false; }
        }

        private static readonly HashSet<string> SkipDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Library", "Temp", "obj", "Build", "Builds", "Logs", "UserSettings", "Packages",
            "ProjectSettings", "node_modules", "Pods", "DerivedDataCache", "dist", "out"
        };

        private static bool ScanAssets(string dir, int remainingDepth, ref int budget,
            ref int count, ref string root, ref string marker)
        {
            if (--budget < 0) return false;
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return true;
                if (TryGetGitDir(dir, out string found))
                {
                    count++;
                    root = dir;
                    marker = found;
                    return count == 1; // 同一个工作树内部不再寻找别的仓库
                }
                if (remainingDepth == 0) return true;
                foreach (var child in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(child);
                    if (name.StartsWith(".", StringComparison.Ordinal) || SkipDirectories.Contains(name)) continue;
                    if (!ScanAssets(child, remainingDepth - 1, ref budget, ref count, ref root, ref marker))
                        return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is System.Security.SecurityException) { return false; }
        }

        private static string ResolveBranchOnBackground(string repoRoot, string configured)
        {
            if (!string.IsNullOrWhiteSpace(configured))
                return configured;

            if (string.IsNullOrEmpty(repoRoot))
                return "";

            var r = RunGit(repoRoot, "symbolic-ref --short HEAD");
            if (r.Ok && !string.IsNullOrWhiteSpace(r.Stdout))
                return (r.Stdout ?? "").Trim();

            r = RunGit(repoRoot, "rev-parse --abbrev-ref HEAD");
            if (r.Ok && !string.IsNullOrWhiteSpace(r.Stdout))
            {
                string b = (r.Stdout ?? "").Trim();
                if (b != "HEAD") return b;
            }
            return "main";
        }

        // ── Git 命令底层封装 ─────────────────────────────────────────────
        private static GitCommandResult RunGit(string workingDir, string args)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = args,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                        return new GitCommandResult { Ok = false, Stderr = "无法启动 git 进程" };

                    string stdout = "";
                    string stderr = "";
                    var stdoutThread = new Thread(() =>
                    {
                        try { stdout = proc.StandardOutput.ReadToEnd(); }
                        catch { /* 进程被 Kill / 流已释放 */ }
                    });
                    var stderrThread = new Thread(() =>
                    {
                        try { stderr = proc.StandardError.ReadToEnd(); }
                        catch { /* 进程被 Kill / 流已释放 */ }
                    });
                    stdoutThread.IsBackground = true;
                    stderrThread.IsBackground = true;
                    stdoutThread.Start();
                    stderrThread.Start();

                    if (!proc.WaitForExit(15000))
                    {
                        try { proc.Kill(); } catch { }
                        // 等进程与读线程收尾，避免 using 释放流后读线程继续访问
                        try { proc.WaitForExit(2000); } catch { }
                        stdoutThread.Join(1000);
                        stderrThread.Join(1000);
                        return new GitCommandResult { Ok = false, Stderr = "git 命令超时（15s）" };
                    }

                    stdoutThread.Join(1000);
                    stderrThread.Join(1000);
                    return new GitCommandResult
                    {
                        Ok = proc.ExitCode == 0,
                        ExitCode = proc.ExitCode,
                        Stdout = stdout,
                        Stderr = stderr,
                    };
                }
            }
            catch (Exception ex)
            {
                return new GitCommandResult { Ok = false, Stderr = ex.Message };
            }
        }

        /// <summary>
        /// 按 Windows 命令行（CommandLineToArgvW / CRT）规则转义单个参数：
        /// 反斜杠只在引号前需要加倍；末尾反斜杠在闭合引号前也要加倍。
        /// 原来的实现把所有反斜杠都翻倍，路径里会多出反斜杠（含引号或尾部反斜杠时解析错误）。
        /// </summary>
        private static string QuoteArg(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            if (s.IndexOfAny(new[] { ' ', '\t', '"', '\n', '\v' }) < 0) return s;

            var sb = new StringBuilder(s.Length + 8);
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in s)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                    continue;
                }
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
            if (backslashes > 0)
                sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // ── 日志转发 ──────────────────────────────────────────────────────
        private static void Log(string msg, LogLevel level)
        {
            try { OnLog?.Invoke(msg, level); } catch { }
            switch (level)
            {
                case LogLevel.Error:
                    Debug.LogError("[GitWatcher] " + msg);
                    break;
                case LogLevel.Warn:
                    Debug.LogWarning("[GitWatcher] " + msg);
                    break;
                default:
                    Debug.Log("[GitWatcher] " + msg);
                    break;
            }
        }

        private static void EnqueueMainThread(Action action)
        {
            if (action == null) return;
            lock (s_mainThreadActions)
            {
                s_mainThreadActions.Enqueue(action);
            }
        }

        private static void DrainMainThreadActions()
        {
            while (true)
            {
                Action action = null;
                lock (s_mainThreadActions)
                {
                    if (s_mainThreadActions.Count == 0)
                        break;
                    action = s_mainThreadActions.Dequeue();
                }

                try { action?.Invoke(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        /// <summary>清空通知历史</summary>
        public static void ClearHistory()
        {
            lock (s_lock) { s_history.Clear(); }
        }

        /// <summary>后台检测结果（跨线程传递，仅数据）</summary>
        private sealed class PushCheckResult
        {
            public GitStatusSnapshot Snapshot;
            public string Branch;
            public string Remote;
            public string LocalHash;
            public string RemoteHash;
            public int Behind;
            public string LogSummary;
            public List<CommitEntry> Commits;
            public bool IsNewPush;
        }
    }

    /// <summary>一次 git 命令的结果</summary>
    public class GitCommandResult
    {
        public bool Ok;
        public int ExitCode;
        public string Stdout;
        public string Stderr;
    }

    /// <summary>当前仓库状态快照</summary>
    public class GitStatusSnapshot
    {
        public string Branch;
        public string Remote;
        public string LocalHash;
        public string RemoteHash;
        public int Ahead;
        public int Behind;
        public DateTime? LastFetchTime;
        public bool IsRepo = true;
        public string NewCommitsSummary;

        public bool IsAhead => Ahead > 0;
        public bool IsBehind => Behind > 0;
        public bool InSync => Ahead == 0 && Behind == 0 && !string.IsNullOrEmpty(LocalHash);
    }

    /// <summary>一次推送事件</summary>
    public class PushEvent
    {
        // 记录检测当时的仓库，历史通知不借用面板后来切换的路径。
        public string RepoRoot;
        public bool IsPreview;
        public string Branch;
        public string Remote;
        public string RemoteHash;
        public string LocalHash;
        public int CommitCount;
        public DateTime DetectedAt;
        public string Summary;
        /// <summary>每个 commit 的详细元数据（作者、日期、subject、hash）。可能为 null。</summary>
        public List<CommitEntry> Commits;
        /// <summary>最新一个 commit 的作者（用于通知窗口简略显示）。</summary>
        public string PrimaryAuthor;

        public string ShortHash => string.IsNullOrEmpty(RemoteHash) ? "" : RemoteHash.Substring(0, Math.Min(7, RemoteHash.Length));
    }

    /// <summary>单条 commit 的元数据</summary>
    public class CommitEntry
    {
        public string Hash;        // 完整 40 位 hash
        public string ShortHash;   // 7 位短 hash
        public string Author;      // 作者名
        public string AuthorEmail; // 作者邮箱
        public DateTime Date;      // 提交时间（本地时区）
        public string Subject;     // commit 标题（首行）

        public string DisplayAuthor => string.IsNullOrEmpty(Author) ? "" : Author;
        public string DisplayTime => Date.ToString("yyyy-MM-dd HH:mm");
    }
}
