"""Public tool contract for lexical lifecycle review, no Editor or SDK required."""
from pathlib import Path
import json
import tempfile
import unittest
import xy_mcp_server as m


class AsyncReview(unittest.TestCase):
    def review(self, source):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td).resolve()
            (p/"ProjectSettings").mkdir()
            (p/"ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.53f1")
            f = p/"Assets/Modules/Example/Example.cs"
            f.parent.mkdir(parents=True)
            f.write_text(source, encoding="utf8")
            data = json.loads(m.handle("unity_module_context", dict(projectPath=str(p),
                module="Assets/Modules/Example", mode="expand", sections=["asyncRisks"])))
            self.assertTrue(data["readOnly"])
            self.assertFalse(data["runtimeObserved"])
            return data["evidence"]["asyncRisks"]

    def test_late_sky_and_destroyed_manager(self):
        rows = self.review("""class Sky {
 async Task Load() {
   var mat = await LoadMaterial(key);
   RenderSettings.skybox = mat;
 }
 void OnExit() { RenderSettings.skybox = old; }
}
class PoiMgr {
 async UniTask Enter() { await Load(); InitModelMgr(); }
 void InitModelMgr() { gameObject.AddComponent<ModelMgr>(); }
}""")
        self.assertEqual([(x["kind"],x["line"],x["awaitLine"]) for x in rows], [
            ("globalWriteAfterAwait",4,3), ("restoreOwnership",6,None), ("mountCallAfterAwait",9,9)])
        self.assertEqual(rows[2]["mountCandidateLines"], [10])
        self.assertEqual(rows[0]["review"], ["session","nullCheck","ownership"])
        self.assertEqual(rows[2]["review"], ["session","component"])

    def test_guard_is_only_a_hint_and_expires_at_next_await(self):
        rows = self.review("""class Example {
 async Task Run() {
    await A();
    if (!IsCurrent(session) || !this) return;
    gameObject.AddComponent<Mgr>();
    await B();
    transform.Find("Poi");
 }
}""")
        self.assertEqual(len(rows), 2)
        self.assertEqual(rows[0]["review"], [])
        self.assertEqual(rows[0]["assessment"], "manualReview")
        self.assertEqual(rows[1]["review"], ["session","component"])

    def test_assignment_await_and_no_leakage_across_methods(self):
        rows = self.review("""class Example {
 async Task Play() { RenderSettings.skybox = await Get(); }
 void Other() { RenderSettings.skybox = value; }
 async Task Foo() {
    string message = "await Load(); gameObject.AddComponent<X>();";
    // await Load();
    gameObject.AddComponent<Y>();
    await Z();
    if (RenderSettings.skybox == old) return;
 }
}""")
        self.assertEqual(len(rows),1)
        self.assertEqual(rows[0]["awaitLine"],2)
        self.assertEqual(rows[0]["method"],"Play")

    def test_local_scope_and_exit_check(self):
        rows = self.review("""class Example {
 void Dispose() {
   if (Owns(session)) RenderSettings.skybox = baseline;
 }
 async Task Run() { await Foo(); if (obj == null) return; gameObject.SetActive(true); }
}""")
        self.assertEqual(rows[0]["review"], [])
        self.assertIn("component", rows[1]["review"])
        self.assertEqual(rows[1]["kind"],"componentAccessAfterAwait")
