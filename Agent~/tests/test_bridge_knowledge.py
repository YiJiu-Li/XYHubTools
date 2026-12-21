"""Check that distributed cases remain searchable and their cited regression names exist."""
import importlib.util
from pathlib import Path
import unittest

PACKAGE=Path(__file__).resolve().parents[2]
MOD=PACKAGE/"Agent~/skills/xy-unity-agent/scripts/search_bridge_cases.py"
spec=importlib.util.spec_from_file_location("bridge_case_index",MOD)
index=importlib.util.module_from_spec(spec);spec.loader.exec_module(index)

class BridgeKnowledge(unittest.TestCase):
    def test_unique_cases_and_applicability(self):
        cases=index.search("");self.assertEqual(len(cases),len({c['id'] for c in cases}))
        for c in cases:
            self.assertTrue(c['appliesTo']['unity'] and c['observed'] and c['notProven'])
            for ref in c["regressions"]:
                path,symbol=ref.split("::"); self.assertIn(symbol+"(",(PACKAGE/path).read_text(encoding="utf-8-sig"))
    def test_queries_preserve_hypothesis_boundary(self):
        self.assertEqual([c["id"] for c in index.search("天空盒 stale_write")],["trace.late-write"])
        self.assertIn("假设",index.search("SkyBoxCtr")[0]['notProven'])
        self.assertEqual(index.search("nonexistent-bridge-tag"),[])
