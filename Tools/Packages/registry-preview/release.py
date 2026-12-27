"""Release a tested ZeroEngine package cohort with the existing ZE publisher."""
from __future__ import annotations

import argparse
from contextlib import contextmanager
import importlib.util
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

from activate_release import INDEX_LIMIT, active_version, activate, check_public_index, sha
from prepare_pob_core import git
from publish_release import PUBLIC, dump, get, prepare_backup, verify_bytes
from sign_release import DELIVERY_PROFILES, GIT_ID, PACKAGE, VERSION, catalog_json, plan_selected, prepare_selected
from verify_release import verify
from worker_release import TOOLS, require_trust, tool_digest, unpack_bundle, write_bundle


SOURCE = Path(__file__).resolve().parent
REPOSITORY = SOURCE.parents[2]
CATALOG = SOURCE / 'release-manifest.mjs'
ORGANIZATION = '16767998560366'
# The publisher runs the deployed immutable tool release. The controller's
# catalog and verification fixes can ship without updating the signer.
WORKER_TOOLS_COMMIT = '9ef6ef55b06479acd285eed8d7c9b16fddecb770'
SSH = ['ssh', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=10',
       '-o', 'ServerAliveInterval=5', '-o', 'ServerAliveCountMax=3', 'zgs-worker-linux-01']


def read(path):
    return json.loads(path.read_bytes())


def check_consumer(project):
    tools = REPOSITORY / 'com.zerogamestudio.zeroengine.ai-support/Tools~/sync_skill.py'
    spec = importlib.util.spec_from_file_location('ze_archive_check', tools)
    skill = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(skill)
    project = project.resolve()
    return skill.check_archive_delivery(project, skill.load(project / 'Packages/manifest.json'),
                                        skill.load(project / 'Packages/packages-lock.json'))


def _load_audit_module():
    tools_packages_dir = str(SOURCE.parent)
    if tools_packages_dir not in sys.path:
        sys.path.insert(0, tools_packages_dir)
    audit_path = SOURCE.parent / 'audit_packages.py'
    spec = importlib.util.spec_from_file_location('ze_delivery_audit', audit_path)
    audit_mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(audit_mod)
    return audit_mod


def check_plan_testables(resolved, pending, testables, catalog_packages, delivery_profile=None):
    """Fail-closed testable verification usable in both --check preflight and full release."""
    if not testables:
        return
    audit_mod = _load_audit_module()
    schema_version = 3 if delivery_profile is not None else 2
    findings = audit_mod.check_plan_testables(
        resolved, pending, tuple(testables), catalog_packages=catalog_packages, schema_version=schema_version
    )
    errors = [item for item in findings if item.get('severity') == 'error']
    if errors:
        summary = ', '.join(sorted({f"{e.get('package') or '<cohort>'}:{e['code']}" for e in errors}))
        raise ValueError(f'Testable preflight failed ({len(errors)} error(s)): {summary}')
    for item in findings:
        if item.get('severity') == 'warning':
            print(f"warning: {item['code']}: {item['detail']}", file=sys.stderr)


def audit_delivery(prepared, signed=None, testables=(), catalog_packages=None, output_file=None, repository=None):
    """Run all 7 delivery audit gates (including cross-package & reused-testable checks) and fail closed on errors."""
    repo = Path(repository).resolve() if repository is not None else REPOSITORY
    audit_mod = _load_audit_module()
    report = audit_mod.inspect_delivery(
        prepared,
        repo,
        signed_root=signed,
        testables=tuple(testables or ()),
        use_git_commit=True,
        catalog_packages=catalog_packages,
    )
    if output_file is not None:
        out_path = Path(output_file)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    errors = [item for item in report.get('findings', []) if item.get('severity') == 'error']
    if errors:
        summary = ', '.join(sorted({f"{e.get('package') or '<cohort>'}:{e['code']}" for e in errors}))
        raise ValueError(f'Delivery audit failed ({len(errors)} error(s)): {summary}')
    return report


