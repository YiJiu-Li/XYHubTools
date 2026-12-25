"""Real localhost transport fixtures only. Never send commands to an installed Bridge."""
import io
import json
import os
from pathlib import Path
import socket
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import unittest
from unittest.mock import patch

import test_bridge_reliability as fixture
m = fixture.m


class Pipe:
    def __init__(self, project):
        self.project = project
        self.status_project = project
        self.writes, self.reads = [], []
        self.sess = "2026-01-01T00:00:00Z"
        self.credential = "fixture-only"
        self.disconnect = False
        self.on_probe = None
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def reply(self, obj, status=200):
                body = json.dumps(obj).encode()
                self.send_response(status)
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def do_GET(self):
                owner.reads.append(self.path)
                if self.headers.get("Authorization") != "Bearer " + owner.credential:
                    return self.reply({"error": "denied"}, 401)
                if self.path == "/api/editor_status":
                    if owner.on_probe:
                        owner.on_probe()
                    return self.reply({"projectPath": str(owner.status_project), "unityVersion": "fixture"})
                self.reply({"commands": []})

            def do_POST(self):
                if self.headers.get("Authorization") != "Bearer " + owner.credential:
                    return self.reply({"error": "denied"}, 401)
                owner.writes.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
                if owner.disconnect:
                    self.close_connection = True
                    return
                self.reply({"success": True, "result": {"jobId":"fixture-job"}})

        self.http = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=self.http.serve_forever, daemon=True)
        self.thread.start()
        self.write_descriptor()

    def write_descriptor(self, **change):
        p = self.project / "Library/Pipeline/.unity-pipeline-port"
        p.parent.mkdir(exist_ok=True, parents=True)
        d = dict(projectPath=str(self.project), startedAt=self.sess, pid=4242,
                 port=self.http.server_address[1], evalToken=self.credential)
        d.update(change)
        p.write_text(json.dumps(d), encoding="utf8")

    def close(self):
        self.http.shutdown()
        self.http.server_close()
        self.thread.join(timeout=2)


