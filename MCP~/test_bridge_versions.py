"""Read-only version checks for user, project, and live MCP copies. No Unity required."""
import hashlib
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("xy_versions", Path(__file__).with_name("xy_mcp_server.py"))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    if not isinstance(value, str):
        value = json.dumps(value)
    path.write_bytes(value.encode("utf-8"))


def script(version, count):
    tools = [{"name": f"unity_fixture_{i}"} for i in range(count)]
    return f'SERVER_VERSION = "{version}"\nALL_TOOLS = {json.dumps(tools)}\nraise RuntimeError("must not import")\n'


class BridgeVersionTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        base = Path(temporary.name).resolve()
        self.project = base / "工程"
        self.pkg = self.project / "Assets/XYHubTools"
        self.source = self.pkg / "MCP~/xy_mcp_server.py"
        self.installed = base / "home/.xybridge/xy_mcp_server.py"
        self.skill = self.project / ".agents/skills/xy-unity-agent"
        self.receipt = self.skill / ".xy-agent-install.json"
        self.editor = dict(projectPath=str(self.project), bridgeVersion="2.1.0")
        write(self.pkg / "package.json", {"name": "com.yzj.xyhubtools", "version": "2.9.0"})
        write(self.pkg / "Agent~/agent.json", {"id": "xy-unity-agent", "version": "1.5.0"})
        write(self.skill / "SKILL.md", "fixture")
        write(self.receipt, {"owner": "com.yzj.xyhubtools/xy-unity-agent", "version": "1.4.0"})
        write(self.source, script("2.3.0", 39))
        write(self.installed, script("2.2.1", 36))
        for replacement in (
            patch.object(m.os.path, "expanduser", return_value=str(base / "home")),
            patch.object(m, "__file__", str(self.source)),
            patch.object(m, "RUNNING_SCRIPT_SHA256", hashlib.sha256(self.source.read_bytes()).hexdigest()),
            patch.object(m.UP, "editor_info", self.editor),
            patch.object(m.UP, "project_path", str(self.project)),
        ):
            replacement.start()
            self.addCleanup(replacement.stop)

    def health(self):
        return m.bridge_health(str(self.project))

    def test_temp_service_is_not_a_successful_upgrade(self):
        before = self.installed.read_bytes(), self.receipt.read_bytes()
        with patch.object(m.UP, "call", return_value=dict(self.editor, ok=True, processId=123)):
            ping = m.handle("unity_ping", {})
            h = json.loads(m.handle("unity_status", {}))["bridge"]
        self.assertFalse(ping.is_error)
        self.assertIn("ℹ 当前工程独立 MCP", ping)
        self.assertNotIn("安装 / 更新 MCP", ping)
        self.assertTrue(h["projectIndependent"])
        self.assertEqual(h["installUpdateScope"], "shared")
        self.assertIn("更新当前工程智能体技能包", ping)
        self.assertEqual((h["package"]["version"], h["editor"]["bridgeVersion"]), ("2.9.0", "2.1.0"))
        self.assertEqual((h["projectSource"]["version"], h["projectSource"]["toolCount"]), ("2.3.0", 39))
        self.assertEqual((h["installed"]["version"], h["installed"]["toolCount"]), ("2.2.1", 36))
        self.assertTrue(h["installUpdateRequired"])
        self.assertFalse(h["restartRequired"])
        self.assertFalse(h["runningFromInstalled"])
        self.assertTrue(h["sourceMatchesRunning"])
        self.assertFalse(h["runningMatchesInstalled"])
        self.assertFalse(h["sourceMatchesInstalled"])
        self.assertEqual(h["agent"]["state"], "outdated")
        self.assertEqual([w["code"] for w in h["warnings"]], ["shared_install_differs", "agent_outdated"])
        self.assertEqual(before, (self.installed.read_bytes(), self.receipt.read_bytes()))

    def test_installed_updated_but_process_still_old(self):
        previous = hashlib.sha256(self.installed.read_bytes()).hexdigest()
        write(self.installed, self.source.read_text())
        with patch.object(m, "__file__", str(self.installed)), patch.object(m, "RUNNING_SCRIPT_SHA256", previous):
            h = self.health()
        self.assertFalse(h["installUpdateRequired"])
        self.assertTrue(h["restartRequired"])
        self.assertTrue(h["runningFromInstalled"])
        self.assertFalse(h["runningMatchesInstalled"])
        self.assertEqual(h["warnings"][0]["code"], "mcp_restart_required")

    def test_matching_upm_overrides_stale_assets_and_records_tool_filter(self):
        upm = self.project.parent / "local-package"
        self.pkg.rename(upm)
        self.editor["packageRoot"] = str(upm)
        write(self.pkg / "package.json", {"name": "com.yzj.xyhubtools", "version": "1.0.0"})
        write(self.source, script("1.0.0", 1))
        write(self.installed, (upm / "MCP~/xy_mcp_server.py").read_text())
        write(self.receipt, {"owner": "com.yzj.xyhubtools/xy-unity-agent", "version": "1.5.0"})
        with patch.object(m, "__file__", str(self.installed)), patch.object(m, "TOOLS", m.ALL_TOOLS[:1]):
            h = self.health()
        self.assertEqual(h["warnings"], [])
        self.assertEqual(h["agent"]["state"], "version_match")
        self.assertTrue(h["sourceMatchesInstalled"] and h["sourceMatchesRunning"] and h["runningMatchesInstalled"])
        self.assertEqual((h["registeredTools"], h["exposedTools"]), (len(m.ALL_TOOLS), 1))

    def test_missing_install_does_not_create_files(self):
        self.installed.unlink()
        self.skill.rename(self.project / "saved-skill")
        h = self.health()
        self.assertTrue(h["installUpdateRequired"])
        self.assertIsNone(h["runningMatchesInstalled"])
        self.assertEqual(h["agent"]["state"], "missing")
        self.assertFalse(self.installed.exists() or self.skill.exists())

    def test_newer_user_copy_and_unknown_owner_do_not_trigger_overwrite(self):
        write(self.installed, script("2.10.0", 39))
        write(self.receipt, {"owner": "different", "version": "1.4.0"})
        h = self.health()
        self.assertIsNone(h["installUpdateRequired"])
        self.assertIsNone(h["agent"]["installedVersion"])
        self.assertEqual([w["code"] for w in h["warnings"]], ["installed_newer", "agent_unverified"])

    def test_identical_version_but_different_content(self):
        write(self.installed, self.source.read_text() + "# local change")
        h = self.health()
        self.assertTrue(h["installUpdateRequired"])
        self.assertFalse(h["sourceMatchesInstalled"])
        self.assertEqual("info", h["warnings"][0]["severity"])

    def test_different_running_or_unbound_copy_still_warns(self):
        for key, value in [("binding_blocked", True), ("project_path", str(self.project.parent))]:
            with patch.object(m.UP, key, value):
                status = m._version_health(str(self.project), self.editor)
                self.assertFalse(status["projectIndependent"])
                self.assertEqual("mcp_install_required", status["warnings"][0]["code"])
        with patch.object(m, "__file__", str(self.installed)), patch.object(
                m, "RUNNING_SCRIPT_SHA256", hashlib.sha256(self.installed.read_bytes()).hexdigest()):
            h = self.health()
            self.assertFalse(h["projectIndependent"])
            self.assertFalse(h["activeScriptMatchesSource"])
            self.assertIn("安装 / 更新 MCP", h["warnings"][0]["message"])

    def test_no_assets_fallback_for_invalid_upm_and_no_status_for_wrong_binding(self):
        self.editor["packageRoot"] = str(self.project.parent / "invalid-upm")
        h = self.health()
        self.assertIsNone(h["projectSource"])
        self.assertIsNone(h["installUpdateRequired"])
        self.assertEqual(h["warnings"][0]["code"], "source_unknown")
        with patch.object(m.UP, "call", return_value={"ok": False, "error": "wrong target"}):
            ping = m.handle("unity_ping", {})
        self.assertTrue(ping.is_error)
        self.assertNotIn("pong", ping)


if __name__ == "__main__":
    unittest.main()