@contextmanager
def release_lock():
    # Use the existing Worker01 custody for a process-held publication lock.
    command = shlex.join(['sudo', '-n', 'flock', '-n', '/run/lock/zgs-ze-upm-release.lock',
                          'sh', '-c', 'printf "locked\\n"; cat >/dev/null'])
    with subprocess.Popen([*SSH, command], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL) as session:
        try:
            if session.stdout.readline() != b'locked\n':
                raise RuntimeError('Worker01 is unreachable or another ZE release is active')
            yield session
        finally:
            session.stdin.close()
            try:
                session.wait(timeout=10)
            except subprocess.TimeoutExpired:
                session.kill()
                session.wait()


def worker(intent, mode, stdin, stdout):
    program = (SOURCE / 'worker_release.py').read_text(encoding='utf-8')
    tools = json.dumps(intent['workerTools'], separators=(',', ':'))
    command = shlex.join(['sudo', '-n', 'python3', '-B', '-c', program, mode, intent['run'],
                          intent['planSha256'], tools])
    result = subprocess.run([*SSH, command], stdin=stdin, stdout=stdout, stderr=subprocess.PIPE, timeout=600)
    if result.returncode:
        detail = result.stderr.decode(errors='replace').strip().splitlines()
        raise RuntimeError(f'Worker01 {mode} failed (exit {result.returncode}): ' + (detail[-1] if detail else 'no reply'))


def sign(intent, prepared, signed):
    with tempfile.TemporaryDirectory(dir=prepared.parent) as directory:
        work = Path(directory)
        with (work / 'input.tgz').open('w+b') as upload, (work / 'signed.tar').open('w+b') as download:
            write_bundle(prepared, upload, 'w:gz')
            upload.seek(0)
            worker(intent, 'sign', upload, download)
            download.seek(0)
            candidate = work / 'signed'
            unpack_bundle(download, candidate)
        receipt = signed_receipt(prepared, candidate)
        candidate.rename(signed)
    return receipt


def signed_receipt(prepared, signed):
    plan = read(prepared / 'release-input.json')
    versions = {name: item['version'] for name, item in plan['packages'].items()}
    metadata = read(signed / 'signed-release.json')
    if (metadata.get('schemaVersion') not in (2, 3)
            or metadata.get('schemaVersion') != plan.get('schemaVersion', 2)
            or metadata['organizationKey'] != plan['organizationKey']
            or metadata['sourceCommit'] != plan['commit'] or metadata['versions'] != versions
            or metadata['packages'].keys() != versions.keys()):
        raise ValueError('The received signed bytes differ from the Worker01 receipt')
    expected = {f'{name}/{name}-{version}.tgz' for name, version in versions.items()}
    on_disk = {path.relative_to(signed).as_posix() for path in signed.rglob('*') if path.suffix.lower() == '.tgz'}
    if on_disk - expected:
        raise ValueError('Unused signed archives: ' + ', '.join(sorted(on_disk - expected)))
    if expected - on_disk:
        raise ValueError('Missing signed archives: ' + ', '.join(sorted(expected - on_disk)))
    for name, record in metadata['packages'].items():
        asset = f'{name}-{versions[name]}.tgz'
        if record['asset'] != asset:
            raise ValueError('Unexpected signed archive identity')
        verify_bytes((signed / name / asset).read_bytes(), record)
    return metadata


def stage(intent, signed, proof_path, trust, export):
    with tempfile.TemporaryDirectory(dir=export.parent) as directory:
        candidate = Path(directory) / 'export'
        candidate.mkdir()
        for entry in trust['packages']:
            name, version = entry['name'], entry['version']
            asset = f'{name}-{version}.tgz'
            shutil.copyfile(signed / name / asset, candidate / asset)
        with (candidate / 'origin-receipt.json').open('wb') as origin, proof_path.open('rb') as proof:
            worker(intent, 'origin', proof, origin)
        candidate.rename(export)


