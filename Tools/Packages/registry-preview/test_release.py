import base64
import copy
import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest

from activate_release import check_public_index
from publish_release import PUBLIC
from release import detect_default_storage, signed_receipt
from verify_release import UNKNOWN_EDITOR_VERSION, detect_editor_version, resolve_warm_slot
from worker_release import require_trust, unpack_bundle


class ReleaseBoundaries(unittest.TestCase):
    name = 'com.zerogamestudio.zeroengine.activity'

    def test_signed_receipt_checks_archive_directory(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            asset = f'{self.name}-1.1.0.tgz'
            data = b'signed fixture'
            prepared = root / 'prepared'
            signed = root / 'signed'
            prepared.mkdir()
            (signed / self.name).mkdir(parents=True)
            (prepared / 'release-input.json').write_text(json.dumps({
                'commit': 'a' * 40, 'organizationKey': '123', 'packages': {self.name: {'version': '1.1.0'}}
            }), encoding='utf-8')
            record = {'asset': asset, 'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest(),
                      'sha512': 'sha512-' + base64.b64encode(hashlib.sha512(data).digest()).decode()}
            receipt = {'schemaVersion': 2, 'sourceCommit': 'a' * 40, 'organizationKey': '123',
                       'versions': {self.name: '1.1.0'}, 'packages': {self.name: record}}
            (signed / 'signed-release.json').write_text(json.dumps(receipt), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'Missing signed archives'):
                signed_receipt(prepared, signed)
            (signed / self.name / asset).write_bytes(data)
            self.assertEqual(signed_receipt(prepared, signed), receipt)
            orphan = signed / 'unused.tgz'
            orphan.write_bytes(data)
            with self.assertRaisesRegex(ValueError, 'Unused signed archives: unused.tgz'):
                signed_receipt(prepared, signed)
            self.assertEqual(orphan.read_bytes(), data)

    def test_signed_receipt_accepts_v3_and_rejects_schema_mismatch(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            asset = f'{self.name}-1.1.1.tgz'
            data = b'signed v3 fixture'
            prepared = root / 'prepared'
            signed = root / 'signed'
            prepared.mkdir()
            (signed / self.name).mkdir(parents=True)
            (prepared / 'release-input.json').write_text(json.dumps({
                'schemaVersion': 3, 'commit': 'a' * 40, 'organizationKey': '123',
                'packages': {self.name: {'version': '1.1.1', 'deliveryProfile': 'consumer-v1'}},
            }), encoding='utf-8')
            record = {'asset': asset, 'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest(),
                      'sha512': 'sha512-' + base64.b64encode(hashlib.sha512(data).digest()).decode(),
                      'deliveryProfile': 'consumer-v1'}
            (signed / self.name / asset).write_bytes(data)
            receipt_v3 = {'schemaVersion': 3, 'sourceCommit': 'a' * 40, 'organizationKey': '123',
                          'versions': {self.name: '1.1.1'}, 'packages': {self.name: record}}
            (signed / 'signed-release.json').write_text(json.dumps(receipt_v3), encoding='utf-8')
            self.assertEqual(signed_receipt(prepared, signed), receipt_v3)

            receipt_v2 = dict(receipt_v3, schemaVersion=2)
            (signed / 'signed-release.json').write_text(json.dumps(receipt_v2), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'differ from the Worker01 receipt'):
                signed_receipt(prepared, signed)

    def test_catalog_check_rejects_missing_versions_and_changed_integrity(self):
        asset = self.name + '-1.1.0.tgz'
        record = {'asset': asset, 'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40, 'sha512': 'frozen'}
        tags = {'latest': '1.1.0'}
        catalog = {'packages': {self.name: {'versions': {'1.1.0': record}, 'tags': tags}}}
        version = {'name': self.name, 'version': '1.1.0', 'dist': {
            'integrity': record['sha512'], 'tarball': f'{PUBLIC}/{self.name}/-/{asset}'},
            'zgsPilot': {'sourceCommit': record['sourceCommit'], 'sourceTree': record['sourceTree']}}
        index = {'_updated': 0, self.name: {'name': self.name, 'versions': {'1.1.0': version}, 'dist-tags': tags}}
        check_public_index(json.dumps(index), catalog)
        stale = copy.deepcopy(index)
        stale[self.name]['versions'].clear()
        with self.assertRaisesRegex(ValueError, 'versions or tags differ'):
            check_public_index(json.dumps(stale), catalog)
        version['dist']['integrity'] = 'changed'
        with self.assertRaisesRegex(ValueError, 'metadata differs'):
            check_public_index(json.dumps(index), catalog)
        version['dist']['integrity'] = record['sha512']
        record.pop('sourceTree')
        version['zgsPilot'].pop('sourceTree')
        check_public_index(json.dumps(index), catalog)

    def test_origin_requires_the_exact_local_unity_proof(self):
        signed = {'packages': {self.name: {'sha256': 'a' * 64}}, 'versions': {self.name: '1.1.0'}}
        row = {'name': self.name, 'version': '1.1.0', 'sha256': 'a' * 64,
               'signatureStatus': 'Valid', 'source': 'LocalTarball'}
        require_trust(signed, {'packages': [row]})
        for change in ({'sha256': 'b' * 64}, {'source': 'Registry'}, {'signatureStatus': 'Invalid'}):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, 'Unity verification'):
                require_trust(signed, {'packages': [dict(row, **change)]})

    def test_transfer_refuses_a_tar_member_outside_the_output_root(self):
        payload = io.BytesIO()
        with tarfile.open(fileobj=payload, mode='w') as bundle:
            entry = tarfile.TarInfo('../outside')
            entry.size = 1
            bundle.addfile(entry, io.BytesIO(b'x'))
        payload.seek(0)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            with self.assertRaisesRegex(ValueError, 'Unexpected'):
                unpack_bundle(payload, root / 'unpacked')
            self.assertFalse((root / 'outside').exists())

    def test_verify_release_detects_editor_version_without_hardcoded_default(self):
        self.assertEqual(
            detect_editor_version(Path('D:/unity/editors/6000.7.0f1/Editor/Unity.exe')),
            '6000.7.0f1',
        )
        self.assertEqual(
            detect_editor_version(Path('/Applications/Unity/Hub/Editor/6000.8.1f1/Unity.app/Contents/MacOS/Unity')),
            '6000.8.1f1',
        )
        self.assertEqual(
            detect_editor_version(Path('D:/custom/Unity.exe')),
            UNKNOWN_EDITOR_VERSION,
        )
        self.assertIsNone(resolve_warm_slot('auto', Path('D:/custom/Unity.exe')))
        import os
        prev = os.environ.get('ZE_RELEASE_EDITOR_VERSION')
        try:
            os.environ['ZE_RELEASE_EDITOR_VERSION'] = '6000.9.2f1'
            self.assertEqual(detect_editor_version(Path('D:/custom/Unity.exe')), '6000.9.2f1')
        finally:
            if prev is None:
                os.environ.pop('ZE_RELEASE_EDITOR_VERSION', None)
            else:
                os.environ['ZE_RELEASE_EDITOR_VERSION'] = prev

    def test_detect_default_storage_matches_live_wrangler_binding(self):
        self.assertEqual(detect_default_storage(), 'kv')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            toml_emb = root / 'emb.toml'
            toml_emb.write_text('name = "x"\n', encoding='utf-8')
            self.assertEqual(detect_default_storage(toml_emb), 'embedded')
            toml_r2 = root / 'r2.toml'
            toml_r2.write_text('[[r2_buckets]]\nbinding = "ZE_CATALOG_R2"\n', encoding='utf-8')
            self.assertEqual(detect_default_storage(toml_r2), 'r2')
            toml_kv = root / 'kv.toml'
            toml_kv.write_text('[[kv_namespaces]]\nbinding = "ZE_CATALOG_KV"\nid = "0"\n', encoding='utf-8')
            self.assertEqual(detect_default_storage(toml_kv), 'kv')

    def test_resolve_warm_slot_auto_keys_dynamically_by_editor_version(self):
        with tempfile.TemporaryDirectory() as directory:
            cache = Path(directory)
            s1 = resolve_warm_slot('auto', Path('D:/Unity/6000.8.1f1/Editor/Unity.exe'), cache_root=cache)
            s2 = resolve_warm_slot('auto', Path('/Applications/Unity/Hub/Editor/7000.0.0f1/Unity.app/Contents/MacOS/Unity'), cache_root=cache)
            self.assertEqual(s1, cache.resolve() / 'warm-slots' / 'unity-6000.8.1f1')
            self.assertEqual(s2, cache.resolve() / 'warm-slots' / 'unity-7000.0.0f1')
            self.assertNotEqual(s1, s2)
            self.assertIsNone(resolve_warm_slot('none', Path('D:/Unity/6000.8.1f1/Editor/Unity.exe'), cache_root=cache))
            self.assertIsNone(resolve_warm_slot(None, Path('D:/Unity/6000.8.1f1/Editor/Unity.exe'), cache_root=cache))


if __name__ == '__main__':
    unittest.main()
