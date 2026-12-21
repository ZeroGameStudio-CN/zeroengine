"""A sealed bundle must restore pinned packages, data and private config."""
import hashlib
from contextlib import closing
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tarfile
import tempfile
import tracemalloc
import unittest
from unittest.mock import patch

from ze_leaderboards import recovery
from ze_leaderboards.recovery import backup, verify_bundle, CHUNK


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="ze-ranked-recovery-")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.app = self.root/"app"
        self.app.mkdir()
        package = Path(__file__).resolve().parents[1]/"ze_leaderboards"
        target = self.app/"ze_leaderboards"
        target.mkdir()
        for path in package.glob("*.py"):
            shutil.copyfile(path, target/path.name)
        (target/"LICENSE").write_text("fixture license")
        self.manifest = {"schemaVersion": 1, "revision": "a"*40, "files": {
            "ze_leaderboards/"+p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in target.iterdir()}}
        self.save_manifest()
        (self.app/"app.py").write_text("from ze_leaderboards.core import RunService\n")
        (self.app/"service.py").write_text("from ze_leaderboards.ledger import SQLiteLedger\n")
        (self.app/"constraints.txt").write_text("fixture==1.0\n")
        self.db = self.root/"live.sqlite3"
        with closing(sqlite3.connect(self.db)) as db:
            db.execute("CREATE TABLE scores(id INTEGER PRIMARY KEY,score INTEGER,data BLOB)")
            db.execute("INSERT INTO scores VALUES(1,42,zeroblob(?))", (12*CHUNK,))
            db.commit()
        self.layout = {"ledger": str(self.db), "app": str(self.app), "units": {}}
        for name in ("policy", "signing-key", "publisher-key"):
            path = self.root/name
            path.write_text("fixture-only-not-a-real-credential")
            self.layout[name] = str(path)
        unit = self.root/"fixture.service"
        unit.write_text("[Service]\nExecStart=/fixture\n")
        self.layout["units"]["fixture.service"] = str(unit)
        self.output = self.root/"backups"

    def save_manifest(self):
        (self.app/"zeroengine-source.json").write_text(json.dumps(self.manifest))

    def test_cold_restore_contains_data_pinned_package_and_runtime_dependencies(self):
        result = backup(self.layout, self.output, "20261112T000000Z")
        bundle = self.output/result["bundle"]
        manifest = verify_bundle(bundle)
        for name in ("core.py", "ledger.py", "maintenance.py", "recovery.py", "LICENSE"):
            self.assertIn("app/ze_leaderboards/"+name, manifest["files"])
        self.assertIn("app/zeroengine-source.json", manifest["files"])
        self.assertIn("app/constraints.txt", manifest["files"])
        restored = self.root/"isolated-restore"
        restored.mkdir()
        with tarfile.open(bundle) as archive:
            for member in archive:
                # All names/types were validated by verify_bundle above.
                path = restored/member.name
                path.parent.mkdir(parents=True, exist_ok=True)
                with archive.extractfile(member) as source, path.open("wb") as target:
                    shutil.copyfileobj(source, target, CHUNK)
        process = subprocess.run([sys.executable, "-B", "-c",
            "import app,service; from ze_leaderboards.recovery import verify_bundle"],
            cwd=restored/"app", capture_output=True, text=True)
        self.assertEqual(0, process.returncode, process.stderr)
        with closing(sqlite3.connect(restored/"state/runs.sqlite3")) as db:
            self.assertEqual((42, 12*CHUNK), db.execute("SELECT score,length(data) FROM scores").fetchone())
        self.assertEqual("fixture-only-not-a-real-credential", (restored/"config/signing-key").read_text())

    def test_large_database_is_streamed_with_bounded_python_memory(self):
        tracemalloc.start()
        try:
            with patch.object(Path, "read_bytes", side_effect=AssertionError("Unbounded whole-file read")):
                result = backup(self.layout, self.output, "20261112T000000Z")
            _, peak = tracemalloc.get_traced_memory()
        finally:
            tracemalloc.stop()
        self.assertLess(peak, 4*CHUNK)
        self.assertTrue((self.output/result["database"]).is_file())

    def test_missing_runtime_or_bad_pin_cannot_rotate_a_good_backup(self):
        first = backup(self.layout, self.output, "20261112T000000Z")
        original = hashlib.sha256((self.output/first["bundle"]).read_bytes()).hexdigest()
        (self.app/"ze_leaderboards/core.py").write_text("changed source\n")
        with self.assertRaisesRegex(ValueError, "source hash mismatch"):
            backup(self.layout, self.output, "20261112T000001Z")
        self.assertEqual(original, hashlib.sha256((self.output/first["bundle"]).read_bytes()).hexdigest())
        self.assertEqual([], list(self.output.glob("*.partial")))
        (self.app/"ze_leaderboards/core.py").unlink()
        with self.assertRaises(ValueError):
            backup(self.layout, self.output, "20261112T000002Z")
        self.assertTrue((self.output/first["database"]).exists())

    def test_package_without_manifest_and_manifest_escape_are_rejected(self):
        (self.app/"zeroengine-source.json").unlink()
        with self.assertRaisesRegex(ValueError, "provenance missing"):
            backup(self.layout, self.output, "20261112T000000Z")
        self.manifest["files"]["ze_leaderboards/../../private"] = "a"*64
        self.save_manifest()
        with self.assertRaisesRegex(ValueError, "source member"):
            backup(self.layout, self.output, "20261112T000001Z")

    def test_bundle_verification_precedes_retention_and_preserves_manual_holds(self):
        self.output.mkdir(mode=0o700)
        hold = self.output/"manual-preservation.tar.gz"
        hold.write_text("must remain")
        for number in range(4):
            backup(self.layout, self.output, f"20261112T00000{number}Z")
        self.assertEqual(3, len(list(self.output.glob("recovery-*.tar.gz"))))
        self.assertEqual(1, len(list(self.output.glob("runs-*.sqlite3"))))
        self.assertEqual("must remain", hold.read_text())
        sealed = sorted(p.name for p in self.output.iterdir())
        with patch("ze_leaderboards.recovery.verify_bundle", side_effect=ValueError("fixture verification failed")):
            with self.assertRaisesRegex(ValueError, "verification failed"):
                backup(self.layout, self.output, "20261112T000004Z")
        self.assertEqual(sealed, sorted(p.name for p in self.output.iterdir()))

    def test_archive_only_retires_the_raw_snapshot_after_a_verified_replacement(self):
        backup(self.layout, self.output, "20261112T000000Z")
        before = sorted(p.name for p in self.output.iterdir())
        with patch("ze_leaderboards.recovery.verify_bundle", side_effect=ValueError("fixture verification failed")):
            with self.assertRaisesRegex(ValueError, "verification failed"):
                backup(self.layout, self.output, "20261112T000001Z", keep_sqlite_snapshot=False)
        self.assertEqual(before, sorted(p.name for p in self.output.iterdir()))

        result = backup(self.layout, self.output, "20261112T000001Z", keep_sqlite_snapshot=False)
        self.assertIsNone(result["database"])
        self.assertIn("state/runs.sqlite3", verify_bundle(self.output/result["bundle"])["files"])
        self.assertEqual(["recovery-20261112T000000Z.tar.gz", "recovery-20261112T000001Z.tar.gz"],
                         sorted(p.name for p in self.output.iterdir()))

    def test_bundle_verification_reads_the_gzip_trailer(self):
        result = backup(self.layout, self.output, "20261112T000000Z")
        bundle = self.output/result["bundle"]
        bundle.write_bytes(bundle.read_bytes()[:-8])
        with self.assertRaises(EOFError):
            verify_bundle(bundle)

    def _copy_while_writing(self):
        connect = sqlite3.connect
        progress = []

        class Interleaved(sqlite3.Connection):
            def backup(self, target, **kwargs):
                check = kwargs.pop("progress")

                def step(status, left, total):
                    progress.append(total - left)
                    if len(progress) > 32:
                        raise AssertionError("copy failed to advance under live writes")
                    if left:
                        with writer:
                            writer.execute("UPDATE scores SET score=score+1 WHERE id=1")
                    check(status, left, total)
                return super().backup(target, progress=step, **kwargs)

        with closing(connect(self.db, timeout=0)) as writer:
            self.assertEqual("wal", writer.execute("PRAGMA journal_mode=WAL").fetchone()[0])
            writer.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()
            with patch.object(sqlite3, "connect", side_effect=lambda *a, **kw: connect(*a, **kw, factory=Interleaved)):
                result = backup(self.layout, self.output, "20261112T000000Z")
            self.assertGreater(writer.execute("SELECT score FROM scores").fetchone()[0], 42)
            self.assertEqual(0, writer.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0])
        return result, progress

    def test_wal_copy_is_a_single_read_snapshot_while_scores_change(self):
        result, copied = self._copy_while_writing()
        self.assertGreater(len(copied), 1)
        self.assertEqual(copied, sorted(set(copied)))
        with closing(sqlite3.connect(self.output/result["database"])) as restored:
            self.assertEqual(42, restored.execute("SELECT score FROM scores").fetchone()[0])
        verify_bundle(self.output/result["bundle"])

    def test_growth_deadline_and_capacity_fail_without_rotation(self):
        good = backup(self.layout, self.output, "20261111T000000Z", keep_sqlite_snapshot=False)
        with patch.object(recovery, "WAL_GROWTH_LIMIT", 0), self.assertRaises(TimeoutError):
            self._copy_while_writing()
        with patch.object(recovery, "SNAPSHOT_SECONDS", 0), self.assertRaises(TimeoutError):
            backup(self.layout, self.output, "20261112T000000Z")
        with patch.object(shutil, "disk_usage") as space:
            space.return_value.total, space.return_value.free = 1024*CHUNK, 200*CHUNK
            with self.assertRaisesRegex(OSError, "headroom"):
                backup(self.layout, self.output, "20261112T000000Z")
        self.assertEqual([good["bundle"]], [p.name for p in self.output.iterdir()])
        verify_bundle(self.output/good["bundle"])

    @unittest.skipUnless(os.name == "posix", "Linux service locking")
    def test_single_scratch_slot_and_stale_copy_recovery(self):
        self.output.mkdir(mode=0o700)
        hold = self.output/".manual.partial"
        hold.write_bytes(b"keep")
        with recovery._workspace(self.output) as (temp, archive):
            temp.write_bytes(b"busy")
            with self.assertRaises(BlockingIOError):
                backup(self.layout, self.output, "20261112T000000Z")
            self.assertEqual(temp.read_bytes(), b"busy")
        temp.symlink_to(hold)
        with self.assertRaisesRegex(ValueError, "Unsafe backup scratch"):
            backup(self.layout, self.output, "20261112T000000Z")
        temp.unlink()
        temp.write_bytes(b"interrupted")
        archive.write_bytes(b"interrupted")
        Path(str(temp)+"-wal").write_bytes(b"interrupted")
        result = backup(self.layout, self.output, "20261112T000000Z", keep_sqlite_snapshot=False)
        self.assertEqual(b"keep", hold.read_bytes())
        self.assertEqual({hold.name, result["bundle"]}, {p.name for p in self.output.iterdir()})
        verify_bundle(self.output/result["bundle"])


if __name__ == "__main__":
    unittest.main()