def timed(output, name, action):
    start = time.monotonic()
    outcome = 'failed'
    try:
        value = action()
        outcome = 'ok'
        return value
    finally:
        row = {'phase': name, 'seconds': round(time.monotonic() - start, 3), 'outcome': outcome}
        with (output / 'timings.jsonl').open('a', encoding='utf-8') as stream:
            stream.write(json.dumps(row) + '\n')
        print(json.dumps(row), flush=True)


def finish_catalog(before, candidate):
    digest = sha(candidate)
    if sha(CATALOG) != digest:
        if sha(CATALOG) != sha(before):
            raise ValueError('The checked-out catalog changed; preserve the verified candidate')
        temporary = CATALOG.with_name('.release-manifest-' + uuid.uuid4().hex + '.mjs')
        try:
            shutil.copyfile(candidate, temporary)
            os.replace(temporary, CATALOG)
        finally:
            temporary.unlink(missing_ok=True)
    return digest


def release(args, selection, output):
    start = time.monotonic()
    delivery_profile = getattr(args, 'delivery_profile', None)
    full_packages = sorted(set(getattr(args, 'full_package', ()) or ()))
    testable_packages = sorted(set(full_packages) | set(getattr(args, 'testable', ()) or ()))
    source_identity = {'commit': args.commit, 'selection': selection}
    if delivery_profile is not None or full_packages or testable_packages:
        source_identity['delivery'] = {'profile': delivery_profile, 'fullPackages': full_packages, 'testables': testable_packages}
    intent_file = output / 'release-intent.json'
    completed_file = output / 'release-receipt.json'
    before, prepared, signed = (output / name for name in ('catalog-before.mjs', 'prepared', 'signed'))
    local_proof = output / 'unity' / 'unity-trust-receipt.json'
    export, promotion, control = (output / name for name in ('origin', 'promotion', 'control'))
    candidate = promotion / 'release-manifest.mjs'
    if args.resume:
        intent = read(intent_file)
        if intent['source'] != source_identity or intent['baselineSha256'] != sha(before):
            raise ValueError('Resume the same reviewed output, commit and package selection')
        if completed_file.exists():
            report = read(completed_file)
            check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog_json(candidate))
            if report['catalogSha256'] != sha(candidate):
                raise ValueError('The completed catalog receipt differs')
            return report
    else:
        output.mkdir(parents=True, exist_ok=False)

    control_sources = {name: sha(SOURCE / name) for name in ('edge-router.mjs', 'wrangler.toml')}
    with release_lock() as lock:
        if not args.resume:
            def prepare():
                if git(REPOSITORY, 'remote', 'get-url', 'origin').decode().strip().removesuffix('.git') != \
                        'https://github.com/ZeroGameStudio-CN/zeroengine':
                    raise ValueError('Use the canonical public ZeroEngine checkout')
                git(REPOSITORY, 'fetch', 'origin', 'main')
                relative = SOURCE.relative_to(REPOSITORY).as_posix()
                names = ('release-manifest.mjs', 'edge-router.mjs', 'wrangler.toml')
                git(REPOSITORY, 'diff', '--quiet', 'origin/main', '--', *(f'{relative}/{name}' for name in names))
                worker_tools = {name: tool_digest(git(REPOSITORY, 'show', f'{WORKER_TOOLS_COMMIT}:{relative}/{name}'))
                                for name in TOOLS}
                shutil.copyfile(CATALOG, before)
                control.mkdir()
                shutil.copyfile(SOURCE / 'wrangler.toml', control / 'wrangler.toml')
                catalog = catalog_json(before)
                prepare_selected(REPOSITORY, args.commit, selection, ORGANIZATION, prepared, catalog['packages'],
                                 delivery_profile=delivery_profile, full_profile_packages=full_packages)
                audit_delivery(prepared, signed=None, testables=testable_packages,
                               catalog_packages=catalog['packages'],
                               output_file=output / 'delivery-audit-prepared.json')
                version = active_version(args.node, args.wrangler, control)
                # Pre-deploy readback may hit an older Worker before edge-router v3 field rollout;
                # post-activation check_public_index enforces strict_v3_provenance=True on the new Worker.
                check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog, strict_v3_provenance=False)
                plan_sha = sha(prepared / 'release-input.json')
                details = {'source': source_identity, 'run': uuid.uuid4().hex, 'baselineSha256': sha(before),
                           'controlSources': control_sources, 'workerTools': worker_tools,
                           'beforeVersion': version, 'planSha256': plan_sha,
                           'tag': f'ze-upm-{args.commit[:8]}-{plan_sha[:12]}'}
                dump(intent_file, details)
                return details

            intent = timed(output, 'prepare', prepare)

        if (sha(prepared / 'release-input.json') != intent['planSha256']
                or intent['controlSources'] != control_sources
                or sha(control / 'wrangler.toml') != control_sources['wrangler.toml']):
            raise ValueError('Prepared source or deployment configuration changed')
        if not signed.exists():
            signature = timed(output, 'sign', lambda: sign(intent, prepared, signed))
        else:
            signature = signed_receipt(prepared, signed)
        timed(output, 'delivery_audit', lambda: audit_delivery(
            prepared, signed=signed, testables=testable_packages,
            catalog_packages=catalog_json(before)['packages'],
            output_file=output / 'delivery-audit-signed.json',
        ))
        if not local_proof.exists():
            if local_proof.parent.exists():
                raise RuntimeError('Resolve the original isolated Unity attempt before retrying')
            timed(output, 'unity', lambda: verify(prepared, signed, local_proof.parent,
                                                 args.unity, args.editor, False, args.unity_seconds))
        trust = read(local_proof)
        require_trust(signature, trust)
        if not export.exists():
            timed(output, 'worker01', lambda: stage(intent, signed, local_proof, trust, export))

        promoted = promotion / 'promotion-receipt.json'
        if not promoted.exists():
            if promotion.exists():
                # Metadata assets and the GitHub tag are immutable. Reuse the
                # original origin and prepare an identical backup in a fresh folder.
                promotion.rename(output / ('partial-promotion-' + uuid.uuid4().hex))
            check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog_json(before), strict_v3_provenance=False)
            timed(output, 'github', lambda: prepare_backup(before, [export], intent['tag'], promotion, local_proof))
        original = promotion / 'edge-versioned'
        resumed = promotion / 'edge-resumed'
        activation = next((path for path in (resumed, original) if (path / 'activation-receipt.json').exists()), None)
        if activation:
            deployed = read(activation / 'activation-receipt.json')
            if active_version(args.node, args.wrangler, control) != deployed['activeVersion']:
                raise ValueError('The previously activated package release changed')
            check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog_json(candidate))
        else:
            if sha(CATALOG) != intent['baselineSha256']:
                raise ValueError('The checked-out registry catalog changed')
            retry = None
            if original.exists():
                if resumed.exists() or not (original / 'rollback-receipt.json').is_file():
                    raise RuntimeError('Inspect the original Cloudflare activation readback before retrying')
                retry = original
            if lock.poll() is not None:
                raise RuntimeError('The Worker01 release lock was lost')
            deployed = timed(output, 'activate', lambda: activate(promotion, before, args.node, args.wrangler,
                                                                  intent['beforeVersion'], resume=retry))
        digest = finish_catalog(before, candidate)
        report = {'commit': args.commit, 'packages': signature['versions'], 'githubRelease': read(promoted)['githubRelease'],
                  'workerVersion': deployed['activeVersion'], 'catalogSha256': digest, 'unityProof': str(local_proof)}
        try:
            worker(intent, 'clean', subprocess.DEVNULL, subprocess.DEVNULL)
        except (RuntimeError, subprocess.TimeoutExpired):
            report['workerStagingRetained'] = intent['run']
        report['seconds'] = round(time.monotonic() - start, 3)
        dump(completed_file, report)
        return report


