"""Tests for unity_art_workbench MCP tool registration and dispatch."""
import importlib.util
import json
import unittest
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("xy_art_wb", Path(__file__).with_name("xy_mcp_server.py"))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class ArtWorkbenchMcpTests(unittest.TestCase):
    def test_tool_registered_in_all_tools_and_groups(self):
        names = {t["name"] for t in m.ALL_TOOLS}
        self.assertIn("unity_art_workbench", names)
        self.assertEqual(m.ADVANCED_MESSAGES.get("unity_art_workbench"), "art_workbench")
        self.assertIn("unity_art_workbench", m.TOOL_GROUPS.get("art", []))
        art_tools, label = m.resolve_tools_for_spec("art")
        self.assertEqual(label, "xybridge-art")
        self.assertIn("unity_art_workbench", {t["name"] for t in art_tools})

    def test_dispatch_forwards_art_workbench_payload(self):
        captured = {}

        def fake_call(msg_type, payload, timeout_s=None):
            captured["type"] = msg_type
            captured["payload"] = json.loads(payload)
            return {"ok": True, "message": json.dumps({"ok": True, "material": "Mat_A"})}

        with patch.object(m.UP, "call", side_effect=fake_call):
            result = m.handle("unity_art_workbench", {
                "op": "material_set",
                "target": "Hero",
                "property": "_BaseColor",
                "propertyType": "color",
                "value": "#FFD700FF",
            })

        self.assertFalse(getattr(result, "is_error", False))
        self.assertEqual(captured["type"], "art_workbench")
        self.assertEqual(captured["payload"]["op"], "material_set")
        self.assertEqual(captured["payload"]["property"], "_BaseColor")


if __name__ == "__main__":
    unittest.main()
