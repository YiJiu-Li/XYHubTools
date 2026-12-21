using System;
using System.Linq;
using System.Threading.Tasks;
using S=Framework.XYEditor.Bridge.SemanticBatchCore;
class Qa {
 static int checks,writes;
 static string[] values=Enumerable.Repeat("A",20).ToArray();
 static bool reject;
 static void Check(bool yes,string note){if(!yes)throw new Exception(note);checks++;Console.WriteLine("PASS "+note);}
 static S.Row Inspect(string spec){
   int i=int.Parse(spec);
   if(i==6 && reject)throw new InvalidOperationException("Ambiguous");
   return new S.Row{Spec=spec,ComponentId="Light"+spec,Property="m_Enabled",Old=values[i],Next="B"};
 }
 static void Write(S.Row r){writes++;values[int.Parse(r.Spec)]=r.Next;}
 static string Read(S.Row r){return values[int.Parse(r.Spec)];}
 static S.Report Apply(string planId){return S.Apply("P","s1",planId,Inspect,Write,Read);}
 static void Main(){
   string[] specs=Enumerable.Range(0,20).Select(x=>x.ToString()).ToArray();
   Func<S.Report> plan=()=>S.Plan("P","s1",specs,Inspect);
   reject=true;var p=plan();
   Check(!p.Ok && p.PlanId==null && p.States[6]=="failed" && p.States.Count(x=>x=="notExecuted")==19 && writes==0,"step 7 of 20 rejected before write");
   reject=false;p=plan();values[6]="C";var result=Apply(p.PlanId);
   Check(!result.Ok && result.States[6]=="failed" && writes==0,"old value changed at step 7 before commit");
   values[6]="A";p=plan();result=S.Apply("P","s2",p.PlanId,Inspect,Write,Read);
   Check(!result.Ok && writes==0,"session mismatch");
   p=plan();result=S.Apply("Q","s1",p.PlanId,Inspect,Write,Read);
   Check(!result.Ok && writes==0,"project mismatch");
   p=plan();result=S.Apply("P","s1",p.PlanId,Inspect,r=>{Write(r);if(writes==2)values[0]="C";},Read);
   Check(!result.Ok && result.States[0]=="failed" && result.States[19]=="verified","later callback changed earlier value on final read");
   values=Enumerable.Repeat("A",20).ToArray();writes=0;p=plan();
   result=S.Apply("P","s1",p.PlanId,Inspect,r=>{Write(r);if(writes==3)throw new Exception("no ack");},Read);
   Check(!result.Ok && result.States[2]=="verified" && result.States[3]=="notExecuted" && writes==3,"write interrupted but confirmed by readback, then stopped");
   values=Enumerable.Repeat("A",20).ToArray();writes=0;p=plan();
   result=S.Apply("P","s1",p.PlanId,Inspect,r=>{Write(r);if(writes==3)throw new Exception("no ack");},r=>{if(r.Spec=="2")throw new Exception("no readback");return Read(r);});
   Check(!result.Ok && result.States[2]=="unknown" && result.States[3]=="notExecuted" && writes==3,"unknown after write, remaining steps stopped");
   Check(!Apply(p.PlanId).Ok && writes==3,"unknown not replayed");
   p=plan();result=Apply(p.PlanId);
   Check(result.Ok && result.States.All(x=>x=="verified") && writes==20,"readback of all rows, unchanged fields skipped");
   Console.WriteLine("Passed: "+checks);
 }
}
