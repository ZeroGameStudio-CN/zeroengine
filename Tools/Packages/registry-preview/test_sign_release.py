"""Archive byte preservation is separate from Unity's signature trust verdict."""
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest

from sign_release import (
    EMPTY_EXCLUDED_SHA256,
    apply_delivery_profile,
    is_excluded_for_profile,
    plan_cohort,
    run,
    tree_digest,
    validate_plan,
    verify_archive,
    write_prepared,
)


class CohortContract(unittest.TestCase):
    core = 'com.zerogamestudio.zeroengine.core'
    application = 'com.zerogamestudio.zeroengine.achievement'

    def load(self, name):
        if name == self.core:
            return 'a' * 40, {'name': name, 'version': '2.2.2',
                              'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Core'}
        return 'b' * 40, {'name': name, 'version': '1.0.0',
                          'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Achievement',
                          'dependencies': {self.core: '2.0.0', 'com.unity.ugui': '1.0.0'}}

    def test_uses_verified_sibling_versions_without_changing_unity_dependencies(self):
        resolved, new = plan_cohort(self.load, {self.application: None}, {}, '123')
        self.assertEqual(list(new), [self.core, self.application])
        self.assertEqual(resolved[self.core], '2.2.2')
        self.assertEqual(new[self.application]['dependencies'], {self.core: '2.2.2', 'com.unity.ugui': '1.0.0'})

    def test_reuses_the_existing_parent_and_refuses_mutating_an_admitted_version(self):
        core = {'sourceTree': 'a' * 40, 'dependencies': {}, 'signingOrganizationId': '123'}
        existing = {self.core: {'versions': {'2.2.2': core}}}
        _, new = plan_cohort(self.load, {self.application: '1.0.1'}, existing, '123')
        self.assertNotIn(self.core, new)
        core['sourceTree'] = 'c' * 40
        with self.assertRaisesRegex(ValueError, 'immutable'):
            plan_cohort(self.load, {self.application: None}, existing, '123')

    def test_rejects_project_private_dependencies(self):
        def private(name):
            tree, manifest = self.load(name)
            return tree, dict(manifest, dependencies={'com.zerogamestudio.pob.formula': '0.1.0'})
        with self.assertRaisesRegex(ValueError, 'Project-local'):
            plan_cohort(private, {self.application: None}, {}, '123')

    def test_checks_dependency_author_and_display_name(self):
        for patch, error in [
            ({'author': {'name': 'Zero Game Studio'}}, 'author.name'),
            ({'displayName': 'ZeroEngine.Core'}, 'displayName must use'),
            ({'displayName': 'ZeroEngine  Core'}, 'displayName must use'),
            ({'displayName': 'ZeroEngine Achievement'}, 'share the displayName'),
        ]:
            def load(name):
                tree, manifest = self.load(name)
                return tree, dict(manifest, **patch) if name == self.core else manifest

            with self.subTest(patch=patch), self.assertRaisesRegex(ValueError, error):
                plan_cohort(load, {self.application: None}, {}, '123')