class IdentityTests(fixture.InstanceDirMixin, unittest.TestCase):
    def setUp(self):
        super().setUp()
        root = Path(self.dir)
        self.a, self.b = root/"A", root/"AB"
        self.a.mkdir()
        self.b.mkdir()
        self.up = m.UnitySocket()
        u = patch.object(m, "UP", self.up)
        u.start(); self.addCleanup(u.stop); self.addCleanup(self.up.close)
        env = patch.dict(os.environ, {"XYBRIDGE_PROJECT": ""})
        env.start(); self.addCleanup(env.stop)
        self.addCleanup(setattr, m, "_PROJECT_ARG", m._PROJECT_ARG)
        m._PROJECT_ARG = None

    def pipe(self):
        p = Pipe(self.a)
        self.addCleanup(p.close)
        return p

    def tcp(self, declared, actual=None, **kw):
        u = fixture.FakeUnity(project=str(actual or declared), **kw)
        self.addCleanup(u.close)
        path = self.write_instance(u.port, project=str(declared),
                                   name=declared.name+".json", session="test-editor-session")
        return u, path

    def test_only_pipeline_a_tcp_b_zero_b_writes(self):
        p = self.pipe()
        b, _ = self.tcp(self.b)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        self.assertFalse(m.handle("unity_pipeline", {"command":"test fixture marker"}).is_error)
        self.assertEqual(len(p.writes), 1)
        self.assertTrue(m.handle("unity_set_property", {"spec":"fixture|marker|1"}).is_error)
        batch = m.handle("unity_batch", {"dry_run":False, "steps":[
            {"tool":"unity_set_property", "arguments":{"spec":"fixture|marker|1"}}]})
        self.assertTrue(batch.is_error)
        self.assertEqual(b.types().count("set_property"), 0)
        self.assertFalse(getattr(m.cmd_use_project(str(self.b)), "is_error", True))
        self.assertTrue(self.up.call("set_property", "fixture")["ok"])
        self.assertEqual(b.types().count("set_property"), 1)
        sent = next(q for q in b.requests if q["type"] == "set_property")
        self.assertTrue(m._same_project(sent["expectedProjectPath"], str(self.b)))
        self.assertEqual(sent["expectedEditorSessionId"], "test-editor-session")

    def test_absolute_env_pipeline_never_connects_to_other_tcp_first(self):
        self.pipe()
        b, _ = self.tcp(self.b)
        m._PROJECT_ARG = str(self.a)
        self.assertFalse(self.up.call("set_property", "fixture")["ok"])
        self.assertEqual(b.types(), [])
        self.assertFalse(m.handle("unity_pipeline", {"command":"fixture"}).is_error)

    def test_status_refusal_blocks_handshake_only_binding(self):
        b, _ = self.tcp(self.b)
        reply = b._reply
        b._reply = lambda msg: (dict(reply(msg), ok=False, error="refused")
                                if msg["type"] == "status" else reply(msg))
        self.assertTrue(m.cmd_use_project(str(self.b)).is_error)
        self.assertFalse(self.up.call("set_property", "fixture")["ok"])
        self.assertEqual(b.types(), ["ping", "status"])

    def test_failed_rebind_never_keeps_old_target(self):
        b, _ = self.tcp(self.b)
        self.assertFalse(m.cmd_use_project(str(self.b)).is_error)
        self.assertTrue(m.cmd_use_project("no such matching project").is_error)
        self.assertFalse(self.up.call("set_property","fixture")["ok"])
        self.assertEqual(b.types().count("set_property"), 0)

    def test_wrong_handshake_project_pid_or_session_no_business_frame(self):
        for condition in ("path","pid","session","missing"):
            with self.subTest(condition):
                u, path = self.tcp(self.a, self.b if condition=="path" else self.a,
                    pid=4243 if condition=="pid" else 4242,
                    session={"session":"other","missing":None}.get(condition, "test-editor-session"))
                self.assertTrue(m.cmd_use_project(str(self.a)).is_error)
                self.assertFalse(self.up.call("set_property","fixture")["ok"])
                self.assertEqual(u.types(), ["ping"])
                Path(path).unlink()

    def test_missing_or_changed_descriptor_denies_stale_connection(self):
        b, path = self.tcp(self.b)
        self.assertFalse(m.cmd_use_project(str(self.b)).is_error)
        Path(path).unlink()
        self.assertFalse(self.up.call("set_property","fixture")["ok"])
        self.assertNotIn("set_property", b.types())

    def test_scope_invalid_after_reconnect_and_switch_back(self):
        self.pipe()
        a, _ = self.tcp(self.a)
        self.tcp(self.b)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        old = m.binding_snapshot()
        self.up.close()
        self.assertTrue(self.up.call("ping")["ok"])
        self.assertNotEqual(old, m.binding_snapshot())
        with self.assertRaises(ValueError), m.binding_scope(old):
            self.up.call("set_property", "must not appear")
        before = m.binding_snapshot()
        self.assertFalse(m.cmd_use_project(str(self.b)).is_error)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        with self.assertRaises(ValueError), m.binding_scope(before):
            self.up.call("set_property", "must not appear")
        self.assertNotIn("set_property", a.types())

    def test_session_changes_between_step_and_send(self):
        a, _ = self.tcp(self.a)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        snap = m.binding_snapshot()
        with m.binding_scope(snap):
            self.up.close()
            r = self.up.call("set_property","must not appear")
            self.assertFalse(r["ok"])
        self.assertNotIn("set_property", a.types())

    def test_pipeline_wrong_live_project_and_rotated_during_probe_zero_post(self):
        p = self.pipe()
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        p.status_project = self.b
        self.assertTrue(m.handle("unity_pipeline", {"command": "fixture marker"}).is_error)
        p.status_project = self.a
        p.on_probe = lambda: p.write_descriptor(startedAt="changed-after-probe")
        self.assertTrue(m.handle("unity_pipeline", {"command": "fixture marker"}).is_error)
        self.assertEqual(p.writes, [])
        self.assertTrue(all(x == "/api/editor_status" for x in p.reads))

    def test_pipeline_generation_change_rejects_before_post(self):
        p = self.pipe()
        self.tcp(self.a)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        snap = m.binding_snapshot()
        p.write_descriptor(startedAt="another session")
        with self.assertRaises(ValueError), m.binding_scope(snap):
            m.handle("unity_pipeline", {"command":"fixture"})
        self.assertEqual(p.writes, [])

    def test_tcp_pipeline_pid_disagreement_zero_post(self):
        p = self.pipe()
        self.tcp(self.a)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        p.write_descriptor(pid=66)
        self.assertTrue(m.handle("unity_pipeline", {"command": "fixture marker"}).is_error)
        self.assertEqual(p.writes, [])

    def test_pipeline_disconnect_after_post_no_replay_or_fallback(self):
        p = self.pipe()
        a, _ = self.tcp(self.a)
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        p.disconnect = True
        r = json.loads(m.handle("unity_pipeline", {"command":"fixture marker"}))
        self.assertTrue(r["outcomeUnknown"])
        self.assertFalse(r["retryable"])
        self.assertEqual(len(p.writes),1)
        self.assertEqual(a.types(), ["ping", "status"])  # binding probe only, no replay after POST

    def test_job_handle_cannot_survive_descriptor_token_change_with_same_start_time(self):
        p = self.pipe()
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        old = json.loads(m.handle("unity_pipeline", {"command":"fixture read", "job":True}))["xyJob"]
        p.credential = "fixture-rotated"
        p.write_descriptor()
        result = json.loads(m.handle("unity_pipeline_job", {"job":old,"action":"cancel"}))
        self.assertEqual(result["code"], "job_session_expired")
        self.assertEqual(len(p.writes), 1)

    def test_status_checks_pipeline_even_without_tcp(self):
        p = self.pipe()
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        status = json.loads(m.handle("unity_status", {}))
        payload = status["bridge"]["pipeline"]
        self.assertIsNone(payload["identityError"])
        self.assertTrue(m._same_project(payload["verifiedPeer"]["projectPath"], str(self.a)))
        self.assertFalse(status["ok"])  # TCP unavailable, distinguish the two transports.
        self.assertEqual(p.writes, [])

    def test_silent_seven_seconds_then_reply_within_budget(self):
        a, _ = self.tcp(self.a)
        native = a._reply
        def respond(msg):
            if msg.get("type") == "get_selection":
                time.sleep(7)
            return native(msg)
        a._reply = respond
        self.assertFalse(m.cmd_use_project(str(self.a)).is_error)
        start = time.monotonic()
        res = self.up.call("get_selection", timeout_s=9)
        elapsed=time.monotonic()-start
        self.assertTrue(res["ok"], res)
        self.assertGreaterEqual(elapsed, 6.9)
        self.assertLess(elapsed, 9)
        print("silence7 elapsed=%.3f replies=%d" % (elapsed, a.types().count("get_selection")))

    def test_unrelated_frames_cannot_extend_total_deadline(self):
        s, p = socket.socketpair()
        self.addCleanup(p.close)
        self.up._sock = s
        self.up._token = "fixture"
        self.up.project_path = str(self.a)
        self.up.editor_session = "fixture"
        def send():
            p.recv(65536)
            for _ in range(12):
                try: p.sendall(b'{"reply_to":"unrelated"}\n')
                except OSError: return
                time.sleep(.075)
        th = threading.Thread(target=send, daemon=True); th.start()
        start=time.monotonic()
        r=self.up.call("set_property", "fixture", timeout_s=.4)
        elapsed=time.monotonic()-start
        self.assertTrue(r["outcomeUnknown"]); self.assertFalse(r["retryable"])
        self.assertTrue(.3 <= elapsed < .85, elapsed)

    def test_upm_status_uses_resolved_source_not_assets_guess(self):
        pkg = self.a / "Library/PackageCache/xy@fixture"
        (pkg/"MCP~").mkdir(parents=True)
        (pkg/"package.json").write_text('{"name":"com.yzj.xyhubtools","version":"2.99-fixture"}')
        (pkg/"MCP~/xy_mcp_server.py").write_text("#fixture")
        self.up.editor_info = dict(projectPath=str(self.a), packageRoot=str(pkg))
        result=m.bridge_health(str(self.a))
        self.assertEqual(result["package"]["version"], "2.99-fixture")
        self.assertEqual(Path(result["projectSource"]["path"]),pkg/"MCP~/xy_mcp_server.py")
        self.assertEqual(result["server"]["runningSha256"], m.RUNNING_SCRIPT_SHA256)
        self.assertIsNone(result["pipeline"]["verifiedPeer"])

if __name__ == "__main__":
    unittest.main(verbosity=2)
