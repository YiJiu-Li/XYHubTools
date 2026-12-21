using System;
using System.Threading;

namespace Framework.XYEditor.Bridge
{
    // The editor main-thread queue does not carry ExecutionContext. Keep the accepting
    // session across awaits and explicitly re-enter it when invoking the queued callback.
    internal static class BridgeSessionFence
    {
        private static readonly AsyncLocal<string> Inbound = new AsyncLocal<string>();
        private static string _current;
        internal static string Current { get { return Volatile.Read(ref _current); } }
        internal static void Start() { Volatile.Write(ref _current, Guid.NewGuid().ToString("N")); }
        internal static void Stop() { Volatile.Write(ref _current, null); }

        internal sealed class Scope : IDisposable
        {
            private readonly string _previous;
            internal Scope(string session) { _previous = Inbound.Value; Inbound.Value = session; }
            public void Dispose() { Inbound.Value = _previous; }
        }

        internal static Action Guard(Action action)
        {
            string owner = Inbound.Value;
            if (owner == null) return action; // unrelated editor UI and lifecycle callbacks
            return () =>
            {
                if (!string.Equals(owner, Current, StringComparison.Ordinal)) return;
                using (new Scope(owner)) action();
            };
        }
    }
}