class SignedArchiveContract(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='ze-signed-archive-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.source = self.root / 'source'
        self.source.mkdir()
        self.files = {'package.json': json.dumps({'zgsPilot': {'sourceCommit': 'a' * 40, 'sourceTree': 'b' * 40}}).encode(),
                      'Runtime/Example.cs': b'public class Example {}', 'Runtime/Example.cs.meta': b'guid: stable'}
        for name, data in self.files.items():
            path = self.source / name
            path.parent.mkdir(exist_ok=True)
            path.write_bytes(data)

    def archive(self, files):
        target = self.root / 'candidate.tgz'
        with tarfile.open(target, 'w:gz') as archive:
            for name, data in files.items():
                member = tarfile.TarInfo('package/' + name)
                member.size = len(data)
                archive.addfile(member, io.BytesIO(data))
        return target

    def test_preserves_every_source_and_guid_byte(self):
        archive = self.archive({**self.files, '.attestation.p7m': b'fixture-attestation'})
        result = verify_archive(archive, self.source, '123')
        self.assertEqual(result['matchedSourceFiles'], 3)
        self.assertTrue(result['sourceBytesUnchanged'])

    def test_rejects_changed_runtime_or_guid(self):
        for name in ('Runtime/Example.cs', 'Runtime/Example.cs.meta'):
            with self.subTest(name=name):
                files = {**self.files, '.attestation.p7m': b'fixture-attestation', name: b'changed'}
                with self.assertRaisesRegex(ValueError, 'changed'):
                    verify_archive(self.archive(files), self.source, '123')

    def test_rejects_unsigned_and_extra_files(self):
        for extra in ({}, {'.attestation.p7m': b'fixture', 'unexpected.cs': b'code'}):
            with self.subTest(extra=list(extra)):
                with self.assertRaisesRegex(ValueError, 'attestation'):
                    verify_archive(self.archive({**self.files, **extra}), self.source, '123')

    def test_rejects_escaping_member(self):
        with self.assertRaisesRegex(ValueError, 'archive path'):
            verify_archive(self.archive({**self.files, '.attestation.p7m': b'fixture', '../outside': b'code'}), self.source, '123')

    def test_allows_only_unchanged_manifest_data_and_ignored_git_control_files(self):
        (self.source / '.gitignore').write_bytes(b'fixture')
        compact = json.dumps(json.loads(self.files['package.json']), separators=(',', ':')).encode()
        archive = self.archive({**self.files, 'package.json': compact, '.attestation.p7m': b'fixture'})
        report = verify_archive(archive, self.source, '123')
        self.assertTrue(report['runtimeBytesUnchanged'])
        self.assertTrue(report['packageJsonReformatted'])
        self.assertEqual(report['omittedGitIgnore'], ['.gitignore'])
        with self.assertRaisesRegex(ValueError, 'metadata'):
            verify_archive(self.archive({**self.files, 'package.json': b'{}', '.attestation.p7m': b'fixture'}), self.source, '123')


class DeliveryProfileV3Contract(unittest.TestCase):
    core = 'com.zerogamestudio.zeroengine.core'
    urp = 'com.zerogamestudio.zeroengine.render.urp'

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='ze-delivery-v3-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)

    def load(self, name):
        if name == self.core:
            return 'a' * 40, {'name': name, 'version': '2.14.1',
                              'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Core'}
        return 'b' * 40, {'name': name, 'version': '0.13.6',
                          'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Render URP',
                          'dependencies': {self.core: '2.14.0'}}

    def test_consumer_v1_excludes_only_root_tests_and_tests_meta(self):
        raw = {
            'package.json': b'{"name":"x"}',
            'Runtime/Foo.cs': b'class Foo {}',
            'Runtime/Tests/NotExcluded.cs': b'class KeepMe {}',
            'Samples~/Demo/Tests/SampleTest.cs': b'class KeepSample {}',
            'tests/lowercase.cs': b'class KeepCase {}',
            'Tests.meta': b'guid: 11111111111111111111111111111111\n',
            'Tests/Editor/FooTests.cs': b'class FooTests {}',
            'Tests/Editor/FooTests.cs.meta': b'guid: 22222222222222222222222222222222\n',
        }
        kept, full_sha, excluded, excl_sha = apply_delivery_profile(raw, 'consumer-v1')
        self.assertEqual(full_sha, tree_digest(raw))
        self.assertEqual([e['path'] for e in excluded], ['Tests.meta', 'Tests/Editor/FooTests.cs', 'Tests/Editor/FooTests.cs.meta'])
        self.assertIn('Runtime/Tests/NotExcluded.cs', kept)
        self.assertIn('Samples~/Demo/Tests/SampleTest.cs', kept)
        self.assertIn('tests/lowercase.cs', kept)
        self.assertNotIn('Tests.meta', kept)
        self.assertNotIn('Tests/Editor/FooTests.cs', kept)
        self.assertNotEqual(excl_sha, EMPTY_EXCLUDED_SHA256)

        kept_full, full_sha2, excluded_full, excl_sha2 = apply_delivery_profile(raw, 'full-v1')
        self.assertEqual(kept_full, raw)
        self.assertEqual(full_sha2, full_sha)
        self.assertEqual(excluded_full, [])
        self.assertEqual(excl_sha2, EMPTY_EXCLUDED_SHA256)
        self.assertFalse(is_excluded_for_profile('Runtime/Tests/NotExcluded.cs', 'consumer-v1'))

    def test_plan_cohort_enforces_delivery_profile_immutability_and_full_override(self):
        resolved, pending = plan_cohort(
            self.load, {self.urp: None}, {}, '123',
            delivery_profile='consumer-v1', full_profile_packages=(self.urp,),
        )
        self.assertEqual(resolved, {self.core: '2.14.1', self.urp: '0.13.6'})
        self.assertEqual(pending[self.core]['deliveryProfile'], 'consumer-v1')
        self.assertEqual(pending[self.urp]['deliveryProfile'], 'full-v1')

        # Legacy catalog record lacking deliveryProfile MUST NOT be reused as consumer-v1.
        legacy_existing = {self.core: {'versions': {'2.14.1': {
            'sourceTree': 'a' * 40, 'dependencies': {}, 'signingOrganizationId': '123',
        }}}}
        with self.assertRaisesRegex(ValueError, 'immutable'):
            plan_cohort(self.load, {self.urp: None}, legacy_existing, '123', delivery_profile='consumer-v1')

        # Matching consumer-v1 catalog record IS reused cleanly.
        v3_existing = {self.core: {'versions': {'2.14.1': {
            'sourceTree': 'a' * 40, 'dependencies': {}, 'signingOrganizationId': '123',
            'deliveryProfile': 'consumer-v1', 'deliveryPolicyVersion': 1,
        }}}}
        _, pending2 = plan_cohort(
            self.load, {self.urp: None}, v3_existing, '123',
            delivery_profile='consumer-v1', full_profile_packages=(self.urp,),
        )
        self.assertNotIn(self.core, pending2)
        self.assertIn(self.urp, pending2)

        # Switching consumer-v1 back to full-v1 on same version MUST fail as immutable.
        with self.assertRaisesRegex(ValueError, 'immutable'):
            plan_cohort(self.load, {self.core: None}, v3_existing, '123', delivery_profile='full-v1')

    def _build_prepared_and_signed(self, profile='consumer-v1'):
        name = self.core
        version = '2.14.1'
        commit = 'c' * 40
        tree = 'a' * 40
        raw = {
            'package.json': json.dumps({
                'name': name, 'version': version,
                'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Core',
            }).encode(),
            'Runtime/Core.cs': b'public class Core {}\n',
            'Runtime/Core.cs.meta': b'guid: 11111111111111111111111111111111\n',
            'Tests.meta': b'guid: 22222222222222222222222222222222\nfolderAsset: yes\n',
            'Tests/Editor/CoreTests.cs': b'public class CoreTests {}\n',
        }
        kept, full_sha, excluded, excl_sha = apply_delivery_profile(raw, profile)
        meta = json.loads(kept['package.json'])
        meta['zgsPilot'] = {
            'sourceCommit': commit, 'sourceTree': tree, 'purpose': 'signed-registry-release',
            'deliveryProfile': profile, 'deliveryPolicyVersion': 1,
            'fullSourceSha256': full_sha, 'excludedFileCount': len(excluded), 'excludedFilesSha256': excl_sha,
        }
        kept['package.json'] = (json.dumps(meta, indent=2) + '\n').encode()
        prep_sha = tree_digest(kept)
        plan = {
            'schemaVersion': 3, 'commit': commit, 'organizationKey': '123',
            'resolved': {name: version},
            'packages': {name: {
                'sourceTree': tree, 'version': version, 'dependencies': {},
                'deliveryProfile': profile, 'deliveryPolicyVersion': 1,
                'fullSourceSha256': full_sha, 'excludedFileCount': len(excluded),
                'excludedFilesSha256': excl_sha, 'sourceSha256': prep_sha,
            }},
        }
        validate_plan(plan)
        prepared = self.root / f'prepared-{profile}'
        write_prepared(prepared, {name: kept}, plan, excluded_inventories={name: excluded})
        signed = self.root / f'signed-{profile}'
        pkg_out = signed / name
        pkg_out.mkdir(parents=True)
        archive_path = pkg_out / f'{name}-{version}.tgz'
        with tarfile.open(archive_path, 'w:gz') as tf:
            for rel, data in {**kept, '.attestation.p7m': b'fixture-att'}.items():
                info = tarfile.TarInfo('package/' + rel)
                info.size = len(data)
                tf.addfile(info, io.BytesIO(data))
        return prepared, signed, archive_path, kept

    def test_v3_verify_only_succeeds_and_rejects_negative_tampering(self):
        prepared, signed, archive_path, kept = self._build_prepared_and_signed('consumer-v1')
        receipt = run(prepared / 'release-input.json', signed, verify_only=True)
        self.assertEqual(receipt['schemaVersion'], 3)
        rec = receipt['packages'][self.core]
        self.assertEqual(rec['deliveryProfile'], 'consumer-v1')
        self.assertEqual(rec['excludedFileCount'], 2)

        # Negative 1: sneaking Tests/ file into archive must fail strict verify_archive.
        with tarfile.open(archive_path, 'w:gz') as tf:
            for rel, data in {**kept, 'Tests/Editor/CoreTests.cs': b'sneaked', '.attestation.p7m': b'fixture-att'}.items():
                info = tarfile.TarInfo('package/' + rel)
                info.size = len(data)
                tf.addfile(info, io.BytesIO(data))
        with self.assertRaisesRegex(ValueError, 'attestation'):
            run(prepared / 'release-input.json', signed, verify_only=True)

        # Negative 2: missing runtime file in archive must fail.
        with tarfile.open(archive_path, 'w:gz') as tf:
            for rel, data in ({k: v for k, v in kept.items() if k != 'Runtime/Core.cs'} | {'.attestation.p7m': b'fixture-att'}).items():
                info = tarfile.TarInfo('package/' + rel)
                info.size = len(data)
                tf.addfile(info, io.BytesIO(data))
        with self.assertRaisesRegex(ValueError, 'attestation'):
            run(prepared / 'release-input.json', signed, verify_only=True)

        # Restore valid archive, then Negative 3: tamper excluded inventory file.
        with tarfile.open(archive_path, 'w:gz') as tf:
            for rel, data in {**kept, '.attestation.p7m': b'fixture-att'}.items():
                info = tarfile.TarInfo('package/' + rel)
                info.size = len(data)
                tf.addfile(info, io.BytesIO(data))
        inv_path = prepared / 'delivery' / f'{self.core}.excluded.json'
        inv_path.write_text('[]\n', encoding='utf-8')
        with self.assertRaisesRegex(ValueError, 'Excluded-file inventory'):
            run(prepared / 'release-input.json', signed, verify_only=True)

        # Negative 4: full-v1 plan with nonzero excludedFileCount fails validate_plan.
        plan = json.loads((prepared / 'release-input.json').read_text(encoding='utf-8'))
        plan['packages'][self.core]['deliveryProfile'] = 'full-v1'
        with self.assertRaisesRegex(ValueError, 'zero excluded files'):
            validate_plan(plan)

    def test_release_audit_delivery_fails_closed_on_testable_violation(self):
        import release
        import subprocess
        from sign_release import prepare_selected

        fake_repo = self.root / 'fake-repo'
        pkg_dir = fake_repo / self.core
        (pkg_dir / 'Runtime').mkdir(parents=True)
        (pkg_dir / 'Tests' / 'Editor').mkdir(parents=True)
        (pkg_dir / 'package.json').write_bytes(json.dumps({
            'name': self.core, 'version': '2.14.1',
            'author': {'name': 'ZeroGameStudio'}, 'displayName': 'ZeroEngine Core',
        }).encode('utf-8'))
        (pkg_dir / 'Runtime' / 'Core.cs').write_bytes(b'public class Core {}\n')
        (pkg_dir / 'Runtime' / 'Core.cs.meta').write_bytes(b'guid: 11111111111111111111111111111111\n')
        (pkg_dir / 'Tests.meta').write_bytes(b'guid: 22222222222222222222222222222222\nfolderAsset: yes\n')
        (pkg_dir / 'Tests' / 'Editor' / 'CoreTests.cs').write_bytes(b'public class CoreTests {}\n')

        for args in (
            ['git', 'init', '-q'],
            ['git', 'config', 'core.autocrlf', 'false'],
            ['git', 'config', 'user.email', 'test@example.invalid'],
            ['git', 'config', 'user.name', 'Test'],
            ['git', 'add', '.'],
            ['git', 'commit', '-q', '-m', 'init'],
            ['git', 'update-ref', 'refs/remotes/origin/main', 'HEAD'],
        ):
            subprocess.run(args, cwd=fake_repo, check=True)
        real_commit = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=fake_repo, text=True).strip()

        prepared = self.root / 'prepared-real-git'
        prepare_selected(fake_repo, real_commit, {self.core: None}, '123', prepared, {}, delivery_profile='consumer-v1')

        out_clean = self.root / 'audit-clean.json'
        rep = release.audit_delivery(prepared, signed=None, testables=(), catalog_packages={}, output_file=out_clean, repository=fake_repo)
        self.assertEqual([], rep['findings'])
        self.assertTrue(out_clean.is_file())

        with self.assertRaisesRegex(ValueError, 'delivery.testable-missing'):
            release.audit_delivery(prepared, signed=None, testables=(self.core,), catalog_packages={}, repository=fake_repo)

        from contextlib import redirect_stderr
        output = io.StringIO()
        with redirect_stderr(output):
            release.check_plan_testables({self.core: '1.0.0'}, {self.core: {'deliveryProfile': 'full-v1'}},
                                         (self.core, self.core + '-typo'), {}, delivery_profile='consumer-v1')
        self.assertIn('delivery.testable-outside-plan', output.getvalue())
        self.assertIn(self.core + '-typo', output.getvalue())

        # Shared plan-level testable preflight (--check) must also fail closed on reused consumer-v1 testables.
        reused_cat = {'com.zerogamestudio.zeroengine.editor-ui': {'versions': {'2.0.0-preview.6': {
            'deliveryProfile': 'consumer-v1', 'excludedFileCount': 19,
        }}}}
        with self.assertRaisesRegex(ValueError, 'delivery.testable-missing'):
            release.check_plan_testables(
                {'com.zerogamestudio.zeroengine.editor-ui': '2.0.0-preview.6'},
                {},
                ('com.zerogamestudio.zeroengine.editor-ui',),
                reused_cat,
                delivery_profile='consumer-v1',
            )

        # Release prepare hook must abort BEFORE signing when delivery audit emits delivery.provenance.
        plan_path = prepared / 'release-input.json'
        plan_with_reused = json.loads(plan_path.read_text(encoding='utf-8'))
        plan_with_reused['resolved']['com.zerogamestudio.zeroengine.reused'] = '1.0.0'
        plan_path.write_text(json.dumps(plan_with_reused, indent=2) + '\n', encoding='utf-8')
        broken_cat = {'com.zerogamestudio.zeroengine.reused': {'versions': {'1.0.0': {
            'sourceCommit': '0' * 40, 'sourceTree': 'f' * 40, 'deliveryProfile': 'consumer-v1',
        }}}}
        with self.assertRaisesRegex(ValueError, 'delivery.provenance'):
            release.audit_delivery(prepared, signed=None, testables=(), catalog_packages=broken_cat, repository=fake_repo)


if __name__ == '__main__':
    unittest.main()
