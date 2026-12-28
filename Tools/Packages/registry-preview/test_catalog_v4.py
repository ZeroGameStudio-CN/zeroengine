import base64
import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
import time
import unittest

import catalog_store as cs
import github_backup_queue as gbq
import release as rel
import verify_release as vr
import worker_service as ws
from publish_release import PUBLIC


def _make_signed_tgz(dest: Path, pkg_name: str, version: str, commit: str, extra_files: dict[str, bytes] | None = None):
    dest.parent.mkdir(parents=True, exist_ok=True)
    pkg_json = json.dumps({
        'name': pkg_name,
        'version': version,
        'displayName': 'ZeroEngine Demo',
        'zgsPilot': {'sourceCommit': commit, 'sourceTree': 'b' * 40},
    }, indent=2).encode('utf-8')
    files = {
        'package.json': pkg_json,
        'Runtime/Demo.cs': b'public class Demo {}\n',
        '.attestation.p7m': b'mock-signed-attestation',
        **(extra_files or {}),
    }
    with tarfile.open(dest, 'w:gz') as tf:
        for rel_path, data in sorted(files.items()):
            info = tarfile.TarInfo('package/' + rel_path)
            info.size = len(data)
            tf.addfile(info, io.BytesIO(data))
    raw = dest.read_bytes()
    return {
        'asset': dest.name,
        'bytes': len(raw),
        'sha256': hashlib.sha256(raw).hexdigest(),
        'sha512': 'sha512-' + base64.b64encode(hashlib.sha512(raw).digest()).decode(),
        'sourceCommit': commit,
        'sourceTree': 'b' * 40,
        'dependencies': {},
    }


