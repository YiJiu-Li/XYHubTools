using System;
using System.Linq;
using System.Threading.Tasks;
using Slot = XY.Lifecycle.PointSessionSlot<object>;
using Trace = Framework.XYEditor.Bridge.XYTraceProbe;

class LifecycleAcceptance
{
    static int passed;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    static async Task Reenter(bool guard, bool shared)
    {
        Trace.NewEpoch();
        object baseline = new object(), sky = baseline, bMarker = new object();
        int writes = 0, mounts = 0;
        var slot = new Slot(() => sky, value => { sky = value; ++writes; }, value => value != null);
        var a = slot.Enter();
        var entryA = Trace.Enter("sample");
        var request = Trace.Start(entryA, "load");
        var gate = new TaskCompletionSource<object>();
        Trace.Entry entryB = null;
        async Task Resume()
        {
            var loaded = await gate.Task;
            Trace.Complete(request);
            if (guard)
            {
                if (!slot.TryAssign(a, loaded, true)) return;
                if (slot.CanContinue(a, false)) ++mounts;
            }
            else { sky = loaded; ++writes; } // Intentional negative control
            Trace.WrittenTo(request, entryB, "sky", "material", ReferenceEquals(sky,bMarker) ? "B" : "A");
        }
        var pending = Resume();
        Trace.Exit(entryA);
        slot.Exit(a);
        Trace.Cleanup(entryA);
        var b = slot.Enter();
        entryB = Trace.Enter("sample");
        if (!slot.TryAssign(b, bMarker, true)) throw new Exception("B not assigned");
        slot.Exit(a);
        gate.SetResult(shared ? bMarker : new object());
        await pending;
        var events = Trace.Read().events;
        Check(a.Token.IsCancellationRequested && slot.CanContinue(b,true) && mounts == 0 &&
              events.Count(e => e.classification == "late_return") == 1 &&
              events.Count(e => e.classification == "stale_write") == (guard ? 0 : 1) &&
              writes == (guard ? 1 : 2) && (ReferenceEquals(sky,bMarker) == (guard || shared)),
              "A returns after B, guard=" + guard + ", same material=" + shared);
        slot.Exit(b);
        Trace.Exit(entryB);
        Check(guard || shared ? sky == baseline : sky != baseline, "only restore owned value");
    }

    static void Main()
    {
        foreach (bool guard in new[] { false, true })
            foreach (bool shared in new[] { false, true })
                Reenter(guard, shared).GetAwaiter().GetResult();
        object baseline = new object(), sky = baseline;
        var slot = new Slot(() => sky, value => sky = value, value => value != null);
        var a = slot.Enter();
        Check(!slot.TryAssign(a, null, true) && sky == baseline, "empty result preserves baseline");
        Check(!slot.TryAssign(a,new object(),false) && !slot.CanContinue(a,false) && sky == baseline,
              "destroyed component prevents assignment and mount");
        bool revoked = false;
        a.Token.Register(() => revoked = !slot.CanContinue(a, true));
        var b = slot.Enter();
        Check(revoked && a.Token.IsCancellationRequested, "revoke before cancellation callback");
        if (!slot.TryAssign(b, new object(), true)) throw new Exception("missing write");
        object external = sky = new object();
        Check(!slot.TryAssign(b, new object(), true) && sky == external, "external takeover blocks next write");
        slot.Exit(b);
        slot.Exit(b);
        Check(sky == external && !slot.CanContinue(b,true), "idempotent cleanup preserves external owner");
        Console.WriteLine("Passed: " + passed);
    }
}
