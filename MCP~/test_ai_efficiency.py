"""Unit tests for AI efficiency optimizations: snapshot, filtered queries, tool presets."""
import importlib.util
import json
from pathlib import Path
import unittest
from unittest.mock import patch

MCP = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("xy_ai_eff", MCP / "xy_mcp_server.py")
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class AiEfficiencyTests(unittest.TestCase):
    def test_editor_snapshot_dispatch(self):
        payload = {"projectPath": "E:/Proj", "scene": "Main", "roslynReady": True}
        with patch.object(m.UP, "call", return_value={"ok": True, "message": json.dumps(payload)}) as call:
            res = m.handle("unity_editor_snapshot", {})
        call.assert_called_once_with("editor_snapshot")
        self.assertEqual(json.loads(res)["roslynReady"], True)

    def test_console_logs_backward_compat_and_filtered(self):
        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_console_logs", {"count": 20})
        call.assert_called_once_with("get_console_logs", "20")

        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_console_logs", {"count": 10, "levels": ["Error"], "search": "NullRef", "deduplicate": True, "stack_lines": 5})
        cmd, body = call.call_args[0]
        self.assertEqual(cmd, "get_console_logs")
        parsed = json.loads(body)
        self.assertEqual((parsed["count"], parsed["levels"], parsed["search"], parsed["stackLines"]), (10, ["Error"], "NullRef", 5))

    def test_scene_graph_and_component_filters(self):
        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_scene_graph", {"depth": 2})
        call.assert_called_once_with("get_scene_graph", "2")

        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_scene_graph", {"root_path": "Canvas", "component_filter": "Button", "active_only": True})
        self.assertEqual(call.call_args[0][0], "get_scene_graph")
        self.assertEqual(json.loads(call.call_args[0][1])["componentFilter"], "Button")

        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_component", {"target": "Main Camera", "properties": ["m_LocalPosition"], "prefab_overrides_only": True})
        self.assertEqual(call.call_args[0][0], "get_component")
        comp_q = json.loads(call.call_args[0][1])
        self.assertEqual((comp_q["target"], comp_q["properties"], comp_q["prefabOverridesOnly"]), ("Main Camera", ["m_LocalPosition"], True))

    def test_inline_component_with_filter_and_conflict(self):
        with patch.object(m.UP, "call", return_value={"ok": True, "message": "{}"}) as call:
            m.handle("unity_get_component", {"target": "Main Camera|Camera", "properties": ["m_ClearFlags"]})
            body = json.loads(call.call_args.args[1])
            self.assertEqual((body["target"], body["component_type"]), ("Main Camera", "Camera"))
            reply = m.handle("unity_get_component", {"target":"Main Camera|Camera", "component_type":"Light"})
            self.assertTrue(reply.is_error)
            self.assertEqual(call.call_count, 1)

    def test_tool_presets_and_groups(self):
        all_tools, all_name = m.resolve_tools_for_spec("all")
        self.assertEqual(all_name, "xybridge")
        self.assertEqual(len(all_tools), len(m.ALL_TOOLS))

        poi_tools, poi_name = m.resolve_tools_for_spec("poi")
        self.assertEqual(poi_name, "xybridge-poi")
        self.assertLess(len(poi_tools), len(all_tools))
        poi_names = {t["name"] for t in poi_tools}
        self.assertIn("unity_editor_snapshot", poi_names)
        self.assertIn("unity_audit_module", poi_names)
        self.assertNotIn("unity_shadergraph", poi_names)

        combo_tools, _ = m.resolve_tools_for_spec("core,shader")
        combo_names = {t["name"] for t in combo_tools}
        self.assertIn("unity_shadergraph", combo_names)
        self.assertIn("unity_editor_snapshot", combo_names)


if __name__ == "__main__":
    unittest.main()
