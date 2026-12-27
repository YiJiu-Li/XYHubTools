// ═══════════════════════════════════════════════════════════════
//  ConsoleService — Unity Console 日志收集
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor.Compilation;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class ConsoleService
    {
        private const int MaxLogEntries = 500;

        private static readonly LogEntry[] _entries = new LogEntry[MaxLogEntries];
        private static int _entryHead;
        private static int _entryCount;
        private static readonly List<CompilerErrorEntry> _compilerErrors = new List<CompilerErrorEntry>(32);
        private static readonly object _lock = new object();
        private static bool _hooked;
        private static readonly object _hookLock = new object();

        /// <summary>新日志到达事件（外部订阅用）</summary>
        internal static event Action<LogEntry> OnNewEntry;

        [Serializable]
        internal class LogEntry
        {
            public string type;
            public string message;
            public string stackTrace;
            public string timestamp;
        }

        [Serializable]
        internal class CompilerErrorEntry
        {
            public string assembly;
            public string file;
            public int line;
            public int column;
            public string type;
            public string message;
        }

        [Serializable]
        internal class LogsResult
        {
            public int total;
            public int returned;
            public LogEntry[] entries;
        }

        [Serializable]
        internal class FilteredLogEntry
        {
            public string type;
            public string message;
            public string stackTrace;
            public string firstTimestamp;
            public string lastTimestamp;
            public int count;
        }

        [Serializable]
        internal class FilteredLogsResult
        {
            public int total;
            public int matched;
            public int returned;
            public bool deduplicated;
            public FilteredLogEntry[] entries;
            public CompilerErrorEntry[] compilerErrors;
        }

        [Serializable]
        private class FilterRequest
        {
            public int count = 50;
            public string[] levels;
            public string search;
            public bool deduplicate = true;
            public int stackLines = 8;
            public bool includeCompilerErrors = true;
        }

        internal static void EnsureHooked()
        {
            if (_hooked)
                return;
            // Application.logMessageReceived 是 Unity 主线程事件：socket 线程调用时转投主线程
            if (!YZJBridge.IsMainThread)
            {
                YZJBridge.PostToMainThread(EnsureHooked);
                return;
            }
            lock (_hookLock)
            {
                if (_hooked)
                    return;
                _hooked = true;
                Application.logMessageReceived += OnLogMessageReceived;
                CompilationPipeline.compilationStarted += OnCompilationStarted;
                CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompilationFinished;
            }
        }

        private static void OnCompilationStarted(object context)
        {
            lock (_lock)
            {
                _compilerErrors.Clear();
            }
        }

        private static void OnAssemblyCompilationFinished(string assemblyPath, CompilerMessage[] messages)
        {
            if (messages == null || messages.Length == 0) return;
            lock (_lock)
            {
                foreach (var msg in messages)
                {
                    if (msg.type != CompilerMessageType.Error) continue;
                    if (_compilerErrors.Count >= 100) break;
                    _compilerErrors.Add(new CompilerErrorEntry
                    {
                        assembly = assemblyPath ?? "",
                        file = msg.file ?? "",
                        line = msg.line,
                        column = msg.column,
                        type = msg.type.ToString(),
                        message = msg.message ?? "",
                    });
                }
            }
        }

        private static void AddEntryLocked(LogEntry e)
        {
            if (_entryCount < MaxLogEntries)
            {
                _entries[(_entryHead + _entryCount) % MaxLogEntries] = e;
                _entryCount++;
            }
            else
            {
                _entries[_entryHead] = e;
                _entryHead = (_entryHead + 1) % MaxLogEntries;
            }
        }

        private static LogEntry GetEntryLocked(int index)
        {
            return _entries[(_entryHead + index) % MaxLogEntries];
        }

        private static void OnLogMessageReceived(string condition, string stackTrace, LogType type)
        {
            LogEntry e;
            lock (_lock)
            {
                e = new LogEntry
                {
                    type = type.ToString(),
                    message = condition,
                    stackTrace = string.IsNullOrEmpty(stackTrace) ? null : stackTrace,
                    timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                };
                AddEntryLocked(e);
            }
            // 事件回调在锁外触发，避免订阅者内部再回调 ConsoleService 死锁
            try
            {
                OnNewEntry?.Invoke(e);
            }
            catch
            { /* 订阅者异常不影响主流程 */
            }
        }

        internal static string GetRecent(int count)
        {
            if (count <= 0)
                count = 50;
            lock (_lock)
            {
                int start = Math.Max(0, _entryCount - count);
                int actual = Math.Min(count, _entryCount);
                var result = new LogsResult
                {
                    total = _entryCount,
                    returned = actual,
                    entries = new LogEntry[actual],
                };
                for (int i = 0; i < actual; i++)
                    result.entries[i] = GetEntryLocked(start + i);
                return JsonUtility.ToJson(result);
            }
        }

        internal static string GetFiltered(string rawInput)
        {
            string trimmed = (rawInput ?? "").Trim();
            int plainCount = 50;
            if (string.IsNullOrEmpty(trimmed) || int.TryParse(trimmed, out plainCount))
                return GetRecent(plainCount > 0 ? plainCount : 50);

            FilterRequest req = null;
            try { req = JsonUtility.FromJson<FilterRequest>(trimmed); }
            catch { req = null; }
            if (req == null)
                return GetRecent(50);

            int limit = req.count > 0 ? Math.Min(req.count, MaxLogEntries) : 50;
            int stackLimit = Math.Max(0, req.stackLines);
            HashSet<string> levelFilter = null;
            if (req.levels != null && req.levels.Length > 0)
            {
                levelFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var lvl in req.levels)
                    if (!string.IsNullOrWhiteSpace(lvl)) levelFilter.Add(lvl.Trim());
            }
            string search = string.IsNullOrWhiteSpace(req.search) ? null : req.search.Trim();

            lock (_lock)
            {
                var matched = new List<LogEntry>();
                for (int i = 0; i < _entryCount; i++)
                {
                    var e = GetEntryLocked(i);
                    if (levelFilter != null && !levelFilter.Contains(e.type ?? ""))
                        continue;
                    if (search != null)
                    {
                        bool inMsg = (e.message ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
                        bool inStack = (e.stackTrace ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!inMsg && !inStack) continue;
                    }
                    matched.Add(e);
                }

                var output = new List<FilteredLogEntry>();
                if (req.deduplicate)
                {
                    var byKey = new Dictionary<string, FilteredLogEntry>(StringComparer.Ordinal);
                    foreach (var e in matched)
                    {
                        string key = (e.type ?? "") + "\0" + (e.message ?? "");
                        if (byKey.TryGetValue(key, out var existing))
                        {
                            existing.count++;
                            existing.lastTimestamp = e.timestamp;
                        }
                        else
                        {
                            var item = new FilteredLogEntry
                            {
                                type = e.type,
                                message = e.message,
                                stackTrace = TrimStack(e.stackTrace, e.type, stackLimit),
                                firstTimestamp = e.timestamp,
                                lastTimestamp = e.timestamp,
                                count = 1,
                            };
                            byKey[key] = item;
                            output.Add(item);
                        }
                    }
                }
                else
                {
                    foreach (var e in matched)
                    {
                        output.Add(new FilteredLogEntry
                        {
                            type = e.type,
                            message = e.message,
                            stackTrace = TrimStack(e.stackTrace, e.type, stackLimit),
                            firstTimestamp = e.timestamp,
                            lastTimestamp = e.timestamp,
                            count = 1,
                        });
                    }
                }

                int totalMatched = output.Count;
                if (output.Count > limit)
                    output = output.GetRange(output.Count - limit, limit);

                var res = new FilteredLogsResult
                {
                    total = _entryCount,
                    matched = totalMatched,
                    returned = output.Count,
                    deduplicated = req.deduplicate,
                    entries = output.ToArray(),
                    compilerErrors = req.includeCompilerErrors ? _compilerErrors.ToArray() : Array.Empty<CompilerErrorEntry>(),
                };
                return JsonUtility.ToJson(res);
            }
        }

        internal static CompilerErrorEntry[] GetCompilerErrorsSnapshot()
        {
            lock (_lock) return _compilerErrors.ToArray();
        }

        internal static List<FilteredLogEntry> GetRecentErrorSummary(int maxItems)
        {
            lock (_lock)
            {
                var byKey = new Dictionary<string, FilteredLogEntry>(StringComparer.Ordinal);
                var list = new List<FilteredLogEntry>();
                for (int i = 0; i < _entryCount; i++)
                {
                    var e = GetEntryLocked(i);
                    if (e.type != "Error" && e.type != "Exception" && e.type != "Assert")
                        continue;
                    string key = (e.type ?? "") + "\0" + (e.message ?? "");
                    if (byKey.TryGetValue(key, out var existing))
                    {
                        existing.count++;
                        existing.lastTimestamp = e.timestamp;
                    }
                    else
                    {
                        var item = new FilteredLogEntry
                        {
                            type = e.type,
                            message = e.message,
                            stackTrace = TrimStack(e.stackTrace, e.type, 6),
                            firstTimestamp = e.timestamp,
                            lastTimestamp = e.timestamp,
                            count = 1,
                        };
                        byKey[key] = item;
                        list.Add(item);
                    }
                }
                if (list.Count > maxItems)
                    list = list.GetRange(list.Count - maxItems, maxItems);
                return list;
            }
        }

        private static string TrimStack(string stack, string type, int maxLines)
        {
            if (string.IsNullOrEmpty(stack)) return null;
            if (type == "Log") return null; // 普通 Log 默认省略冗长堆栈，大幅压缩 Token
            if (maxLines <= 0) return null;
            var lines = stack.Replace("\r\n", "\n").Split('\n');
            if (lines.Length <= maxLines) return stack;
            var sb = new StringBuilder();
            for (int i = 0; i < maxLines; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i]);
            }
            sb.Append("\n... (").Append(lines.Length - maxLines).Append(" more frames)");
            return sb.ToString();
        }

        [Serializable]
        private class ClearResult
        {
            public int cleared;
        }

        internal static string Clear()
        {
            lock (_lock)
            {
                int cleared = _entryCount;
                Array.Clear(_entries, 0, _entries.Length);
                _entryHead = 0;
                _entryCount = 0;
                _compilerErrors.Clear();
                return JsonUtility.ToJson(new ClearResult { cleared = cleared });
            }
        }
    }
}
