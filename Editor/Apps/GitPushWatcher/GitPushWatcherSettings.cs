// Git 推送监听设置：按 Unity 工程路径隔离，而不是按仓库、产品名或工作目录共享。
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.GitPushWatcher
{
    internal static class GitPushWatcherSettings
    {
        // 枚举名同时是原全局键、现工程键的业务后缀，不要重命名。
        private enum Key
        {
            Enabled, IntervalSec, Branch, Remote, AutoFetch, NotifyStyle, NotifyAutoDismissSec,
            RepoPathOverride, AcknowledgedRemoteHash, AcknowledgedBranch,
        }

        private const string LegacyPrefix = "XYGitWatcher_";
        private static readonly string[] Suffixes = Enum.GetNames(typeof(Key));
        private static readonly string[] ScopedKeys = new string[Suffixes.Length];
        private static readonly string MigrationKey;
        public static string ProjectRoot { get; }
        public static string ProjectHash { get; }
        public static string ProjectName { get; }

        internal static readonly StringComparison PathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // 由服务或面板首先在 Editor 主线程访问；后台 Git 任务只用事先捕获的值。
        static GitPushWatcherSettings()
        {
            ProjectRoot = NormalizePath(Path.GetDirectoryName(Application.dataPath));
            ProjectName = new DirectoryInfo(ProjectRoot).Name;
            string identity = ProjectRoot.Replace(Path.DirectorySeparatorChar, '/');
            if (PathComparison == StringComparison.OrdinalIgnoreCase) identity = identity.ToLowerInvariant();
            using (var sha = SHA256.Create())
                ProjectHash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity)), 0, 6)
                    .Replace("-", "").ToLowerInvariant();

            string prefix = LegacyPrefix + "P_" + ProjectHash + "_";
            for (int i = 0; i < ScopedKeys.Length; i++) ScopedKeys[i] = prefix + Suffixes[i];
            MigrationKey = prefix + "MigrationV1";
            MigrateOnce();
        }

        // GetFullPath 消去 . 和 ..；去掉尾分隔符，但盘符根/UNC 共享根本身不截断。
        internal static string NormalizePath(string path)
        {
            string full = Path.GetFullPath(path).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            int minLength = Path.GetPathRoot(full).Length;
            int length = full.Length;
            while (length > minLength && full[length - 1] == Path.DirectorySeparatorChar) length--;
            return full.Substring(0, length);
        }

        // 不将 C:foo、\foo 或相对路径绑定到 Unity 启动时偶然所在的工作目录。
        internal static bool TryGetAbsolutePath(string input, out string full)
        {
            full = "";
            if (string.IsNullOrWhiteSpace(input)) return false;
            try
            {
                string path = input.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                if (!Path.IsPathRooted(path)) return false;
                if (Path.DirectorySeparatorChar == '\\')
                {
                    if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                        path.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
                    if (!path.StartsWith(@"\\", StringComparison.Ordinal) &&
                        !(path.Length >= 3 && path[1] == ':' && path[2] == '\\')) return false;
                }
                full = NormalizePath(path);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException
                                       || ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool IsOwnedLegacyPath(string full)
        {
            if (string.Equals(full, ProjectRoot, PathComparison)) return true;
            string boundary = ProjectRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(boundary, PathComparison)) return false;
            // 即使字符串位于项目内，也不把穿过联接/符号链接的旧覆盖路径归属给本工程。
            try
            {
                for (string p = full; !string.Equals(p, ProjectRoot, PathComparison); p = Path.GetDirectoryName(p))
                {
                    if (string.IsNullOrEmpty(p)) return false;
                    try
                    {
                        if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return false;
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        private static string K(Key key) => ScopedKeys[(int)key];

        private static void MigrateOnce()
        {
            if (EditorPrefs.HasKey(MigrationKey)) return;
            // 已有任何一项工程数据，视为用户已经配置过，绝不填入剩余旧全局值。
            bool pristine = !Array.Exists(ScopedKeys, EditorPrefs.HasKey);
            if (pristine)
            {
                string old = EditorPrefs.GetString(LegacyPrefix + nameof(Key.RepoPathOverride), "");
                string resolved = "";
                bool unbound = string.IsNullOrWhiteSpace(old);
                bool owned = !unbound && TryGetAbsolutePath(old, out resolved) && IsOwnedLegacyPath(resolved);
                if (owned || unbound)
                {
                    for (int i = 0; i < ScopedKeys.Length; i++)
                    {
                        var key = (Key)i;
                        // 无明确归属时仅迁移显示/间隔。尤其不能继承 Enabled 或远端确认点。
                        if (!owned && key != Key.IntervalSec && key != Key.NotifyStyle && key != Key.NotifyAutoDismissSec)
                            continue;
                        string source = LegacyPrefix + Suffixes[i];
                        if (!EditorPrefs.HasKey(source)) continue;
                        switch (key)
                        {
                            case Key.Enabled: case Key.AutoFetch:
                                EditorPrefs.SetBool(K(key), EditorPrefs.GetBool(source)); break;
                            case Key.NotifyStyle: case Key.NotifyAutoDismissSec: case Key.IntervalSec:
                                EditorPrefs.SetInt(K(key), EditorPrefs.GetInt(source)); break;
                            case Key.RepoPathOverride:
                                EditorPrefs.SetString(K(key), resolved); break;
                            default:
                                EditorPrefs.SetString(K(key), EditorPrefs.GetString(source)); break;
                        }
                    }
                }
            }
            // 保留旧全局键以兼容仍在使用旧版的工程；记录跳过/拒绝也是一次迁移决策。
            EditorPrefs.SetBool(MigrationKey, true);
        }

        public static bool Enabled
        {
            get => EditorPrefs.GetBool(K(Key.Enabled), false);
            set => EditorPrefs.SetBool(K(Key.Enabled), value);
        }

        public static int IntervalSec
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(K(Key.IntervalSec), 60), 10, 3600);
            set => EditorPrefs.SetInt(K(Key.IntervalSec), Mathf.Clamp(value, 10, 3600));
        }

        public static string Branch
        {
            get => EditorPrefs.GetString(K(Key.Branch), "");
            set => EditorPrefs.SetString(K(Key.Branch), value ?? "");
        }

        public static string Remote
        {
            get
            {
                string remote = EditorPrefs.GetString(K(Key.Remote), "origin");
                return string.IsNullOrWhiteSpace(remote) ? "origin" : remote;
            }
            set => EditorPrefs.SetString(K(Key.Remote), string.IsNullOrWhiteSpace(value) ? "origin" : value);
        }

        public static bool AutoFetch
        {
            get => EditorPrefs.GetBool(K(Key.AutoFetch), true);
            set => EditorPrefs.SetBool(K(Key.AutoFetch), value);
        }

        public static NotifyStyle NotifyStyle
        {
            get
            {
                int style = EditorPrefs.GetInt(K(Key.NotifyStyle), (int)NotifyStyle.FloatingWindow);
                return style == (int)NotifyStyle.LogOnly ? NotifyStyle.LogOnly : NotifyStyle.FloatingWindow;
            }
            set => EditorPrefs.SetInt(K(Key.NotifyStyle), (int)value);
        }

        public static int NotifyAutoDismissSec
        {
            get => Math.Max(0, EditorPrefs.GetInt(K(Key.NotifyAutoDismissSec), 0));
            set => EditorPrefs.SetInt(K(Key.NotifyAutoDismissSec), Math.Max(0, value));
        }

        public static string RepoPathOverride
        {
            get => EditorPrefs.GetString(K(Key.RepoPathOverride), "");
            set => EditorPrefs.SetString(K(Key.RepoPathOverride), value?.Trim() ?? "");
        }

        public static string LastSeenRemoteHash
        {
            get => EditorPrefs.GetString(K(Key.AcknowledgedRemoteHash), "");
            set => EditorPrefs.SetString(K(Key.AcknowledgedRemoteHash), value ?? "");
        }

        public static string LastSeenBranch
        {
            get => EditorPrefs.GetString(K(Key.AcknowledgedBranch), "");
            set => EditorPrefs.SetString(K(Key.AcknowledgedBranch), value ?? "");
        }

        public static void ResetSeenState()
        {
            EditorPrefs.DeleteKey(K(Key.AcknowledgedRemoteHash));
            EditorPrefs.DeleteKey(K(Key.AcknowledgedBranch));
        }

        public static void ResetAll()
        {
            foreach (string key in ScopedKeys) EditorPrefs.DeleteKey(key);
            // MigrationKey 特意不删，避免下次重开 Unity 又恢复之前的全局值。
        }
    }

    public enum NotifyStyle
    {
        FloatingWindow = 0,
        LogOnly = 1,
    }
}
