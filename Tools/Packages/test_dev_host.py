import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

from dev_host import (
    HOST_MARKER,
    OVERRIDE_LOCK_REL,
    OVERRIDE_RECEIPT_REL,
    _exclusive_lock,
    _file_uri,
    host_status,
    override_consumer,
    restore_consumer,
    sync_dev_host,
)


def _write_pkg(root: Path, name: str, deps=None, unity="6000.6"):
    pkg_dir = root / name
    pkg_dir.mkdir(parents=True, exist_ok=True)
    payload = {"name": name, "version": "1.0.0", "unity": unity}
    if deps:
        payload["dependencies"] = deps
    (pkg_dir / "package.json").write_text(json.dumps(payload, indent=2), encoding="utf-8")
    return pkg_dir


def _make_junction_or_symlink(link: Path, target: Path) -> bool:
    if os.name == "nt":
        r = subprocess.run(
            ["cmd", "/c", "mklink", "/J", str(link), str(target)],
            capture_output=True,
            text=True,
        )
        return r.returncode == 0
    try:
        os.symlink(target, link, target_is_directory=target.is_dir())
        return True
    except OSError:
        return False


class DevHostTests(unittest.TestCase):
    def test_sync_links_source_directly_and_preserves_warm_library(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")
            _write_pkg(
                root,
                "com.zerogamestudio.zeroengine.ui",
                deps={"com.zerogamestudio.zeroengine.core": "1.0.0"},
            )
            host = base / "ZE_DevHost"

            r1 = sync_dev_host(root, host, lane="modular")
            self.assertEqual(r1["status"], "synced")
            self.assertEqual(r1["editorVersion"], "6000.7.0f1")
            self.assertEqual(r1["selected"], 2)
            self.assertFalse(r1["libraryWarm"])
            self.assertTrue((host / HOST_MARKER).is_file())
            self.assertFalse((host / "Packages/com.zerogamestudio.zeroengine.core").exists())
            manifest = json.loads((host / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertTrue(manifest["dependencies"]["com.zerogamestudio.zeroengine.core"].startswith("file:"))
            self.assertEqual(manifest["dependencies"]["com.unity.pipeline"], "1.1.0")
            self.assertEqual(manifest["dependencies"]["com.unity.test-framework"], "1.9.0")
            self.assertCountEqual(
                manifest["testables"],
                ["com.zerogamestudio.zeroengine.core", "com.zerogamestudio.zeroengine.ui"],
            )

            lib_marker = host / "Library" / "ArtifactDB"
            lib_marker.parent.mkdir(parents=True)
            lib_marker.write_text("warm", encoding="utf-8")
            user_scene = host / "Assets" / "Playground.unity"
            user_scene.write_text("scene", encoding="utf-8")

            r2 = sync_dev_host(root, host, packages=["com.zerogamestudio.zeroengine.ui"])
            self.assertTrue(r2["libraryWarm"])
            self.assertEqual(r2["editorVersion"], "6000.7.0f1")
            self.assertEqual(r2["lane"], "custom")
            self.assertEqual(r2["selected"], 2)
            self.assertEqual(lib_marker.read_text(encoding="utf-8"), "warm")
            self.assertEqual(user_scene.read_text(encoding="utf-8"), "scene")

            st = host_status(host)
            self.assertEqual(st["status"], "ready")
            self.assertEqual(st["linkedPackages"], 2)
            self.assertTrue(st["libraryWarm"])

    def test_sync_refuses_silent_worktree_rebind_and_allows_explicit_rebind(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root_a = base / "ze-a"
            root_b = base / "ze-b"
            _write_pkg(root_a, "com.zerogamestudio.zeroengine.core")
            _write_pkg(root_b, "com.zerogamestudio.zeroengine.core")
            host = base / "ZE_DevHost"

            sync_dev_host(root_a, host, editor_version="6000.7.0f1")
            with self.assertRaisesRegex(ValueError, "--rebind"):
                sync_dev_host(root_b, host, editor_version="6000.7.0f1")

            r = sync_dev_host(root_b, host, editor_version="6000.7.0f1", rebind=True)
            self.assertEqual(r["sourceRoot"], root_b.resolve().as_posix())
            self.assertEqual(host_status(host)["status"], "ready")

    def test_sync_checks_explicit_package_compatibility_and_interaction_prereqs(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.future", unity="6000.9")
            _write_pkg(
                root,
                "com.zerogamestudio.zeroengine.consumer",
                deps={"com.zerogamestudio.zeroengine.future": "1.0.0"},
                unity="6000.6",
            )
            _write_pkg(root, "com.zerogamestudio.zeroengine.interaction", unity="6000.6")
            host = base / "ZE_DevHost"

            with self.assertRaisesRegex(ValueError, "incompatible"):
                sync_dev_host(
                    root,
                    host,
                    packages=["com.zerogamestudio.zeroengine.consumer"],
                    editor_version="6000.7.0f1",
                )

            r = sync_dev_host(
                root,
                host,
                packages=["com.zerogamestudio.zeroengine.interaction"],
                editor_version="6000.7.0f1",
            )
            self.assertEqual(r["status"], "synced")
            manifest = json.loads((host / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest["dependencies"]["com.unity.ugui"], "1.0.0")
            self.assertEqual(manifest["dependencies"]["com.unity.modules.ui"], "1.0.0")

    def test_status_detects_missing_manifest_drift_and_interrupted_init(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")
            host = base / "ZE_DevHost"

            sync_dev_host(root, host, editor_version="6000.7.0f1")
            (host / "Packages/manifest.json").unlink()
            self.assertEqual(host_status(host)["status"], "incomplete")

            # Recoverable interrupted init marker allows retry while keeping unmanaged refusal
            (host / HOST_MARKER).write_text(
                json.dumps(
                    {
                        "schemaVersion": 1,
                        "managedBy": "Tools/Packages/dev_host.py",
                        "sourceRoot": root.resolve().as_posix(),
                        "initializing": True,
                    }
                ),
                encoding="utf-8",
            )
            self.assertEqual(host_status(host)["status"], "interrupted-init")
            self.assertEqual(sync_dev_host(root, host, editor_version="6000.7.0f1")["status"], "synced")
            self.assertEqual(host_status(host)["status"], "ready")

    def test_sync_refuses_existing_unmanaged_directory_and_overlap(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")

            unmanaged = base / "POB"
            (unmanaged / "Assets").mkdir(parents=True)
            with self.assertRaisesRegex(ValueError, "non-ZE_DevHost"):
                sync_dev_host(root, unmanaged, editor_version="6000.7.0f1")
            self.assertFalse((unmanaged / ".ze-dev-host.lock").exists())

            with self.assertRaisesRegex(ValueError, "overlap"):
                sync_dev_host(root, root / "nested", editor_version="6000.7.0f1")

    def test_consumer_override_and_exact_byte_restore_detects_all_drift(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.ui")

            consumer = base / "POB"
            (consumer / "Packages").mkdir(parents=True)
            orig_manifest = (
                '{\n  "dependencies": {\n'
                '    "com.zerogamestudio.zeroengine.ui": "file:ZEArchives/com.zerogamestudio.zeroengine.ui-2.3.6.tgz",\n'
                '    "com.unity.ugui": "1.0.0"\n'
                "  }\n}\n"
            ).encode("utf-8")
            orig_lock = b'{"dependencies":{"com.zerogamestudio.zeroengine.ui":{"source":"local-tarball"}}}\n'
            (consumer / "Packages/manifest.json").write_bytes(orig_manifest)
            (consumer / "Packages/packages-lock.json").write_bytes(orig_lock)

            ov = override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])
            self.assertEqual(ov["status"], "overridden")
            self.assertTrue((consumer / OVERRIDE_RECEIPT_REL).is_file())
            self.assertEqual(OVERRIDE_RECEIPT_REL.parts[0], "UserSettings")
            applied_bytes = (consumer / "Packages/manifest.json").read_bytes()
            updated = json.loads(applied_bytes.decode("utf-8"))

            with self.assertRaisesRegex(ValueError, "already active"):
                override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])

            # Editing top-level field (scopedRegistries) blocks non-forced restore
            with_reg = dict(updated, scopedRegistries=[{"name": "X", "url": "https://x.test", "scopes": ["a"]}])
            (consumer / "Packages/manifest.json").write_text(json.dumps(with_reg), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "drifted"):
                restore_consumer(consumer)

            # Editing overridden pin itself blocks non-forced restore
            edited_pin = json.loads(applied_bytes.decode("utf-8"))
            edited_pin["dependencies"]["com.zerogamestudio.zeroengine.ui"] = "1.2.3"
            (consumer / "Packages/manifest.json").write_text(json.dumps(edited_pin), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "drifted"):
                restore_consumer(consumer)

            # Deleting manifest blocks non-forced restore
            (consumer / "Packages/manifest.json").unlink()
            with self.assertRaisesRegex(ValueError, "missing"):
                restore_consumer(consumer)

            # Copied receipt into another project is refused
            other = base / "OtherProject"
            (other / "Packages").mkdir(parents=True)
            (other / "UserSettings").mkdir(parents=True)
            (other / OVERRIDE_RECEIPT_REL).write_bytes((consumer / OVERRIDE_RECEIPT_REL).read_bytes())
            (other / "Packages/manifest.json").write_bytes(applied_bytes)
            with self.assertRaisesRegex(ValueError, "different project"):
                restore_consumer(other)

            # Restore applied bytes and verify clean restore
            (consumer / "Packages/manifest.json").write_bytes(applied_bytes)
            (consumer / "Packages/packages-lock.json").write_bytes(
                b'{"dependencies":{"com.zerogamestudio.zeroengine.ui":{"source":"local"}}}\n'
            )
            res = restore_consumer(consumer)
            self.assertEqual(res["status"], "restored")
            self.assertTrue(res["restoredLock"])
            self.assertFalse(res["removedLock"])
            self.assertFalse((consumer / OVERRIDE_RECEIPT_REL).exists())
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), orig_manifest)
            self.assertEqual((consumer / "Packages/packages-lock.json").read_bytes(), orig_lock)

    def test_restore_removes_lock_created_during_override_and_checks_lock_before_writing(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.ui")

            consumer = base / "NoLockProject"
            (consumer / "Packages").mkdir(parents=True)
            orig_manifest = b'{"dependencies":{"com.zerogamestudio.zeroengine.ui":"1.0.0"}}\n'
            (consumer / "Packages/manifest.json").write_bytes(orig_manifest)

            override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])
            # Unity generates packages-lock.json during local trial
            (consumer / "Packages/packages-lock.json").write_bytes(
                b'{"dependencies":{"com.zerogamestudio.zeroengine.ui":{"source":"local"}}}\n'
            )
            res = restore_consumer(consumer)
            self.assertFalse(res["restoredLock"])
            self.assertTrue(res["removedLock"])
            self.assertFalse((consumer / "Packages/packages-lock.json").exists())
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), orig_manifest)

            # Corrupt lock checksum must fail BEFORE modifying manifest.json
            (consumer / "Packages/packages-lock.json").write_bytes(b'{"dependencies":{}}\n')
            override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])
            applied_bytes = (consumer / "Packages/manifest.json").read_bytes()
            receipt_file = consumer / OVERRIDE_RECEIPT_REL
            receipt = json.loads(receipt_file.read_text(encoding="utf-8"))
            receipt["lockSha256"] = "0" * 64
            receipt_file.write_text(json.dumps(receipt), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "lock checksum"):
                restore_consumer(consumer)
            # Manifest must remain untouched (not half-restored)
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), applied_bytes)

    def test_exclusive_lock_blocks_competing_override(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.ui")
            consumer = base / "POB"
            (consumer / "Packages").mkdir(parents=True)
            (consumer / "Packages/manifest.json").write_bytes(
                b'{"dependencies":{"com.zerogamestudio.zeroengine.ui":"1.0.0"}}\n'
            )
            with _exclusive_lock(consumer.resolve(), OVERRIDE_LOCK_REL):
                with self.assertRaisesRegex(ValueError, "holds the lock"):
                    override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])

    def test_refuses_linked_or_junction_managed_directories(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")
            outside = base / "outside"
            outside.mkdir()
            (outside / "manifest.json").write_bytes(b'{"dependencies":{"com.zerogamestudio.zeroengine.core":"1.0.0"}}\n')

            consumer = base / "Consumer"
            consumer.mkdir()
            if not _make_junction_or_symlink(consumer / "Packages", outside):
                self.skipTest("Symlink/junction creation unavailable in this environment")
            with self.assertRaisesRegex(ValueError, "linked/reparse"):
                override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.core"])

    def test_file_uri_cross_drive_fallback(self):
        with mock.patch("dev_host.os.path.relpath", side_effect=ValueError("path is on mount 'C:', start on mount 'D:'")):
            uri = _file_uri(Path("C:/src/pkg"), Path("D:/proj/Packages"))
            self.assertTrue(uri.startswith("file:"))
            self.assertTrue(uri.endswith("/src/pkg"))

    def test_6000_7_defaults_and_preserves_pipeline_110_and_blocks_live_rebind_or_shrink(self):
        import datetime

        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root_a = base / "ze-a"
            root_b = base / "ze-b"
            _write_pkg(root_a, "com.zerogamestudio.zeroengine.core")
            _write_pkg(root_a, "com.zerogamestudio.zeroengine.ui", deps={"com.zerogamestudio.zeroengine.core": "1.0.0"})
            _write_pkg(root_a, "com.zerogamestudio.zeroengine.audio", deps={"com.zerogamestudio.zeroengine.core": "1.0.0"})
            _write_pkg(root_b, "com.zerogamestudio.zeroengine.core")
            host = base / "ZE_DevHost"

            r1 = sync_dev_host(root_a, host, lane="modular", editor_version="6000.7.0f1")
            self.assertEqual(r1["editorVersion"], "6000.7.0f1")
            manifest = json.loads((host / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest["dependencies"]["com.unity.pipeline"], "1.1.0")
            self.assertEqual(manifest["dependencies"]["com.unity.test-framework"], "1.9.0")

            # Subsequent sync without version flags preserves 6000.7.0f1, pipeline 1.1.0, and test-framework 1.9.0,
            # and upgrades activeInputHandler: 0 -> 2 so persistent GUI startups never block on Input System dialogs.
            ps = host / "ProjectSettings" / "ProjectSettings.asset"
            ps.write_text("%YAML 1.1\n  activeInputHandler: 0\n", encoding="utf-8")
            sync_dev_host(root_a, host, lane="modular")
            self.assertIn("activeInputHandler: 2", ps.read_text(encoding="utf-8"))
            manifest2 = json.loads((host / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest2["dependencies"]["com.unity.pipeline"], "1.1.0")
            self.assertEqual(manifest2["dependencies"]["com.unity.test-framework"], "1.9.0")

            # Simulate live Unity Pipeline Editor heartbeat on persistent modular host.
            port_file = host / "Library" / "Pipeline" / ".unity-pipeline-port"
            port_file.parent.mkdir(parents=True, exist_ok=True)
            now_iso = datetime.datetime.now(datetime.timezone.utc).isoformat().replace("+00:00", "Z")
            port_file.write_text(json.dumps({"pid": 12345, "lastHeartbeat": now_iso}), encoding="utf-8")

            # Same-root modular sync still succeeds (e.g. picking up a newly added package).
            self.assertEqual(sync_dev_host(root_a, host, lane="modular")["status"], "synced")

            # Live host refuses --rebind to another worktree and refuses shrinking modular -> subset.
            with self.assertRaisesRegex(ValueError, "Active Unity Editor"):
                sync_dev_host(root_b, host, lane="modular", rebind=True)
            with self.assertRaisesRegex(ValueError, "Active Unity Editor"):
                sync_dev_host(root_a, host, packages=["com.zerogamestudio.zeroengine.ui"])

    def test_bom_crlf_project_version_preserves_editor_and_empty_selection_fails_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core", unity="6000.7")
            _write_pkg(
                root,
                "com.zerogamestudio.zeroengine.ui",
                deps={"com.zerogamestudio.zeroengine.core": "1.0.0"},
                unity="6000.7",
            )
            host = base / "ZE_DevHost"
            sync_dev_host(root, host, lane="modular", editor_version="6000.7.0f1")
            (host / "ProjectSettings" / "ProjectVersion.txt").write_bytes(
                b"\xef\xbb\xbfm_EditorVersion: 6000.7.0f1\r\nm_EditorVersionWithRevision: 6000.7.0f1 (abcdef)\r\n"
            )
            r2 = sync_dev_host(root, host, lane="modular")
            self.assertEqual(r2["editorVersion"], "6000.7.0f1")
            self.assertEqual(r2["selected"], 2)

            with self.assertRaisesRegex(ValueError, "No compatible ZeroEngine packages"):
                sync_dev_host(root, base / "ZE_DevHost_Old", lane="modular", editor_version="6000.6.4f1")

    def test_status_detects_child_package_manifest_drift_and_null_lock_entries(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")
            _write_pkg(root, "com.zerogamestudio.zeroengine.ui")
            host = base / "ZE_DevHost"
            sync_dev_host(root, host, lane="modular", editor_version="6000.7.0f1")
            self.assertEqual(host_status(host)["status"], "ready")

            (host / "Packages" / "packages-lock.json").write_text(
                json.dumps({"dependencies": {"com.zerogamestudio.zeroengine.core": None}}),
                encoding="utf-8",
            )
            st_lock = host_status(host)
            self.assertEqual(st_lock["status"], "lock-drift")
            self.assertTrue(st_lock["lockIssues"])

            manifest_deps = json.loads((host / "Packages" / "manifest.json").read_text(encoding="utf-8"))["dependencies"]
            (host / "Packages" / "packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.zerogamestudio.zeroengine.core": {"source": "local", "version": manifest_deps["com.zerogamestudio.zeroengine.core"]},
                        "com.zerogamestudio.zeroengine.ui": {"source": "local", "version": manifest_deps["com.zerogamestudio.zeroengine.ui"]},
                    }
                }),
                encoding="utf-8",
            )
            self.assertEqual(host_status(host)["status"], "ready")

            # Stale local file URI in lock must trigger lock-drift
            (host / "Packages" / "packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.zerogamestudio.zeroengine.core": {"source": "local", "version": "file:../wrong-checkout/core"},
                        "com.zerogamestudio.zeroengine.ui": {"source": "local", "version": manifest_deps["com.zerogamestudio.zeroengine.ui"]},
                    }
                }),
                encoding="utf-8",
            )
            self.assertEqual(host_status(host)["status"], "lock-drift")

            # Restore valid lock, then verify newly added sibling package is caught as manifest-drift
            (host / "Packages" / "packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.zerogamestudio.zeroengine.core": {"source": "local", "version": manifest_deps["com.zerogamestudio.zeroengine.core"]},
                        "com.zerogamestudio.zeroengine.ui": {"source": "local", "version": manifest_deps["com.zerogamestudio.zeroengine.ui"]},
                    }
                }),
                encoding="utf-8",
            )
            _write_pkg(root, "com.zerogamestudio.zeroengine.brandnew")
            self.assertEqual(host_status(host)["status"], "manifest-drift")
            sync_dev_host(root, host, lane="modular")
            manifest_deps2 = json.loads((host / "Packages" / "manifest.json").read_text(encoding="utf-8"))["dependencies"]
            (host / "Packages" / "packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        k: {"source": "local", "version": manifest_deps2[k]}
                        for k in ("com.zerogamestudio.zeroengine.core", "com.zerogamestudio.zeroengine.ui", "com.zerogamestudio.zeroengine.brandnew")
                    }
                }),
                encoding="utf-8",
            )
            self.assertEqual(host_status(host)["status"], "ready")

            _write_pkg(
                root,
                "com.zerogamestudio.zeroengine.ui",
                deps={"com.zerogamestudio.zeroengine.core": "1.0.0"},
            )
            st_graph = host_status(host)
            self.assertEqual(st_graph["status"], "graph-drift")
            self.assertIn("com.zerogamestudio.zeroengine.ui", st_graph["driftedPackages"])

    def test_restore_is_idempotent_after_interrupted_restore_and_protects_unrelated_lock_edits(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.ui")
            consumer = base / "POB"
            (consumer / "Packages").mkdir(parents=True)
            orig_manifest = (
                '{"dependencies":{"com.zerogamestudio.zeroengine.ui":"1.0.0","com.unity.ugui":"1.0.0"}}\n'
            ).encode("utf-8")
            orig_lock = (
                '{"dependencies":{"com.zerogamestudio.zeroengine.ui":{"source":"registry","version":"1.0.0"},'
                '"com.unity.ugui":{"source":"builtin","version":"1.0.0"}}}\n'
            ).encode("utf-8")
            (consumer / "Packages/manifest.json").write_bytes(orig_manifest)
            (consumer / "Packages/packages-lock.json").write_bytes(orig_lock)

            override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])

            applied_bytes = (consumer / "Packages/manifest.json").read_bytes()
            (consumer / "Packages/packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.zerogamestudio.zeroengine.ui": {"source": "local"},
                        "com.unity.ugui": {"source": "builtin", "version": "2.0.0"},
                    }
                }),
                encoding="utf-8",
            )
            with self.assertRaisesRegex(ValueError, "unrelated package"):
                restore_consumer(consumer)
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), applied_bytes)

            # Simulate crash after manifest already written back to original, before lock restored / receipt unlinked
            (consumer / "Packages/manifest.json").write_bytes(orig_manifest)
            (consumer / "Packages/packages-lock.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.zerogamestudio.zeroengine.ui": {"source": "local"},
                        "com.unity.ugui": {"source": "builtin", "version": "1.0.0"},
                    }
                }),
                encoding="utf-8",
            )
            res = restore_consumer(consumer)
            self.assertEqual(res["status"], "restored")
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), orig_manifest)
            self.assertEqual((consumer / "Packages/packages-lock.json").read_bytes(), orig_lock)
            self.assertFalse((consumer / OVERRIDE_RECEIPT_REL).exists())


if __name__ == "__main__":
    unittest.main()
