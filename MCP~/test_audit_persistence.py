"""Cross-process project audit checks using disposable projects only."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch


MCP = Path(__file__).resolve().parent
RULES = MCP.parent / "Agent~" / "rules" / "unity-core" / "rules.json"
spec = importlib.util.spec_from_file_location("xy_disk_contract", MCP / "xy_mcp_server.py")
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class AuditPersistenceTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name) / "project"
        self.assets = self.root / "Assets"
        self.assets.mkdir(parents=True)
        self.cache = self.root / "Library" / "XYBridge" / "audit-index-v1.json"
        self.meta = self.assets / "PrivateName.prefab.meta"
        self.meta.write_text("guid: " + "a"*32 + "\nimporter: secret", encoding="utf-8")
        (self.assets / "PrivateName.prefab").write_text("Prefab:\n  name: private", encoding="utf-8")
        (self.assets / "Second.mat.meta").write_text("guid: " + "b"*32, encoding="utf-8")
        (self.assets / "Second.mat").write_text("Material:\n", encoding="utf-8")
        self.args = dict(scope="project", projectPath=str(self.root), offline=True, rulePackPath=str(RULES))
        self.reset_memory()

    @staticmethod
    def reset_memory():
        m._AUDIT_INDEXES.clear()
        m._AUDIT_CACHE.clear()
        m._AUDIT_CURSORS.clear()

    def audit(self, mode=None, **options):
        if mode is not None:
            options["indexPersistence"] = mode
        return json.loads(m.handle("unity_audit_module", dict(self.args, **options)))

    def new_process(self, mode):
        script = ("import json, sys, xy_mcp_server as m; "
                  "print(m.handle('unity_audit_module', json.loads(sys.argv[1])))")
        args = json.dumps(dict(self.args, indexPersistence=mode))
        proc = subprocess.run([sys.executable, "-B", "-X", "utf8", "-c", script, args], cwd=MCP,
                              encoding="utf-8", capture_output=True, timeout=30, check=True)
        return json.loads(proc.stdout)

    def test_default_never_reads_or_creates_cache_and_mode_is_explicit(self):
        self.assertEqual(self.audit()["indexCache"]["diskRead"], "off")
        self.assertFalse(self.cache.parent.exists())
        self.reset_memory()
        self.assertEqual(self.audit("readOnly")["indexCache"]["diskRead"], "missing")
        self.assertFalse(self.cache.parent.exists())
        self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "saved")
        before = self.cache.stat().st_mtime_ns
        self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "unchanged")
        self.reset_memory()
        self.assertEqual(self.audit()["indexCache"]["metadataReads"], 2)
        self.assertEqual(self.cache.stat().st_mtime_ns, before)
        self.assertFalse(self.audit("write")["ok"])
        rejected = m.handle("unity_audit_module", dict(scope="scene", indexPersistence="readWrite"))
        self.assertIn("scope=project", rejected)

    def test_cross_process_hits_update_only_changed_rows_and_remove_missing_ones(self):
        first = self.new_process("readWrite")["indexCache"]
        self.assertEqual((first["metadataReads"], first["diskEntries"]), (2, 2))
        previous = self.cache.read_bytes()
        second = self.new_process("readOnly")["indexCache"]
        self.assertEqual((second["diskHits"], second["metadataReads"]), (2, 0))
        self.meta.write_text("guid: " + "b"*32, encoding="utf-8")
        third = self.new_process("readOnly")
        self.assertEqual(third["duplicateGuidCount"], 1)
        self.assertEqual((third["indexCache"]["diskHits"], third["indexCache"]["metadataReads"]), (1, 1))
        self.assertEqual(self.cache.read_bytes(), previous)
        self.assertEqual(self.new_process("readWrite")["indexCache"]["diskWrite"], "saved")
        self.meta.unlink()
        (self.assets / "Added.png.meta").write_text("guid: " + "c"*32, encoding="utf-8")
        fourth = self.new_process("readWrite")
        self.assertEqual(fourth["duplicateGuidCount"], 0)
        stats = fourth["indexCache"]
        self.assertEqual((stats["diskHits"], stats["metadataReads"], stats["diskEntries"]), (1, 1, 2))
        self.assertEqual(self.new_process("readWrite")["indexCache"]["diskWrite"], "unchanged")

    def test_no_source_paths_asmdefs_or_cursors_on_disk(self):
        asmdef = self.assets / "Private.asmdef"
        asmdef.write_text('{"name":"PrivateAssembly"}', encoding="utf-8")
        (self.assets / "Private.cs").write_text("class ProjectSecret {}", encoding="utf-8")
        first = self.audit("readWrite", scanBudgetBytes=1)
        payload = self.cache.read_text(encoding="ascii")
        for text in ("Private", "ProjectSecret", "secret", "private", "prefab", "Assets", first["nextContinuation"]):
            self.assertNotIn(text, payload)
        self.reset_memory()
        asmdef.write_text('{"name":"Changed","references":["GUID:bad"]}', encoding="utf-8")
        out = self.audit("readOnly")
        self.assertEqual(out["brokenAsmdefRefCount"], 1)
        self.assertEqual(out["indexCache"]["diskHits"], 2)
        self.assertFalse(self.audit("readOnly", continuation=first["nextContinuation"])["ok"])

    def test_damaged_wrong_project_bad_format_and_oversize_fall_back_without_writes(self):
        self.audit("readWrite")
        data = json.loads(self.cache.read_bytes())
        damaged = dict(data["entries"])
        damaged[next(iter(damaged))] = "f"*32
        for payload in [b"{", b"null", json.dumps(dict(data, version=99)).encode(),
                        json.dumps(dict(data, project="0"*64)).encode(), json.dumps(dict(data, entries=damaged)).encode()]:
            self.reset_memory()
            self.cache.write_bytes(payload)
            stats = self.audit("readOnly")["indexCache"]
            self.assertEqual((stats["diskRead"], stats["metadataReads"]), ("invalid", 2))
            self.assertEqual(self.cache.read_bytes(), payload)
        self.reset_memory()
        with patch.object(m, "_AUDIT_DISK_LIMIT", 1):
            stats = self.audit("readWrite")["indexCache"]
            self.assertEqual((stats["diskRead"], stats["diskWrite"]), ("invalid", "oversize"))
        self.reset_memory()
        self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "saved")
        other = self.root.parent / "other"
        (other / "Assets").mkdir(parents=True)
        other_cache = other / self.cache.relative_to(self.root)
        other_cache.parent.mkdir(parents=True)
        other_cache.write_bytes(self.cache.read_bytes())
        result = self.audit("readOnly", projectPath=str(other))
        self.assertEqual(result["indexCache"]["diskRead"], "invalid")

    def test_interrupted_atomic_replace_preserves_previous_file_and_memory_index(self):
        self.audit("readWrite")
        old = self.cache.read_bytes()
        self.meta.write_text("guid: " + "b"*32, encoding="utf-8")
        with patch.object(m.os, "replace", side_effect=PermissionError("read only")):
            result = self.audit("readWrite")
            self.assertEqual(result["indexCache"]["diskWrite"], "unavailable")
            self.assertEqual(result["duplicateGuidCount"], 1)
            self.assertTrue(self.audit()["indexCache"]["indexReused"])
        self.assertEqual(self.cache.read_bytes(), old)
        self.assertEqual(list(self.cache.parent.iterdir()), [self.cache])
        self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "saved")

    def test_hard_link_target_is_never_read_or_replaced(self):
        self.cache.parent.mkdir(parents=True)
        protected = self.root.parent / "keep"
        protected.write_bytes(b"untouched")
        try:
            os.link(protected, self.cache)
        except OSError:
            # Some Windows sandboxes block creation of any links. Simulate st_nlink.
            original = os.lstat
            self.cache.write_bytes(b"untouched")
            def hard_link(path, *args, **kwargs):
                info = original(path, *args, **kwargs)
                if Path(path) == self.cache:
                    return SimpleNamespace(st_mode=info.st_mode, st_nlink=2)
                return info
            with patch.object(m.os, "lstat", side_effect=hard_link):
                stats = self.audit("readWrite")["indexCache"]
        else:
            stats = self.audit("readWrite")["indexCache"]
            self.assertTrue(self.cache.samefile(protected))
        self.assertEqual((stats["diskRead"], stats["diskWrite"]), ("unavailable", "unavailable"))
        self.assertEqual(self.cache.read_bytes(), b"untouched")

    def test_directory_link_is_rejected_before_creating_index_folder(self):
        external = self.root.parent / "outside"
        external.mkdir()
        library = self.root / "Library"
        try:
            library.symlink_to(external, target_is_directory=True)
        except OSError:
            # Windows without CreateSymbolicLink privilege: model a junction's reparse flag.
            import stat
            library.mkdir()
            original = os.lstat
            def junction(path, *args, **kwargs):
                info = original(path, *args, **kwargs)
                if Path(path) == library:
                    return SimpleNamespace(st_mode=info.st_mode, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
                return info
            with patch.object(m.os, "lstat", side_effect=junction):
                self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "unavailable")
        else:
            self.assertEqual(self.audit("readWrite")["indexCache"]["diskWrite"], "unavailable")
        self.assertFalse((library / "XYBridge").exists())
        self.assertFalse((external / "XYBridge").exists())
