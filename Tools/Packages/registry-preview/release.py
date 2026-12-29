"""Release a tested ZeroEngine package cohort with the existing ZE publisher."""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import importlib.util
import json
import os
import re
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import uuid

from activate_release import INDEX_LIMIT, active_version, activate, check_public_index, sha
from catalog_store import (
    KvApiBackend, LocalCasBackend, R2ApiBackend, WranglerKvBackend,
    commit_release_v4, flip_pointer_v4, load_cf_kv_credentials, load_hmac_key,
    read_current, read_package_metadata_batch, read_snapshot, stage_release_v4, stage_signed_blobs,
)
from github_backup_queue import check_admission_allowed, enqueue_backup
from prepare_pob_core import git
from publish_release import PUBLIC, dump, get, prepare_backup, verify_bytes
from sign_release import DELIVERY_PROFILES, GIT_ID, PACKAGE, VERSION, catalog_json, plan_selected, prepare_selected
from verify_release import (
    UNITY_LAUNCHERS, detect_editor_version, resolve_warm_slot, verify, verify_remote,
)
from worker_release import TOOLS, require_trust, tool_digest, unpack_bundle, write_bundle


SOURCE = Path(__file__).resolve().parent
REPOSITORY = SOURCE.parents[2]
CATALOG = SOURCE / 'release-manifest.mjs'
DEFAULT_DELIVERY_MATRIX = SOURCE / 'delivery-matrix.json'
ORGANIZATION = '16767998560366'
# The publisher runs the deployed immutable tool release. The controller's
# catalog and verification fixes can ship without updating the signer.
WORKER_TOOLS_COMMIT = '9ef6ef55b06479acd285eed8d7c9b16fddecb770'
SSH = ['ssh', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=10',
       '-o', 'ServerAliveInterval=5', '-o', 'ServerAliveCountMax=3', 'zgs-worker-linux-01']
_TIMING_LOCK = threading.Lock()


def read(path):
    return json.loads(path.read_bytes())


