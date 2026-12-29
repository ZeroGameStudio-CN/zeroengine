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

    def test_cas_cache_and_verified_edge_fast_read_fallback_and_two_phase_commit(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            backend = cs.LocalCasBackend(root / 'cas')
            disk_cache = cs.LocalSha256Cache(root / 'disk-cache')
            backend.cas_cache = disk_cache
            hmac_key = 'fast-read-hmac'

            e1 = self._entry(root, '1.0.0')
            p1 = cs.commit_release_v4(backend, entries=[e1], release_id='rel-1', hmac_key=hmac_key)
            snap1 = cs.read_snapshot(backend, p1)
            meta_key = snap1['packages'][self.pkg]['metaKey']
            meta_sha = snap1['packages'][self.pkg]['metaSha256']
            meta_raw = backend.get(meta_key)[0]

            # 1. Edge fast-read with exact SHA match avoids backend.get and populates disk cache
            get_calls = []
            orig_get = backend.get
            def counting_get(key, *a, **kw):
                get_calls.append(key)
                return orig_get(key)
            backend.get = counting_get

            edge_calls = []
            def good_edge(url):
                edge_calls.append(url)
                return meta_raw

            docs = cs.read_package_metadata_batch(backend, snap1, [self.pkg], edge_fetch=good_edge)
            self.assertIn(self.pkg, docs)
            self.assertEqual(len(edge_calls), 1)
            self.assertEqual(get_calls, [])

            # 2. Second read hits LocalSha256Cache: 0 edge calls AND 0 backend calls!
            docs2 = cs.read_package_metadata_batch(backend, snap1, [self.pkg], edge_fetch=good_edge)
            self.assertEqual(docs2[self.pkg]['name'], self.pkg)
            self.assertEqual(len(edge_calls), 1)
            self.assertEqual(get_calls, [])

            # 3. Tampered disk cache + stale/tampered edge response -> fail-closed fallback to backend.get!
            cache_file = disk_cache._entry_path(meta_sha)
            cache_file.write_bytes(b'corrupted-cache')
            docs3 = cs.read_package_metadata_batch(backend, snap1, [self.pkg], edge_fetch=lambda _u: b'{"stale":true}')
            self.assertEqual(docs3[self.pkg]['name'], self.pkg)
            self.assertEqual(get_calls, [meta_key])
            # Self-healed disk cache now holds verified bytes
            self.assertEqual(disk_cache.get_verified(meta_sha), meta_raw)

            # 4. Two-phase stage_release_v4 + flip_pointer_v4 keeps `current` untouched until flip!
            backend.get = orig_get
            e2 = self._entry(root, '1.1.0')
            staged = cs.stage_release_v4(backend, entries=[e2], release_id='rel-2', hmac_key=hmac_key)
            ptr_before_flip, _ = cs.read_current(backend, hmac_key=hmac_key)
            self.assertEqual(ptr_before_flip['generation'], 1)
            self.assertTrue(backend.exists(staged['pointer']['rootKey']))
            ptr_after_flip = cs.flip_pointer_v4(backend, staged)
            self.assertEqual(ptr_after_flip['generation'], 2)
            live_ptr, _ = cs.read_current(backend, hmac_key=hmac_key)
            self.assertEqual(live_ptr['rootSha256'], ptr_after_flip['rootSha256'])

    def test_warm_slot_allows_ze_version_bump_but_rejects_graph_edge_or_unity_dep_change(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            signed = root / 'signed'
            warm = root / 'warm-slot'
            warm.mkdir()
            core = 'com.zerogamestudio.zeroengine.core'
            data = 'com.zerogamestudio.zeroengine.data'

            def _make_with_deps(ver: str, deps: dict):
                tgz = signed / self.pkg / f'{self.pkg}-{ver}.tgz'
                pkg_json = json.dumps({
                    'name': self.pkg, 'version': ver, 'displayName': 'ZeroEngine Demo',
                    'dependencies': deps,
                    'zgsPilot': {'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40},
                }, indent=2).encode('utf-8')
                tgz.parent.mkdir(parents=True, exist_ok=True)
                with tarfile.open(tgz, 'w:gz') as tf:
                    for rel_path, blob in sorted({
                        'package.json': pkg_json,
                        'Runtime/Demo.cs': b'public class Demo {}\n',
                        '.attestation.p7m': b'mock-signed',
                    }.items()):
                        info = tarfile.TarInfo('package/' + rel_path)
                        info.size = len(blob)
                        tf.addfile(info, io.BytesIO(blob))
                raw = tgz.read_bytes()
                return tgz, {
                    'asset': tgz.name, 'bytes': len(raw),
                    'sha256': hashlib.sha256(raw).hexdigest(),
                    'sha512': 'sha512-' + base64.b64encode(hashlib.sha512(raw).digest()).decode(),
                    'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40, 'dependencies': deps,
                }

            tgz1, rec1 = _make_with_deps('1.0.1', {core: '2.21.0', 'com.unity.burst': '1.8.0'})
            tgz2, rec2 = _make_with_deps('1.0.2', {core: '2.22.0', 'com.unity.burst': '1.8.0'})
            tgz3, rec3 = _make_with_deps('1.0.3', {core: '2.22.0', data: '1.0.0', 'com.unity.burst': '1.8.0'})
            tgz4, rec4 = _make_with_deps('1.0.4', {core: '2.22.0', 'com.unity.burst': '1.8.1'})

            # Pure ZE dependency version bump -> SAME structural digest & stays WARM!
            self.assertEqual(vr.structural_archive_digest(tgz1), vr.structural_archive_digest(tgz2))
            catalog = {self.pkg: {'tags': {'latest': '1.0.1'}, 'versions': {'1.0.1': {'dependencies': {core: '2.21.0', 'com.unity.burst': '1.8.0'}}}}}
            mode_warm, reasons_warm, _ = vr.classify_verification_mode(
                {'commit': 'a' * 40, 'organizationKey': '123', 'packages': {self.pkg: {'version': '1.0.2', 'dependencies': rec2['dependencies']}}},
                {'versions': {self.pkg: '1.0.2'}, 'packages': {self.pkg: rec2}},
                signed, warm_slot=warm, catalog_packages=catalog, editor_version='6000.7.0f1',
            )
            self.assertEqual(mode_warm, 'warm')
            self.assertEqual(reasons_warm, [])

            # Added ZE dependency edge -> structural digest changes & falls back to COLD!
            self.assertNotEqual(vr.structural_archive_digest(tgz1), vr.structural_archive_digest(tgz3))
            mode_add, reasons_add, _ = vr.classify_verification_mode(
                {'commit': 'a' * 40, 'organizationKey': '123', 'packages': {self.pkg: {'version': '1.0.3', 'dependencies': rec3['dependencies']}}},
                {'versions': {self.pkg: '1.0.3'}, 'packages': {self.pkg: rec3}},
                signed, warm_slot=warm, catalog_packages=catalog, editor_version='6000.7.0f1',
            )
            self.assertEqual(mode_add, 'cold')
            self.assertTrue(any('dependency-graph-changed' in r for r in reasons_add))

            # Non-ZE Unity dependency version bump -> structural digest changes & falls back to COLD!
            self.assertNotEqual(vr.structural_archive_digest(tgz1), vr.structural_archive_digest(tgz4))
            mode_unity, reasons_unity, _ = vr.classify_verification_mode(
                {'commit': 'a' * 40, 'organizationKey': '123', 'packages': {self.pkg: {'version': '1.0.4', 'dependencies': rec4['dependencies']}}},
                {'versions': {self.pkg: '1.0.4'}, 'packages': {self.pkg: rec4}},
                signed, warm_slot=warm, catalog_packages=catalog, editor_version='6000.7.0f1',
            )
            self.assertEqual(mode_unity, 'cold')
            self.assertTrue(any('dependency-graph-changed' in r for r in reasons_unity))

            # Shared blob cache round-trip & corruption self-heal
            blob_cache = root / 'blobs' / 'sha256'
            vr._cache_verified_archive(tgz1, rec1, blob_cache)
            cached_path = blob_cache / rec1['sha256']
            self.assertTrue(cached_path.is_file())
            self.assertEqual(vr._read_or_fetch_reused_tarball(self.pkg, rec1, blob_cache), tgz1.read_bytes())

    def test_unity_direct_batchmode_launcher_and_smart_cli_fallback(self):
        from unittest import mock

        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            signed = root / 'signed'
            rec = _make_signed_tgz(signed / self.pkg / f'{self.pkg}-1.0.1.tgz', self.pkg, '1.0.1', 'a' * 40)
            tree_sha = vr.delivered_tree_digest(signed / self.pkg / f'{self.pkg}-1.0.1.tgz')
            plan = {
                'commit': 'a' * 40, 'organizationKey': '123',
                'resolved': {self.pkg: '1.0.1'},
                'packages': {self.pkg: {'version': '1.0.1', 'dependencies': {}}},
            }
            sr = {'versions': {self.pkg: '1.0.1'}, 'packages': {self.pkg: rec}}
            fake_editor = root / '6000.7.0f1' / 'Editor' / 'Unity.exe'
            fake_editor.parent.mkdir(parents=True)
            fake_editor.write_bytes(b'editor')
            fake_cli = root / 'unity.exe'
            fake_cli.write_bytes(b'cli')

            # 1. Direct batchmode succeeds on first try -> 0 CLI invocations!
            calls1 = []
            def fake_proc_ok(cmd, *, env, timeout):
                calls1.append(list(cmd))
                Path(env['ZE_RELEASE_VERIFICATION_PROOF']).write_text(json.dumps({
                    'schemaVersion': 2,
                    'requestNonce': env['ZE_RELEASE_REQUEST_NONCE'],
                    'releaseId': env['ZE_RELEASE_RELEASE_ID'],
                    'verificationMode': env['ZE_RELEASE_VERIFICATION_MODE'],
                    'editorVersion': '6000.7.0f1',
                    'resolvedGraphSha256': 'c' * 64,
                    'packages': [{
                        'name': self.pkg, 'version': '1.0.1', 'source': 'LocalTarball',
                        'signatureStatus': 'Valid', 'sha256': rec['sha256'], 'installedTreeSha256': tree_sha,
                    }],
                }), encoding='utf-8')
                Path(cmd[cmd.index('-logFile') + 1]).write_text('ok\n-accessToken\nSECRET_TOKEN\n', encoding='utf-8')
                return 0

            out1 = root / 'run1'
            out1.mkdir()
            with mock.patch.object(vr, '_run_bounded_process', side_effect=fake_proc_ok):
                _, _, timings1 = vr._run_unity_once(
                    project=out1 / 'Project', upm_cache=out1 / 'cache', run_output=out1,
                    plan=plan, signed_release=sr, signed=signed, unity=fake_cli, editor=fake_editor,
                    editor_version='6000.7.0f1', public=False, seconds=60, verification_mode='warm',
                    release_id='rel-direct-ok', launcher='auto',
                )
            self.assertEqual(len(calls1), 1)
            self.assertEqual(calls1[0][0], str(fake_editor))
            self.assertIn('-batchmode', calls1[0])
            self.assertEqual(timings1['launcher'], 'direct-batchmode')
            self.assertFalse(timings1['cliFallbackUsed'])
            self.assertNotIn('SECRET_TOKEN', (out1 / 'unity.log').read_text(encoding='utf-8'))

            # 2. Direct fails with license error -> auto-falls back to unity CLI and succeeds!
            calls2 = []
            def fake_proc_license_fallback(cmd, *, env, timeout):
                calls2.append(list(cmd))
                if cmd[0] == str(fake_editor):
                    Path(cmd[cmd.index('-logFile') + 1]).write_text('No valid Unity Editor license found\n', encoding='utf-8')
                    return 1
                Path(env['ZE_RELEASE_VERIFICATION_PROOF']).write_text(json.dumps({
                    'schemaVersion': 2,
                    'requestNonce': env['ZE_RELEASE_REQUEST_NONCE'],
                    'releaseId': env['ZE_RELEASE_RELEASE_ID'],
                    'verificationMode': env['ZE_RELEASE_VERIFICATION_MODE'],
                    'editorVersion': '6000.7.0f1',
                    'resolvedGraphSha256': 'c' * 64,
                    'packages': [{
                        'name': self.pkg, 'version': '1.0.1', 'source': 'LocalTarball',
                        'signatureStatus': 'Valid', 'sha256': rec['sha256'], 'installedTreeSha256': tree_sha,
                    }],
                }), encoding='utf-8')
                Path(cmd[cmd.index('--log-file') + 1]).write_text('cli ok\n', encoding='utf-8')
                return 0

            out2 = root / 'run2'
            out2.mkdir()
            with mock.patch.object(vr, '_run_bounded_process', side_effect=fake_proc_license_fallback):
                _, _, timings2 = vr._run_unity_once(
                    project=out2 / 'Project', upm_cache=out2 / 'cache', run_output=out2,
                    plan=plan, signed_release=sr, signed=signed, unity=fake_cli, editor=fake_editor,
                    editor_version='6000.7.0f1', public=False, seconds=60, verification_mode='warm',
                    release_id='rel-fallback', launcher='auto',
                )
            self.assertEqual(len(calls2), 2)
            self.assertEqual(calls2[0][0], str(fake_editor))
            self.assertEqual(calls2[1][0], str(fake_cli))
            self.assertEqual(timings2['launcher'], 'unity-cli')
            self.assertTrue(timings2['cliFallbackUsed'])
            self.assertTrue((out2 / 'unity-direct.log').is_file())

            # 3. Direct fails with real C# compile error -> fail fast, NEVER waste time calling unity CLI!
            calls3 = []
            def fake_proc_compile_err(cmd, *, env, timeout):
                calls3.append(list(cmd))
                Path(cmd[cmd.index('-logFile') + 1]).write_text('Assets/Foo.cs(1,1): error CS0246: missing type\n', encoding='utf-8')
                return 1

            out3 = root / 'run3'
            out3.mkdir()
            with mock.patch.object(vr, '_run_bounded_process', side_effect=fake_proc_compile_err):
                with self.assertRaisesRegex(RuntimeError, 'direct-batchmode'):
                    vr._run_unity_once(
                        project=out3 / 'Project', upm_cache=out3 / 'cache', run_output=out3,
                        plan=plan, signed_release=sr, signed=signed, unity=fake_cli, editor=fake_editor,
                        editor_version='6000.7.0f1', public=False, seconds=60, verification_mode='warm',
                        release_id='rel-compile-err', launcher='auto',
                    )
            self.assertEqual(len(calls3), 1)

    def test_dual_review_regressions_hmac_preloaded_cli_banner_rollback_and_warm_lock(self):
        import os
        from unittest import mock

        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            backend = cs.LocalCasBackend(root / 'cas')
            hmac_key = 'reg-hmac-key'

            # 1. C2: Stale preloaded_metadata MUST fail closed instead of dropping intervening version!
            e1 = self._entry(root, '1.0.0')
            p1 = cs.commit_release_v4(backend, entries=[e1], release_id='r1', hmac_key=hmac_key)
            e2 = self._entry(root, '1.0.1')
            p2 = cs.commit_release_v4(backend, entries=[e2], release_id='r2', hmac_key=hmac_key)
            e3 = self._entry(root, '1.0.2')
            with self.assertRaisesRegex(ValueError, 'Stale or mismatched preloaded metadata'):
                cs.stage_release_v4(
                    backend, entries=[e3], release_id='r3', hmac_key=hmac_key,
                    preloaded_metadata={self.pkg: {'1.0.0': e1['metadata']}},
                )

            # 2. M08: rollback_pointer MUST reject tampered index that doesn't match target snapshot!
            all_path = backend._path(p1['indexes']['allKey'])
            orig_all = all_path.read_bytes()
            all_path.write_bytes(b'{"tampered":true}\n')
            with self.assertRaisesRegex(ValueError, 'do not match the verified target catalog snapshot'):
                cs.rollback_pointer(
                    backend, target_root_key=p1['rootKey'], target_root_sha256=p1['rootSha256'],
                    release_id='rb-tamper', hmac_key=hmac_key,
                )
            all_path.write_bytes(orig_all)

            # 3. I1: Real Unity COMMAND LINE ARGUMENTS banner + pre-redaction Access token error triggers fallback;
            # real compile error after banner does NOT trigger fallback!
            banner = (
                'COMMAND LINE ARGUMENTS:\nD:\\Unity.exe\n-batchmode\n-executeMethod\n'
                'VerifyReleaseSignatures.Verify\nSuccessfully changed project path to: C:/Proj\n'
            )
            proof_missing = root / 'no-proof.json'
            self.assertTrue(vr._should_fallback_to_unity_cli(banner + 'Failed to refresh Access token\n', proof_missing))
            self.assertTrue(vr._should_fallback_to_unity_cli(banner + 'Error connecting to Unity Licensing Client\n', proof_missing))
            self.assertFalse(vr._should_fallback_to_unity_cli(banner + 'Assets/A.cs(1,1): error CS1002: ; expected\n', proof_missing))
            self.assertFalse(vr._should_fallback_to_unity_cli(banner + 'at VerifyReleaseSignatures.Verify ()\n', proof_missing))

            # 4. I10: validate_receipt rejects missing editorVersion when editor_version is known
            with self.assertRaisesRegex(ValueError, 'editorVersion differs'):
                vr.validate_receipt(
                    {
                        'requestNonce': 'n1', 'releaseId': 'r1', 'verificationMode': 'warm',
                        'resolvedGraphSha256': 'c' * 64, 'packages': [],
                    },
                    [], request_nonce='n1', release_id='r1', editor_version='6000.7.0f1', verification_mode='warm',
                )

            # 5. I3: _warm_slot_lock held by live PID -> _WarmSlotBusyError leaves warm-slot untouched!
            warm = root / 'busy-warm'
            (warm / 'Project').mkdir(parents=True)
            state_f = warm / 'warm-slot-state.json'
            state_f.write_text(json.dumps({'editorVersion': '6000.7.0f1', 'structuralHashes': {}}), encoding='utf-8')
            lock_f = warm / 'warm-slot.lock'
            lock_f.write_text(json.dumps({'pid': os.getpid(), 'token': 'other-owner', 'acquiredAt': time.time()}), encoding='utf-8')
            with self.assertRaises(vr._WarmSlotBusyError):
                with vr._warm_slot_lock(warm, timeout_seconds=0.1):
                    pass
            self.assertTrue(state_f.is_file())
            self.assertTrue(lock_f.is_file())

            # 6. C1: release() fails closed in production KV mode when HMAC key is absent!
            import argparse
            fake_args = argparse.Namespace(
                commit='a' * 40, storage='kv', r2_local_root=None, hmac_key_file=None,
                delivery_matrix=None, delivery_profile=None, full_package=[], testable=[],
                async_github_backup=None, force_cold=False, warm_slot='none', editor='D:/Unity/6000.7.0f1/Editor/Unity.exe',
                resume=False, kv_namespace_id='9e98fff603ab4549b3bb3c9d19b5ed24', node='node', wrangler='wrangler.js',
            )
            with mock.patch.object(rel, 'load_hmac_key', return_value=None):
                with self.assertRaisesRegex(ValueError, 'requires CATALOG_HMAC_KEY'):
                    rel.release(fake_args, {self.pkg: '1.0.0'}, root / 'out-no-hmac')

            # 7. I08 + M05: Reused ZE dependency structural change triggers cold fallback & ZGS_ZE_ARTIFACT_CACHE unifies blob cache!
            dep_pkg = 'com.zerogamestudio.zeroengine.core'
            blob_root = root / 'shared-art-cache'
            dep_tgz_v2 = root / 'dep-v2.tgz'
            dep_rec_v2 = _make_signed_tgz(dep_tgz_v2, dep_pkg, '2.2.0', 'a' * 40, extra_files={'Runtime/NewDep.asmdef': b'{"name":"NewDep"}'})
            dep_blob_dir = blob_root / 'blobs' / 'sha256'
            dep_blob_dir.mkdir(parents=True)
            (dep_blob_dir / dep_rec_v2['sha256']).write_bytes(dep_tgz_v2.read_bytes())

            signed_dir = root / 'signed-i08'
            pkg_rec = _make_signed_tgz(signed_dir / self.pkg / f'{self.pkg}-1.0.2.tgz', self.pkg, '1.0.2', 'a' * 40)
            warm_i08 = root / 'warm-i08'
            warm_i08.mkdir()
            (warm_i08 / 'warm-slot-state.json').write_text(json.dumps({
                'editorVersion': '6000.7.0f1',
                'structuralHashes': {
                    self.pkg: vr.structural_archive_digest(signed_dir / self.pkg / f'{self.pkg}-1.0.2.tgz'),
                    dep_pkg: '0' * 64,  # prior structural hash for reused dep differs from v2!
                },
            }), encoding='utf-8')
            with mock.patch.dict(os.environ, {'ZGS_ZE_ARTIFACT_CACHE': str(blob_root), 'ZE_BLOB_CACHE_DIR': ''}):
                self.assertEqual(vr.default_blob_cache_dir(), dep_blob_dir.resolve())
                mode_dep, reasons_dep, _ = vr.classify_verification_mode(
                    {'commit': 'a' * 40, 'organizationKey': '123', 'resolved': {self.pkg: '1.0.2', dep_pkg: '2.2.0'}, 'packages': {self.pkg: {'version': '1.0.2', 'dependencies': {dep_pkg: '2.2.0'}}}},
                    {'versions': {self.pkg: '1.0.2'}, 'packages': {self.pkg: pkg_rec}},
                    signed_dir,
                    warm_slot=warm_i08,
                    catalog_packages={
                        self.pkg: {'tags': {'latest': '1.0.1'}, 'versions': {'1.0.1': {'dependencies': {dep_pkg: '2.1.0'}}}},
                        dep_pkg: {'tags': {'latest': '2.2.0'}, 'versions': {'2.2.0': dep_rec_v2}},
                    },
                    editor_version='6000.7.0f1',
                )
            self.assertEqual(mode_dep, 'cold')
            self.assertIn(f'structural-asmdef-or-plugin-changed:{dep_pkg}', reasons_dep)

            # 8. Direct KvApiBackend credential auto-loading from local cf-kv-api.json (env override + no wrangler required)
            creds_root = root / 'cf-local-app'
            creds_dir = creds_root / 'ZgsZeRegistry'
            creds_dir.mkdir(parents=True)
            creds_file = creds_dir / 'cf-kv-api.json'
            creds_file.write_text(json.dumps({'accountId': 'a' * 32, 'apiToken': 'tok_file_123'}), encoding='utf-8')
            with mock.patch.dict(os.environ, {'CF_ACCOUNT_ID': '', 'CF_API_TOKEN': '', 'ZE_CF_KV_CREDS_FILE': '', 'LOCALAPPDATA': str(creds_root)}):
                loaded = cs.load_cf_kv_credentials()
                self.assertEqual(loaded, ('a' * 32, 'tok_file_123'))
                ns_args = argparse.Namespace(r2_local_root=None, kv_namespace_id='9e98fff603ab4549b3bb3c9d19b5ed24', cf_creds_file=None, node='node', wrangler=None)
                backend = rel._open_cas_backend(ns_args, 'kv')
                self.assertIsInstance(backend, cs.KvApiBackend)
                self.assertEqual(backend.account_id, 'a' * 32)
                self.assertEqual(backend.api_token, 'tok_file_123')
            with mock.patch.dict(os.environ, {'CF_ACCOUNT_ID': 'b' * 32, 'CF_API_TOKEN': 'tok_env_456', 'LOCALAPPDATA': str(creds_root)}):
                self.assertEqual(cs.load_cf_kv_credentials(), ('b' * 32, 'tok_env_456'))
            # Explicit bad/missing file does not crash and returns None when env & defaults empty
            empty_app = root / 'empty-app'
            empty_app.mkdir()
            with mock.patch.dict(os.environ, {'CF_ACCOUNT_ID': '', 'CF_API_TOKEN': '', 'ZE_CF_KV_CREDS_FILE': '', 'LOCALAPPDATA': str(empty_app)}), \
                    mock.patch.object(Path, 'home', return_value=empty_app):
                self.assertIsNone(cs.load_cf_kv_credentials(creds_file=root / 'missing.json'))


if __name__ == '__main__':
    unittest.main()
