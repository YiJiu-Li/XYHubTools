
"""Project-scoped AI workflows. No live Editor needed."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import xy_mcp_server as m
import test_xy_verify as verify


class ProjectTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.project = Path(tmp.name).resolve()
        self.source = self.project/"Assets/Modules/A/Entry.cs"
        self.source.parent.mkdir(parents=True)
        self.source.write_text("class Entry {\npublic void Throw() {}\n}")
        (self.project/"ProjectSettings").mkdir()
        (self.project/"ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.53f1")

    def call(self, tool, **kwargs):
        return json.loads(m.handle("unity_"+tool,dict(projectPath=str(self.project),**kwargs)))


class TriageTests(ProjectTest):
    def test_stack_context_and_module(self):
        log = {"entries":[{"stackTrace":"Entry.Throw () (at Assets/Modules/A/Entry.cs:2)\n(at Assets/../private.cs:1)"}]}
        with patch.object(m,"_observe",side_effect=lambda root,fn:fn()), patch.object(
                m,"_editor_json",side_effect=[{},log,{"components":[]}]):
            reply = self.call("diagnose",target="Entry")
        self.assertIn("Throw",reply["frames"][0]["lines"][1])
        self.assertFalse(reply["frames"][1]["available"])
        self.assertEqual("resolved",reply["resources"]["status"])
        self.assertIn("component",reply)

    def test_lookup_and_preset(self):
        result = self.call("capabilities",query="抛掷")
        self.assertEqual("point",result["matches"][0]["kind"])
        self.assertEqual(2,result["matches"][0]["line"])
        self.assertIn("unity_verify",m.TOOL_PRESETS["poi"])

    def test_bound_to_requested_project(self):
        with patch.object(m,"binding_snapshot",return_value={"projectPath":str(self.project.parent)}):
            self.assertFalse(self.call("diagnose")["ok"])


class RegressionTests(unittest.TestCase):
    setUp = verify.VerifyTests.setUp
    pipeline = verify.VerifyTests.pipeline
    run_case = verify.VerifyTests.run_case

    def test_auto_full(self):
        self.args["suite"]="auto"
        self.assertEqual("lifecycle",m._test_plan(self.args["changes"],"auto")["suite"])
        file = self.source.parent/"Editor"/"change.cs"
        file.parent.mkdir()
        self.source.rename(file)
        self.args["changes"][0]["path"]="Assets/Editor/change.cs"
        plan = m._test_plan(self.args["changes"],"auto")
        self.assertEqual("all",plan["suite"])
        for name in plan["expected"]:
            if name.startswith(m._VERIFY_PREFIX): continue
            self.listing.append(dict(self.listing[0],fullName=name))
            self.records.append({"fullName":name,"status":"Passed"})
        self.handlers["test run"]=lambda:(True,{"success":True,"result":self.records})
        self.assertEqual(len(plan["expected"]),len(self.run_case(True)["cases"]))
        self.records[-1]["status"]="Skipped"
        self.assertIn("regression failed",self.run_case()["error"])
        self.listing.pop()
        self.assertEqual("test_discovery",self.run_case()["stage"])

class ImpactTests(ProjectTest):
    def test_transitive_asset_and_caller(self):
        def guid(file, letter):
            Path(str(file)+".meta").write_text("guid: "+letter*32)
        guid(self.source,"a")
        instance = self.source.with_suffix(".prefab")
        instance.write_text("guid: "+"a"*32)
        guid(instance,"b")
        nested = self.project/"Assets/Modules/B/Nested.prefab"
        nested.parent.mkdir()
        nested.write_text("guid: "+"b"*32)
        result = m._asset_impacts(str(self.project),{"Assets/Modules/A/Entry.cs"})
        self.assertEqual(2,len(result["prefabs"]))
        self.assertEqual(["Assets/Modules/A","Assets/Modules/B"],result["modules"])

    def test_compare_trace(self):
        events = [dict(module="A",seq=i,kind=k,session=s,classification=cls) for i,(s,k,cls) in enumerate([
            ("a","enter","normal"),("a","start","normal"),("a","exit","normal"),
            ("b","enter","normal"),("a","complete","late_return"),("b","step","normal"),
            ("a","write","stale_write")],1)]
        page = dict(events=events)
        result = m._compare_flow(page,"A")
        self.assertEqual(1,result["firstDifference"]["index"])
        self.assertEqual(7,result["firstAnomaly"]["seq"])
        self.assertEqual(6,result["lastNormalBeforeAnomaly"]["seq"])
        events.pop()
        self.assertIsNone(m._compare_flow(page,"A")["firstAnomaly"])
        self.assertEqual("incomplete",m._compare_flow(dict(page,gap=True),"A")["comparison"])
        self.assertEqual("need_two_entries",m._compare_flow(page,"B")["comparison"])

class AcceptanceTests(ProjectTest):
    def setUp(self):
        super().setUp()
        self.spec = {"kind":"component","target":"Main Camera|Camera","property":"m_ClearFlags","expected":2}
        self.value = 1
        self.context = {"scenePath":"scene","isPlaying":False,"unityVersion":"2022"}
        for op in [patch.object(m,"_observe",side_effect=lambda root,read:read()),
                   patch.object(m,"_editor_json",side_effect=self.editor)]:
            op.start()
            self.addCleanup(op.stop)

    def editor(self,command,payload=None):
        if command=="get_component":
            return {"instanceId":1,"components":[{"properties":{"m_ClearFlags":self.value}}]}
        if command=="editor_snapshot": return self.context
        if command=="visual_review": return {"findings":[],"path":"","view":"camera","uniformSample":True}
        raise AssertionError(command)

    def test_real_difference_required(self):
        args = dict(issue="camera",checks=[self.spec])
        first = self.call("reproduce",mode="before",**args)
        self.assertTrue(first["reproduced"])
        self.assertFalse(self.call("reproduce",mode="after",baseline=first["baseline"])["verified"])
        self.value = 2
        reply = self.call("reproduce",mode="after",baseline=first["baseline"])
        self.assertTrue(reply["verified"])
        self.assertEqual(first["recipeDigest"],reply["recipeDigest"])
        self.assertFalse(self.call("reproduce",mode="after",baseline=first["baseline"],checks=[self.spec])["ok"])
        self.context["isPlaying"]=True
        self.assertFalse(self.call("reproduce",mode="after",baseline=first["baseline"])["ok"])

    def test_generation_and_capture_gaps(self):
        plan = self.call("reproduce",mode="plan",issue="第二次退出界面",module="A")
        self.assertEqual(["flow","visual"],[x["kind"] for x in plan["recipe"]["checks"]])
        self.assertEqual("incomplete",self.call("visual_qa")["status"])
        self.assertFalse(self.call("reproduce",mode="before",issue="broken",checks=[{"kind":"component","target":"A"}])["ok"])

    def test_plan_revision_and_coverage(self):
        brief={"title":"QA","pages":[{"name":"A","rows":[[{"id":"a","title":"Camera","body":"clear"}]]}]}
        args=dict(brief=brief,run=True,bindings=[dict(id="1/a",path="Assets/Modules/A/Entry.cs",line=2,check=self.spec)])
        draft=self.call("acceptance",**args)
        self.assertEqual("approval_required",draft["items"][0]["status"])
        args.update(approvalRef="test-only",approvedDigest=draft["digest"])
        self.assertEqual("failed",self.call("acceptance",**args)["items"][0]["status"])
        self.value=2
        self.assertTrue(self.call("acceptance",**args)["allChecksPassed"])
        brief["title"]="new"
        self.assertFalse(self.call("acceptance",**args)["approvedInput"])

    def test_fixture_replay_guard(self):
        fixture = {"isolatedFixture":True,"changeId":"a","changes":[{"path":"Assets/Modules/A/Entry.cs","sha256":hashlib.sha256(self.source.read_bytes()).hexdigest()}]}
        fake={"ok":True,"sourceManifestSha256":"x","plan":{"expected":["one"]}}
        with patch.object(m,"run_verify",return_value=json.dumps(fake)) as run:
            before=self.call("reproduce",mode="before",issue="camera",checks=[self.spec],fixture=fixture)
            self.assertFalse(self.call("reproduce",mode="after",baseline=before["baseline"])["ok"])
            self.value=2
            self.assertTrue(self.call("reproduce",mode="after",baseline=before["baseline"],fixture=fixture)["verified"])
            self.assertEqual(2,run.call_count)

    def proof(self):
        self.value=1
        b=self.call("reproduce",mode="before",issue="camera",checks=[self.spec])
        self.value=2
        manifest=[dict(path="Assets/Modules/A/Entry.cs",sha256=hashlib.sha256(self.source.read_bytes()).hexdigest())]
        return self.call("reproduce",mode="after",baseline=b["baseline"],changes=manifest)["receipt"]

    def test_case_roundtrip_stale_and_repeat(self):
        proof=self.proof()
        args=dict(mode="save",receipt=proof,cause="camera type",solution="restore flags")
        saved=self.call("cases",**args)
        self.assertTrue(saved["ok"],saved)
        self.assertFalse(self.call("cases",**args)["ok"])
        self.assertTrue(self.call("cases",mode="search",query="camera")["history"][0]["sameRecordedSources"])
        self.source.write_text("changed")
        self.assertFalse(self.call("cases",mode="inspect",id=saved["id"])["sameRecordedSources"])
        self.value=1
        self.assertFalse(self.call("cases",mode="rerun",id=saved["id"])["observationsPassed"])
        text=(self.project/saved["stored"]).read_text(encoding="utf8")
        self.assertNotIn("instanceId",text)
        (self.project/saved["stored"]).write_text(text.replace("restore","rewrite"),encoding="utf8")
        self.assertFalse(self.call("cases",mode="inspect",id=saved["id"])["ok"])

    def test_case_secret_stale_and_forgery_rejected(self):
        args=dict(mode="save",receipt=self.proof(),cause="api_key=xx",solution="fix")
        self.assertFalse(self.call("cases",**args)["ok"])
        self.source.write_text("other")
        args.update(cause="case")
        self.assertFalse(self.call("cases",**args)["ok"])
        args.update(receipt="not-a-proof")
        self.assertFalse(self.call("cases",**args)["ok"])
        self.assertFalse(self.call("cases",mode="inspect",id="../x")["ok"])
        self.assertFalse((self.project/"Library").exists())

    def test_edited_html_graph(self):
        brief={"title":"Edited","pages":[{"name":"A","nodes":[{"id":"a","title":"First","body":"revised"}],"edges":[]}]}
        self.assertEqual("revised",self.call("acceptance",brief=brief)["items"][0]["requirement"])
        brief["pages"][0]["edges"].append({"source":"a","target":"b"})
        self.assertFalse(self.call("acceptance",brief=brief)["ok"])

    def test_layout_observation_separate_from_screenshot(self):
        spec={"kind":"visual","target":"A/B","problem":"outside_view"}
        frame=dict(view="camera",findings=[],matched=1,limits=[],path="",uniformSample=True)
        with patch.object(m,"_editor_json",return_value=frame):
            record=m._run_check(spec)
            self.assertEqual("passed",record["status"])
            self.assertFalse(record["evidence"]["captureComplete"])
            frame["findings"]=[{"problem":"outside_view"}]
            self.assertEqual("failed",m._run_check(spec)["status"])
            frame["matched"]=2
            self.assertEqual("review",m._run_check(spec)["status"])

    def test_game_capture_requires_the_same_live_target(self):
        spec={"view":"game","target":"Canvas/Progress"}
        frame=dict(view="game",gameOrientation="upright",matched=1,path="frame.png",uniformSample=False,findings=[],limits=[])
        def graph(instance):
            return {"matches":[{"instanceId":instance,"path":"Canvas/Progress","active":True}],"truncated":False}
        for before,after,expected in [(graph(1),graph(1),True),(graph(1),graph(2),False),
                                      ({"matches":[]},{"matches":[]},False)]:
            with patch.object(m,"_editor_json",side_effect=[before,dict(frame,limits=[]),after]):
                reply=m._visual_data(spec)
            self.assertEqual(expected,reply["captureComplete"])
            self.assertEqual("sampled" if expected else "incomplete",reply["status"])

    def test_empty_game_background_is_not_ui_evidence(self):
        frame=dict(view="game",matched=0,path="frame.png",uniformSample=False,findings=[],limits=[])
        with patch.object(m,"_editor_json",return_value=frame):
            self.assertFalse(m._visual_data({})["captureComplete"])

    def test_legacy_screen_capture_requires_verified_output(self):
        directory=self.project/"TempScreenshots"
        directory.mkdir()
        raw=directory/("qa_"+"a"*32+".png")
        raw.write_bytes(b"old")
        data={"path":str(raw),"width":900,"height":600}
        def pipeline(command,args):
            self.assertEqual(command,"capture game_view")
            self.assertEqual("screen",args["source"])
            path=Path(args["output-path"])
            self.assertEqual(directory,path.parent)
            path.write_bytes(b"new")
            return dict(source="screen",encoding="png",width=900,height=600,savedPath=str(path),bytes=3)
        with patch.object(m,"bound_project_path",return_value=str(self.project)):
            with patch.object(m,"_verify_object",return_value={"source":"camera"}):
                with self.assertRaises(ValueError):
                    m._legacy_game_capture(data)
            with patch.object(m,"_verify_object",side_effect=pipeline):
                m._legacy_game_capture(data)
        self.assertEqual(b"old",raw.read_bytes())
        self.assertEqual(b"new",Path(data["path"]).read_bytes())
        self.assertEqual("upright",data["gameOrientation"])