def atomic_dump(path: Path, value) -> None:
    """Atomically write JSON receipt/intent so crashes never leave half-written files."""
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(f'.{path.name}.{os.getpid()}.{uuid.uuid4().hex[:8]}.tmp')
    try:
        tmp.write_text(json.dumps(value, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)


def _archive_partial_promotion(output: Path, promotion: Path) -> None:
    if promotion.exists() and not (promotion / 'promotion-receipt.json').is_file():
        promotion.rename(output / ('partial-promotion-' + uuid.uuid4().hex))


def _validate_promotion_receipt(receipt: dict, before: Path, tag: str) -> dict:
    if not isinstance(receipt, dict) or not receipt.get('admissionReady'):
        raise ValueError('Existing promotion-receipt.json is not admissionReady')
    if receipt.get('previousCatalogSha256') != sha(before):
        raise ValueError('Existing promotion-receipt.json does not match baseline catalog SHA-256')
    gh_url = str(receipt.get('githubRelease') or '')
    if not gh_url.endswith('/' + tag):
        raise ValueError(f'Existing promotion-receipt.json tag differs from expected {tag}')
    return receipt


def _verify_public_kv_readback(entries: list[dict], *, public_base: str = PUBLIC, attempts: int = 4) -> bool:
    """Bounded cache-bypassing readback of one newly admitted version on the live edge."""
    if not entries or not public_base.startswith('https://'):
        return False
    probe = entries[0]
    name, ver, record = probe['name'], probe['version'], probe['record']
    url = f'{public_base.rstrip("/")}/{name}/{ver}'
    from publish_release import check_version
    for attempt in range(attempts):
        try:
            raw = get(url, 512 * 1024)
            doc = json.loads(raw.decode('utf-8'))
            check_version(name, ver, doc, record)
            return True
        except Exception:
            if attempt + 1 < attempts:
                time.sleep(min(1.5 * (attempt + 1), 4.0))
    return False


def resolve_delivery_matrix(
    matrix_path: Path | None,
    selection: dict[str, str | None],
    *,
    cli_profile: str | None = None,
    cli_full_packages=(),
    cli_testables=(),
) -> tuple[str | None, list[str], list[str]]:
    """Resolve effective delivery profile, full-v1 package list, and consumer testables."""
    full_pkgs = set(cli_full_packages or ())
    testables = set(cli_testables or ())
    profile = cli_profile
    if matrix_path is not None:
        doc = json.loads(Path(matrix_path).read_text(encoding='utf-8-sig'))
        if doc.get('schemaVersion') != 1:
            raise ValueError('Unsupported delivery-matrix.json schemaVersion')
        if profile is None:
            profile = doc.get('defaultProfile')
        if profile not in DELIVERY_PROFILES:
            raise ValueError(f'Unknown delivery profile in delivery-matrix: {profile}')
        for pkg in doc.get('fullProfilePackages') or ():
            if not PACKAGE.fullmatch(pkg):
                raise ValueError('Invalid package in delivery-matrix fullProfilePackages: ' + str(pkg))
            full_pkgs.add(pkg)
        for consumer_cfg in (doc.get('consumers') or {}).values():
            for pkg in (consumer_cfg or {}).get('testables') or ():
                if PACKAGE.fullmatch(pkg):
                    testables.add(pkg)
                    full_pkgs.add(pkg)
    if profile is not None:
        full_pkgs |= testables
    testables |= full_pkgs
    # Only enforce full-v1 overrides on packages in the selected closure or declared testables.
    return profile, sorted(full_pkgs), sorted(testables)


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
                          stderr=subprocess.DEVNULL,
                          creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0)) as session:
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
    result = subprocess.run([*SSH, command], stdin=stdin, stdout=stdout, stderr=subprocess.PIPE, timeout=600,
                            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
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
        with _TIMING_LOCK:
            with (output / 'timings.jsonl').open('a', encoding='utf-8') as stream:
                stream.write(json.dumps(row) + '\n')
            print(json.dumps(row), flush=True)


def run_post_sign_parallel(tasks: dict[str, callable], output: Path | None = None) -> dict:
    """Execute independent post-sign phases (delivery_audit || unity || r2_stage_blobs) in parallel."""
    if not tasks:
        return {}
    results = {}
    with ThreadPoolExecutor(max_workers=len(tasks)) as pool:
        futures = {
            name: pool.submit((lambda n=name, fn=fn: timed(output, n, fn) if output is not None else fn()))
            for name, fn in tasks.items()
        }
        first_error = None
        for name, fut in futures.items():
            try:
                results[name] = fut.result()
            except Exception as exc:
                if first_error is None:
                    first_error = exc
        if first_error is not None:
            raise first_error
    return results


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


def detect_default_storage(wrangler_toml: Path = SOURCE / 'wrangler.toml') -> str:
    """Detect active edge catalog binding from wrangler.toml so ordinary `release.py` calls stay aligned."""
    if not wrangler_toml.is_file():
        return 'embedded'
    text = wrangler_toml.read_text(encoding='utf-8')
    if re.search(r'binding\s*=\s*"ZE_CATALOG_R2"', text):
        return 'r2'
    if re.search(r'binding\s*=\s*"ZE_CATALOG_KV"', text):
        return 'kv'
    return 'embedded'


def _strip_cas_metadata(snapshot: dict) -> dict:
    """Project a Catalog v4 snapshot back to clean v3 release-manifest.mjs schema for offline checks & backup."""
    out = {
        'publicBase': snapshot['publicBase'],
        'updatedAt': snapshot.get('updatedAt', ''),
        'packages': {},
    }
    for name, pkg in snapshot.get('packages', {}).items():
        clean_pkg = {k: v for k, v in pkg.items() if k not in ('metaKey', 'metaSha256', 'versions')}
        clean_pkg['versions'] = {
            ver: {k: v for k, v in rec.items() if k not in ('blobKey', 'recordKey', 'recordSha256')}
            for ver, rec in pkg.get('versions', {}).items()
        }
        out['packages'][name] = clean_pkg
    return out


def _open_cas_backend(args, storage_mode: str):
    local_root = getattr(args, 'r2_local_root', None)
    if local_root is not None:
        return LocalCasBackend(Path(local_root).resolve())
    if storage_mode == 'kv':
        ns_id = (getattr(args, 'kv_namespace_id', None) or os.environ.get('ZE_KV_NAMESPACE_ID', '')).strip()
        if not ns_id:
            wrangler_toml = SOURCE / 'wrangler.toml'
            if wrangler_toml.is_file():
                m = re.search(r'binding\s*=\s*"ZE_CATALOG_KV"[\s\S]*?id\s*=\s*"([a-f0-9]{32})"', wrangler_toml.read_text(encoding='utf-8'))
                if m:
                    ns_id = m.group(1)
        creds = load_cf_kv_credentials(creds_file=getattr(args, 'cf_creds_file', None))
        if creds is not None and ns_id:
            return KvApiBackend(creds[0], ns_id, creds[1])
        return WranglerKvBackend(ns_id, args.node, args.wrangler)
    creds = load_cf_kv_credentials(creds_file=getattr(args, 'cf_creds_file', None))
    account_id = creds[0] if creds is not None else os.environ.get('CF_ACCOUNT_ID', '').strip()
    bucket = os.environ.get('ZE_R2_BUCKET', '').strip()
    api_token = creds[1] if creds is not None else os.environ.get('CF_API_TOKEN', '').strip()
    return R2ApiBackend(account_id, bucket, api_token)


def release(args, selection, output):
    start = time.monotonic()
    matrix_path = getattr(args, 'delivery_matrix', None)
    delivery_profile, full_packages, testable_packages = resolve_delivery_matrix(
        matrix_path,
        selection,
        cli_profile=getattr(args, 'delivery_profile', None),
        cli_full_packages=getattr(args, 'full_package', ()) or (),
        cli_testables=getattr(args, 'testable', ()) or (),
    )
    storage_mode = getattr(args, 'storage', None) or detect_default_storage()
    async_queue = getattr(args, 'async_github_backup', None)
    force_cold = bool(getattr(args, 'force_cold', False))
    warm_slot = None if force_cold else resolve_warm_slot(
        getattr(args, 'warm_slot', None), getattr(args, 'editor', None) or '',
    )

    if storage_mode == 'embedded' and detect_default_storage() != 'embedded':
        raise ValueError(
            f'wrangler.toml binds {detect_default_storage().upper()} Catalog v4; omit --storage or pass '
            f'--storage {detect_default_storage()} so release activation updates the live edge catalog'
        )
    if async_queue is not None:
        if storage_mode != 'r2':
            raise ValueError('--async-github-backup requires --storage r2 (Worker01 + R2 dual durability)')
        check_admission_allowed(Path(async_queue))

    source_identity = {'commit': args.commit, 'selection': selection}
    if delivery_profile is not None or full_packages or testable_packages:
        source_identity['delivery'] = {'profile': delivery_profile, 'fullPackages': full_packages, 'testables': testable_packages}
    if storage_mode != 'embedded':
        source_identity['storage'] = storage_mode
    intent_file = output / 'release-intent.json'
    completed_file = output / 'release-receipt.json'
    before, manifest_before, prepared, signed = (
        output / name for name in ('catalog-before.mjs', 'manifest-before.mjs', 'prepared', 'signed')
    )
    local_proof = output / 'unity' / 'unity-trust-receipt.json'
    export, promotion, control = (output / name for name in ('origin', 'promotion', 'control'))
    candidate = promotion / 'release-manifest.mjs'
    if args.resume:
        intent = read(intent_file)
        if intent['source'] != source_identity or intent['baselineSha256'] != sha(before):
            raise ValueError('Resume the same reviewed output, commit and package selection')
        if completed_file.exists():
            report = read(completed_file)
            if storage_mode == 'embedded':
                check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog_json(candidate))
                if report['catalogSha256'] != sha(candidate):
                    raise ValueError('The completed catalog receipt differs')
            return report
    else:
        output.mkdir(parents=True, exist_ok=False)

    control_sources = {name: sha(SOURCE / name) for name in ('edge-router.mjs', 'wrangler.toml')}
    cas_backend = _open_cas_backend(args, storage_mode) if storage_mode in ('r2', 'kv') else None
    cas_hmac_key = load_hmac_key(key_file=getattr(args, 'hmac_key_file', None))
    if storage_mode in ('r2', 'kv') and getattr(args, 'r2_local_root', None) is None and not cas_hmac_key:
        raise ValueError(
            f'Production {storage_mode.upper()} Catalog v4 requires CATALOG_HMAC_KEY '
            '(set ZE_CATALOG_HMAC_KEY, --hmac-key-file, or %LOCALAPPDATA%/ZgsZeRegistry/catalog-hmac.key); '
            'refusing to publish an unsigned current pointer'
        )

    prepared_current_state: tuple[dict | None, str | None] | None = None
    with release_lock() as lock:
        if not args.resume:
            def prepare():
                nonlocal prepared_current_state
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
                shutil.copyfile(CATALOG, manifest_before)
                control.mkdir()
                shutil.copyfile(SOURCE / 'wrangler.toml', control / 'wrangler.toml')
                cas_snapshot = None
                cas_baseline_root_sha = None
                cas_baseline_gen = None
                if storage_mode in ('r2', 'kv') and cas_backend is not None:
                    cas_ptr, cas_etag = read_current(cas_backend, hmac_key=cas_hmac_key)
                    prepared_current_state = (cas_ptr, cas_etag)
                    if cas_ptr is not None:
                        cas_baseline_root_sha = cas_ptr.get('rootSha256')
                        cas_baseline_gen = cas_ptr.get('generation')
                        cas_snapshot = read_snapshot(cas_backend, cas_ptr)
                        catalog = cas_snapshot
                        # Persist exact pre-commit CAS snapshot (stripped to v3 schema) as baseline catalog.
                        before.write_text('export default ' + json.dumps(_strip_cas_metadata(catalog), indent=2) + ';\n', encoding='utf-8')
                    else:
                        if getattr(args, 'r2_local_root', None) is None:
                            raise ValueError(f'Production {storage_mode.upper()} Catalog v4 current pointer is missing; run explicit migration/recovery before publishing')
                        catalog = catalog_json(before)
                else:
                    catalog = catalog_json(before)
                prepare_selected(REPOSITORY, args.commit, selection, ORGANIZATION, prepared, catalog['packages'],
                                 delivery_profile=delivery_profile, full_profile_packages=full_packages)
                if storage_mode in ('r2', 'kv') and cas_backend is not None:
                    if cas_snapshot is not None:
                        pending_names = sorted(read(prepared / 'release-input.json')['packages'].keys())
                        prev_docs = read_package_metadata_batch(
                            cas_backend, cas_snapshot, pending_names, public_base=PUBLIC,
                        )
                        prev_meta_map = {
                            pkg_name: dict(doc.get('versions') or {})
                            for pkg_name, doc in prev_docs.items()
                        }
                        atomic_dump(output / 'r2-previous-metadata.json', prev_meta_map)
                    else:
                        atomic_dump(output / 'r2-previous-metadata.json', {})
                audit_delivery(prepared, signed=None, testables=testable_packages,
                               catalog_packages=catalog['packages'],
                               output_file=output / 'delivery-audit-prepared.json')
                version = active_version(args.node, args.wrangler, control) if storage_mode == 'embedded' else f'{storage_mode}-cas'
                if storage_mode == 'embedded':
                    check_public_index(get(PUBLIC + '/-/all', INDEX_LIMIT), catalog, strict_v3_provenance=False)
                plan_sha = sha(prepared / 'release-input.json')
                details = {'source': source_identity, 'run': uuid.uuid4().hex, 'baselineSha256': sha(before),
                           'controlSources': control_sources, 'workerTools': worker_tools,
                           'beforeVersion': version, 'planSha256': plan_sha,
                           'tag': f'ze-upm-{args.commit[:8]}-{plan_sha[:12]}'}
                if cas_baseline_root_sha is not None:
                    details['baselineRootSha256'] = cas_baseline_root_sha
                    details['baselineGeneration'] = cas_baseline_gen
                atomic_dump(intent_file, details)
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

        before_catalog_packages = catalog_json(before)['packages']
        parallel_tasks: dict[str, callable] = {
            'delivery_audit': lambda: audit_delivery(
                prepared, signed=signed, testables=testable_packages,
                catalog_packages=before_catalog_packages,
                output_file=output / 'delivery-audit-signed.json',
            ),
        }
        if not local_proof.exists():
            if local_proof.parent.exists():
                raise RuntimeError('Resolve the original isolated Unity attempt before retrying')
            verify_host = (getattr(args, 'verify_host', None) or '').strip()
            if verify_host:
                pref_ver = detect_editor_version(args.editor) if getattr(args, 'editor', None) else None
                parallel_tasks['unity'] = lambda: verify_remote(
                    prepared, signed, local_proof.parent, verify_host,
                    verify_editor=getattr(args, 'verify_editor', None),
                    public=False, seconds=args.unity_seconds,
                    warm_slot_spec=getattr(args, 'warm_slot', 'auto'),
                    force_cold=force_cold,
                    catalog_path=before,
                    release_id=intent['run'],
                    launcher=getattr(args, 'unity_launcher', 'auto'),
                    preferred_editor_version=pref_ver,
                )
            else:
                parallel_tasks['unity'] = lambda: verify(
                    prepared, signed, local_proof.parent,
                    args.unity, args.editor, False, args.unity_seconds,
                    warm_slot=warm_slot, force_cold=force_cold,
                    catalog_packages=before_catalog_packages, release_id=intent['run'],
                    launcher=getattr(args, 'unity_launcher', 'auto'),
                )
        if storage_mode == 'r2' and cas_backend is not None:
            parallel_tasks['r2_stage_blobs'] = lambda: stage_signed_blobs(cas_backend, signed, signature)
        run_post_sign_parallel(parallel_tasks, output=output)

        trust = read(local_proof)
        require_trust(signature, trust)
        if not export.exists():
            timed(output, 'worker01', lambda: stage(intent, signed, local_proof, trust, export))

        if storage_mode in ('r2', 'kv'):
            origin_receipt = read(export / 'origin-receipt.json')
            if lock.poll() is not None:
                raise RuntimeError('The Worker01 release lock was lost')
            prev_meta_path = output / 'r2-previous-metadata.json'
            prev_meta_obj = read(prev_meta_path) if prev_meta_path.is_file() else {}
            github_base = f"https://github.com/ZeroGameStudio-CN/zeroengine/releases/download/{intent['tag']}/"
            backup_report = None
            cas_commit_receipt = output / 'r2-commit-receipt.json'
            cas_commit_intent = output / 'kv-commit-intent.json'
            expected_base_root = intent.get('baselineRootSha256')

            # Idempotent crash recovery: if a pre-flip commit intent exists and live `current`
            # already matches our exact run + rootSha256, materialize the commit receipt safely.
            if not cas_commit_receipt.is_file() and cas_commit_intent.is_file():
                saved_intent = read(cas_commit_intent)
                saved_ptr = saved_intent.get('pointer') or {}
                live_ptr, _ = read_current(cas_backend, hmac_key=cas_hmac_key)
                if (live_ptr is not None
                        and live_ptr.get('releaseId') == intent['run']
                        and live_ptr.get('rootSha256') == saved_ptr.get('rootSha256')):
                    atomic_dump(cas_commit_receipt, saved_ptr)

            # Fail closed on --resume if another release advanced live `current` since prepare()!
            if args.resume and not cas_commit_receipt.is_file() and expected_base_root is not None:
                live_ptr, live_etag = read_current(cas_backend, hmac_key=cas_hmac_key)
                if live_ptr is None or live_ptr.get('rootSha256') != expected_base_root:
                    raise ValueError(
                        f'{storage_mode.upper()} Catalog v4 baseline drifted since prepare() '
                        f'(expected {expected_base_root}, live {live_ptr.get("rootSha256") if live_ptr else None}); '
                        'start a fresh release from the latest catalog'
                    )
                prepared_current_state = (live_ptr, live_etag)

            public_verified = None
            if storage_mode == 'kv':
                # KV stores metadata/indexes only; overlap immutable KV object staging with GitHub
                # backup upload, and flip the single `current` pointer ONLY after BOTH succeed!
                promoted = promotion / 'promotion-receipt.json'
                if cas_commit_receipt.is_file():
                    if not promoted.exists():
                        _archive_partial_promotion(output, promotion)
                        timed(output, 'github', lambda: prepare_backup(
                            before, [export], intent['tag'], promotion, local_proof,
                            previous_metadata=prev_meta_obj,
                        ))
                    backup_report = _validate_promotion_receipt(read(promoted), before, intent['tag'])
                    pointer = read(cas_commit_receipt)
                    live_ptr, _ = read_current(cas_backend, hmac_key=cas_hmac_key)
                    if (live_ptr is None
                            or live_ptr.get('rootSha256') != pointer.get('rootSha256')
                            or live_ptr.get('releaseId') != intent['run']):
                        raise ValueError('Resumed KV Catalog v4 commit receipt no longer matches active pointer')
                else:
                    # Do NOT pass unverified prepare-time prev_meta_obj into stage_release_v4;
                    # cas_backend._cache + LocalSha256Cache provide 0ms SHA-256-verified metadata hits.
                    publish_tasks: dict[str, callable] = {
                        'kv_stage': lambda: stage_release_v4(
                            cas_backend,
                            entries=origin_receipt['entries'],
                            release_id=intent['run'],
                            signed_root=None,
                            public_base=PUBLIC,
                            hmac_key=cas_hmac_key,
                            store_blobs=False,
                            github_base=github_base,
                            known_current=prepared_current_state,
                        ),
                    }
                    if not promoted.exists():
                        _archive_partial_promotion(output, promotion)
                        publish_tasks['github'] = lambda: prepare_backup(
                            before, [export], intent['tag'], promotion, local_proof,
                            previous_metadata=prev_meta_obj,
                        )
                    publish_results = run_post_sign_parallel(publish_tasks, output=output)
                    backup_report = _validate_promotion_receipt(read(promoted), before, intent['tag'])
                    if lock.poll() is not None:
                        raise RuntimeError('The Worker01 release lock was lost')
                    staged_v4 = publish_results['kv_stage']
                    atomic_dump(cas_commit_intent, {
                        'run': intent['run'],
                        'tag': intent['tag'],
                        'baselineRootSha256': expected_base_root,
                        'pointer': staged_v4['pointer'],
                    })
                    pointer = timed(output, 'kv_commit', lambda: flip_pointer_v4(cas_backend, staged_v4))
                    atomic_dump(cas_commit_receipt, pointer)
                if getattr(args, 'r2_local_root', None) is None:
                    public_verified = timed(output, 'public_verify', lambda: _verify_public_kv_readback(origin_receipt['entries']))
            else:
                if cas_commit_receipt.is_file():
                    pointer = read(cas_commit_receipt)
                    live_ptr, _ = read_current(cas_backend, hmac_key=cas_hmac_key)
                    if (live_ptr is None
                            or live_ptr.get('rootSha256') != pointer.get('rootSha256')
                            or live_ptr.get('releaseId') != intent['run']):
                        raise ValueError(f'Resumed {storage_mode.upper()} Catalog v4 commit receipt no longer matches active pointer')
                else:
                    staged_r2 = stage_release_v4(
                        cas_backend,
                        entries=origin_receipt['entries'],
                        release_id=intent['run'],
                        signed_root=signed,
                        public_base=PUBLIC,
                        hmac_key=cas_hmac_key,
                        store_blobs=True,
                        github_base=github_base,
                        known_current=prepared_current_state,
                    )
                    atomic_dump(cas_commit_intent, {
                        'run': intent['run'],
                        'tag': intent['tag'],
                        'baselineRootSha256': expected_base_root,
                        'pointer': staged_r2['pointer'],
                    })
                    pointer = timed(output, f'{storage_mode}_commit', lambda: flip_pointer_v4(cas_backend, staged_r2))
                    atomic_dump(cas_commit_receipt, pointer)
                if async_queue is not None:
                    backup_report = timed(output, 'github_enqueue', lambda: enqueue_backup(
                        Path(async_queue),
                        release_id=intent['run'],
                        tag=intent['tag'],
                        commit=args.commit,
                        catalog_before_path=before,
                        export_dirs=[export],
                        trust_path=local_proof,
                        output_dir=promotion,
                        previous_metadata_path=prev_meta_path if prev_meta_path.is_file() else None,
                    ))
                else:
                    promoted = promotion / 'promotion-receipt.json'
                    if not promoted.exists():
                        _archive_partial_promotion(output, promotion)
                        timed(output, 'github', lambda: prepare_backup(
                            before, [export], intent['tag'], promotion, local_proof,
                            previous_metadata=prev_meta_obj,
                        ))
                    backup_report = _validate_promotion_receipt(read(promoted), before, intent['tag'])
            digest = None
            mirror_synced = False
            mirror_error = None
            if storage_mode == 'kv' and candidate.is_file() and manifest_before.is_file():
                try:
                    digest = finish_catalog(manifest_before, candidate)
                    mirror_synced = True
                except ValueError as exc:
                    digest = None
                    mirror_error = str(exc)
            report = {
                'commit': args.commit,
                'packages': signature['versions'],
                'storage': storage_mode,
                'catalogPointer': pointer,
                'githubBackup': backup_report,
                'unityProof': str(local_proof),
                'mirrorSynced': mirror_synced,
            }
            if public_verified is not None:
                report['publicVerified'] = public_verified
            if mirror_error is not None:
                report['mirrorError'] = mirror_error
            if digest is not None:
                report['catalogSha256'] = digest
        else:
            promoted = promotion / 'promotion-receipt.json'
            if not promoted.exists():
                if promotion.exists():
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
        atomic_dump(completed_file, report)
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
    parser.add_argument('--delivery-matrix', type=Path,
                        help='Path to delivery-matrix.json (defaults profile to consumer-v1 with full-v1 overrides)')
    parser.add_argument('--full-package', action='append', default=[], metavar='NAME',
                        help='Force full-v1 delivery (keep Tests/) for specific packages such as consumer testables')
    parser.add_argument('--testable', action='append', default=[], metavar='NAME',
                        help='Consumer testable package verified to retain complete Tests/ across prepared and reused packages')
    parser.add_argument('--storage', choices=('embedded', 'r2', 'kv'), default=None,
                        help='Catalog activation storage mode (auto-detects kv/r2/embedded from wrangler.toml when omitted)')
    parser.add_argument('--kv-namespace-id',
                        help='Cloudflare Workers KV namespace ID for --storage kv (auto-detected from wrangler.toml when omitted)')
    parser.add_argument('--hmac-key-file', type=Path,
                        help='Optional path to local CATALOG_HMAC_KEY file (falls back to ZE_CATALOG_HMAC_KEY, %%LOCALAPPDATA%%/ZgsZeRegistry/catalog-hmac.key, ~/.config/zgs-ze-registry/catalog-hmac.key, or /etc/zgs-ze-upm-preview/catalog-hmac.key)')
    parser.add_argument('--cf-creds-file', type=Path,
                        help='Optional path to Cloudflare KV API credentials JSON (falls back to CF_ACCOUNT_ID+CF_API_TOKEN, ZE_CF_KV_CREDS_FILE, or local cf-kv-api.json)')
    parser.add_argument('--r2-local-root', type=Path,
                        help='Swap only the CAS storage backend to a local directory (WARNING: still uses live Worker01/GitHub unless mocked; for isolated CAS testing prefer catalog_store.py / unit tests)')
    parser.add_argument('--async-github-backup', type=Path,
                        help='Durable async GitHub backup queue directory (requires --storage r2)')
    parser.add_argument('--warm-slot', default=os.environ.get('ZE_RELEASE_WARM_SLOT', 'auto'),
                        help='Warm Unity sign-verify slot: "auto" (default, dynamically keyed by detected Editor version under local cache), "none" (cold), or an explicit path; auto-falls back to cold on high-risk or error')
    parser.add_argument('--force-cold', action='store_true',
                        help='Force cold isolated Unity verification even when --warm-slot is configured')
    parser.add_argument('--output', type=Path, help='External release evidence directory')
    parser.add_argument('--project', type=Path, help='Check a consumer project using signed ZE archives')
    parser.add_argument('--editor', default=os.environ.get('ZE_RELEASE_EDITOR'))
    parser.add_argument('--verify-host', default=os.environ.get('ZE_RELEASE_VERIFY_HOST'),
                        help='Optional remote SSH host (e.g. zgs-dev-macos-01) for off-box Unity signature verification')
    parser.add_argument('--verify-editor', default=os.environ.get('ZE_RELEASE_VERIFY_EDITOR'),
                        help='Optional Unity Editor path on --verify-host (auto-discovered when omitted)')
    parser.add_argument('--wrangler', default=os.environ.get('ZE_RELEASE_WRANGLER'))
    parser.add_argument('--unity', default='unity')
    parser.add_argument('--unity-launcher', choices=UNITY_LAUNCHERS,
                        default=os.environ.get('ZE_RELEASE_UNITY_LAUNCHER', 'auto'),
                        help='Unity verification launcher: auto (direct Editor batchmode with CLI fallback), direct, or cli')
    parser.add_argument('--node', default='node')
    parser.add_argument('--unity-seconds', type=int, default=300)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--check', action='store_true', help='Check local inputs without signing or publishing')
    mode.add_argument('--resume', action='store_true', help='Resume the original known release inputs and receipts')
    args = parser.parse_args()
    args.storage = args.storage or detect_default_storage()
    selection = {}
    for value in args.package:
        name, separator, version = value.partition('=')
        if not PACKAGE.fullmatch(name) or name in selection or (separator and not VERSION.fullmatch(version)):
            parser.error('Choose each public package once, with a complete optional version')
        selection[name] = version or None
    if args.full_package and not (args.delivery_profile or args.delivery_matrix):
        parser.error('--full-package requires --delivery-profile or --delivery-matrix')
    if (args.delivery_profile or args.full_package or args.delivery_matrix) and not selection:
        parser.error('--delivery-profile, --delivery-matrix and --full-package require --package')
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
                eff_profile, eff_full, eff_testables = resolve_delivery_matrix(
                    args.delivery_matrix, selection,
                    cli_profile=args.delivery_profile,
                    cli_full_packages=args.full_package,
                    cli_testables=args.testable,
                )
                catalog_packages = catalog_json(CATALOG)['packages']
                resolved, pending = plan_selected(
                    REPOSITORY, args.commit, selection, ORGANIZATION, catalog_packages,
                    delivery_profile=eff_profile, full_profile_packages=eff_full,
                )
                check_plan_testables(resolved, pending, eff_testables, catalog_packages,
                                     delivery_profile=eff_profile)
                report.update(commit=args.commit, packages=resolved, newVersions=len(pending))
                if eff_profile is not None:
                    report['deliveryProfile'] = eff_profile
                    report['fullPackages'] = eff_full
                if eff_testables:
                    report['testables'] = eff_testables
            print(json.dumps(report, ensure_ascii=False), flush=True)
            return
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        parser.error(str(error))

    has_kv_api_creds = load_cf_kv_credentials(creds_file=args.cf_creds_file) is not None
    need_wrangler = args.storage == 'embedded' or (
        args.storage == 'kv' and args.r2_local_root is None and not has_kv_api_creds
    )
    use_remote_verify = bool((args.verify_host or '').strip())
    if not args.output or (not use_remote_verify and not args.editor) or (need_wrangler and not args.wrangler):
        parser.error('Provide an evidence directory, Unity Editor (or --verify-host) and Wrangler JavaScript entry point')
    required_tools = [] if use_remote_verify else ['editor']
    if not use_remote_verify and args.unity_launcher == 'cli':
        required_tools.append('unity')
    if need_wrangler:
        required_tools.extend(('node', 'wrangler'))
    for name in required_tools:
        setattr(args, name, executable(parser, getattr(args, name), name))
    if use_remote_verify and args.editor:
        cand_ed = Path(args.editor).expanduser()
        args.editor = cand_ed.resolve() if cand_ed.is_file() else cand_ed
    if not use_remote_verify and args.unity_launcher != 'cli':
        if args.unity:
            cand = Path(args.unity).expanduser()
            found = cand if cand.is_file() else shutil.which(str(args.unity))
            args.unity = Path(found).resolve() if found else None
        else:
            args.unity = None
    output = args.output.resolve()
    if output.is_relative_to(REPOSITORY) or any((path / 'Packages/manifest.json').is_file()
                                                for path in (output, *output.parents)):
        parser.error('Use scratch outside the repository and consumer Unity projects')
    print(json.dumps(release(args, selection, output), ensure_ascii=False), flush=True)


if __name__ == '__main__':
    main()
