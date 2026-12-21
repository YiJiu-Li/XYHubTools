"""Offline stdio/Editor contract checks. No running Unity, sockets or credentials required."""
import importlib.util
import json
import unittest
from contextlib import nullcontext
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("xy_semantic_fixture", Path(__file__).with_name("xy_mcp_server.py"))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class SemanticBatchContract(unittest.TestCase):
    def setUp(self):
        self.project = str(Path(__file__).resolve().parent.parent)
        self.snapshot = {"projectPath":self.project, "editorSessionId":"editor-a", "generation":10, "pipelineSession":"p1"}
        self.key = "a"*32
        self.steps = [{"tool":"unity_set_property", "arguments":{"spec":"Target%d|Sample.number|2"%i}} for i in range(20)]
        self.ops=[]
        m._BATCH_TICKETS.clear()

        def call(op, message, timeout_s=120):
            self.ops.append(op)
            data={"projectPath":self.project, "editorSessionId":"editor-a","ok":True}
            if op == "batch_plan":
                specs=json.loads(message)["specs"]
                self.assertEqual(specs,[x["arguments"]["spec"] for x in self.steps])
                data.update(planId=self.key,writeAttempts=0,
                            results=[{"index":i,"status":"notExecuted","objectId":"gid:target","componentId":"gid:"+str(i),
                                      "property":"number","oldValue":0,"newValue":2} for i in range(20)])
            else:
                self.assertEqual(op,"batch_apply");self.assertEqual(json.loads(message),{"planId":self.key})
                data.update(writeAttempts=20,results=[{"index":i,"status":"verified"} for i in range(20)])
            return {"ok":True, "message":json.dumps(data)}
        self.raw=call
        for name, val in (("binding_snapshot", lambda: dict(self.snapshot)),("binding_scope",lambda snapshot:nullcontext())):
            p=patch.object(m,name,val);p.start();self.addCleanup(p.stop)
        p=patch.object(m.UP,"call",side_effect=call);self.mock=p.start();self.addCleanup(p.stop)

    def ask(self,**kw):
        r=m.handle("unity_batch",kw)
        return r.is_error,json.loads(r)

    def issue(self):
        err,r=self.ask(mode="semantic",steps=self.steps)
        self.assertFalse(err,r);self.assertEqual(r["planId"],self.key)
        self.assertEqual(r["executedSteps"],0)
        return r

    def test_default_schema_only_no_transport(self):
        self.assertEqual(self.ask(steps=self.steps)[1]["mode"],"schemaOnly")
        self.assertEqual(self.ops,[])

    def test_ticket_issued_and_consumed_exactly_once(self):
        self.issue()
        err,r=self.ask(mode="execute",planId=self.key)
        self.assertFalse(err,r);self.assertEqual([x["status"] for x in r["results"]],["verified"]*20)
        self.assertTrue(m.handle("unity_batch",{"mode":"execute","planId":self.key}).is_error)
        self.assertEqual(self.ops,["batch_plan","batch_apply"])

    def test_missing_or_incompatible_semantic_step_never_falls_back(self):
        self.steps[6]={"tool":"unity_get_component","arguments":{"target":"T"}}
        err,r=self.ask(mode="semantic",steps=self.steps)
        self.assertTrue(err);self.assertEqual(r["results"][6]["status"],"failed")
        self.assertEqual(r["writeAttempts"],0);self.assertFalse(self.ops)

    def test_changed_project_generation_pipeline_or_editor_prevents_apply(self):
        for field,value in [("generation",11),("editorSessionId","editor-b"),("projectPath",self.project+"-B"),("pipelineSession","p2")]:
            with self.subTest(field=field):
                self.issue();old=self.snapshot[field];self.snapshot[field]=value
                err,r=self.ask(mode="execute",planId=self.key)
                self.assertTrue(err);self.assertEqual(r["writeAttempts"],0)
                self.assertEqual(set(x["status"] for x in r["results"]),{"notExecuted"})
                self.snapshot[field]=old
        self.assertNotIn("batch_apply",self.ops)

    def test_ambiguous_seventh_step_editor_declines_20(self):
        def reject(op,message,**kw):
            response=self.raw(op,message,**kw);p=json.loads(response["message"]);p.pop("planId")
            p.update(ok=False,error="ambiguous",writeAttempts=0);p["results"][6]["status"]="failed"
            return {"ok":True,"message":json.dumps(p)}
        self.mock.side_effect=reject
        err,r=self.ask(mode="semantic",steps=self.steps)
        self.assertTrue(err);self.assertEqual(r["results"][6]["status"],"failed")
        self.assertEqual(self.ops,["batch_plan"]);self.assertFalse(m._BATCH_TICKETS)

    def test_disconnect_unknown_without_replay(self):
        self.issue()
        self.mock.side_effect=None;self.mock.return_value={"ok":False,"outcomeUnknown":True,"error":"disconnected"}
        err,r=self.ask(mode="execute",planId=self.key)
        self.assertTrue(err);self.assertTrue(r["outcomeUnknown"]);self.assertIsNone(r["writeAttempts"])
        self.assertEqual([x["status"] for x in r["results"]],["unknown"]*20)
        self.assertTrue(m.handle("unity_batch",{"mode":"execute","planId":self.key}).is_error)
        self.assertEqual(self.mock.call_count,2)

    def test_malformed_receipt_cannot_imply_verification(self):
        self.issue();self.mock.side_effect=None;self.mock.return_value={"ok":True,"message":'{"ok":true}'}
        err,r=self.ask(mode="execute",planId=self.key)
        self.assertTrue(err);self.assertTrue(r["outcomeUnknown"]);self.assertFalse(r["retryable"])

    def test_external_plan_or_substituted_steps_refused(self):
        self.assertTrue(m.handle("unity_batch",{"mode":"execute","planId":self.key}).is_error)
        self.issue()
        self.assertTrue(m.handle("unity_batch",{"mode":"execute","planId":self.key,"steps":self.steps}).is_error)
        self.assertNotIn("batch_apply",self.ops)

    def test_conflicting_mode_never_writes(self):
        for args in ({"mode":"schemaOnly","dry_run":False},{"mode":"semantic","dry_run":False}):
            self.assertTrue(m.handle("unity_batch",dict(args,steps=self.steps)).is_error)
        self.assertFalse(self.ops)

if __name__=="__main__": unittest.main()
