"""Offline verify orchestration with injected Pipeline replies. Does not run Unity nor open sockets."""
import contextlib
import copy
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).parent))
import xy_mcp_server as m


class VerifyTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        (root/"Assets").mkdir()
        self.source=root/"Assets"/"change.cs"; self.source.write_bytes(b"change")
        self.args={"projectPath":str(root),"changeId":"fixture-source-1","isolatedFixture":True,
                   "changes":[{"path":"Assets/change.cs","sha256":hashlib.sha256(b"change").hexdigest()}]}
        self.snapshot={"projectPath":str(root),"editorSessionId":"test-session","pipelineSession":1,"generation":1}
        self.calls=[]; self.handlers={}
        gate = patch.object(m, "_unity_call", return_value={"message":'{"ok":true,"ready":true}'})
        self.scene = gate.start()
        self.addCleanup(gate.stop)
        self.editor={"status":"ready","compiling":False,"domainReloadInProgress":False,"playMode":"stopped",
                     "codeLoadCount":1,"projectPath":str(root)}
        self.compiler={"status":"completed","failed":False,"compilationFailed":False,"errors":[]}
        self.listing=[{"fullName":m._VERIFY_PREFIX+k,"mode":"EditMode","explicit":False,"assembly":m._VERIFY_ASSEMBLY}
                      for k in m._VERIFY_CASES]
        self.records=[]
        for k,mode in m._VERIFY_CASES.items():
            neg=mode=="stale"
            case={"scenario":mode,"status":"passed","module":"xy.verify/test","epoch":"test-only","states":[{"phase":"exit"}],
                  "around":[{"kind":"write"}],"lateReturns":int(mode!="normal"),"staleWrites":2 if neg else 0,
                  "expectedNegativeControl":neg,"firstAnomaly":({"classification":"stale_write","source":"fixture.cs","line":1} if neg else None)}
            self.records.append({"fullName":m._VERIFY_PREFIX+k,"status":"Passed","message":"XYVERIFY1:"+json.dumps(case)})
        for helper, new in [("binding_snapshot",lambda require_tcp: dict(self.snapshot)),
                             ("binding_scope",lambda snapshot:contextlib.nullcontext()),
                             ("pipeline_request",self.pipeline)]:
            op=patch.object(m,helper,new); op.start(); self.addCleanup(op.stop)

    def pipeline(self, endpoint, payload, seconds):
        self.assertEqual(endpoint,"/api/exec")
        command=payload["command"]; params=payload["parameters"]
        self.calls.append(command)
        if command in self.handlers: return self.handlers[command]()
        if command=="editor status": result=self.editor
        elif command=="script recompile_status": result=self.compiler
        elif command=="job wait":
            self.assertEqual(params["condition"]["member"],"UnityEditor.EditorUtility.scriptCompilationFailed")
            self.assertIs(params["condition"]["value"],False); result={"met":True,"state":"met","value":False}
        elif command=="test list": result=self.listing
        elif command=="test status": result={"status":"no_tests"}
        elif command=="test run":
            self.assertEqual(params,{"mode":"editor","filter":m._VERIFY_PREFIX,"filter-type":"TestName","async-tests":False})
            result=self.records
        else: self.fail("unexpected Pipeline command "+command)
        return True, {"success":True,"result":copy.deepcopy(result)}

    def run_case(self, success=False):
        raw=m.run_verify(self.args); report=json.loads(raw)
        self.assertEqual(report["ok"],success,report.get("error"))
        self.assertEqual(raw.is_error,not success)
        return report

    def no_test(self):
        r=self.run_case(); self.assertNotIn("test run",self.calls); return r

    def test_four_attributed_fixture_results(self):
        r=self.run_case(True)
        self.assertEqual(self.calls,["editor status","script recompile_status","job wait","test list","test status","editor status","test run","editor status"])
        self.assertEqual(r["verdict"],"controlled_fixture_passed")
        self.assertEqual(r["negativeControlObservation"]["classification"],"stale_write")
        self.assertEqual(r["evidenceScope"]["realModuleOrDevice"],"unverified")
    def test_unity_empty_inline_event_does_not_hide_failure_reason(self):
        row = self.records[0]
        record = json.loads(row["message"].split(":", 1)[1])
        record.update(firstAnomaly={"seq":0, "classification":""}, status="failed", problem="manager count")
        row.update(status="Failed", message="XYVERIFY1:" + json.dumps(record))
        self.assertEqual(self.run_case()["firstAnomaly"]["reason"], "manager count")

    def test_unsaved_scene_prevents_test_runner_prompt(self):
        self.scene.return_value = {"message":'{"ok":false,"error":"Unsaved scene changes"}'}
        result = self.no_test()
        self.assertEqual(result["stage"], "scene_preflight")
        self.assertFalse(result["testSubmitted"])
        self.scene.assert_called_once_with("verify_scene_ready", "", timeout_s=5)
    def test_compile_only_without_isolation(self):
        self.args.pop("isolatedFixture"); r=self.run_case(True)
        self.assertEqual(r["verdict"],"compiler_check_only"); self.assertNotIn("test list",self.calls)
    def test_project_mismatch(self):
        self.args["projectPath"]+=os.sep+"wrong"; self.no_test(); self.assertEqual(self.calls,[])
    def test_malformed_boolean(self):
        self.args["isolatedFixture"]="false"; self.no_test(); self.assertEqual(self.calls,[])
    def test_version_mismatch(self):
        self.source.write_bytes(b"new"); self.no_test(); self.assertEqual(self.calls,[])
    def test_path_escape(self):
        self.args["changes"][0]["path"]="Assets/../outside.cs"; self.no_test(); self.assertEqual(self.calls,[])
    def test_running_editor(self):
        self.editor["playMode"]="playing"; self.no_test(); self.assertEqual(self.calls,["editor status"])
    def test_compilation_failed_before_tests(self):
        self.compiler.update(failed=True,errors=["Assets/Bad.cs(2,1) CS1002"]); r=self.no_test()
        self.assertIn("Bad.cs",r["compiler"]["errors"][0]); self.assertNotIn("test list",self.calls)
    def test_missing_compiler_fields(self):
        del self.compiler["failed"]; self.no_test()
    def test_unobserved_compile_condition(self):
        self.handlers["job wait"]=lambda:(True,{"success":True,"result":{"state":"met","met":True,"value":"false"}}); self.no_test()
    def test_partial_match_collision(self):
        self.listing.append(dict(self.listing[0],fullName=self.listing[0]["fullName"]+"Unsafe")); self.no_test()
    def test_unavailable_driver(self):
        self.listing.pop(); self.no_test()
    def test_no_cancel_busy_test(self):
        self.handlers["test status"]=lambda:(True,{"success":True,"result":{"status":"running"}}); self.no_test()
    def test_no_submission_on_source_drift_after_discovery(self):
        def busy(): self.source.write_bytes(b"replacement"); return True,{"success":True,"result":{"status":"no_tests"}}
        self.handlers["test status"]=busy; self.no_test()
    def test_unknown_outcome_no_replay(self):
        self.handlers["test run"]=lambda:(False,{"outcomeUnknown":True,"code":"transport_interrupted"})
        r=self.run_case(); self.assertTrue(r["outcomeUnknown"]); self.assertEqual(self.calls.count("test run"),1)
    def test_success_without_per_test_proof_rejected(self):
        self.records[0]["message"]=""; self.run_case()
    def test_skipped_never_passes(self):
        self.records[2]["status"]="Skipped"; self.run_case()
    def test_duplicate_test_records(self):
        self.records[2]=self.records[1]; self.run_case()
    def test_changed_manifest_after_tests_invalidates(self):
        def changed():
            self.source.write_bytes(b"new"); return True,{"success":True,"result":self.records}
        self.handlers["test run"]=changed; r=self.run_case()
        self.assertEqual(r["evidenceScope"]["fixture"],"invalidated")
    def test_domain_change_after_tests_invalidates(self):
        def reloaded():
            self.editor["codeLoadCount"]+=1; return True,{"success":True,"result":self.records}
        self.handlers["test run"]=reloaded; self.run_case()
    def test_http_failure_not_hidden(self):
        self.handlers["test run"]=lambda:(False,{"success":False,"error":"assertion failed","result":self.records})
        self.run_case()
    def test_negative_control_missing_has_no_false_pass(self):
        self.records[-1]["message"]=self.records[-1]["message"].replace("stale_write","normal")
        self.run_case()


if __name__=="__main__": unittest.main()
