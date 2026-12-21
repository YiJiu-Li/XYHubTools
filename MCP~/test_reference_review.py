"""Synthetic position/GUID cardinalities. Only Editor transport is simulated."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import xy_mcp_server as m


class ReferenceReview(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.asset = self.root/"Assets/Modules/Point01/A.prefab"
        self.asset.parent.mkdir(parents=True)
        self.checked = []
        self.set_rows(121, 61)
        for change in (patch.object(m.UP, "instance", dict(projectPath=str(self.root),pid=13)),
                       patch.object(m.UP, "project_path", str(self.root)),
                       patch.object(m.UP, "binding_blocked", False),
                       patch.object(m.UP, "call", side_effect=self.editor)):
            change.start()
            self.addCleanup(change.stop)

    def editor(self, name, payload, **kwargs):
        args = json.loads(payload)
        ids = args.get("guids", [])
        self.assertLessEqual(len(ids), 60)
        self.checked += ids
        result = dict(projectPath=str(self.root), scope=args["scope"], stable=True, packages=[],
                      assemblies=[], guidPaths=[dict(guid=g,path="") for g in ids])
        return dict(ok=True,message=json.dumps(result))

    def set_rows(self, count, distinct):
        self.asset.write_text("".join("  m_Target: {guid: %032x}\n" % ((1<<100)+i%distinct)
                                      for i in range(count)), encoding="utf8")

    def audit(self, **opts):
        rules = Path(__file__).resolve().parent.parent/"Agent~/rules/unity-core/rules.json"
        args = dict(scope="project", projectPath=str(self.root), reviewReferences=True,
                    rulePackPath=str(rules), modulePath="Assets/Modules/Point01")
        args.update(opts)
        return json.loads(m.handle("unity_audit_module", args))

    def test_reference_counts_and_dedup(self):
        self.set_rows(4227,228)
        out = self.audit()
        details = out["scanProgress"]["referenceSampleThisPage"]
        self.assertEqual(len(details),60)
        while out["nextReferenceContinuation"]:
            out = self.audit(referenceContinuation=out["nextReferenceContinuation"])
            self.assertTrue(out["referenceOnly"])
            self.assertLessEqual(len(out["referenceReview"]["details"]),240)
            details.extend(out["referenceReview"]["details"])
        r = out["referenceReview"]
        self.assertTrue(r["allOccurrencesVerified"])
        self.assertEqual((4227,228), (r["editorCheckedOccurrences"],r["missingGuids"]))
        self.assertEqual(4227, r["byScope"]["currentModule"]["missingOccurrences"])
        self.assertEqual(4227,len({(x["line"],x["column"]) for x in details}))
        self.assertEqual(len(self.checked),len(set(self.checked)))
        self.assertEqual(228,len(self.checked))

    def test_replay_and_binding_changes(self):
        token = self.audit()["nextReferenceContinuation"]
        self.assertFalse(self.audit(referenceContinuation=token,continuation="abc")["ok"])
        with patch.object(m.UP, "editor_session", "second"):
            self.assertFalse(self.audit(referenceContinuation=token)["ok"])
        self.assertTrue(self.audit(referenceContinuation=token)["ok"])
        self.assertFalse(self.audit(referenceContinuation=token)["ok"])
        token = self.audit()["nextReferenceContinuation"]
        self.set_rows(122,61)
        self.assertFalse(self.audit(referenceContinuation=token)["ok"])

    def test_offline_never_claims_editor_checks_or_missing(self):
        out = self.audit(offline=True)
        last = self.audit(offline=True,referenceContinuation=out["nextReferenceContinuation"])
        r = last["referenceReview"]
        self.assertEqual((r["editorCheckedGuids"],r["missingGuids"],r["unverifiedOccurrences"]), (0,0,121))
        self.assertFalse(r["allOccurrencesVerified"])
        self.assertTrue(last["partial"])
        self.assertFalse(self.checked)

    def test_grouping_and_multiple_columns(self):
        for name in ("Framework/Samples/Demo","Framework/Core","Modules/Other","Other"):
            p = self.root/"Assets"/name/"B.prefab"
            p.parent.mkdir(parents=True)
            p.write_text("x: {guid: "+"a"*32+"}, y: {guid: "+"a"*32+"}\n", encoding="utf8")
        result = self.audit()["referenceReview"]
        self.assertEqual([result["byScope"][scope]["occurrences"] for scope in
                          ("samples","framework","otherModules","other")],[2,2,2,2])
