// Optional Editor-only adapter. No SDK assembly reference, no media control calls.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;

namespace Framework.XYEditor.Bridge
{
    internal sealed class XYTraceAvPro
    {
        const string PlayerName = "RenderHeads.Media.AVProVideo.MediaPlayer";
        static readonly Type Player = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().FirstOrDefault(t => t.FullName == PlayerName);
        internal static bool Available => Player != null;
        readonly Dictionary<Component, Listener> hooks = new Dictionary<Component, Listener>();
        readonly XYTraceProbe.Entry entry;
        readonly GameObject root;
        readonly Func<bool> live;

        internal XYTraceAvPro(XYTraceProbe.Entry entry, GameObject root, Func<bool> live)
        {
            this.entry = entry;
            this.root = root;
            this.live = live;
        }

        internal int Attached => hooks.Values.Count(h => h.Attached);

        internal void Refresh()
        {
            if (!Available) return;
            foreach (var player in hooks.Keys.Where(p => !p || !p.transform.IsChildOf(root.transform)).ToArray())
            {
                hooks[player].Dispose();
                hooks.Remove(player);
            }
            foreach (var player in root.GetComponentsInChildren(Player, true))
            {
                if (!player || hooks.ContainsKey(player)) continue;
                var listener = new Listener(this, player);
                hooks.Add(player, listener);
                listener.Attach();
            }
        }

        internal void Sample()
        {
            foreach (var listener in hooks.Values) listener.Sample();
        }

        internal void Clear()
        {
            foreach (var listener in hooks.Values) listener.Dispose();
            hooks.Clear();
        }

        sealed class Listener
        {
            readonly XYTraceAvPro owner;
            readonly Component player;
            readonly string id;
            object events;
            Delegate callback;
            MethodInfo remove, clock;
            PropertyInfo control, opened;
            bool? wasOpen;
            double nextTime, lastPosition = double.NaN;
            bool disposed;
            internal bool Attached { get; private set; }

            internal Listener(XYTraceAvPro owner, Component player)
            {
                this.owner = owner;
                this.player = player;
                id = player.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            }

            bool Live => !disposed && player && owner.live() && player.transform.IsChildOf(owner.root.transform);
            void Report(string key, string detail = "")
            {
                if (Live) XYTraceProbe.Observed(owner.entry, "avpro." + key, id + detail);
            }

            internal void Attach()
            {
                try
                {
                    // Use the SDK's public UnityEvent<TPlayer,TEvent,TError> signature.
                    events = Player.GetProperty("Events")?.GetValue(player);
                    if (events == null) throw new MissingMemberException();
                    var add = events.GetType().GetMethods().Single(m => m.Name == "AddListener"
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsGenericType
                        && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(UnityAction<,,>));
                    var handler = add.GetParameters()[0].ParameterType;
                    var args = handler.GetGenericArguments();
                    if (args[0] != Player || !args[1].IsEnum || !args[2].IsEnum) throw new MissingMemberException();
                    remove = events.GetType().GetMethod("RemoveListener", new[] { handler });
                    if (remove == null) throw new MissingMemberException();
                    var target = typeof(Listener).GetMethod(nameof(OnMediaEvent), BindingFlags.NonPublic | BindingFlags.Instance);
                    callback = Delegate.CreateDelegate(handler, this, target.MakeGenericMethod(args));
                    control = Player.GetProperty("Control");
                    opened = Player.GetProperty("MediaOpened");
                    clock = control?.PropertyType.GetMethod("GetCurrentTime", Type.EmptyTypes);
                    add.Invoke(events, new object[] { callback });
                    Attached = true;
                    Report("attached");
                    if (clock == null || opened == null) Report("samplingIncomplete");
                }
                catch (Exception)
                {
                    Report("eventsUnavailable");
                    Dispose();
                }
            }

            void OnMediaEvent<TPlayer, TEvent, TError>(TPlayer sender, TEvent kind, TError error)
            {
                if (!ReferenceEquals(sender, player) || !Live) return;
                // Never relay media paths, URLs, headers or unfiltered SDK messages.
                string name = kind.ToString();
                switch (name)
                {
                    case "Started":
                    case "FirstFrameReady":
                    case "ReadyToPlay":
                    case "MetaDataReady":
                    case "FinishedPlaying":
                    case "Closing":
                        Report(name);
                        if (name == "Closing") { lastPosition = double.NaN; nextTime = 0; }
                        break;
                    case "Error": Report("Error", "=" + error); break;
                }
            }

            internal void Sample()
            {
                if (!Attached || !Live) return;
                try
                {
                    if (opened != null)
                    {
                        bool value = (bool)opened.GetValue(player);
                        if (value != wasOpen) Report("mediaOpened", "=" + value);
                        wasOpen = value;
                        if (!value) return;
                    }
                    if (clock == null || EditorApplication.timeSinceStartup < nextTime) return;
                    nextTime = EditorApplication.timeSinceStartup + 0.5;
                    object current = control.GetValue(player);
                    if (current == null) return;
                    var seconds = Convert.ToDouble(clock.Invoke(current, null), CultureInfo.InvariantCulture);
                    if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 || seconds == lastPosition) return;
                    lastPosition = seconds;
                    Report("positionSeconds", "=" + seconds.ToString("0.###", CultureInfo.InvariantCulture));
                }
                catch (Exception)
                {
                    clock = null;
                    opened = null;
                    Report("samplingUnavailable");
                }
            }

            internal void Dispose()
            {
                if (disposed) return;
                disposed = true;
                Attached = false;
                if (callback == null || remove == null) return;
                try { remove.Invoke(events, new object[] { callback }); }
                catch (Exception) { XYTraceProbe.Observed(owner.entry, "avpro.detachFailed", id); }
            }
        }
    }
}
