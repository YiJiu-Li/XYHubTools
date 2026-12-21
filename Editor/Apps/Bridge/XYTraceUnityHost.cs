// Installed in the Editor assembly, never in the player. Sampling does not modify any scene or runtime asset.
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    [InitializeOnLoad]
    internal static class XYTraceUnityHost
    {
        internal const string AdapterKey = "Framework.XYEditor.Bridge.Trace.v1";
        static readonly int MainThread;
        static int LatestFrame = -1;

        static XYTraceUnityHost()
        {
            MainThread = Thread.CurrentThread.ManagedThreadId;
            XYTraceProbe.FrameProvider = CaptureFrame;
            EditorApplication.update += SampleFrame;
            EditorApplication.playModeStateChanged += PlayBoundary;
            // A runtime assembly cannot reference an Editor assembly even behind UNITY_EDITOR.
            // This in-process editor-only delegate lets explicitly instrumented callbacks carry an opaque token.
            AppDomain.CurrentDomain.SetData(AdapterKey,
                new Func<string, object, string, string, string, string, string, int, object>(Observe));
        }

        static void SampleFrame() { Volatile.Write(ref LatestFrame, Time.frameCount); }
        static void PlayBoundary(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;
            Volatile.Write(ref LatestFrame, -1);
            XYTraceProbe.NewEpoch();
        }

        static XYTraceProbe.FrameSample CaptureFrame()
        {
            if (Thread.CurrentThread.ManagedThreadId == MainThread)
            {
                var f = Time.frameCount;
                Volatile.Write(ref LatestFrame, f);
                return new XYTraceProbe.FrameSample { Frame = f, Mode = "unity_frame" };
            }
            var sampled = Volatile.Read(ref LatestFrame);
            return new XYTraceProbe.FrameSample { Frame = sampled, Mode = sampled < 0 ? "unavailable" : "last_editor_sample" };
        }

        // Non-network adapter for actual call sites: op, entry/request, subject, key, value, file, member, line.
        // For enter subject=module instance; start subject=operation; step subject=step; write subject=actual target.
        static object Observe(string op, object token, string subject, string key, string val, string file, string member, int line)
        {
            switch (op)
            {
                case "enter": return XYTraceProbe.Enter(subject, val, file, member, line);
                case "watch":
                    var pair = (Tuple<object, GameObject>)token;
                    XYTraceMedia.Watch((XYTraceProbe.Entry)pair.Item1, pair.Item2);
                    break;
                case "start": return XYTraceProbe.Start((XYTraceProbe.Entry)token, subject, val, file, member, line);
                case "load": XYTraceProbe.Load((XYTraceProbe.Entry)token, val, file, member, line); break;
                case "step": XYTraceProbe.Step((XYTraceProbe.Entry)token, subject, val, file, member, line); break;
                case "complete": XYTraceProbe.Complete((XYTraceProbe.Request)token, val, file, member, line); break;
                case "write": XYTraceProbe.Written((XYTraceProbe.Request)token, subject, key, val, file, member, line); break;
                case "exit":
                case "cleanup":
                    var entry = (XYTraceProbe.Entry)token;
                    if (op == "exit") XYTraceProbe.Exit(entry, val, file, member, line);
                    else XYTraceProbe.Cleanup(entry, val, file, member, line);
                    // Tick removes closed entries on the Editor thread. Callbacks
                    // already reject inactive sessions even for a worker-thread exit.
                    break;
                default: throw new ArgumentException("Unknown trace observation", "op");
            }
            return null;
        }

        // RunOnMain dispatch only. Refuse unknown operations; there is deliberately no remote append/clear endpoint.
        internal static string Execute(string json)
        {
            Dictionary<string, object> args = FlatJson.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            foreach (var key in args.Keys)
                if (key != "cursor" && key != "limit") return XyJ.Fail("trace_read: unknown parameter: " + key);
            object raw;
            if (args.TryGetValue("cursor", out raw) && !(raw is string)) return XyJ.Fail("cursor must be a string");
            string cursor = XyJ.Str(args, "cursor");
            int limit = 128;
            if (args.TryGetValue("limit", out raw))
            {
                if (!(raw is double) && !(raw is int) && !(raw is long)) return XyJ.Fail("limit must be an integer");
                double d = Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture);
                if (!(d >= 1 && d <= XYTraceProbe.MaxPage && Math.Truncate(d) == d))
                    return XyJ.Fail("limit must be an integer in 1..256");
                limit = (int)d;
            }
            var page = XYTraceProbe.Read(cursor, limit);
            XYTraceMedia.Describe(page);
            return JsonUtility.ToJson(page);
        }
    }
}
