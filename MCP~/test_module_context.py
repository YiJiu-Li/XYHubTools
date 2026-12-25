"""Runs the public handle against offline Unity fixtures. Set XY_CONTEXT_SERVER for integration."""
import importlib.util, json, os, pathlib, sys, tempfile, unittest
from unittest import mock
HERE=pathlib.Path(__file__).resolve().parent
def load_model(name,p):
    spec=importlib.util.spec_from_file_location(name,p)
    mod=importlib.util.module_from_spec(spec); spec.loader.exec_module(mod); return mod
SERVER=pathlib.Path(os.environ.get("XY_CONTEXT_SERVER",str(HERE/"stage/MCP~/xy_mcp_server.py" if (HERE/"stage").exists() else HERE/"xy_mcp_server.py")))
m=load_model("xy_module_context_fixture",SERVER)
g1="11111111111111111111111111111111"; g2="22222222222222222222222222222222"
g3="33333333333333333333333333333333"; gu="99999999999999999999999999999999"
class Context(unittest.TestCase):
    def setUp(self):
        kwargs={"prefix":"context-fixture-"}; env=os.environ.get("XY_CONTEXT_FIXTURES")
        if env: kwargs["dir"]=env
        self.temp=tempfile.TemporaryDirectory(**kwargs); self.addCleanup(self.temp.cleanup)
        self.p=pathlib.Path(self.temp.name).resolve()
        self.a="Assets/Modules/A"; self.b="Assets/Modules/B"
        self.w("ProjectSettings/ProjectVersion.txt","m_EditorVersion: 2022.3.53f1")
        self.w(self.a+"/ModuleConfigAsset.asset","MonoBehaviour:\n  Ident: demo-a\n  Namespace: Sample.A\n  ClassName: Entry\n  PoiCode: P100")
        self.w(self.b+"/ModuleConfigAsset.asset","MonoBehaviour:\n  Ident: demo-b\n  PoiCode: P200")
        self.w(self.a+"/Entry.cs",'''namespace Sample.A {
public class Entry : ModuleBase {
    public override async UniTask OnEnterAsync() {
        root.AddComponent<
            PoiMgr>();
        await Resources.LoadAsync<Texture>("env-1001");
        Custom.LoadAsync(GetKey());
        var fake = "AddComponent<Wrong>()";
        /* root.AddComponent<Ghost>(); */
    }
    public override void OnExit() {}
}}''')
        self.w(self.a+"/point.prefab",'''%YAML 1.1
--- !u!1 &1
GameObject:
  m_Name: Root
  m_IsActive: 1
--- !u!4 &4
Transform:
  m_GameObject: {fileID: 1}
  m_Father: {fileID: 0}
--- !u!1 &2
GameObject:
  m_Name: Poi
  m_IsActive: 0
--- !u!4 &5
Transform:
  m_GameObject: {fileID: 2}
  m_Father: {fileID: 4}
--- !u!114 &6
MonoBehaviour:
  source: {fileID: 1, guid: '''+g2+", type: 3}")
        self.w(self.a+"/point.prefab.meta","fileFormatVersion: 2\nguid: "+g1)
        self.w(self.b+"/Mat.mat","Material:\n  texture: {fileID: 1, guid: "+g3+", type: 3}")
        self.w(self.b+"/Mat.mat.meta","fileFormatVersion: 2\nguid: "+g2)
        self.w(self.b+"/tex.png.meta","fileFormatVersion: 2\nguid: "+g3)
        self.w(self.b+"/tex.png","")
        self.w(self.b+"/incoming.asset","ref: {fileID: 1, guid: "+g1+", type: 3}")
        self.w(self.a+"/Resources/env-1001.asset","%YAML 1.1")
        self.w(self.a+"/Sample.asmdef",'{"name": "Sample.A", "references": ["Common.Framework"]}')
    def w(self,f,s):
        p=self.p/f; p.parent.mkdir(exist_ok=True,parents=True); p.write_text(s,encoding="utf8")
    def find(self,mod="demo-a",**args):
        return json.loads(m.handle("unity_module_context",dict(projectPath=str(self.p),module=mod,**args)))
    def test_focus_and_index_refresh(self):
        self.assertEqual(set(self.find(focus="logic")["counts"]),{"entry","mounts","lifecycle","asyncRisks"})
        self.assertIn("loaders",self.find(focus="media")["counts"])
        self.assertFalse(self.find(focus="references",sections=["entry"])["ok"])
        before=self.find(focus="references")
        self.assertEqual(1,before["counts"]["reverseImpacts"])
        self.assertEqual(before,self.find(focus="references"))
        self.w(self.b+"/incoming.asset","changed")
        self.assertEqual(0,self.find(focus="references")["counts"]["reverseImpacts"])
        self.w(self.a+"/point.prefab.meta","guid: "+g3)
        self.assertEqual(self.find(refreshIndex=True),self.find())

    def test_frozen_budget(self):
        original=self.find(mode="expand")
        args=dict(mode="expand",maxChars=2048)
        v=self.find(**args)
        self.assertIn("nextPageCursor",v)
        bad=self.find(mode="expand",maxChars=3000,pageCursor=v["nextPageCursor"])
        self.assertFalse(bad["ok"])
        seen={k:[] for k in original["evidence"]}
        while True:
            self.assertLessEqual(len(m._small(v)),2048)
            for k,values in v["evidence"].items(): seen[k].extend(values)
            if not v["nextPageCursor"]: break
            v=self.find(**args,pageCursor=v["nextPageCursor"])
        self.assertEqual(original["evidence"],seen)

    def test_collect_schema_and_partial_failure(self):
        args={"projectPath":str(self.p),"items":[{"kind":"component","target":"missing"}]}
        with mock.patch.object(m,"_observe",return_value=json.dumps({"items":[{"error":"missing"}]})):
            r=m.handle("unity_collect",args)
            self.assertTrue(r.is_error)
            self.assertEqual(json.loads(r)["failedIndices"],[0])
        args["items"]*=17
        self.assertTrue(m.handle("unity_collect",args).is_error)

    def test_summary_and_expand(self):
        s=self.find();self.assertEqual("resolved",s["status"]); self.assertEqual(self.a,s["modulePath"])
        self.assertTrue(s["readOnly"]);self.assertFalse(s["runtimeObserved"])
        self.assertTrue(all(len(v)<=2 for v in s["evidence"].values()))
        s=self.find(mode="expand"); e=s["evidence"]
        self.assertEqual((2,"uniqueStaticMatch"),(e["entry"][0]["line"],e["entry"][0]["resolution"]))
        self.assertEqual(["OnEnterAsync","OnExit"],[x["value"] for x in e["lifecycle"] if x["kind"]=="declarationCandidate"])
        self.assertEqual([("PoiMgr",4)],[(x["value"],x["line"]) for x in e["mounts"]])
        self.assertEqual("notObserved",e["mounts"][0]["execution"])
        self.assertEqual(("Root/Poi",12,False),(e["nodes"][1]["nodePath"],e["nodes"][1]["line"],e["nodes"][1]["activeSelf"]))
        self.assertIn("not a missing",s["mountPolicy"])
        self.assertEqual(self.a+"/Resources/env-1001.asset",e["resources"][0]["assetCandidates"][0])
        self.assertTrue(any("dynamicKeys" in u for u in s["unknowns"]))
    def test_reference_chain_reverse_and_risk(self):
        e=self.find("P100",mode="expand")["evidence"]
        self.assertTrue(any(x["path"]==self.b+"/Mat.mat" and x["value"]==self.b+"/tex.png" and x["depth"]==1 for x in e["dependencies"]))
        self.assertTrue(any(x["path"]==self.b+"/incoming.asset" and x["line"]==1 for x in e["reverseImpacts"]))
        self.assertTrue(any(x["kind"]=="referenceToOtherModule" and x["path"]==self.a+"/point.prefab" for x in e["crossPointRisks"]))
    def test_ambiguous_module_and_explicit_choice(self):
        self.w(self.b+"/ModuleConfigAsset.asset","Ident: demo-a\n")
        s=self.find();self.assertEqual("ambiguous",s["status"])
        self.assertEqual({self.a,self.b},{p["modulePath"] for p in s["candidates"]})
        self.assertNotIn("evidence",s)
        self.assertEqual("resolved",self.find(self.a)["status"])
        self.assertEqual("unknown",self.find("nobody")["status"])
    def test_ambiguous_class_and_guid_are_not_proven(self):
        self.w(self.a+"/other/file.cs","namespace Sample.A { class Entry {} }")
        self.w(self.a+"/double.asset.meta","guid: "+g2)
        self.w(self.a+"/double.asset","")
        e=self.find(mode="expand")["evidence"]
        self.assertEqual(2,len(e["entry"])); self.assertTrue(all(x["resolution"]=="candidate" for x in e["entry"]))
        self.assertTrue(any(x["kind"]=="ambiguousGuid" and len(x["assetCandidates"])==2 for x in e["dependencies"]))
        self.assertFalse(any(x["value"]==self.b+"/Mat.mat" for x in e["crossPointRisks"]))
    def test_generic_no_adapter_and_section_pagination(self):
        self.w("Assets/Chapters/Dock/Boot.cs","class Boot : MonoBehaviour {\n void Awake() {}\n}")
        e=self.find("Dock",mode="expand",sections=["entry"])
        self.assertEqual({"entry"},set(e["evidence"])); self.assertEqual("baseTypeCandidate",e["evidence"]["entry"][0]["kind"])
        e=self.find(mode="expand",sections=["config"],offset=1,limit=1)
        self.assertEqual(1,len(e["evidence"]["config"]))
        self.assertEqual("Namespace",e["evidence"]["config"][0]["field"])
    def test_paths_and_live_snapshot_fail_closed(self):
        for bad in ("../A","C:/foo","Assets/../Windows","Assets//Modules/A","Assets/A\\B"):
            self.assertFalse(self.find(bad)["ok"])
        with mock.patch.object(m.UP,"project_path",str(self.p/"other")),mock.patch.object(m,"_unity_call",side_effect=AssertionError):
            s=self.find(prefabSnapshot=self.a+"/point.prefab")
            self.assertEqual("unknown",s["editorPrefab"]["status"])
            self.assertFalse(self.find(prefabSnapshot=self.b+"/foo.prefab")["ok"])
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",return_value={"message":'{"assetPath":"wrong"}'}):
            self.assertEqual("unknown",self.find(prefabSnapshot=self.a+"/point.prefab")["editorPrefab"]["status"])
    def test_selector_parser_parity(self):
        cli=SERVER.parent.parent/"Agent~/skills/xy-unity-agent/scripts/inspect_project.py"
        inspector=load_model("inspector_cli",cli)
        obs=inspector.inspect(self.p,"A")
        s=self.find(mode="expand",sections=["config"])
        self.assertEqual(s["unityVersion"],obs["unityVersion"])
        self.assertEqual(obs["module"]["configFields"],{i["field"]:i["value"] for i in s["evidence"]["config"] if i["kind"]=="moduleConfigField"})
    def test_comments_and_strings_not_execution(self):
        self.w(self.a+"/Entry.cs",'/* class Entry : ModuleBase { } */\n// void OnExit() {}\nvar s = @"AddComponent<G>()";')
        e=self.find(mode="expand")["evidence"];self.assertFalse(e["mounts"]);self.assertFalse(e["entry"]);self.assertFalse(e["lifecycle"])
    def test_binary_and_unknown_reference_are_not_missing(self):
        self.w(self.a+"/maybe.asset","opaque: {fileID: 1, guid: "+gu+", type: 3}")
        (self.p/self.a/"binary.prefab").write_bytes(b"\x00\x13")
        s=self.find(mode="expand");self.assertTrue(any(x["kind"]=="unresolvedGuid" for x in s["evidence"]["dependencies"]))
        self.assertTrue(any("binaryAssets" in x for x in s["unknowns"]))
    def test_offline_does_not_execute_project_scripts_or_contact_editor(self):
        self.w(".agents/skills/xy-unity-agent/scripts/inspect_project.py","raise Exception('target code executed')")
        with mock.patch.object(m,"_unity_call",side_effect=AssertionError), mock.patch.object(m,"bound_project_path",side_effect=AssertionError):
            self.assertEqual("resolved",self.find()["status"])
    def test_loader_scope_and_lifecycle_call_candidates(self):
        self.w(self.a+"/Entry.cs", """namespace Sample.A { class Entry : ModuleBase {
 public override void OnEnter() {
     manager.Initialize();
     gameObject.AddComponent<PoiMgr>();
 }
 void OnExit() { manager.Dispose(); }
} }
""")
        self.w(self.a+"/PoiMgr.cs","class PoiMgr : MonoBehaviour {\n  void Initialize() {}\n  public void Dispose() {}\n}")
        e=self.find(mode="expand")["evidence"]
        calls=[x for x in e["lifecycle"] if x["kind"]=="sourceCallCandidate"]
        self.assertEqual([("OnEnter","Initialize",3),("OnExit","Dispose",6)],[(x["caller"],x["value"],x["line"]) for x in calls])
        self.assertEqual(self.a+"/PoiMgr.cs",calls[0]["declarationCandidates"][0]["path"])
        self.assertEqual("OnEnter",e["mounts"][0]["sourceLifecycle"])
    def test_budget_truncation_never_resolves_name(self):
        old=m._CtxScan.walk
        def incomplete(scan):old(scan);scan.dir_complete=False
        with mock.patch.object(m._CtxScan,"walk",incomplete):
            self.assertEqual("unknown",self.find()["status"])
            s=self.find(self.a)
            self.assertEqual("resolved",s["status"]);self.assertTrue(any("discoveryLimit" in n for n in s["unknowns"]))
    def test_editor_snapshot_checks_exact_identity_and_never_autoconnects(self):
        rel=self.a+"/point.prefab"
        valid={"assetPath":rel,"projectPath":str(self.p),"structureJson":'{"children":[]}',"poiContext":"mock"}
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",return_value={"message":json.dumps(valid)}) as call:
            s=self.find(prefabSnapshot=rel)
            self.assertEqual("EditorPrefabAsset",s["editorPrefab"]["kind"])
            self.assertFalse(s["runtimeObserved"])
            request=json.loads(call.call_args[0][1]); self.assertEqual({"assetPath":rel,"projectPath":str(self.p)},request)
    def test_editor_large_prefab_auto_pages_and_continues(self):
        rel=self.a+"/point.prefab"
        def page(offset,size):
            end=min(544,offset+size)
            return {"message":json.dumps(dict(projectPath=str(self.p),assetPath=rel,snapshotId="example",
                nodes=[dict(indexPath="@0/"+str(i)) for i in range(offset,end)],
                offset=offset,total=544,returned=end-offset,truncated=end<544,
                nextCursor="example:"+str(end) if end<544 else "",since=""))}
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",
                side_effect=[page(0,128),page(128,256),page(384,256)]) as call:
            rows=[]
            args=dict(prefabSnapshot=rel)
            for expected in (128,256,160):
                response=self.find(**args)["editorPrefab"]
                self.assertEqual("observed",response["status"])
                self.assertEqual(expected,response["returned"])
                self.assertEqual("module_context_prefab",call.call_args[0][0])
                sent=json.loads(call.call_args[0][1])
                self.assertEqual(args.get("prefabCursor"),sent.get("prefabCursor"))
                rows.extend(row["indexPath"] for row in response["nodes"])
                args.update(prefabCursor=response["nextCursor"],prefabPageSize=256)
            self.assertFalse(response["truncated"])
            self.assertEqual(["@0/"+str(i) for i in range(544)],rows)
    def test_prefab_subtree_filter_and_delta(self):
        rel=self.a+"/point.prefab"
        opts=dict(prefabRoot="@0/2",prefabComponent="UnityEngine.Light",prefabIncludeInactive=False,
                  prefabSince="previous")
        result=dict(projectPath=str(self.p),assetPath=rel,snapshotId="next",since="previous",
                    returned=1,total=1,offset=0,nextCursor="",truncated=False,
                    nodes=[dict(nodePath="Root/Poi",indexPath="@0/2",change="removed")])
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",
                return_value={"message":json.dumps(result)}) as call:
            response=self.find(prefabSnapshot=rel,**opts)["editorPrefab"]
            self.assertEqual("removed",response["nodes"][0]["change"])
            self.assertEqual(dict(projectPath=str(self.p),assetPath=rel,prefabPageSize=128,**opts),
                             json.loads(call.call_args[0][1]))
            result.update(nodes=[],total=0,returned=0)
            call.return_value={"message":json.dumps(result)}
            self.assertEqual([],self.find(prefabSnapshot=rel,**opts)["editorPrefab"]["nodes"])
    def test_prefab_unsupported_or_stale_pages_do_not_claim_success(self):
        rel=self.a+"/point.prefab"
        identity=dict(projectPath=str(self.p),assetPath=rel)
        legacy=dict(**identity,structureJson='{"children":[]}',poiContext="legacy")
        partial=dict(**identity,snapshotId="wrong",returned=1,total=2,offset=1,
                     nodes=[{}],nextCursor="",truncated=False)
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",
                side_effect=[{"message":json.dumps(legacy)},{"message":json.dumps(partial)},
                             RuntimeError("Stale Prefab cursor\n  at Editor.Service.Read(C:/work/file.cs:20)"),
                             RuntimeError("Ambiguous Prefab path\n  at Editor.Service.Read(C:/work/file.cs:20)")]):
            for args,reason in ((dict(prefabRoot="Root/Poi"),"Upgrade"),
                                (dict(prefabCursor="previous:1"),"mismatched"),
                                (dict(prefabCursor="previous:1"),"Stale"),
                                (dict(prefabRoot="Root/Poi"),"Ambiguous")):
                result=self.find(prefabSnapshot=rel,**args)
                self.assertFalse(result["ok"])
                self.assertEqual("unknown",result["status"])
                self.assertEqual("resolved",result["moduleStatus"])
                self.assertTrue(result["evidence"]["entry"])
                self.assertNotIn("file.cs",json.dumps(result))
                self.assertEqual("unknown",result["editorPrefab"]["status"])
                self.assertIn(reason,result["editorPrefab"]["reason"])
    def test_ambiguous_subtree_reports_actionable_candidates_and_mcp_failure(self):
        rel = self.a+"/point.prefab"
        candidates = [dict(nodePath="Root/Same",indexPath="@0/"+str(i),childCount=i,activeSelf=i==0)
                      for i in range(2)]
        page = dict(projectPath=str(self.p),assetPath=rel,ok=False,status="unknown",
                    errorCode="ambiguousPrefabPath",candidateCount=2,candidates=candidates,
                    reason="Ambiguous Prefab path\n  at Editor.Service.Read(C:/work/file.cs:20)")
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",
                return_value={"message":json.dumps(page)}):
            for only in (True,False):
                raw=m.handle("unity_module_context",dict(projectPath=str(self.p),module=self.a,
                    prefabOnly=only,prefabSnapshot=rel,prefabRoot="Root/Same/Leaf"))
                self.assertTrue(raw.is_error)
                result=json.loads(raw)
                self.assertFalse(result["ok"])
                self.assertEqual("unknown",result["status"])
                self.assertEqual("resolved",result["moduleStatus"])
                self.assertEqual("ambiguousPrefabPath",result["errorCode"])
                self.assertEqual(candidates,result["editorPrefab"]["candidates"])
                self.assertIn("prefabRoot",result["editorPrefab"]["nextAction"])
                self.assertIn("indexPath",result["nextAction"])
                self.assertNotIn("file.cs",raw)
                if not only: self.assertTrue(result["evidence"]["entry"])
    def test_prefab_only_requires_exact_target_and_skips_project_walk(self):
        rel = self.a+"/point.prefab"
        with mock.patch.object(m._CtxScan, "walk", side_effect=AssertionError), \
             mock.patch.object(m.UP, "project_path", str(self.p)), \
             mock.patch.object(m, "_unity_call", return_value={"ok":True, "message":json.dumps({
                 "assetPath":rel, "projectPath":str(self.p), "nodes":[], "offset":0,
                 "total":0, "returned":0, "snapshotId":"abcd", "truncated":False, "nextCursor":""
             })}) as call:
            self.assertFalse(self.find(prefabOnly=True, prefabSnapshot=rel)["ok"])
            self.assertFalse(self.find(self.a, prefabOnly=True)["ok"])
            self.assertFalse(self.find(self.b, prefabOnly=True, prefabSnapshot=rel)["ok"])
            call.assert_not_called()
            result = self.find(self.a, prefabOnly=True, prefabSnapshot=rel, prefabPageSize=128)
            self.assertEqual(result["editorPrefab"]["status"], "observed")
            self.assertEqual(result["sourceKind"], "prefabOnly")
            self.assertNotIn("prefabOnly", json.loads(call.call_args[0][1]))

    def test_invalid_prefab_options_do_not_contact_editor(self):
        with mock.patch.object(m.UP,"project_path",str(self.p)),mock.patch.object(m,"_unity_call",side_effect=AssertionError):
            self.assertFalse(self.find(prefabCursor="missing:1")["ok"])
            for opts in (dict(prefabPageSize=0),dict(prefabPageSize=257),dict(prefabPageSize=True),
                         dict(prefabRoot=" "),dict(prefabComponent="a"*513),dict(prefabIncludeInactive="false"),
                         dict(prefabCursor=""),dict(prefabSince="previous\x00")):
                self.assertFalse(self.find(prefabSnapshot=self.a+"/point.prefab",**opts)["ok"])
    def test_no_false_resolved_orphan_meta(self):
        self.w(self.b+"/orphan.mat.meta","guid: "+gu)
        self.w(self.a+"/ref.asset","guid: "+gu)
        r=self.find(mode="expand"); self.assertTrue(any("orphanOrUnindexedMeta" in u for u in r["unknowns"]))
        self.assertTrue(any(i["value"]==gu and i["kind"]=="unresolvedGuid" for i in r["evidence"]["dependencies"]))
if __name__=="__main__": unittest.main(verbosity=2)
