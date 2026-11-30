import json
from pathlib import Path
import tempfile
import unittest

from dev_host import (
    HOST_MARKER,
    OVERRIDE_RECEIPT_REL,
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

            r1 = sync_dev_host(root, host, lane="modular", editor_version="6000.6.9f1")
            self.assertEqual(r1["status"], "synced")
            self.assertEqual(r1["selected"], 2)
            self.assertFalse(r1["libraryWarm"])
            self.assertTrue((host / HOST_MARKER).is_file())
            # Linked via file:, never copied into host/Packages
            self.assertFalse((host / "Packages/com.zerogamestudio.zeroengine.core").exists())
            manifest = json.loads((host / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertTrue(manifest["dependencies"]["com.zerogamestudio.zeroengine.core"].startswith("file:"))
            self.assertEqual(manifest["dependencies"]["com.unity.pipeline"], "1.0.1")
            self.assertCountEqual(
                manifest["testables"],
                ["com.zerogamestudio.zeroengine.core", "com.zerogamestudio.zeroengine.ui"],
            )

            # Simulate warm Library and user scene in Assets
            lib_marker = host / "Library" / "ArtifactDB"
            lib_marker.parent.mkdir(parents=True)
            lib_marker.write_text("warm", encoding="utf-8")
            user_scene = host / "Assets" / "Playground.unity"
            user_scene.write_text("scene", encoding="utf-8")

            # Re-sync to a focused package subset; editor version and Library/Assets must survive
            r2 = sync_dev_host(root, host, packages=["com.zerogamestudio.zeroengine.ui"])
            self.assertTrue(r2["libraryWarm"])
            self.assertEqual(r2["editorVersion"], "6000.6.9f1")
            self.assertEqual(r2["lane"], "custom")
            self.assertEqual(r2["selected"], 2)  # sibling closure pulls core
            self.assertEqual(lib_marker.read_text(encoding="utf-8"), "warm")
            self.assertEqual(user_scene.read_text(encoding="utf-8"), "scene")

            st = host_status(host)
            self.assertEqual(st["status"], "ready")
            self.assertEqual(st["linkedPackages"], 2)
            self.assertTrue(st["libraryWarm"])

    def test_sync_refuses_existing_unmanaged_directory_and_overlap(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            root = base / "zeroengine"
            _write_pkg(root, "com.zerogamestudio.zeroengine.core")

            unmanaged = base / "POB"
            (unmanaged / "Assets").mkdir(parents=True)
            with self.assertRaisesRegex(ValueError, "non-ZE_DevHost"):
                sync_dev_host(root, unmanaged, editor_version="6000.6.9f1")

            with self.assertRaisesRegex(ValueError, "overlap"):
                sync_dev_host(root, root / "nested", editor_version="6000.6.9f1")

    def test_consumer_override_and_exact_byte_restore(self):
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
            updated = json.loads((consumer / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertIn("zeroengine/com.zerogamestudio.zeroengine.ui", updated["dependencies"]["com.zerogamestudio.zeroengine.ui"])
            self.assertEqual(updated["dependencies"]["com.unity.ugui"], "1.0.0")

            # Second override while active must be refused
            with self.assertRaisesRegex(ValueError, "already active"):
                override_consumer(root, consumer, ["com.zerogamestudio.zeroengine.ui"])

            # Simulate Unity rewriting lockfile during trial
            (consumer / "Packages/packages-lock.json").write_bytes(b'{"dependencies":{"changed":true}}\n')

            # Unrelated manifest drift blocks restore without --force
            drifted = dict(updated)
            drifted["dependencies"] = dict(updated["dependencies"], **{"com.unity.ugui": "2.0.0"})
            (consumer / "Packages/manifest.json").write_text(json.dumps(drifted), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Unrelated manifest"):
                restore_consumer(consumer)

            # Revert unrelated drift and restore cleanly
            (consumer / "Packages/manifest.json").write_text(json.dumps(updated), encoding="utf-8")
            res = restore_consumer(consumer)
            self.assertEqual(res["status"], "restored")
            self.assertTrue(res["restoredLock"])
            self.assertFalse((consumer / OVERRIDE_RECEIPT_REL).exists())
            self.assertEqual((consumer / "Packages/manifest.json").read_bytes(), orig_manifest)
            self.assertEqual((consumer / "Packages/packages-lock.json").read_bytes(), orig_lock)


if __name__ == "__main__":
    unittest.main()
