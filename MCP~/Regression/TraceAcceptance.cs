using System;
using System.Linq;
using System.Threading.Tasks;
using T=Framework.XYEditor.Bridge.XYTraceProbe;
class Qa {
 static int n;
 static void Check(bool yes,string note){if(!yes)throw new Exception(note);n++;Console.WriteLine("PASS "+note);}
 static void Main(){
    T.NewEpoch();
    var start = T.Read().nextCursor;
    var a=T.Enter("qa");var ra=T.Start(a,"load");T.Exit(a);
    var b=T.Enter("qa");var rb=T.Start(b,"load");T.Complete(rb);T.Written(rb,"sky","material","same");
    T.Complete(ra);T.Written(ra,"sky","material","same");T.Cleanup(a);
    var q=T.Read(start);var p=T.Read(start,2);
    Check(q.events.Length==10 && p.events.Length==2 && p.hasMore && T.Read(p.nextCursor).events.Length==8,"two independent cursors");
    Check(q.events[7].classification=="late_return" && q.events[8].classification=="stale_write" && q.events[6].classification=="normal","same-value late return vs stale write");
    Check(q.events[8].session==a.Session && q.events[8].activeSession==b.Session && q.events[8].request==ra.Id && q.events[8].line>0,"owner and call site");
    Check(T.IsCurrent(b) && !T.IsCurrent(a),"old cleanup leaves new session current");
    q.events[0].value="tamper";Check(T.Read(start).events[0].value!="tamper","read snapshots independent");
    var cursor=q.nextCursor;
    Parallel.For(0,T.Capacity+3,i=>T.Step(b,"event",i.ToString()));
    var page=T.Read(cursor,256);
    Check(page.gap && page.gapReason=="buffer_overflow" && page.dropped==3,"concurrent overflow exact count");
    long prev=page.firstAvailable-1;int count=0;
    while(true) {foreach(var e in page.events){if(e.seq!=++prev)throw new Exception("seq");count++;} if(!page.hasMore)break;page=T.Read(page.nextCursor,256);}
    Check(count==T.Capacity,"paged ring has no duplicate or missing events");
    Check(!T.Read("bogus").ok&&!T.Read("",0).ok&&!T.Read("",257).ok,"invalid cursor or page size");
    T.NewEpoch();var newer=T.Enter("qa");T.Written(ra,"sky","material","same");
    var cross=T.Read(cursor);Check(cross.gap && cross.gapReason=="epoch_changed" && cross.events.Last().classification=="stale_write" && T.IsCurrent(newer),"reload gap and previous epoch rejected");
    Console.WriteLine("Passed: "+n);
 }
}
