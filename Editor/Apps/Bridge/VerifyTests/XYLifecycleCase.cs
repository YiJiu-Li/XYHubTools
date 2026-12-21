// This driver owns its state. It never calls application entry points or changes a scene.
using System;
using System.Collections.Generic;
using System.Linq;
using Framework.XYEditor.Bridge;

namespace Framework.XYEditor.Bridge.VerifyTests
{
    public static class XYLifecycleCase
    {
        public interface ISkySlot
        {
            object Material { get; set; }
            object Shared { get; }
            object Baseline { get; }
            string Identity(object material);
            void RegisterManager(string id);
            void RemoveManager(string id);
            int ManagerCount { get; }
        }
        [Serializable] public sealed class Snapshot
        {
            public string phase, active, material, lastWriter;
            public int managers, endings, writes;
        }
        [Serializable] public sealed class CaseReport
        {
            public string scenario, module, epoch, status, problem, fixtureConsoleLog, driverAssemblyMvid, probeAssemblyMvid;
            public Snapshot[] states;
            public XYTraceProbe.TraceEvent firstAnomaly;
            public XYTraceProbe.TraceEvent[] around;
            public int lateReturns, staleWrites;
            public bool expectedNegativeControl;
        }
        static string Tail()
        {
            var p = XYTraceProbe.Read("", XYTraceProbe.MaxPage);
            for (int i = 0; p.ok && p.hasMore && i < 8; ++i)
                p = XYTraceProbe.Read(p.nextCursor, XYTraceProbe.MaxPage);
            if (!p.ok || p.hasMore) throw new InvalidOperationException("trace busy: unable to take a bounded checkpoint");
            return p.nextCursor;
        }

