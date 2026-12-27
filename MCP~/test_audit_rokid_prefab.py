"""Offline synthetic tests for prefab and rokid audit scopes."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

MCP = Path(__file__).resolve().parent
ROKID_RULES = MCP.parent / "Agent~" / "rules" / "rokid-poi" / "rules.json"
spec = importlib.util.spec_from_file_location("xy_audit_rokid", MCP / "xy_mcp_server.py")
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class AuditRokidPrefabTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / "Assets").mkdir()
        self.no_discovery = patch.object(m, "list_instances", side_effect=AssertionError("audit attempted discovery"))
        self.no_discovery.start()
        self.addCleanup(self.no_discovery.stop)
        m._AUDIT_CURSORS.clear()
        m._AUDIT_INDEXES.clear()
        m._AUDIT_CACHE.clear()

    def write(self, rel, value):
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(value if isinstance(value, str) else json.dumps(value), encoding="utf-8")
        return path

    def audit(self, **overrides):
        args = dict(scope="prefab", projectPath=str(self.root), offline=True, rulePackPath=str(ROKID_RULES))
        args.update(overrides)
        return json.loads(m.handle("unity_audit_module", args))

    def test_binary_and_truncation_are_not_clean_scans(self):
        for i in (1, 2):
            base = "Assets/%d.prefab" % i
            self.write(base, "\0binary" if i == 1 else "%YAML 1.1\n")
            self.write(base + ".meta", "guid: " + str(i)*32)
        res = self.audit(maxObjects=1)
        self.assertTrue(res["partial"])
        self.assertEqual(res["projectPath"], self.root.as_posix())
        for row in res["ruleCoverage"]:
            if row["evaluated"]:
                self.assertEqual((row["candidateCount"], row["checkedCount"], row["skippedCount"], row["status"]),
                                 (2, 0, 2, "partial"))

    def test_transitive_cycle_and_one_read_per_file(self):
        from collections import Counter
        files = {"Assets/Modules/A/Main.prefab": ("a", "b"),
                 "Assets/Modules/A/Surface.mat": ("b", "ac"),
                 "Assets/Modules/B/External.png": ("c", "")}
        for path, (guid, refs) in files.items():
            self.write(path, "%YAML 1.1\n" + "".join("  ref: {guid: " + g*32 + "}\n" for g in refs))
            self.write(path + ".meta", "guid: " + guid*32)
        opened = Counter()
        def tracked(path, *args, **kw):
            if str(path).endswith((".mat", ".prefab")):
                opened[Path(path).name] += 1
            return open(path, *args, **kw)
        with patch.object(m, "open", tracked, create=True):
            res = self.audit(modulePath="Assets/Modules/A")
        self.assertEqual(opened, {"Main.prefab": 1, "Surface.mat": 1})
        self.assertFalse(res["partial"])
        self.assertEqual([f["ruleId"] for f in res["findings"]], ["rokid.prefab-cross-module-ref"])
        self.assertEqual(res["findings"][0]["evidence"]["crossModuleRefs"][0]["source"], "Assets/Modules/A/Surface.mat")

    def test_empty_and_unknown_are_incomplete(self):
        self.assertTrue(self.audit()["partial"])
        self.write("Assets/Unknown.prefab", "%YAML 1.1\n  ref: {guid: " + "b"*32 + "}\n")
        self.write("Assets/Unknown.prefab.meta", "guid: " + "c"*32)
        self.assertTrue(self.audit()["partial"])

    def test_prefab_missing_business_script_and_cross_module(self):
        # Module 1001 and Module 1002
        self.write("Assets/Modules/1001/ModuleConfigAsset.asset", "Ident: 1001\n")
        self.write("Assets/Modules/1001/ModuleConfigAsset.asset.meta", "guid: " + "1" * 32 + "\n")
        self.write("Assets/Modules/1001/Scripts/Poi1001Logic.cs", "using UnityEngine;\npublic class Poi1001Logic : MonoBehaviour {}\n")
        self.write("Assets/Modules/1001/Scripts/Poi1001Logic.cs.meta", "guid: " + "a" * 32 + "\n")

        self.write("Assets/Modules/1002/ModuleConfigAsset.asset", "Ident: 1002\n")
        self.write("Assets/Modules/1002/ModuleConfigAsset.asset.meta", "guid: " + "2" * 32 + "\n")
        self.write("Assets/Modules/1002/Res/OtherMat.mat", "Material:\n")
        self.write("Assets/Modules/1002/Res/OtherMat.mat.meta", "guid: " + "b" * 32 + "\n")

        # Shared Framework script should NOT be flagged as business script
        self.write("Assets/Framework/Scripts/SharedButton.cs", "using UnityEngine;\npublic class SharedButton : MonoBehaviour {}\n")
        self.write("Assets/Framework/Scripts/SharedButton.cs.meta", "guid: " + "c" * 32 + "\n")

        prefab_yaml = (
            "%YAML 1.1\n"
            "--- !u!1 &100\n"
            "GameObject:\n"
            "  m_Name: Root\n"
            "--- !u!1 &101\n"
            "GameObject:\n"
            "  m_Name: BadChild\n"
            "--- !u!114 &200\n"
            "MonoBehaviour:\n"
            "  m_GameObject: {fileID: 100}\n"
            "  m_Script: {fileID: 0}\n"
            "--- !u!114 &201\n"
            "MonoBehaviour:\n"
            "  m_GameObject: {fileID: 101}\n"
            "  m_Script: {fileID: 11500000, guid: " + "a" * 32 + ", type: 3}\n"
            "--- !u!114 &202\n"
            "MonoBehaviour:\n"
            "  m_GameObject: {fileID: 100}\n"
            "  m_Script: {fileID: 11500000, guid: " + "c" * 32 + ", type: 3}\n"
            "--- !u!23 &300\n"
            "MeshRenderer:\n"
            "  m_Materials:\n"
            "  - {fileID: 2100000, guid: " + "b" * 32 + ", type: 2}\n"
        )
        self.write("Assets/Modules/1001/Res/Main.prefab", prefab_yaml)
        self.write("Assets/Modules/1001/Res/Main.prefab.meta", "guid: " + "d" * 32 + "\n")

        res = self.audit(modulePath="Assets/Modules/1001")
        self.assertTrue(res["ok"])
        self.assertEqual(res["prefabCount"], 1)
        by_id = {f["ruleId"]: f for f in res["findings"]}
        self.assertIn("rokid.prefab-missing-script", by_id)
        self.assertIn("rokid.prefab-business-script", by_id)
        self.assertIn("rokid.prefab-cross-module-ref", by_id)
        self.assertEqual(by_id["rokid.prefab-business-script"]["evidence"]["businessScriptCount"], 1)
        self.assertEqual(by_id["rokid.prefab-cross-module-ref"]["evidence"]["crossModuleRefs"][0]["targetModule"], "Assets/Modules/1002")

    def test_prefab_dangling_ref_confirmed_by_editor(self):
        dead_guid = "deadbeef" * 4
        self.write(
            "Assets/Modules/1001/Res/Dead.prefab",
            "%YAML 1.1\n--- !u!1 &10\nGameObject:\n  m_Name: Node\n"
            "--- !u!23 &20\nMeshRenderer:\n  m_Materials:\n  - {fileID: 2100000, guid: " + dead_guid + ", type: 2}\n",
        )
        self.write("Assets/Modules/1001/Res/Dead.prefab.meta", "guid: " + "e" * 32 + "\n")

        asm_reply = {"ok": True, "message": json.dumps({
            "scope": "assemblyIndex",
            "projectPath": str(self.root),
            "stable": True,
            "packages": [],
            "assemblies": [],
        })}
        guid_reply = {"ok": True, "message": json.dumps({
            "scope": "assetGuids",
            "projectPath": str(self.root),
            "stable": True,
            "guidPaths": [{"guid": dead_guid, "path": ""}],
            "materialProperties": [],
        })}
        with patch.object(m.UP, "instance", {"projectPath": str(self.root)}), \
                patch.object(m.UP, "call", side_effect=[asm_reply, guid_reply]):
            res = self.audit(offline=False, prefabPath="Assets/Modules/1001/Res/Dead.prefab")
        by_id = {f["ruleId"]: f for f in res["findings"]}
        self.assertIn("rokid.prefab-dangling-ref", by_id)
        self.assertEqual(by_id["rokid.prefab-dangling-ref"]["evidence"]["danglingRefs"][0]["guid"], dead_guid)

    def test_rokid_script_android_macro_and_mismatch(self):
        self.write("Assets/Modules/1001/Scripts/Good.cs", (
            "public class Good {\n"
            "  void OnEnter() {\n"
            "#if UNITY_ANDROID && !UNITY_EDITOR\n"
            "    GesEventInput.OnClick += Handle;\n"
            "#endif\n"
            "  }\n"
            "  void OnExit() {\n"
            "#if UNITY_ANDROID && !UNITY_EDITOR\n"
            "    GesEventInput.OnClick -= Handle;\n"
            "#endif\n"
            "  }\n"
            "}\n"
        ))
        self.write("Assets/Modules/1001/Scripts/Good.cs.meta", "guid: " + "1" * 32 + "\n")

        self.write("Assets/Modules/1001/Scripts/Bad.cs", (
            "public class Bad {\n"
            "  void OnEnter() {\n"
            "    RKHand.UpdatePose();\n"
            "#if UNITY_ANDROID && !UNITY_EDITOR\n"
            "    GesEventInput.OnGrab += HandleGrab;\n"
            "#endif\n"
            "  }\n"
            "  void OnExit() {\n"
            "#if UNITY_ANDROID\n"
            "    GesEventInput.OnGrab -= HandleGrab;\n"
            "#endif\n"
            "  }\n"
            "}\n"
        ))
        self.write("Assets/Modules/1001/Scripts/Bad.cs.meta", "guid: " + "2" * 32 + "\n")

        res = self.audit(scope="rokid", modulePath="Assets/Modules/1001")
        self.assertTrue(res["ok"])
        self.assertEqual(res["rokidScriptCount"], 2)
        by_id = {f["ruleId"]: f for f in res["findings"]}
        self.assertIn("rokid.android-macro-missing", by_id)
        self.assertIn("rokid.android-macro-mismatch", by_id)
        self.assertEqual(by_id["rokid.android-macro-missing"]["target"]["path"], "Assets/Modules/1001/Scripts/Bad.cs")
        self.assertEqual(by_id["rokid.android-macro-mismatch"]["evidence"]["macroMismatches"][0]["event"], "GesEventInput.OnGrab")

    def test_rokid_script_flags_else_and_or_branches(self):
        self.write("Assets/Modules/1001/Scripts/ElseBad.cs", (
            "public class ElseBad {\n"
            "  void OnEnter() {\n"
            "#if UNITY_ANDROID && !UNITY_EDITOR\n"
            "    RKHand.UpdatePose();\n"
            "#else\n"
            "    RKHand.UpdatePose();\n"
            "#endif\n"
            "#if UNITY_ANDROID || SOME_OTHER\n"
            "    GesEventInput.OnGrab += Handle;\n"
            "#endif\n"
            "  }\n"
            "}\n"
        ))
        self.write("Assets/Modules/1001/Scripts/ElseBad.cs.meta", "guid: " + "3" * 32 + "\n")
        res = self.audit(scope="rokid", modulePath="Assets/Modules/1001")
        self.assertTrue(res["ok"])
        by_id = {f["ruleId"]: f for f in res["findings"]}
        self.assertIn("rokid.android-macro-missing", by_id)
        calls = by_id["rokid.android-macro-missing"]["evidence"]["unguardedSdkCalls"]
        self.assertEqual([c["line"] for c in calls], [6, 9])


if __name__ == "__main__":
    unittest.main()
