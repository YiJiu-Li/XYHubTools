using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Video;

namespace Framework.XYEditor.Bridge
{
    // In-process Play Mode observation only. No scene components or persistent settings.
    [InitializeOnLoad]
    internal static class XYTraceMedia
    {
        const string Key = "XY.Bridge.Trace.PoiMgr";
        static readonly List<Root> Roots = new List<Root>();
        static Type[] managerTypes;
        static double nextDiscovery, nextSample;
        internal static bool ObserverEnabled => SessionState.GetBool(Key, false);

        static XYTraceMedia()
        {
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.ExitingEditMode)
                    Clear();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
        }

        // The Hub toggle is the only UI entry; keep the existing session preference and lifecycle.
        internal static void SetObserverEnabled(bool enabled)
        {
            if (enabled == ObserverEnabled) return;
            SessionState.SetBool(Key, enabled);
            if (!enabled) RemoveWhere(r => r.Passive, "observerDisabled");
            nextDiscovery = 0;
        }

        internal static void Describe(XYTraceProbe.Page page)
        {
            page.poiObserverEnabled = ObserverEnabled;
            page.mediaRoots = Roots.Count;
            page.avProAvailable = XYTraceAvPro.Available;
            page.avProListeners = Roots.Sum(r => r.AvPro.Attached);
            if (ObserverEnabled || Roots.Count != 0 || page.events.Any(e => e.kind == "observed"))
                page.coverage = "explicit probes and observed components only; manager and audio samples can miss transitions; no inferred business callbacks";
        }

        static void Clear()
        {
            RemoveWhere(r => true, "playOrDomainBoundary");
            nextDiscovery = nextSample = 0;
        }

        static void RemoveWhere(Predicate<Root> condition, string reason)
        {
            for (int i = Roots.Count - 1; i >= 0; --i)
            {
                var root = Roots[i];
                if (!condition(root)) continue;
                Roots.RemoveAt(i);
                root.Detach(reason);
            }
        }

        // Called on the Unity thread by a local adapter. The request token, not a
        // mutable "last entered module", owns all events from this registration.
        internal static void Watch(XYTraceProbe.Entry entry, GameObject go)
        {
            if (!EditorApplication.isPlaying || !go || !go.scene.IsValid() || !XYTraceProbe.IsCurrent(entry)) return;
            RemoveWhere(r => r.Object == go || r.Entry == entry, "observerReplaced");
            var root = new Root(entry, go, null);
            Roots.Add(root);
            root.Refresh();
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying) return;
            double now = EditorApplication.timeSinceStartup;
            if (now < nextSample) return;
            nextSample = now + 0.1;
            RemoveWhere(r => !r.Live, "noLongerObserved");
            bool discover = now >= nextDiscovery;
            if (discover)
            {
                nextDiscovery = now + 0.5;
                if (ObserverEnabled) DiscoverManagers();
            }
            foreach (var root in Roots)
            {
                if (discover) root.Refresh();
                root.Sample();
            }
        }

        static void DiscoverManagers()
        {
            if (managerTypes == null)
                managerTypes = TypeCache.GetTypesDerivedFrom<MonoBehaviour>()
                    .Where(t => t.Name == "PoiMgr" && !t.IsAbstract && !t.ContainsGenericParameters).ToArray();
            foreach (var type in managerTypes)
            foreach (MonoBehaviour mgr in UnityEngine.Object.FindObjectsByType(type,
                         FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!mgr || !mgr.isActiveAndEnabled || Roots.Any(r => mgr.transform.IsChildOf(r.Object.transform))) continue;
                var entry = XYTraceProbe.ObservedManager("observed:" + type.FullName + "#" + mgr.GetInstanceID());
                Roots.Add(new Root(entry, mgr.gameObject, mgr));
            }
        }

        sealed class Root
        {
            internal readonly XYTraceProbe.Entry Entry;
            internal readonly GameObject Object;
            readonly MonoBehaviour manager;
            internal readonly bool Passive;
            internal readonly XYTraceAvPro AvPro;
            internal bool Live => Object && (Passive ? manager && manager.isActiveAndEnabled : XYTraceProbe.IsCurrent(Entry));
            readonly HashSet<VideoPlayer> videos = new HashSet<VideoPlayer>();
            readonly Dictionary<AudioSource, bool> audio = new Dictionary<AudioSource, bool>();

            internal Root(XYTraceProbe.Entry entry, GameObject go, MonoBehaviour mgr)
            {
                Entry = entry;
                Object = go;
                manager = mgr;
                Passive = mgr != null;
                AvPro = new XYTraceAvPro(entry, go, () => Live);
                XYTraceProbe.Observed(Entry, Passive ? "PoiMgr.active" : "media.attached", go.GetInstanceID().ToString());
            }

            internal void Refresh()
            {
                AvPro.Refresh();
                foreach (var v in videos.Where(v => !v || !v.transform.IsChildOf(Object.transform)).ToArray())
                    Unsubscribe(v);
                foreach (var a in audio.Keys.Where(a => !a || !a.transform.IsChildOf(Object.transform)).ToArray())
                    audio.Remove(a);
                foreach (var v in Object.GetComponentsInChildren<VideoPlayer>(true))
                {
                    if (!videos.Add(v)) continue;
                    v.prepareCompleted += Prepared;
                    v.started += Started;
                    v.loopPointReached += LoopPoint;
                    v.errorReceived += Error;
                    Video(v, "video.attached");
                }
                foreach (var a in Object.GetComponentsInChildren<AudioSource>(true))
                    if (!audio.ContainsKey(a)) Audio(a, a.isPlaying);
            }

            internal void Sample()
            {
                AvPro.Sample();
                if (audio.Count == 0) return;
                foreach (var a in audio.Keys.ToArray())
                    if (a && a.transform.IsChildOf(Object.transform) && a.isPlaying != audio[a]) Audio(a, a.isPlaying);
            }

            void Audio(AudioSource a, bool playing)
            {
                audio[a] = playing;
                XYTraceProbe.Observed(Entry, "audio.isPlaying", a.GetInstanceID() + "=" + playing);
            }

            void Video(VideoPlayer player, string key)
            {
                if (Live && player && player.transform.IsChildOf(Object.transform))
                    XYTraceProbe.Observed(Entry, key, player.GetInstanceID().ToString());
            }
            void Prepared(VideoPlayer p) => Video(p, "video.prepareCompleted");
            void Started(VideoPlayer p) => Video(p, "video.started");
            void LoopPoint(VideoPlayer p) => Video(p, "video.loopPointReached");
            // Do not send the error text, URL, user paths or access tokens to MCP.
            void Error(VideoPlayer p, string message) => Video(p, "video.errorReceived");

            void Unsubscribe(VideoPlayer v)
            {
                videos.Remove(v);
                if (!v) return;
                v.prepareCompleted -= Prepared;
                v.started -= Started;
                v.loopPointReached -= LoopPoint;
                v.errorReceived -= Error;
            }

            internal void Detach(string reason)
            {
                AvPro.Clear();
                foreach (var v in videos.ToArray()) Unsubscribe(v);
                audio.Clear();
                XYTraceProbe.Observed(Entry, Passive ? "PoiMgr.observationEnded" : "media.detached", reason);
            }
        }
    }
}
