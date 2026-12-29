import unittest

from publish_release import PUBLIC, build_candidate


class PromotionContract(unittest.TestCase):
    name = 'com.zerogamestudio.zeroengine.activity'
    base = 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/download/'

    def entry(self, version):
        record = {'asset': f'{self.name}-{version}.tgz', 'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40,
                  'sha512': 'sha512-example', 'dependencies': {}}
        return {'name': self.name, 'version': version, 'record': record,
                'metadata': {'name': self.name, 'version': version, 'displayName': 'Activity', 'dependencies': {},
                             'zgsPilot': {'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40},
                             'dist': {'tarball': f'{PUBLIC}/{self.name}/-/{record["asset"]}', 'integrity': record['sha512']}}}

    def test_backup_keeps_original_asset_location_when_new_metadata_is_published(self):
        first = self.entry('1.1.0')
        old_base = self.base + 'old/'
        previous, _ = build_candidate({'publicBase': PUBLIC, 'packages': {}}, [first], old_base, {})
        new_base = self.base + 'new/'
        new, meta = build_candidate(previous, [self.entry('1.1.1-ze-test.1')], new_base,
                                    {self.name: {'1.1.0': first['metadata']}})
        package = new['packages'][self.name]
        self.assertEqual(package['versions']['1.1.0']['githubBase'], old_base)
        self.assertEqual(package['githubBase'], new_base)
        self.assertEqual(meta[self.name]['dist-tags'], {'latest': '1.1.0', 'preview': '1.1.1-ze-test.1'})
        self.assertEqual(package['versions']['1.1.0']['sha512'], first['record']['sha512'])
        self.assertNotIn('githubBase', previous['packages'][self.name]['versions']['1.1.0'])

    def test_checks_original_versions_and_candidate_dependencies_before_promotion(self):
        first = self.entry('1.1.0')
        existing, _ = build_candidate({'publicBase': PUBLIC, 'packages': {}}, [first], self.base + 'old/', {})
        with self.assertRaisesRegex(ValueError, 'already admitted'):
            build_candidate(existing, [first], self.base + 'new/', {})
        unrelated = self.entry('1.1.1')
        pin = {'com.zerogamestudio.zeroengine.core': '2.2.2'}
        unrelated['record']['dependencies'] = unrelated['metadata']['dependencies'] = pin
        with self.assertRaisesRegex(ValueError, 'not admitted'):
            build_candidate(existing, [unrelated], self.base + 'new/', {self.name: {'1.1.0': first['metadata']}})

    def test_check_version_compat_allows_missing_new_v3_fields_but_rejects_wrong_present_values(self):
        from publish_release import check_version
        record = {
            'asset': f'{self.name}-1.1.0.tgz',
            'sourceCommit': 'a' * 40,
            'sourceTree': 'b' * 40,
            'deliveryProfile': 'consumer-v1',
            'deliveryPolicyVersion': 1,
            'fullSourceSha256': '1' * 64,
            'excludedFileCount': 4,
            'excludedFilesSha256': '2' * 64,
            'sha512': 'sha512-example',
            'dependencies': {},
        }
        base_item = {
            'name': self.name,
            'version': '1.1.0',
            'dependencies': {},
            'zgsPilot': {
                'sourceCommit': 'a' * 40,
                'sourceTree': 'b' * 40,
                'deliveryProfile': 'consumer-v1',
                'excludedFilesSha256': '2' * 64,
            },
            'dist': {'tarball': f'{PUBLIC}/{self.name}/-/{record["asset"]}', 'integrity': record['sha512']},
        }
        check_version(self.name, '1.1.0', base_item, record, strict_v3_provenance=False)
        with self.assertRaisesRegex(ValueError, 'metadata differs'):
            check_version(self.name, '1.1.0', base_item, record, strict_v3_provenance=True)
        for field, bad_val in (('deliveryPolicyVersion', 99), ('fullSourceSha256', '0' * 64), ('excludedFileCount', 9)):
            wrong = {**base_item, 'zgsPilot': {**base_item['zgsPilot'], field: bad_val}}
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'metadata differs'):
                check_version(self.name, '1.1.0', wrong, record, strict_v3_provenance=False)

    def test_upload_backup_parallel_uploads_missing_assets_and_verifies_digests(self):
        import hashlib, json, subprocess, tempfile, threading
        from pathlib import Path
        from unittest import mock
        import publish_release as pr

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            files = []
            for idx in range(4):
                p = root / f'asset-{idx}.tgz'
                p.write_bytes(f'payload-{idx}'.encode('utf-8'))
                files.append(p)
            lock = threading.Lock()
            state = {'created': False, 'uploaded': {}}

            def fake_run(cmd, **kwargs):
                if cmd[:2] == ['gh', 'api']:
                    with lock:
                        if not state['created']:
                            return subprocess.CompletedProcess(cmd, 1, b'', b'HTTP 404 Not Found')
                        body = {
                            'tag_name': 'ze-upm-test-tag',
                            'draft': False,
                            'html_url': 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/tag/ze-upm-test-tag',
                            'assets': list(state['uploaded'].values()),
                        }
                        return subprocess.CompletedProcess(cmd, 0, json.dumps(body).encode('utf-8'), b'')
                if cmd[:3] == ['gh', 'release', 'create']:
                    with lock:
                        state['created'] = True
                    return subprocess.CompletedProcess(cmd, 0, b'', b'')
                if cmd[:3] == ['gh', 'release', 'upload']:
                    for fp_str in cmd[6:]:
                        fp = Path(fp_str)
                        raw = fp.read_bytes()
                        with lock:
                            state['uploaded'][fp.name] = {
                                'name': fp.name,
                                'size': len(raw),
                                'digest': 'sha256:' + hashlib.sha256(raw).hexdigest(),
                            }
                    return subprocess.CompletedProcess(cmd, 0, b'', b'')
                raise AssertionError(f'Unexpected subprocess call: {cmd}')

            with mock.patch.object(pr.subprocess, 'run', side_effect=fake_run):
                url = pr.upload_backup('ze-upm-test-tag', 'a' * 40, files, max_workers=4)
            self.assertEqual(url, 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/tag/ze-upm-test-tag')
            self.assertEqual(set(state['uploaded']), {f.name for f in files})

    def test_build_candidate_preview_tag_respects_semver_order(self):
        p10 = self.entry('2.0.0-preview.10')
        base1 = self.base + 'p10/'
        prev, _ = build_candidate({'publicBase': PUBLIC, 'packages': {}}, [p10], base1, {})
        p9 = self.entry('2.0.0-preview.9')
        nxt, meta = build_candidate(prev, [p9], self.base + 'p9/', {self.name: {'2.0.0-preview.10': p10['metadata']}})
        self.assertEqual(nxt['packages'][self.name]['tags']['preview'], '2.0.0-preview.10')
        self.assertEqual(meta[self.name]['dist-tags']['preview'], '2.0.0-preview.10')

    def test_upload_backup_uses_direct_github_rest_api_without_cli_upload_subprocesses(self):
        import hashlib, json, subprocess, tempfile, threading, urllib.parse
        from pathlib import Path
        from unittest import mock
        import publish_release as pr

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            files = []
            for idx in range(3):
                p = root / f'rest-asset-{idx}.tgz'
                p.write_bytes(f'rest-payload-{idx}'.encode('utf-8'))
                files.append(p)
            lock = threading.Lock()
            state = {'created': False, 'uploaded': {}, 'rest_posts': 0, 'cli_uploads': 0}

            def fake_run(cmd, **kwargs):
                if cmd[:3] == ['gh', 'auth', 'token']:
                    return subprocess.CompletedProcess(cmd, 0, b'gho_test_token_value\n', b'')
                if cmd[:2] == ['gh', 'api']:
                    with lock:
                        if not state['created']:
                            return subprocess.CompletedProcess(cmd, 1, b'', b'HTTP 404 Not Found')
                        body = {
                            'tag_name': 'ze-upm-rest-tag',
                            'draft': False,
                            'html_url': 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/tag/ze-upm-rest-tag',
                            'upload_url': 'https://uploads.github.com/repos/ZeroGameStudio-CN/zeroengine/releases/1/assets{?name,label}',
                            'assets': list(state['uploaded'].values()),
                        }
                        return subprocess.CompletedProcess(cmd, 0, json.dumps(body).encode('utf-8'), b'')
                if cmd[:3] == ['gh', 'release', 'create']:
                    with lock:
                        state['created'] = True
                    return subprocess.CompletedProcess(cmd, 0, b'', b'')
                if cmd[:3] == ['gh', 'release', 'upload']:
                    with lock:
                        state['cli_uploads'] += 1
                    return subprocess.CompletedProcess(cmd, 0, b'', b'')
                raise AssertionError(f'Unexpected subprocess call: {cmd}')

            class _FakeResp:
                status = 201
                def __enter__(self): return self
                def __exit__(self, *a): return False
                def read(self): return b'{}'

            def fake_urlopen(req, timeout=120):
                parsed = urllib.parse.urlparse(req.full_url)
                name = urllib.parse.parse_qs(parsed.query)['name'][0]
                self.assertEqual(req.get_header('Authorization'), 'Bearer gho_test_token_value')
                raw = req.data
                with lock:
                    state['rest_posts'] += 1
                    state['uploaded'][name] = {
                        'name': name,
                        'size': len(raw),
                        'digest': 'sha256:' + hashlib.sha256(raw).hexdigest(),
                    }
                return _FakeResp()

            with (
                mock.patch.object(pr.subprocess, 'run', side_effect=fake_run),
                mock.patch.object(pr.urllib.request, 'urlopen', side_effect=fake_urlopen),
            ):
                url = pr.upload_backup('ze-upm-rest-tag', 'a' * 40, files, max_workers=3)
            self.assertEqual(url, 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/tag/ze-upm-rest-tag')
            self.assertEqual(state['rest_posts'], 3)
            self.assertEqual(state['cli_uploads'], 0)


if __name__ == '__main__':
    unittest.main()
