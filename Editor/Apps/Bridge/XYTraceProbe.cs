// Read-only observer. No Unity references: the same state machine can be driven by deterministic adapters.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Framework.XYEditor.Bridge
{
    public static class XYTraceProbe
    {
        public const int Capacity = 1024;
        public const int MaxPage = 256;

        // Tokens are acquired BEFORE work starts and captured in each request's own closure.
        public sealed class Entry
        {
            public readonly string Module, Session, Epoch;
            internal Entry(string m, string s, string e) { Module = m; Session = s; Epoch = e; }
        }

        public sealed class Request
        {
            public readonly Entry Origin;
            public readonly string Id, Operation;
            internal Request(Entry e, string id, string op) { Origin = e; Id = id; Operation = op; }
        }

        [Serializable] public sealed class TraceEvent
        {
            public long seq, utcMs;
            public string epoch, module, session, activeSession, originEpoch, request, operation, kind,
                classification, target, targetModule, targetSession, targetEpoch, key, value, source, member, frameMode;
            public int line, frame, thread;
            public double time;
            internal TraceEvent Copy() { return (TraceEvent)MemberwiseClone(); }
        }

        [Serializable] public sealed class Page
        {
            public bool ok, gap, hasMore;
            public bool poiObserverEnabled;
            public int mediaRoots;
            public bool avProAvailable;
            public int avProListeners;
            public string epoch, nextCursor, gapReason, error, coverage;
            public long dropped, firstAvailable, latest;
            public TraceEvent[] events;
        }

        static readonly object Gate = new object();
        static readonly TraceEvent[] Ring = new TraceEvent[Capacity];
        // Only live, instrumented module instances are retained; Exit/Cleanup remove only their own entry.
        static readonly Dictionary<string, Entry> Active = new Dictionary<string, Entry>(StringComparer.Ordinal);
        static string Epoch = Guid.NewGuid().ToString("N");
        static long Sequence, Id;
        static int Count;
        const string Coverage = "explicit_probe_events_only";
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        internal struct FrameSample { internal int Frame; internal string Mode; }
        internal static Func<FrameSample> FrameProvider;

        // Called only by the editor lifecycle adapter (also handles Domain Reload disabled).
        internal static void NewEpoch()
        {
            lock (Gate)
            {
                Epoch = Guid.NewGuid().ToString("N");
                Count = 0; Sequence = 0; Id = 0;
                Array.Clear(Ring, 0, Capacity);
                Active.Clear();
            }
        }

        static string TrimValue(string s, int max = 512)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            int keep = max - 1;
            if (char.IsHighSurrogate(s[keep - 1])) keep--;
            return s.Substring(0, keep) + "…";
        }

        // Report project-relative or basename only; never expose the absolute home/project path.
        static string Source(string file)
        {
            if (string.IsNullOrEmpty(file)) return "";
            string s = file.Replace('\\', '/');
            foreach (string part in new[] { "/Assets/", "/Packages/" })
            {
                int i = s.LastIndexOf(part, StringComparison.OrdinalIgnoreCase);
                if (i >= 0) return TrimValue(s.Substring(i + 1), 320);
            }
            if (s.StartsWith("Assets/", StringComparison.Ordinal) || s.StartsWith("Packages/", StringComparison.Ordinal))
                return TrimValue(s, 320);
            return TrimValue(s.Substring(s.LastIndexOf('/') + 1), 320);
        }

        static string NextId(string prefix) { return prefix + (++Id).ToString(CultureInfo.InvariantCulture); }

        public static Entry Enter(string module, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            if (string.IsNullOrWhiteSpace(module) || module.Length > 256)
                throw new ArgumentException("Use a non-empty module instance key of at most 256 chars.", "module");
            lock (Gate)
            {
                var e = new Entry(module, NextId("s"), Epoch);
                Active[module] = e;
                Append(e, null, "enter", "", "", value, file, member, line);
                return e;
            }
        }

        public static Request Start(Entry e, string operation, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            if (e == null) throw new ArgumentNullException("e");
            lock (Gate)
            {
                var r = new Request(e, NextId("r"), TrimValue(operation));
                Append(e, r, "start", "", "", value, file, member, line);
                return r;
            }
        }

        public static void Load(Entry e, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            { Record(e, "load", "", value, file, member, line); }

        public static void Step(Entry e, string name, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            { Record(e, "step", name, value, file, member, line); }

        // A sampled manager is not evidence of a particular OnEnter/OnExit invocation.
        // Keep sampled handles out of Active so they cannot invalidate application requests.
        internal static Entry ObservedManager(string module)
        {
            lock (Gate) return new Entry(module, NextId("obs"), Epoch);
        }

        internal static void Observed(Entry e, string name, string value, [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            { Record(e, "observed", name, value, file, member, line); }

        public static void Exit(Entry e, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            { Record(e, "exit", "", value, file, member, line); }

        public static void Cleanup(Entry e, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            { Record(e, "cleanup", "", value, file, member, line); }

        public static void Complete(Request r, string value = "", [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            if (r == null) throw new ArgumentNullException("r");
            lock (Gate) Append(r.Origin, r, "complete", "", "", value, file, member, line);
        }

        // Place immediately AFTER successful actual mutation/read-back. Never call on guard, scheduling or failed setter.
        public static void Written(Request r, string target, string key, string value,
            [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            if (r == null) throw new ArgumentNullException("r");
            lock (Gate) Append(r.Origin, r, "write", target, key, value, file, member, line);
        }

        // For a shared resource with EXPLICIT ownership, including multiple concurrent modules. Do not infer ownership
        // from the material name/value. Pass the observed target owner, not the origin captured by the callback.
        public static void WrittenTo(Request r, Entry owner, string target, string key, string value,
            [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            if (r == null || owner == null) throw new ArgumentNullException(r == null ? "r" : "owner");
            lock (Gate) Append(r.Origin, r, "write", target, key, value, file, member, line, owner);
        }

        // Optional guard for instrumented example/fixtures. This recorder never decides whether the application writes.
        public static bool IsCurrent(Entry e)
        {
            if (e == null) return false;
            Entry active;
            lock (Gate) return Active.TryGetValue(e.Module, out active) && ReferenceEquals(e, active);
        }

        static void Record(Entry e, string kind, string key, string value, string file, string member, int line)
        {
            if (e == null) throw new ArgumentNullException("e");
            lock (Gate)
            {
                Entry active;
                if ((kind == "exit" || kind == "cleanup") &&
                    Active.TryGetValue(e.Module, out active) && ReferenceEquals(active, e)) Active.Remove(e.Module);
                Append(e, null, kind, "", key, value, file, member, line);
            }
        }

        // Gate serializes classification, publication, cursors and epoch boundaries. No remote input fabricates these events.
        static void Append(Entry e, Request r, string kind, string target, string key, string value,
            string file, string member, int line, Entry owner = null)
        {
            Entry active;
            Active.TryGetValue(e.Module, out active);
            bool current = ReferenceEquals(e, active);
            string cls = !current && kind == "complete" ? "late_return" :
                         kind == "write" && (!current || (owner != null && !ReferenceEquals(e, owner))) ? "stale_write" : "normal";
            Func<FrameSample> provider = FrameProvider;
            FrameSample sample = provider == null ? new FrameSample { Frame = -1, Mode = "unavailable" } : provider();
            long seq = ++Sequence;
            Ring[(int)((seq - 1) % Capacity)] = new TraceEvent {
                seq = seq, epoch = Epoch, module = e.Module, session = e.Session, activeSession = active == null ? "" : active.Session,
                originEpoch = e.Epoch, request = r == null ? "" : r.Id, operation = r == null ? "" : r.Operation,
                kind = kind, classification = cls, target = TrimValue(target), targetEpoch = owner == null ? "" : owner.Epoch,
                targetModule = owner == null ? "" : owner.Module, targetSession = owner == null ? "" : owner.Session,
                key = TrimValue(key), value = TrimValue(value),
                source = Source(file), member = TrimValue(member, 160), line = line, frame = sample.Frame, frameMode = sample.Mode,
                thread = System.Threading.Thread.CurrentThread.ManagedThreadId, time = Clock.Elapsed.TotalSeconds,
                utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            if (Count < Capacity) Count++;
        }

        public static Page Read(string cursor = "", int limit = 128)
        {
            lock (Gate)
            {
                long first = Sequence - Count + 1, last = 0;
                var p = new Page { ok = true, epoch = Epoch, nextCursor = "", firstAvailable = first, latest = Sequence,
                    events = new TraceEvent[0], gapReason = "", error = "", coverage = Coverage };
                if (limit < 1 || limit > MaxPage) return Invalid(p, "limit must be 1..256");
                if (!string.IsNullOrEmpty(cursor))
                {
                    int i = cursor.IndexOf(':');
                    Guid g;
                    if (cursor.Length > 64 || i != 32 || !Guid.TryParseExact(cursor.Substring(0, i), "N", out g) ||
                        !long.TryParse(cursor.Substring(i + 1), NumberStyles.None, CultureInfo.InvariantCulture, out last))
                        return Invalid(p, "invalid cursor");
                    if (!string.Equals(Epoch, g.ToString("N"), StringComparison.Ordinal))
                    {
                        p.gap = true; p.gapReason = "epoch_changed"; p.dropped = -1; last = first - 1;
                    }
                    else if (last > Sequence) return Invalid(p, "cursor ahead of recorder");
                }
                if (last < first - 1)
                {
                    p.gap = true; p.gapReason = "buffer_overflow"; p.dropped = first - 1 - last; last = first - 1;
                }
                int n = (int)Math.Min((long)limit, Sequence - last);
                p.events = new TraceEvent[n];
                for (int i = 0; i < n; i++) p.events[i] = Ring[(int)((last++) % Capacity)].Copy();
                p.hasMore = last < Sequence;
                p.nextCursor = Epoch + ":" + last.ToString(CultureInfo.InvariantCulture);
                return p;
            }
        }

        static Page Invalid(Page p, string error) { p.ok = false; p.error = error; return p; }
    }
}