class CatalogV4AndPipelineTests(unittest.TestCase):
    pkg = 'com.zerogamestudio.zeroengine.demo'

    def _entry(self, root: Path, version: str, commit: str = 'a' * 40, deps: dict | None = None):
        tgz = root / 'signed' / self.pkg / f'{self.pkg}-{version}.tgz'
        rec = _make_signed_tgz(tgz, self.pkg, version, commit)
        rec['dependencies'] = dict(deps or {})
        meta = {
            'name': self.pkg,
            'version': version,
            'displayName': 'ZeroEngine Demo',
            'dependencies': dict(deps or {}),
            'zgsPilot': {'sourceCommit': commit, 'sourceTree': 'b' * 40},
            'dist': {'integrity': rec['sha512'], 'tarball': f'{PUBLIC}/{self.pkg}/-/{rec["asset"]}'},
        }
        return {'name': self.pkg, 'version': version, 'record': rec, 'metadata': meta, 'archivePath': tgz}

    def test_catalog_v4_commit_hmac_cas_conflict_and_rollback(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            backend = cs.LocalCasBackend(root / 'cas')
            hmac_key = 'test-hmac-secret'

            e1 = self._entry(root, '1.0.0')
            p1 = cs.commit_release_v4(backend, entries=[e1], release_id='rel-1', hmac_key=hmac_key)
            self.assertEqual(p1['generation'], 1)
            self.assertTrue(cs.verify_pointer_signature(p1, hmac_key))
            self.assertFalse(cs.verify_pointer_signature(p1, 'wrong-key'))
            self.assertTrue(backend.exists(p1['indexes']['allKey']))
            self.assertTrue(backend.exists(p1['indexes']['searchKey']))

            # Re-committing same version fails closed (immutability)
            with self.assertRaisesRegex(ValueError, 'Preserve already admitted'):
                cs.commit_release_v4(backend, entries=[e1], release_id='rel-dup', hmac_key=hmac_key)

            # Second generation appends version 1.1.0 without altering 1.0.0
            e2 = self._entry(root, '1.1.0')
            p2 = cs.commit_release_v4(backend, entries=[e2], release_id='rel-2', hmac_key=hmac_key)
            self.assertEqual(p2['generation'], 2)
            self.assertEqual(p2['previousRootSha256'], p1['rootSha256'])

            # CAS conflict on stale etag
            with self.assertRaises(cs.CasConflictError):
                backend.cas_put_current(b'{}', expected_etag='0' * 64)

            # Rollback monotonically advances to generation 3 pointing back to p1 snapshot
            p3 = cs.rollback_pointer(
                backend, target_root_key=p1['rootKey'], target_root_sha256=p1['rootSha256'],
                release_id='rollback-1', hmac_key=hmac_key,
            )
            self.assertEqual(p3['generation'], 3)
            self.assertEqual(p3['rootSha256'], p1['rootSha256'])
            self.assertEqual(p3['rolledBackFrom'], p2['rootSha256'])
            self.assertTrue(cs.verify_pointer_signature(p3, hmac_key))

    def test_migrate_real_release_manifest_to_v4_and_verify_hmac(self):
        manifest_path = Path(__file__).with_name('release-manifest.mjs')
        with tempfile.TemporaryDirectory() as d:
            backend = cs.LocalCasBackend(Path(d) / 'cas')
            ptr = cs.migrate_manifest_to_v4(manifest_path, backend, hmac_key='mig-key')
            self.assertEqual(ptr['generation'], 1)
            snap = cs.read_snapshot(backend, ptr)
            self.assertGreater(len(snap['packages']), 20)
            read_ptr, _ = cs.read_current(backend, hmac_key='mig-key')
            self.assertEqual(read_ptr['rootSha256'], ptr['rootSha256'])

    def test_kv_mode_commit_skips_blobs_and_preserves_github_failover(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            backend = cs.LocalCasBackend(root / 'kv-cas')
            backend.stores_blobs = False
            e1 = self._entry(root, '1.0.0')
            gh_base = 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/download/ze-kv-1/'
            ptr = cs.commit_release_v4(
                backend,
                entries=[e1],
                release_id='kv-rel-1',
                hmac_key='kv-hmac',
                store_blobs=False,
                github_base=gh_base,
            )
            self.assertEqual(ptr['generation'], 1)
            snap = cs.read_snapshot(backend, ptr)
            rec = snap['packages'][self.pkg]['versions']['1.0.0']
            self.assertNotIn('blobKey', rec)
            self.assertEqual(rec['githubBase'], gh_base)
            self.assertFalse(backend.exists(f"blobs/sha256/{e1['record']['sha256']}"))

            # Verify load_hmac_key reads from restricted file
            key_file = root / 'catalog-hmac.key'
            key_file.write_text('secret-from-file\n', encoding='utf-8')
            self.assertEqual(cs.load_hmac_key(key_file=key_file, env_var='__UNSET_TEST_HMAC__'), 'secret-from-file')

    def test_async_github_backup_queue_sla_and_circuit_breaker(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            qdir = root / 'queue'
            before = root / 'catalog-before.mjs'
            before.write_text('export default {};\n', encoding='utf-8')
            trust = root / 'trust.json'
            trust.write_text('{"packages": []}\n', encoding='utf-8')
            exp = root / 'export'
            exp.mkdir()

            t0 = 1_700_000_000.0
            gbq.enqueue_backup(
                qdir, release_id='rel-001', tag='ze-upm-aaaa1111-bbbb2222cccc', commit='a' * 40,
                catalog_before_path=before, export_dirs=[exp], trust_path=trust,
                output_dir=root / 'promo1', sla_seconds=300, now_epoch=t0,
            )
            st_ok = gbq.check_admission_allowed(qdir, max_pending=3, max_sla_breaches=2, now_epoch=t0 + 60)
            self.assertEqual(st_ok['pendingCount'], 1)
            self.assertFalse(st_ok['circuitOpen'])

            # Second job + advance clock beyond SLA -> 2 SLA breaches opens circuit breaker
            gbq.enqueue_backup(
                qdir, release_id='rel-002', tag='ze-upm-aaaa1111-dddd3333eeee', commit='a' * 40,
                catalog_before_path=before, export_dirs=[exp], trust_path=trust,
                output_dir=root / 'promo2', sla_seconds=300, now_epoch=t0,
            )
            with self.assertRaises(gbq.BackupCircuitOpenError):
                gbq.check_admission_allowed(qdir, max_pending=5, max_sla_breaches=2, now_epoch=t0 + 350)

            # Drain with fake uploader closes circuit breaker
            drained = gbq.drain_queue(qdir, uploader=lambda job: {'githubRelease': 'https://example.test/' + job['tag']}, now_epoch=t0 + 120)
            self.assertEqual(len(drained['processed']), 2)
            self.assertTrue(all(p['withinSla'] for p in drained['processed']))
            st_after = gbq.check_admission_allowed(qdir, now_epoch=t0 + 130)
            self.assertEqual(st_after['pendingCount'], 0)
            self.assertEqual(st_after['completedCount'], 2)

    def test_verify_release_warm_slot_high_risk_matrix_and_receipt_validation(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            signed = root / 'signed'
            warm = root / 'warm-slot'
            warm.mkdir()
            rec = _make_signed_tgz(signed / self.pkg / f'{self.pkg}-1.0.1.tgz', self.pkg, '1.0.1', 'a' * 40)
            plan = {'commit': 'a' * 40, 'organizationKey': '123', 'packages': {self.pkg: {'version': '1.0.1', 'dependencies': {}}}}
            sr = {'versions': {self.pkg: '1.0.1'}, 'packages': {self.pkg: rec}}
            catalog = {self.pkg: {'tags': {'latest': '1.0.0'}, 'versions': {'1.0.0': {'dependencies': {}}}}}

            # Normal patch release on warm slot -> warm, AND version/commit bump keeps identical structural_archive_digest!
            mode, reasons, struct1 = vr.classify_verification_mode(
                plan, sr, signed, warm_slot=warm, catalog_packages=catalog, editor_version='6000.7.0f1'
            )
            self.assertEqual(mode, 'warm')
            self.assertEqual(reasons, [])

            # Release #2 with bumped version & commit (no asmdef/dep changes) MUST keep same structural hash -> stays warm!
            rec2 = _make_signed_tgz(signed / self.pkg / f'{self.pkg}-1.0.2.tgz', self.pkg, '1.0.2', 'd' * 40)
            self.assertEqual(
                vr.structural_archive_digest(signed / self.pkg / f'{self.pkg}-1.0.1.tgz'),
                vr.structural_archive_digest(signed / self.pkg / f'{self.pkg}-1.0.2.tgz'),
            )
            # Adding an .asmdef MUST change structural hash -> cold fallback!
            _make_signed_tgz(signed / self.pkg / f'{self.pkg}-1.0.3.tgz', self.pkg, '1.0.3', 'e' * 40, extra_files={'Runtime/New.asmdef': b'{"name":"New"}'})
            self.assertNotEqual(
                vr.structural_archive_digest(signed / self.pkg / f'{self.pkg}-1.0.1.tgz'),
                vr.structural_archive_digest(signed / self.pkg / f'{self.pkg}-1.0.3.tgz'),
            )

            # New package -> cold fallback!
            mode_new, reasons_new, _ = vr.classify_verification_mode(
                plan, sr, signed, warm_slot=warm, catalog_packages={}, editor_version='6000.7.0f1'
            )
            self.assertEqual(mode_new, 'cold')
            self.assertTrue(any('new-package' in r for r in reasons_new))

            # Structural .asmdef change compared to warm slot state -> cold fallback!
            (warm / 'warm-slot-state.json').write_text(json.dumps({
                'editorVersion': '6000.7.0f1',
                'structuralHashes': {self.pkg: '0' * 64},
            }), encoding='utf-8')
            mode_struct, reasons_struct, _ = vr.classify_verification_mode(
                plan, sr, signed, warm_slot=warm, catalog_packages=catalog, editor_version='6000.7.0f1'
            )
            self.assertEqual(mode_struct, 'cold')
            self.assertTrue(any('structural-asmdef-or-plugin-changed' in r for r in reasons_struct))

            # Receipt validation enforces nonce, releaseId, editorVersion, resolvedGraphSha256, installedTreeSha256
            tree_sha = vr.delivered_tree_digest(signed / self.pkg / f'{self.pkg}-1.0.1.tgz')
            expected = [(self.pkg, '1.0.1', 'LocalTarball', '123', 'a' * 40, rec['sha256'], tree_sha)]
            good_receipt = {
                'schemaVersion': 2,
                'requestNonce': 'nonce-123',
                'releaseId': 'rel-abc',
                'verificationMode': 'warm',
                'editorVersion': '6000.7.0f1',
                'resolvedGraphSha256': 'c' * 64,
                'packages': [{
                    'name': self.pkg, 'version': '1.0.1', 'source': 'LocalTarball',
                    'signatureStatus': 'Valid', 'sha256': rec['sha256'], 'installedTreeSha256': tree_sha,
                }],
            }
            self.assertEqual(vr.validate_receipt(
                good_receipt, expected, request_nonce='nonce-123', release_id='rel-abc',
                editor_version='6000.7.0f1', verification_mode='warm',
            ), 1)
            for tamper in (
                {'requestNonce': 'wrong'},
                {'releaseId': 'wrong'},
                {'resolvedGraphSha256': 'not-a-hash'},
                {'packages': [{**good_receipt['packages'][0], 'installedTreeSha256': 'f' * 64}]},
            ):
                with self.assertRaises(ValueError):
                    vr.validate_receipt(
                        {**good_receipt, **tamper}, expected, request_nonce='nonce-123', release_id='rel-abc',
                        editor_version='6000.7.0f1', verification_mode='warm',
                    )

    def test_delivery_matrix_parallel_post_sign_and_worker_service_protocol(self):
        matrix = Path(__file__).with_name('delivery-matrix.json')
        profile, full_pkgs, testables = rel.resolve_delivery_matrix(matrix, {self.pkg: None})
        self.assertEqual(profile, 'consumer-v1')
        self.assertIn('com.zerogamestudio.zeroengine.render.urp', full_pkgs)
        self.assertIn('com.zerogamestudio.zeroengine.render.urp', testables)

        # Parallel post-sign actually overlaps work
        t0 = time.monotonic()
        with tempfile.TemporaryDirectory() as d:
            res = rel.run_post_sign_parallel({
                'a': lambda: (time.sleep(0.15), 'A')[1],
                'b': lambda: (time.sleep(0.15), 'B')[1],
            }, output=Path(d))
            elapsed = time.monotonic() - t0
            self.assertEqual(res, {'a': 'A', 'b': 'B'})
            self.assertLess(elapsed, 0.28)
            lines = (Path(d) / 'timings.jsonl').read_text(encoding='utf-8').splitlines()
            self.assertEqual(len(lines), 2)

        # Worker service protocol round-trip & validation
        hdr = ws.build_request_header('sign', 'a' * 32, 'b' * 64, {t: 'c' * 64 for t in ws.TOOLS})
        decoded = ws.decode_request_frame(ws.encode_request_frame(hdr))
        self.assertEqual(decoded, hdr)
        with self.assertRaises(ValueError):
            ws.validate_request_header({**hdr, 'op': 'rm-rf'})


if __name__ == '__main__':
    unittest.main()
