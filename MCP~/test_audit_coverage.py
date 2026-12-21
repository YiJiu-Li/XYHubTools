"""Offline synthetic audit contracts; no project discovery, live Editor, or user assets."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("xy_audit_contract", Path(__file__).with_name("xy_mcp_server.py"))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
RULES = Path(__file__).resolve().parent.parent / "Agent~" / "rules" / "unity-core" / "rules.json"


class AuditCoverageTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / "Assets").mkdir()
        self.no_discovery = patch.object(m, "list_instances", side_effect=AssertionError("audit attempted discovery"))
        self.no_discovery.start()
        self.addCleanup(self.no_discovery.stop)
        m._AUDIT_CURSORS.clear()

    def write(self, rel, value):
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        if isinstance(value, bytes):
            path.write_bytes(value)
        else:
            path.write_text(value if isinstance(value, str) else json.dumps(value), encoding="utf-8")
        return path

    def audit(self, **overrides):
        args = dict(scope="project", projectPath=str(self.root), offline=True, rulePackPath=str(RULES))
        args.update(overrides)
        return json.loads(m.handle("unity_audit_module", args))

    def package(self, name, ver, asm, guid):
        folder = "Library/PackageCache/%s@%s/" % (name, ver)
        self.write(folder + "package.json", {"name": name, "version": ver})
        self.write(folder + asm + ".asmdef", {"name": asm})
        self.write(folder + asm + ".asmdef.meta", "guid: " + guid)

    def fixture(self):
        """Historical names only. All IDs/versions/files below are synthetic."""
        deps = {}
        for asm, digit in (("Mathematics", "1"), ("Burst", "2"), ("Collections", "3")):
            pkg = "com.unity." + asm.lower()
            self.package(pkg, "1.0.0", "Unity." + asm, digit * 32)
            deps[pkg] = {"version": "1.0.0", "source": "registry"}
        self.write("Packages/packages-lock.json", {"dependencies": deps})
        self.write("Assets/Cloth/MagicaCloth.asmdef", {"name": "MagicaCloth", "references":
                   ["Unity.Mathematics", "GUID:" + "2" * 32, "Unity.Collections"]})
        self.write("Assets/Cloth/Editor/MagicaCloth.Editor.asmdef", {"name": "MagicaCloth.Editor", "references": ["Unity.Mathematics"]})
        self.write("Assets/Samples/ARMazModuleSamples.asmdef", '{\n  "name": "ARMazModuleSamples",\n  "rootNamespace": "",\n\n  "references":\n  [\n    "GUID:' + '9' * 32 + '"\n  ]\n}\n')

    def test_locked_package_four_resolved_one_unknown_sample_line_seven(self):
        self.fixture()
        with patch.object(m.UP, "call", side_effect=AssertionError("offline used Editor")):
            r = self.audit()
        self.assertEqual((r["resolvedAsmdefRefCount"], r["unknownAsmdefRefCount"], r["brokenAsmdefRefCount"]), (4, 1, 0))
        u = r["assemblyEvidence"]["unknown"][0]
        self.assertEqual((u["file"], u["line"], u["referenceIndex"], u["reference"]),
                         ("Assets/Samples/ARMazModuleSamples.asmdef", 7, 0, "GUID:" + "9" * 32))
        self.assertTrue(r["partial"]); self.assertFalse(r["truncated"]); self.assertEqual(r["findings"], [])
        self.assertTrue(all(v["candidates"][0]["source"].startswith("packages-lock.cache:") for v in r["assemblyEvidence"]["resolved"]))
        asm = next(x for x in r["ruleCoverage"] if x["ruleId"] == "unity.asmdef-broken-ref")
        self.assertEqual((asm["candidateCount"], asm["checkedCount"], asm["unknownCount"]), (5, 4, 1))

    def fake_editor(self, scope, assemblies=(), guids=(), foreign=False, stable=True):
        return {"ok": True, "message": json.dumps({"scope": scope, "projectPath": str(self.root) + ("-B" if foreign else ""),
                "stable": stable, "packages": [], "assemblies": list(assemblies), "guidPaths": list(guids)})}

    def test_compiler_first_with_empty_cache_and_optional_sample_still_unknown(self):
        self.fixture()
        self.write("Packages/packages-lock.json", {"dependencies": {}})
        rows = [{"name": "Unity."+n, "guid": digit*32, "path": "Packages/test/"+n+".asmdef"}
                for n, digit in (("Mathematics", "1"), ("Burst", "2"), ("Collections", "3"))]
        with patch.object(m.UP, "instance", {"projectPath": str(self.root)}), patch.object(m.UP, "call",
                           return_value=self.fake_editor("assemblyIndex", assemblies=rows)) as call:
            r = self.audit(offline=False)
        self.assertEqual(call.call_count, 1)
        self.assertEqual((r["resolvedAsmdefRefCount"], r["unknownAsmdefRefCount"], r["brokenAsmdefRefCount"]), (4,1,0))
        self.assertTrue(all(item["candidates"][0]["source"] == "Editor.CompilationPipeline" for item in r["assemblyEvidence"]["resolved"]))

    def test_no_foreign_editor_or_compiling_editor_evidence(self):
        self.fixture()
        with patch.object(m.UP, "instance", {"projectPath": str(self.root)+"B"}), patch.object(m.UP, "call") as call:
            self.assertTrue(self.audit(offline=False)["authority"].startswith("offline"))
            call.assert_not_called()
        for foreign, stable in ((True, True), (False, False)):
            with patch.object(m.UP, "instance", {"projectPath": str(self.root)}), patch.object(m.UP, "call",
                              return_value=self.fake_editor("assemblyIndex", foreign=foreign, stable=stable)):
                self.assertTrue(self.audit(offline=False)["authority"].startswith("offline"))

    def test_cache_is_not_identity_stale_version_unlocked_sample_shadow_excluded(self):
        self.fixture()
        self.package("com.unity.burst", "99.0.0", "Shadow", "9"*32)
        self.package("com.unlocked", "1.0.0", "Unity.Collections", "9"*32)
        self.write("Library/PackageCache/com.unity.burst@1.0.0/Samples~/S.asmdef", {"name": "Unity.Collections"})
        self.write("Library/PackageCache/com.unity.burst@1.0.0/Samples~/S.asmdef.meta", "guid: "+"9"*32)
        r=self.audit()
        self.assertEqual((r["resolvedAsmdefRefCount"], r["unknownAsmdefRefCount"], r["ambiguousAsmdefRefCount"]),(4,1,0))

    def test_multiple_exact_candidates_unknown_not_false_positive(self):
        self.fixture()
        self.write("Assets/Duplicate.asmdef", {"name":"Unity.Mathematics"})
        r = self.audit()
        self.assertEqual((r["ambiguousAsmdefRefCount"],r["brokenAsmdefRefCount"]),(2,0))
        self.assertEqual(r["assemblyEvidence"]["ambiguous"][0]["candidateCount"],2)

    def test_confirmed_wrong_guid_type_targets_actual_source_not_first_asmdef(self):
        self.write("Assets/A.asmdef", {"name":"A"})
        self.write("Assets/Bad.asmdef", {"name":"Bad","references":["GUID:"+"a"*32]})
        self.write("Assets/Image.png", b"image")
        self.write("Assets/Image.png.meta", "guid: "+"a"*32)
        r=self.audit()
        self.assertEqual(r["findings"][0]["evidence"]["brokenAsmdefRefs.0.file"], "Assets/Bad.asmdef")
        self.assertEqual(r["brokenAsmdefRefCount"],1)

    def test_orphan_meta_or_invalid_target_definition_not_assembly_proof(self):
        self.write("Assets/S.asmdef", {"name":"S","references":["GUID:"+"b"*32,"GUID:"+"a"*32]})
        self.write("Assets/Orphan.asmdef.meta","guid: "+"b"*32)
        self.write("Assets/Malformed.asmdef.meta","guid: "+"a"*32)
        self.write("Assets/Malformed.asmdef","[invalid")
        r=self.audit()
        self.assertEqual((r["resolvedAsmdefRefCount"],r["unknownAsmdefRefCount"],r["brokenAsmdefRefCount"]),(0,2,0))

    def test_asset_guid_requires_positive_editor_lookup_before_missing(self):
        self.write("Assets/A.mat", "Material:\n  m_Shader: {guid: "+"d"*32+"}\n")
        self.assertEqual(self.audit()["danglingRefCount"],0)
        with patch.object(m.UP, "instance", {"projectPath":str(self.root)}), patch.object(m.UP,"call",side_effect=[
                self.fake_editor("assemblyIndex"), self.fake_editor("assetGuids",guids=[{"guid":"d"*32,"path":""}])]):
            r=self.audit(offline=False)
        self.assertEqual(r["danglingRefCount"],1)
        self.assertEqual(r["findings"][0]["evidence"]["danglingRefs.0.refs"][0],{"file":"Assets/A.mat","line":2,"key":"m_Shader"})

    def test_module_dependency_before_other_assets_and_hard_budget(self):
        self.write("Assets/Z/M.prefab","  child: {guid: "+"d"*32+"}\n")
        self.write("Assets/Y.mat.meta","guid: "+"d"*32)
        self.write("Assets/Y.mat","Material:\n"); self.write("Assets/A.mat","A:\n")
        r=self.audit(modulePath="Assets/Z",scanBudgetBytes=64)
        self.assertEqual(r["scanProgress"]["touchedSample"],["Assets/Z/M.prefab","Assets/Y.mat","Assets/A.mat"])
        self.assertEqual(r["scanProgress"]["directOrTransitiveDependenciesPromoted"],1)

    def test_stream_bounded_resume_no_starvation_or_duplicate_reference(self):
        self.write("Assets/A.asset","A:\n"+"  p: {guid: "+"c"*32+"}\n"*1+"z"*200+"\n")
        self.write("Assets/B.mat","Material:\n"+"x"*70)
        self.write("Assets/C.prefab","C:\n")
        r=self.audit(scanBudgetBytes=24); pages=[r]
        while r["nextContinuation"]:
            self.assertTrue(r["partial"] and r["truncated"])
            r=self.audit(scanBudgetBytes=24,continuation=r["nextContinuation"]); pages.append(r)
            self.assertLess(len(pages),32)
        self.assertEqual(pages[0]["scanProgress"]["touchedSample"],["Assets/C.prefab","Assets/A.asset"])
        self.assertIn("Assets/B.mat", pages[1]["scanProgress"]["touchedSample"])
        self.assertTrue(all(x["scanProgress"]["bytesThisPage"]<=24 for x in pages))
        self.assertEqual(sum(x["scanProgress"]["unknownOccurrencesThisPage"] for x in pages),1)
        self.assertEqual(r["scanProgress"]["fullyScannedThroughPage"],3)
        self.assertEqual(r["scanProgress"]["bytesThroughPage"],sum(p.stat().st_size for p in (self.root/"Assets").iterdir()))
        self.assertTrue(r["partial"]); self.assertFalse(r["truncated"])  # this page != entire project

    def test_resume_rejects_changed_input_or_module_and_cache_invalidates(self):
        self.write("Assets/A.asset","x"*90); self.write("Assets/M.asmdef",{"name":"M"})
        r=self.audit(scanBudgetBytes=9)
        token=r["nextContinuation"]
        self.assertFalse(self.audit(scanBudgetBytes=9,continuation=token,modulePath="Assets/X")["ok"])
        self.write("Assets/M.asmdef",{"name":"Renamed","references":["GUID:bad"]})
        self.assertFalse(self.audit(scanBudgetBytes=9,continuation=token)["ok"])
        self.assertEqual(self.audit()["brokenAsmdefRefCount"],1)
        self.assertGreater(self.audit()["indexCache"]["cacheHits"],0)

    def test_unreadable_binary_and_malformed_metadata_never_clean(self):
        self.write("Assets/Bad.asmdef","not json")
        self.write("Assets/Bad.asset",b"\0\1\2")
        out=self.audit()
        self.assertTrue(out["partial"]); self.assertEqual(out["indexIssueCount"],1)
        self.assertEqual(out["scanProgress"]["skippedThroughPage"],1)
        rule=next(r for r in out["ruleCoverage"] if r["ruleId"]=="unity.dangling-reference")
        self.assertEqual(rule["checkedCount"],0)

    def test_scene_skipped_missing_facts_and_finding_cap_evaluate_all(self):
        rules=RULES.read_text(encoding="utf-8")
        facts={"scope":"scene","objects":[{"path":"A","missingScripts":1},{"path":"A/B","missingScripts":1},{"path":"C"}],
               "truncated":True,"nextSceneContinuation":"token","objectCount":3,"rulePacks":[{"name":"unity-core","json":rules}]}
        with patch.object(m.UP,"call",return_value={"ok":True,"message":json.dumps(facts)}):
            out=json.loads(m.handle("unity_audit_module",{"scope":"scene","maxFindings":1}))
        self.assertEqual((out["rulesEvaluated"],out["totalMatchingTargets"],out["findingCount"],out["nextSceneContinuation"]),(1,2,1,"token"))
        self.assertTrue(out["partial"] and out["truncated"])
        report=out["ruleCoverage"][0]
        self.assertEqual((report["missingFacts"],report["checkedTargets"],report["candidateCount"]),(1,2,None))
        self.assertTrue(all(r["reason"] for r in out["ruleCoverage"] if r["status"]=="skipped"))

    def test_unknown_rule_or_out_of_project_module_does_not_report_clean(self):
        out=self.audit(ruleIds=["missing"])
        self.assertTrue(out["partial"]); self.assertEqual(out["rulesEvaluated"],0)
        self.assertFalse(self.audit(modulePath="Assets/../Packages")["ok"])