        public static CaseReport Run(string mode, ISkySlot slot)
        {
            if (!(mode == "normal" || mode == "fast" || mode == "guarded" || mode == "stale"))
                throw new ArgumentException("Unsupported fixture mode");
            if (slot == null || slot.Baseline == null || slot.Shared == null || ReferenceEquals(slot.Shared, slot.Baseline) ||
                !ReferenceEquals(slot.Material, slot.Baseline)) throw new ArgumentException("Invalid fixture materials");
            var module = "xy.verify/" + Guid.NewGuid().ToString("N");
            var states = new List<Snapshot>(); var issues = new List<string>();
            var cursor = Tail();
            XYTraceProbe.Entry current = null;
            string writer = ""; int writes = 0, endings = 0;
            void Expect(bool matches, string message) { if (!matches) issues.Add(message); }
            void SnapshotNow(string phase) => states.Add(new Snapshot { phase = phase, active = current?.Session ?? "",
                managers = slot.ManagerCount, material = slot.Identity(slot.Material), lastWriter = writer, writes = writes, endings = endings });
            XYTraceProbe.Entry Enter(string name)
            {
                var e = XYTraceProbe.Enter(module,name); current = e; slot.RegisterManager(e.Session);
                SnapshotNow("enter-" + name);
                int count = states[states.Count - 1].managers;
                Expect(count == 1, $"Expected one manager on entry {name}, observed {count}");
                return e;
            }
            void Leave(XYTraceProbe.Entry e, string name)
            {
                XYTraceProbe.Exit(e,name); slot.RemoveManager(e.Session);
                if (ReferenceEquals(current,e)) { slot.Material = slot.Baseline; current = null; writer = ""; }
                XYTraceProbe.Cleanup(e,"fixture manager removed; baseline restored"); SnapshotNow("exit-" + name);
            }
            Action Callback(XYTraceProbe.Entry e, string name)
            {
                XYTraceProbe.Load(e,name);
                var request = XYTraceProbe.Start(e,"skybox-load",name);
                // Closure holds the immutable original request, never a global request/session looked up at completion.
                return () => {
                    XYTraceProbe.Complete(request,name);
                    if (ReferenceEquals(current,e) || mode == "stale")
                    {
                        // Both requests assign THE SAME material. Readback alone cannot identify the writer.
                        slot.Material = slot.Shared; ++writes; writer = e.Session;
                        XYTraceProbe.Written(request,"fixture/sky","material",slot.Identity(slot.Material));
                        ++endings;
                        XYTraceProbe.Written(request,"fixture/flow","endings",endings.ToString());
                    }
                    SnapshotNow("release-" + name);
                };
            }
            SnapshotNow("base");
            var a = Enter("A"); var releaseA = Callback(a,"A");
            XYTraceProbe.Entry b = null;
            try {
                if (mode == "normal")
                {
                    releaseA(); Expect(writes == 1 && endings == 1, "normal completion missing"); Leave(a,"A");
                }
                else {
                    Leave(a,"A"); Expect(slot.ManagerCount == 0 && ReferenceEquals(slot.Material,slot.Baseline),"exit A cleanup failed");
                    if (mode == "fast") {
                        releaseA(); Expect(writes == 0 && endings == 0 && ReferenceEquals(slot.Material,slot.Baseline),"write after fast exit");
                    } else {
                        b = Enter("B"); var releaseB = Callback(b,"B");
                        releaseB(); Expect(writes == 1 && endings == 1 && writer == b.Session,"B completion missing");
                        releaseA(); bool stale = mode == "stale";
                        Expect(ReferenceEquals(slot.Material,slot.Shared) && writer == (stale ? a.Session : b.Session) &&
                            writes == (stale ? 2 : 1) && endings == (stale ? 2 : 1), "ownership/write/end-flow count mismatch");
                        Leave(b,"B");
                    }
                }
                Expect(slot.ManagerCount == 0 && current == null && ReferenceEquals(slot.Material,slot.Baseline),"baseline not restored");
            } finally {
                if (current != null) Leave(current,"teardown");
            }
            var events = new List<XYTraceProbe.TraceEvent>();
            for (int i = 0; i < 8; i++) {
                var p = XYTraceProbe.Read(cursor, XYTraceProbe.MaxPage);
                if (!p.ok || p.gap) { issues.Add("trace evidence unavailable: " + p.gapReason); break; }
                events.AddRange(p.events.Where(x => x.module == module)); cursor = p.nextCursor;
                if (!p.hasMore) break;
                if (i == 7) issues.Add("trace evidence truncated");
            }
            var late = events.Where(x => x.classification == "late_return").ToArray();
            var staleEvents = events.Where(x => x.classification == "stale_write").ToArray();
            var first = staleEvents.FirstOrDefault();
            Expect(late.Length == (mode == "normal" ? 0 : 1), "late_return count mismatch");
            Expect(staleEvents.Length == (mode == "stale" ? 2 : 0),"stale_write count mismatch");
            if (late.Length > 0)
                Expect(late[0].session == a.Session && late[0].activeSession == (b?.Session ?? ""),"late_return ownership mismatch");
            if (mode == "stale" && first != null)
                Expect(first.session == a.Session && first.activeSession == b.Session && first.request == late.FirstOrDefault()?.request &&
                       first.key == "material" && first.source != "" && first.line > 0,"stale write attribution missing");
            var center = first ?? late.FirstOrDefault() ?? events.FirstOrDefault(x => x.kind == "write");
            int n = center == null ? -1 : events.IndexOf(center);
            return new CaseReport { scenario = mode, module = module,
                driverAssemblyMvid = typeof(XYLifecycleCase).Assembly.ManifestModule.ModuleVersionId.ToString(),
                probeAssemblyMvid = typeof(XYTraceProbe).Assembly.ManifestModule.ModuleVersionId.ToString(), epoch = events.FirstOrDefault()?.epoch ?? "",
                status = issues.Count == 0 ? "passed" : "failed", problem = string.Join("; ",issues), states = states.ToArray(),
                firstAnomaly = first, expectedNegativeControl = mode == "stale",
                around = n < 0 ? new XYTraceProbe.TraceEvent[0] : events.Skip(Math.Max(n - 1, 0)).Take(3).ToArray(),
                staleWrites = staleEvents.Length, lateReturns = late.Length };
        }
    }
}