def executable(parser, value, label):
    path = Path(value).expanduser()
    installed = path if path.is_file() else shutil.which(value)
    if not installed:
        parser.error(f'{label} is not installed or its path differs')
    return Path(installed).resolve()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--commit', help='Tested full commit reachable on public main')
    parser.add_argument('--package', action='append', default=[], metavar='NAME[=VERSION]')
    parser.add_argument('--delivery-profile', choices=sorted(DELIVERY_PROFILES),
                        help='Optional v3 delivery profile (full-v1 or consumer-v1)')
    parser.add_argument('--full-package', action='append', default=[], metavar='NAME',
                        help='Force full-v1 delivery (keep Tests/) for specific packages such as consumer testables')
    parser.add_argument('--testable', action='append', default=[], metavar='NAME',
                        help='Consumer testable package verified to retain complete Tests/ across prepared and reused packages')
    parser.add_argument('--output', type=Path, help='External release evidence directory')
    parser.add_argument('--project', type=Path, help='Check a consumer project using signed ZE archives')
    parser.add_argument('--editor', default=os.environ.get('ZE_RELEASE_EDITOR'))
    parser.add_argument('--wrangler', default=os.environ.get('ZE_RELEASE_WRANGLER'))
    parser.add_argument('--unity', default='unity')
    parser.add_argument('--node', default='node')
    parser.add_argument('--unity-seconds', type=int, default=300)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--check', action='store_true', help='Check local inputs without signing or publishing')
    mode.add_argument('--resume', action='store_true', help='Resume the original known release inputs and receipts')
    args = parser.parse_args()
    selection = {}
    for value in args.package:
        name, separator, version = value.partition('=')
        if not PACKAGE.fullmatch(name) or name in selection or (separator and not VERSION.fullmatch(version)):
            parser.error('Choose each public package once, with a complete optional version')
        selection[name] = version or None
    if args.full_package and not args.delivery_profile:
        parser.error('--full-package requires --delivery-profile')
    if (args.delivery_profile or args.full_package) and not selection:
        parser.error('--delivery-profile and --full-package require --package')
    for full_pkg in (*args.full_package, *args.testable):
        if not PACKAGE.fullmatch(full_pkg):
            parser.error('Invalid package name: ' + full_pkg)
    if args.commit or selection or not args.check:
        if not GIT_ID.fullmatch(args.commit or '') or not selection:
            parser.error('Provide both a full Git commit and at least one package')
    elif args.project is None:
        parser.error('Provide a package selection or a consumer project to check')
    if args.check and args.output:
        parser.error('--check reports to stdout')

    try:
        report = {'archives': check_consumer(args.project)} if args.project else {}
        if args.check:
            if selection:
                catalog_packages = catalog_json(CATALOG)['packages']
                resolved, pending = plan_selected(
                    REPOSITORY, args.commit, selection, ORGANIZATION, catalog_packages,
                    delivery_profile=args.delivery_profile, full_profile_packages=args.full_package,
                )
                testables = sorted(set(args.full_package) | set(args.testable))
                check_plan_testables(resolved, pending, testables, catalog_packages,
                                     delivery_profile=args.delivery_profile)
                report.update(commit=args.commit, packages=resolved, newVersions=len(pending))
                if args.delivery_profile is not None:
                    report['deliveryProfile'] = args.delivery_profile
                    report['fullPackages'] = sorted(set(args.full_package))
                if testables:
                    report['testables'] = testables
            print(json.dumps(report, ensure_ascii=False), flush=True)
            return
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        parser.error(str(error))

    if not args.output or not args.editor or not args.wrangler:
        parser.error('Provide an evidence directory, Unity Editor and Wrangler JavaScript entry point')
    for name in ('unity', 'editor', 'node', 'wrangler'):
        setattr(args, name, executable(parser, getattr(args, name), name))
    output = args.output.resolve()
    if output.is_relative_to(REPOSITORY) or any((path / 'Packages/manifest.json').is_file()
                                                for path in (output, *output.parents)):
        parser.error('Use scratch outside the repository and consumer Unity projects')
    print(json.dumps(release(args, selection, output), ensure_ascii=False), flush=True)


if __name__ == '__main__':
    main()
