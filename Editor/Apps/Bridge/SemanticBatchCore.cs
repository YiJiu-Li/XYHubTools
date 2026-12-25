using System;
using System.Collections.Generic;
using System.Linq;

namespace Framework.XYEditor.Bridge
{
    // A ticket is single-use. Only the Editor owns its baseline; clients cannot submit it back as truth.
    internal static class SemanticBatchCore
    {
        internal class Row
        {
            internal string Spec, Scope, ObjectId, ComponentId, Property, Type, Old, Next;
            internal object GoAnchor, ComponentAnchor, OldLink, AddedComponent;
            internal int GoInstance, ComponentInstance, SceneHandle;
            internal string Scene, Path;
            internal bool SameTarget(Row x) =>
                ReferenceEquals(GoAnchor,x.GoAnchor) && ReferenceEquals(ComponentAnchor,x.ComponentAnchor) &&
                ReferenceEquals(OldLink,x.OldLink) && Scope == x.Scope && ObjectId == x.ObjectId && ComponentId == x.ComponentId &&
                GoInstance == x.GoInstance && ComponentInstance == x.ComponentInstance &&
                Scene == x.Scene && SceneHandle == x.SceneHandle && Path == x.Path &&
                Property == x.Property && Type == x.Type;
        }

        internal sealed class Ticket
        {
            internal string Project, Session, Id;
            internal readonly DateTime Expiry = DateTime.UtcNow.AddMinutes(5);
            internal Row[] Rows;
        }
        internal sealed class Report
        {
            internal string Error, PlanId;
            internal Row[] Rows;
            internal string[] States, Reasons;
            internal int Attempts;
            internal bool Ok => Error == null;
        }
        static readonly Dictionary<string,Ticket> Pending = new Dictionary<string,Ticket>();

        static Report Init(int count)
        {
            return new Report { Rows = new Row[count], Reasons = new string[count],
                States = Enumerable.Repeat("notExecuted", count).ToArray() };
        }
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        internal static void Invalidate() => Pending.Clear();
        static void Sweep()
        {
            foreach(var id in Pending.Where(p => p.Value.Expiry <= DateTime.UtcNow).Select(p => p.Key).ToArray())
                Pending.Remove(id);
        }
        static bool Overlap(string a, string b) =>
            a == b || a.StartsWith(b+".",StringComparison.Ordinal) || b.StartsWith(a+".",StringComparison.Ordinal);

        internal static Report Plan(string project, string session, string[] specs, Func<string,Row> inspect)
        {
            Check(!string.IsNullOrEmpty(project) && !string.IsNullOrEmpty(session),"Unbound Editor");
            Check(specs != null && specs.Length >= 1 && specs.Length <= 50, "Expected 1..50 edits");
            var r = Init(specs.Length);
            for(int i=0;i<specs.Length;i++)
            {
                try
                {
                    var row = inspect(specs[i]);
                    r.Rows[i] = row;
                    Check(!r.Rows.Take(i).Any(x => x != null && x.ComponentId == row.ComponentId &&
                        Overlap(x.Property, row.Property)), "Overlapping writes in one plan");
                }
                catch(Exception e) { r.Error = "Semantic preflight rejected"; r.States[i]="failed"; r.Reasons[i]=e.Message; }
            }
            if (!r.Ok) return r;
            Sweep();
            Check(Pending.Count < 32,"Too many active plans; wait for expiration");
            var t = new Ticket { Project=project, Session=session, Id=Guid.NewGuid().ToString("N"), Rows=r.Rows };
            Pending.Add(t.Id,t);
            r.PlanId = t.Id;
            return r;
        }

        internal static Report Apply(string project, string session, string id, Func<string,Row> inspect,
            Action<Row> write, Func<Row,string> read)
        {
            Sweep();
            Ticket t;
            if(id==null || !Pending.TryGetValue(id,out t)){
                var refused=Init(0);refused.Error="Unknown, expired, or consumed plan";return refused;
            }
            Pending.Remove(id);
            var r=Init(t.Rows.Length); r.Rows=t.Rows;
            if(project!=t.Project || session!=t.Session) { r.Error="Project or Editor session changed"; return r; }
            Action<int> guard = i => {
                var then=t.Rows[i]; var now=inspect(then.Spec);
                Check(then.SameTarget(now) && then.Old==now.Old && then.Next==now.Next,
                    "Target, old value, editability, or resolved input changed");
            };
            // First pass MUST complete before write #1. Re-check each step again: callbacks may mutate later rows.
            for(int i=0;i<t.Rows.Length;i++)
            {
                try { guard(i); }
                catch(Exception e){r.Error=r.Reasons[i]=e.Message; r.States[i]="failed"; return r;}
            }
            Func<Report> finish = () => {
                // A later OnValidate may have changed an earlier field. Do not promise it is still set.
                for(int k=0;k<t.Rows.Length;k++) if(r.States[k]=="verified") {
                    try { var current=read(t.Rows[k]); if(current!=t.Rows[k].Next) {
                        r.States[k]="failed";r.Reasons[k]="Final readback changed; observed="+current;
                        if(r.Error==null)r.Error=r.Reasons[k];
                    }} catch(Exception e) {
                        r.States[k]="unknown";r.Reasons[k]="Final readback unavailable: "+e.Message;
                        if(r.Error==null)r.Error=r.Reasons[k];
                    }
                }
                return r;
            };
            for(int i=0;i<t.Rows.Length;i++)
            {
                var row=t.Rows[i];
                try { guard(i); }
                catch(Exception e){r.Error=r.Reasons[i]=e.Message; r.States[i]="failed"; return finish();}
                bool issued=false;
                try {
                    if(row.Old!=row.Next) {r.Attempts++;issued=true;write(row);}
                    string actual=read(row);
                    if(actual!=row.Next) {r.Error="Readback differs from requested value";r.Reasons[i]=r.Error+"; observed="+actual;r.States[i]="failed";return finish();}
                    r.States[i]="verified";
                }
                catch(Exception e){
                    r.Error=e.Message;r.Reasons[i]=e.Message;r.States[i]="failed";
                    if(issued){
                        // An error after issuing a write is not proof that the edit failed. Re-read
                        // if identity remains available; report unknown rather than replay if it isn't.
                        try{var current=read(row);r.States[i]=current==row.Next?"verified":"failed";
                            r.Reasons[i]+="; post-error readback="+current;}
                        catch(Exception re){r.States[i]="unknown";r.Reasons[i]+="; no readback: "+re.Message;}
                    }
                    return finish();
                }
            }
            return finish();
        }
    }
}
