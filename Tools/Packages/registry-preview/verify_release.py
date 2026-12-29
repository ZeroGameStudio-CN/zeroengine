"""Have Unity Editor verify the exact signed release cohort (warm slot with cold fallback)."""
from __future__ import annotations

import argparse
import base64
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import secrets
import shutil
import signal
import subprocess
import sys
import tarfile
import time

from publish_release import PUBLIC, dump, get, verify_bytes
from sign_release import ATTESTATION, catalog_json, run

AGENT = 'com.zerogamestudio.zeroengine.ai-support'
UNKNOWN_EDITOR_VERSION = 'unknown'
EDITOR_VERSION_RE = re.compile(r'^\d+\.\d+\.\d+[a-z]\d+(?:c\d+)?$')
SHA256_RE = re.compile(r'^[a-f0-9]{64}$')
STRUCTURAL_SUFFIXES = frozenset({'.asmdef', '.asmref', '.dll', '.so', '.dylib', '.a', '.bundle', '.rsp', '.def'})
UNITY_LAUNCHERS = ('auto', 'direct', 'cli')
SSH_HOST_RE = re.compile(r'^[A-Za-z0-9][A-Za-z0-9._@-]{0,127}$')
REQUEST_NONCE_RE = re.compile(r'^[a-f0-9]{16,64}$')
_REMOTE_VERIFY_TOOLS = (
    'verify_release.py',
    'publish_release.py',
    'sign_release.py',
    'VerifyReleaseSignatures.cs',
)
_COMPILE_OR_VERIFY_ERROR_RE = re.compile(
    r'(?:error CS\d{4}:|Compilation failed:|Scripts have compiler errors|executeMethod method VerifyReleaseSignatures\.|at VerifyReleaseSignatures\.)',
    re.I,
)
_LICENSE_OR_AUTH_ERROR_RE = re.compile(
    r'(?:No valid Unity Editor license|License check failed|Failed to activate|Entitlement.*failed|'
    r'(?:invalid|expired|missing|failed[^\r\n]{0,40})\s+access.?token|access.?token[^\r\n]{0,40}(?:invalid|expired|missing|failed)|'
    r'Error connecting to[^\r\n]{0,40}Licensing|sign in to Unity)',
    re.I,
)
_STRIPPED_CHILD_ENV_VARS = (
    'HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'http_proxy', 'https_proxy', 'all_proxy',
    'CF_API_TOKEN', 'CF_ACCOUNT_ID', 'ZE_CATALOG_HMAC_KEY', 'GH_TOKEN', 'GITHUB_TOKEN',
)
_RESETTABLE_WARM_COLD_PREFIXES = (
    'untracked-warm-slot-residue',
    'corrupt-warm-slot-state',
    'editor-version-changed',
    'structural-asmdef-or-plugin-changed:',
)


def detect_editor_version(editor):
    override = os.environ.get('ZE_RELEASE_EDITOR_VERSION', '').strip()
    if override and EDITOR_VERSION_RE.fullmatch(override):
        return override
    editor_path = Path(editor)
    candidates = [editor_path]
    try:
        resolved = editor_path.resolve()
        if resolved != editor_path:
            candidates.append(resolved)
    except OSError:
        pass
    for candidate in candidates:
        for part in reversed(candidate.parts):
            if EDITOR_VERSION_RE.fullmatch(part):
                return part
    # Dynamic fallback for non-standard macOS Info.plist installs
    info_plist = editor_path.parent.parent / 'Info.plist' if len(editor_path.parts) >= 3 else None
    if info_plist is not None and info_plist.is_file():
        try:
            m = re.search(r'<key>CFBundleVersion</key>\s*<string>([^<]+)</string>', info_plist.read_text(encoding='utf-8', errors='ignore'))
            if m and EDITOR_VERSION_RE.fullmatch(m.group(1).strip()):
                return m.group(1).strip()
        except OSError:
            pass
    return UNKNOWN_EDITOR_VERSION


def _default_registry_cache_root() -> Path:
    if os.name == 'nt':
        local_app = os.environ.get('LOCALAPPDATA', '').strip()
        if local_app:
            return Path(local_app) / 'ZgsZeRegistry'
        try:
            import ctypes
            buf = ctypes.create_unicode_buffer(32768)
            if not ctypes.windll.shell32.SHGetFolderPathW(None, 0x1C, None, 0, buf) and buf.value:
                return Path(buf.value) / 'ZgsZeRegistry'
        except Exception:
            pass
        return Path.home() / 'AppData' / 'Local' / 'ZgsZeRegistry'
    xdg_cache = os.environ.get('XDG_CACHE_HOME', '').strip()
    if xdg_cache:
        return Path(xdg_cache) / 'zgs-ze-registry'
    return Path.home() / '.cache' / 'zgs-ze-registry'


def default_blob_cache_dir(*, cache_root: Path | None = None) -> Path | None:
    """Shared content-addressed tarball cache (<root>/blobs/sha256/<sha256>) used by publisher & consumers."""
    override = os.environ.get('ZE_BLOB_CACHE_DIR', '').strip()
    if override:
        if override.lower() in ('none', 'off', 'false', '0'):
            return None
        return Path(override).expanduser().resolve()
    shared_root = os.environ.get('ZGS_ZE_ARTIFACT_CACHE', '').strip()
    if shared_root:
        if shared_root.lower() in ('none', 'off', 'false', '0'):
            return None
        return Path(shared_root).expanduser().resolve() / 'blobs' / 'sha256'
    base = Path(cache_root).resolve() if cache_root is not None else _default_registry_cache_root()
    return base / 'blobs' / 'sha256'


def _structural_dependencies(deps: dict | None) -> dict[str, str]:
    """Normalize internal ZE version bumps while preserving dependency-graph edges and non-ZE pins.

    Adding or removing any package dependency, or bumping any non-ZE dependency (`com.unity.*`,
    third-party), still changes this signature and triggers cold isolation. Routine ZE cohort
    version bumps across the same dependency edge set stay eligible for the warm sign-verify slot.
    """
    if not isinstance(deps, dict):
        return {}
    out: dict[str, str] = {}
    for key, val in sorted(deps.items()):
        if not isinstance(key, str):
            continue
        out[key] = '*' if key.startswith('com.zerogamestudio.') else str(val or '')
    return out


def _ensure_reused_tarball_cached(dep_name: str, dep_rec: dict, blob_cache: Path | None, *, dst_path: Path | None = None) -> Path | None:
    """Ensure a verified reused dependency tarball exists on disk (blob_cache and/or dst_path) without holding all blobs in RAM."""
    sha = str(dep_rec.get('sha256') or '').lower()
    cache_path = (blob_cache / sha) if (blob_cache is not None and SHA256_RE.fullmatch(sha)) else None
    if cache_path is not None and cache_path.is_file():
        try:
            cached = cache_path.read_bytes()
            verify_bytes(cached, dep_rec)
            if dst_path is not None:
                dst_path.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(cache_path, dst_path)
                return dst_path
            return cache_path
        except (OSError, ValueError):
            try:
                cache_path.unlink(missing_ok=True)
            except OSError:
                pass
    raw_bytes = get(f'{PUBLIC}/{dep_name}/-/{dep_rec["asset"]}', dep_rec['bytes'])
    verify_bytes(raw_bytes, dep_rec)
    if cache_path is not None:
        try:
            cache_path.parent.mkdir(parents=True, exist_ok=True)
            tmp = cache_path.with_name(f'.{sha}.{os.getpid()}.{secrets.token_hex(4)}.tmp')
            try:
                tmp.write_bytes(raw_bytes)
                os.replace(tmp, cache_path)
            finally:
                tmp.unlink(missing_ok=True)
        except OSError:
            pass
    if dst_path is not None:
        dst_path.parent.mkdir(parents=True, exist_ok=True)
        dst_path.write_bytes(raw_bytes)
        return dst_path
    return cache_path


def _read_or_fetch_reused_tarball(dep_name: str, dep_rec: dict, blob_cache: Path | None) -> bytes:
    path = _ensure_reused_tarball_cached(dep_name, dep_rec, blob_cache)
    if path is not None and path.is_file():
        return path.read_bytes()
    raw_bytes = get(f'{PUBLIC}/{dep_name}/-/{dep_rec["asset"]}', dep_rec['bytes'])
    verify_bytes(raw_bytes, dep_rec)
    return raw_bytes


def _cache_verified_archive(archive_path: Path, record: dict, blob_cache: Path | None) -> None:
    if blob_cache is None:
        return
    sha = str(record.get('sha256') or '').lower()
    if not SHA256_RE.fullmatch(sha):
        return
    cache_path = blob_cache / sha
    if cache_path.is_file():
        return
    try:
        raw = archive_path.read_bytes()
        verify_bytes(raw, record)
        cache_path.parent.mkdir(parents=True, exist_ok=True)
        tmp = cache_path.with_name(f'.{sha}.{os.getpid()}.{secrets.token_hex(4)}.tmp')
        try:
            tmp.write_bytes(raw)
            os.replace(tmp, cache_path)
        finally:
            tmp.unlink(missing_ok=True)
    except (OSError, ValueError):
        pass


def default_warm_slot_dir(editor: Path | str, *, cache_root: Path | None = None) -> Path | None:
    """Derive a zero-hardcoding warm sign-verify slot keyed by the active Unity Editor version."""
    ver = detect_editor_version(editor)
    if not ver or ver == UNKNOWN_EDITOR_VERSION:
        return None
    base = Path(cache_root).resolve() if cache_root is not None else _default_registry_cache_root()
    safe_ver = re.sub(r'[^A-Za-z0-9._-]+', '-', ver).strip('-')
    if not safe_ver:
        return None
    return base / 'warm-slots' / f'unity-{safe_ver}'


def resolve_warm_slot(
    raw_spec: str | Path | None,
    editor: Path | str,
    *,
    cache_root: Path | None = None,
) -> Path | None:
    """Resolve `--warm-slot` (`auto`, `none`, or an explicit path) without hardcoded versions or drives."""
    if raw_spec is None:
        return None
    text = str(raw_spec).strip()
    if not text or text.lower() in ('none', 'off', 'false', 'cold'):
        return None
    if text.lower() == 'auto':
        return default_warm_slot_dir(editor, cache_root=cache_root)
    return Path(text).expanduser().resolve()


def delivered_tree_digest(archive_path: Path) -> str:
    """Compute the deterministic installed-tree SHA-256 matching VerifyReleaseSignatures.cs."""
    files: dict[str, bytes] = {}
    with tarfile.open(archive_path, 'r:*') as archive:
        for member in archive.getmembers():
            path = PurePosixPath(member.name)
            if path.is_absolute() or '..' in path.parts or not path.parts or path.parts[0] != 'package':
                raise ValueError('Unexpected archive path: ' + member.name)
            if member.isdir():
                continue
            if not member.isfile():
                raise ValueError('Archive links and special files are not admitted: ' + member.name)
            rel = PurePosixPath(*path.parts[1:]).as_posix()
            if rel == ATTESTATION:
                continue
            files[rel] = archive.extractfile(member).read()
    digest = hashlib.sha256()
    for name in sorted(files):
        digest.update(name.encode('utf-8') + b'\0' + hashlib.sha256(files[name]).digest())
    return digest.hexdigest()


def structural_archive_digest(archive_path: Path) -> str:
    """Hash structural files (.asmdef/.asmref/native plugins + structural package.json fields only).

    Intentionally excludes volatile `version` and `zgsPilot` fields from `package.json` so routine
    patch/minor releases hit the warm sign-verify slot while dependency/Unity/asmdef/plugin changes
    automatically trigger cold isolation.
    """
    files: dict[str, bytes] = {}
    with tarfile.open(archive_path, 'r:*') as archive:
        for member in archive.getmembers():
            if not member.isfile():
                continue
            path = PurePosixPath(member.name)
            if not path.parts or path.parts[0] != 'package':
                continue
            rel = PurePosixPath(*path.parts[1:]).as_posix()
            suffix = PurePosixPath(rel).suffix.lower()
            if rel == 'package.json':
                raw_meta = json.loads(archive.extractfile(member).read().decode('utf-8-sig'))
                structural_meta = {
                    k: (_structural_dependencies(raw_meta.get(k)) if k == 'dependencies' else raw_meta.get(k))
                    for k in ('name', 'unity', 'unityRelease', 'dependencies', 'samples', 'hideInEditor')
                    if k in raw_meta
                }
                files[rel] = json.dumps(structural_meta, sort_keys=True, separators=(',', ':')).encode('utf-8')
            elif suffix in STRUCTURAL_SUFFIXES:
                files[rel] = archive.extractfile(member).read()
    digest = hashlib.sha256()
    for name in sorted(files):
        digest.update(name.encode('utf-8') + b'\0' + hashlib.sha256(files[name]).digest())
    return digest.hexdigest()


def _latest_catalog_record(catalog_packages: dict | None, name: str) -> dict | None:
    if not catalog_packages or name not in catalog_packages:
        return None
    versions = catalog_packages[name].get('versions') or {}
    if not versions:
        return None
    tags = catalog_packages[name].get('tags') or {}
    preferred = tags.get('latest') or tags.get('preview') or list(versions)[-1]
    return versions.get(preferred) or list(versions.values())[-1]


def classify_verification_mode(
    plan: dict,
    signed_release: dict,
    signed_root: Path,
    *,
    warm_slot: Path | None,
    public: bool = False,
    force_cold: bool = False,
    catalog_packages: dict | None = None,
    editor_version: str = UNKNOWN_EDITOR_VERSION,
) -> tuple[str, list[str], dict[str, str]]:
    """Decide warm vs cold Unity signature verification using a fail-closed high-risk matrix."""
    structural_hashes: dict[str, str] = {}
    if not public:
        for name, record in sorted(signed_release.get('packages', {}).items()):
            archive = signed_root / name / record['asset']
            if archive.is_file():
                structural_hashes[name] = structural_archive_digest(archive)
        # Also include structural digests of reused ZE dependencies already verified in blob cache
        # (catches cross-host upstream .asmdef/plugin/non-ZE-pin changes in reused dependencies!).
        if catalog_packages:
            blob_cache = default_blob_cache_dir()
            for dep_name, dep_ver in sorted((plan.get('resolved') or {}).items()):
                if dep_name in structural_hashes or not str(dep_name).startswith('com.zerogamestudio.'):
                    continue
                dep_rec = ((catalog_packages.get(dep_name) or {}).get('versions') or {}).get(dep_ver)
                if not dep_rec or not dep_rec.get('sha256') or not dep_rec.get('bytes') or not dep_rec.get('asset'):
                    continue
                sha = str(dep_rec['sha256']).lower()
                cached_p = (blob_cache / sha) if (blob_cache is not None and SHA256_RE.fullmatch(sha)) else None
                if cached_p is not None and cached_p.is_file():
                    try:
                        verify_bytes(cached_p.read_bytes(), dep_rec)
                        structural_hashes[dep_name] = structural_archive_digest(cached_p)
                    except (OSError, ValueError):
                        pass

    reasons: list[str] = []
    if force_cold:
        reasons.append('forced-cold')
    if public:
        reasons.append('public-registry-cold-required')
    if warm_slot is None:
        reasons.append('no-warm-slot')
    if not editor_version or editor_version == UNKNOWN_EDITOR_VERSION:
        reasons.append('unknown-editor-version')
    if reasons:
        return 'cold', reasons, structural_hashes

    pkg_names = sorted(signed_release.get('packages', {}).keys())
    if AGENT in pkg_names:
        reasons.append('agent-or-tool-package')

    state_file = warm_slot / 'warm-slot-state.json'
    slot_state = {}
    if state_file.is_file():
        try:
            slot_state = json.loads(state_file.read_text(encoding='utf-8-sig'))
        except (OSError, ValueError):
            reasons.append('corrupt-warm-slot-state')
    elif (warm_slot / 'Project').exists():
        # Untracked/dirty warm slot residue without a valid state receipt must fall back to cold isolation.
        reasons.append('untracked-warm-slot-residue')
    if slot_state and slot_state.get('editorVersion') and slot_state['editorVersion'] != editor_version:
        reasons.append('editor-version-changed')
    prev_structural = slot_state.get('structuralHashes') if isinstance(slot_state.get('structuralHashes'), dict) else {}

    for name in pkg_names:
        plan_item = (plan.get('packages') or {}).get(name) or {}
        if catalog_packages is not None:
            if name not in catalog_packages:
                reasons.append(f'new-package:{name}')
            else:
                prev_rec = _latest_catalog_record(catalog_packages, name)
                if prev_rec is not None:
                    if _structural_dependencies(prev_rec.get('dependencies')) != _structural_dependencies(plan_item.get('dependencies')):
                        reasons.append(f'dependency-graph-changed:{name}')
                    if plan_item.get('deliveryProfile') and prev_rec.get('deliveryProfile') != plan_item.get('deliveryProfile'):
                        reasons.append(f'delivery-profile-changed:{name}')
        if name in prev_structural and name in structural_hashes and prev_structural[name] != structural_hashes[name]:
            reasons.append(f'structural-asmdef-or-plugin-changed:{name}')

    for dep_name, dep_hash in sorted(structural_hashes.items()):
        if dep_name in pkg_names:
            continue
        if dep_name in prev_structural and prev_structural[dep_name] != dep_hash:
            reasons.append(f'structural-asmdef-or-plugin-changed:{dep_name}')

    if reasons:
        return 'cold', reasons, structural_hashes
    return 'warm', [], structural_hashes


def _pid_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    if os.name == 'nt':
        import ctypes
        kernel32 = ctypes.windll.kernel32
        PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
        handle = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
        if not handle:
            return False
        try:
            exit_code = ctypes.c_ulong()
            if kernel32.GetExitCodeProcess(handle, ctypes.byref(exit_code)):
                return exit_code.value == 259  # STILL_ACTIVE
            return False
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(pid, 0)
        return True
    except ProcessLookupError:
        return False
    except PermissionError:
        return True


def _atomic_write_text(path: Path, text: str):
    tmp = path.with_name(f'.{path.name}.{os.getpid()}.{secrets.token_hex(4)}.tmp')
    try:
        tmp.write_text(text, encoding='utf-8')
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)


class _WarmSlotBusyError(RuntimeError):
    """Raised when another active process holds the warm sign-verify slot lock."""


@contextmanager
def _warm_slot_lock(warm_slot: Path, timeout_seconds: float = 120.0):
    warm_slot.mkdir(parents=True, exist_ok=True)
    lock_path = warm_slot / 'warm-slot.lock'
    owner_token = secrets.token_hex(12)
    deadline = time.monotonic() + timeout_seconds
    while True:
        try:
            fd = os.open(str(lock_path), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            os.write(fd, json.dumps({'pid': os.getpid(), 'token': owner_token, 'acquiredAt': time.time()}).encode('utf-8'))
            os.close(fd)
            break
        except FileExistsError:
            try:
                raw_text = lock_path.read_text(encoding='utf-8').strip()
                if not raw_text:
                    if time.time() - lock_path.stat().st_mtime > 5.0:
                        lock_path.unlink(missing_ok=True)
                        continue
                else:
                    info = json.loads(raw_text)
                    owner_pid = int(info.get('pid') or 0)
                    age = time.time() - float(info.get('acquiredAt') or 0.0)
                    if age > 5.0 and not _pid_alive(owner_pid):
                        lock_path.unlink(missing_ok=True)
                        continue
            except (OSError, ValueError):
                pass
            if time.monotonic() >= deadline:
                raise _WarmSlotBusyError(f'Warm sign-verify slot lock busy: {lock_path}')
            time.sleep(0.5)
    try:
        yield
    finally:
        try:
            if lock_path.is_file():
                cur = json.loads(lock_path.read_text(encoding='utf-8'))
                if cur.get('token') == owner_token:
                    lock_path.unlink(missing_ok=True)
        except (OSError, ValueError):
            pass


def _prepare_project_layout(project: Path, editor_version: str, manifest: dict, *, warm: bool):
    for folder in ('Assets/Editor', 'Packages', 'ProjectSettings'):
        (project / folder).mkdir(parents=True, exist_ok=True)
    if editor_version and editor_version != UNKNOWN_EDITOR_VERSION:
        (project / 'ProjectSettings/ProjectVersion.txt').write_text(f'm_EditorVersion: {editor_version}\n', encoding='utf-8')
    source = Path(__file__).with_name('VerifyReleaseSignatures.cs')
    editor_dir = project / 'Assets/Editor'
    if warm:
        for child in list(editor_dir.iterdir()):
            if child.name not in (source.name, source.name + '.meta'):
                if child.is_dir():
                    shutil.rmtree(child)
                else:
                    child.unlink(missing_ok=True)
        # Always force UPM to re-resolve exact manifest pins while keeping Library compile caches warm.
        (project / 'Packages/packages-lock.json').unlink(missing_ok=True)
        agents_dir = project / '.agents'
        if agents_dir.exists():
            shutil.rmtree(agents_dir)
    shutil.copyfile(source, editor_dir / source.name)
    manifest_path = project / 'Packages/manifest.json'
    manifest_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')


def validate_receipt(
    receipt: dict,
    expected: list[tuple[str, str, str, str, str, str, str]],
    *,
    request_nonce: str,
    release_id: str,
    editor_version: str,
    verification_mode: str,
) -> int:
    """Fail-closed validation of VerifyReleaseSignatures.cs receipt binding and tree hashes."""
    if not isinstance(receipt, dict) or not isinstance(receipt.get('packages'), list):
        raise ValueError('Malformed Unity signature receipt')
    if receipt.get('requestNonce', '') != request_nonce:
        raise ValueError('Unity signature receipt requestNonce mismatch')
    if receipt.get('releaseId', '') != release_id:
        raise ValueError('Unity signature receipt releaseId mismatch')
    if receipt.get('verificationMode', '') != verification_mode:
        raise ValueError('Unity signature receipt verificationMode mismatch')
    if editor_version and editor_version != UNKNOWN_EDITOR_VERSION and receipt.get('editorVersion') != editor_version:
        raise ValueError(f"Unity signature receipt editorVersion differs: {receipt.get('editorVersion')} != {editor_version}")
    graph_sha = str(receipt.get('resolvedGraphSha256') or '')
    if not SHA256_RE.fullmatch(graph_sha):
        raise ValueError('Unity signature receipt missing valid resolvedGraphSha256')
    observed = set()
    for item in receipt['packages']:
        if item.get('signatureStatus') != 'Valid':
            raise ValueError(f"Invalid signature status in Unity receipt: {item.get('name')}")
        tree_sha = str(item.get('installedTreeSha256') or '')
        if not SHA256_RE.fullmatch(tree_sha):
            raise ValueError(f"Unity receipt missing installedTreeSha256 for {item.get('name')}")
        observed.add((item['name'], item['version'], item['source'], item['sha256'], tree_sha))
    expected_set = {(name, version, source, digest, tree_sha)
                    for name, version, source, _, _, digest, tree_sha in expected}
    if len(receipt['packages']) != len(expected_set) or observed != expected_set:
        raise ValueError('Unity signature receipt differs from the exact reviewed archives')
    return len(observed)


def _redact_unity_log(log: Path) -> None:
    if not log.is_file():
        return
    data = log.read_text(encoding='utf-8', errors='replace')
    data = re.sub(r'(?im)^\s*-accessToken\s*\n[^\r\n]+', '[authentication argument redacted]', data)
    data = re.sub(r'(?im)^.*(?:access.?token|Bearer\s+|password|credential).*$', '[authentication diagnostic redacted]', data)
    log.write_text(data, encoding='utf-8')


def _terminate_process_tree(proc: subprocess.Popen) -> None:
    cflags = getattr(subprocess, 'CREATE_NO_WINDOW', 0)
    if os.name == 'nt':
        killed = False
        try:
            tk = subprocess.run(
                ['taskkill', '/F', '/T', '/PID', str(proc.pid)],
                stdin=subprocess.DEVNULL,
                capture_output=True,
                timeout=15,
                creationflags=cflags,
            )
            killed = (tk.returncode == 0)
        except (OSError, subprocess.SubprocessError):
            killed = False
        if not killed:
            try:
                proc.kill()
            except OSError:
                pass
    else:
        try:
            os.killpg(proc.pid, signal.SIGKILL)
        except (OSError, ProcessLookupError):
            try:
                proc.kill()
            except OSError:
                pass
    try:
        proc.communicate(timeout=10)
    except (subprocess.TimeoutExpired, OSError):
        pass


def _run_bounded_process(command: list[str], *, env: dict[str, str], timeout: int) -> int:
    popen_kwargs: dict = {
        'env': env,
        'stdin': subprocess.DEVNULL,
        'stdout': subprocess.PIPE,
        'stderr': subprocess.PIPE,
    }
    if os.name == 'nt':
        popen_kwargs['creationflags'] = getattr(subprocess, 'CREATE_NO_WINDOW', 0)
    else:
        popen_kwargs['start_new_session'] = True
    proc = subprocess.Popen(command, **popen_kwargs)
    try:
        proc.communicate(timeout=timeout)
        return int(proc.returncode or 0)
    except (subprocess.TimeoutExpired, KeyboardInterrupt):
        _terminate_process_tree(proc)
        raise


def _strip_unity_cmdline_banner(text: str) -> str:
    """Remove Unity's `COMMAND LINE ARGUMENTS:` echo block so argument names do not look like errors."""
    return re.sub(
        r'(?ms)^COMMAND LINE ARGUMENTS:\r?\n.*?(?=^Successfully changed project path to:|\r?\n\r?\n|\Z)',
        '',
        text,
    )


def _should_fallback_to_unity_cli(raw_log_text: str | None, proof: Path) -> bool:
    """Return True when direct Editor batchmode failed before completing package verification."""
    if proof.is_file():
        return False
    if raw_log_text is None:
        return True
    cleaned = _strip_unity_cmdline_banner(raw_log_text)
    if _LICENSE_OR_AUTH_ERROR_RE.search(cleaned):
        return True
    if _COMPILE_OR_VERIFY_ERROR_RE.search(cleaned):
        return False
    return True


def _build_direct_unity_command(editor: Path, project: Path, log: Path) -> list[str]:
    return [
        str(editor),
        '-batchmode',
        '-quit',
        '-nographics',
        '-projectPath', project.as_posix(),
        '-logFile', log.as_posix(),
        '-executeMethod', 'VerifyReleaseSignatures.Verify',
    ]


def _build_cli_unity_command(unity: Path, editor: Path, project: Path, log: Path, seconds: int) -> list[str]:
    return [
        str(unity), 'run', project.as_posix(),
        '--editor-path', str(editor),
        '--timeout', str(seconds),
        '--log-file', log.as_posix(),
        '--no-tail', '--non-interactive', '--proxy-disable', '--format', 'json',
        '--', '-nographics', '-executeMethod', 'VerifyReleaseSignatures.Verify',
    ]


def _resolve_launcher_mode(raw: str | None) -> str:
    val = (raw or os.environ.get('ZE_RELEASE_UNITY_LAUNCHER') or 'auto').strip().lower()
    if val not in UNITY_LAUNCHERS:
        raise ValueError(f'Unsupported Unity launcher mode {val!r}; expected one of {", ".join(UNITY_LAUNCHERS)}')
    return val


def _run_unity_once(
    *,
    project: Path,
    upm_cache: Path,
    run_output: Path,
    plan: dict,
    signed_release: dict,
    signed: Path,
    unity: Path | None,
    editor: Path,
    editor_version: str,
    public: bool,
    seconds: int,
    verification_mode: str,
    release_id: str,
    catalog_packages: dict | None = None,
    launcher: str = 'auto',
    request_nonce: str | None = None,
) -> tuple[dict, dict, dict]:
    t0 = time.monotonic()
    dependencies = dict(plan['resolved'])
    expected: list[tuple[str, str, str, str, str, str, str]] = []
    for name, record in signed_release['packages'].items():
        version = signed_release['versions'][name]
        source = 'Registry' if public else 'LocalTarball'
        if public:
            raw_bytes = get(f'{PUBLIC}/{name}/-/{record["asset"]}', record['bytes'])
            verify_bytes(raw_bytes, record)
            tmp_archive = run_output / 'public-archives' / record['asset']
            tmp_archive.parent.mkdir(parents=True, exist_ok=True)
            tmp_archive.write_bytes(raw_bytes)
            tree_sha = delivered_tree_digest(tmp_archive)
        else:
            archive = signed / name / record['asset']
            dependencies[name] = 'file:' + archive.as_posix()
            tree_sha = delivered_tree_digest(archive)
        expected.append((name, version, source, plan['organizationKey'], plan['commit'], record['sha256'], tree_sha))
    blob_cache = default_blob_cache_dir()
    if not public and catalog_packages:
        reused_targets: list[tuple[str, dict]] = []
        for dep_name, dep_ver in list(dependencies.items()):
            if dep_name in signed_release['packages']:
                continue
            dep_rec = ((catalog_packages.get(dep_name) or {}).get('versions') or {}).get(dep_ver)
            if dep_rec and dep_rec.get('asset') and dep_rec.get('bytes') and dep_rec.get('sha256'):
                reused_targets.append((dep_name, dep_rec))
        if reused_targets:
            reused_dir = run_output / 'reused-archives'
            reused_dir.mkdir(parents=True, exist_ok=True)
            def _fetch_to_disk(item: tuple[str, dict]) -> tuple[str, Path]:
                d_name, d_rec = item
                dst = reused_dir / d_rec['asset']
                _ensure_reused_tarball_cached(d_name, d_rec, blob_cache, dst_path=dst)
                return d_name, dst
            if len(reused_targets) == 1:
                mounted = [_fetch_to_disk(reused_targets[0])]
            else:
                with ThreadPoolExecutor(max_workers=min(6, len(reused_targets))) as pool:
                    mounted = list(pool.map(_fetch_to_disk, reused_targets))
            for dep_name, reused_archive in mounted:
                dependencies[dep_name] = 'file:' + reused_archive.as_posix()
    manifest = {
        'dependencies': dependencies,
        'scopedRegistries': [{'name': 'ZE Registry', 'url': PUBLIC, 'scopes': list(dependencies)}],
    }
    _prepare_project_layout(project, editor_version, manifest, warm=(verification_mode == 'warm'))
    if request_nonce is not None:
        if not REQUEST_NONCE_RE.fullmatch(request_nonce):
            raise ValueError('Invalid request_nonce format')
    else:
        request_nonce = secrets.token_hex(16)
    inputs, proof = run_output / 'expected.tsv', run_output / 'unity-observation.json'
    inputs.write_text('\n'.join('\t'.join(row) for row in expected) + '\n', encoding='utf-8')
    prepare_seconds = round(time.monotonic() - t0, 3)

    environment = dict(
        os.environ,
        UPM_CACHE_ROOT=str(upm_cache),
        ZE_RELEASE_VERIFICATION_PLAN=str(inputs),
        ZE_RELEASE_VERIFICATION_PROOF=str(proof),
        ZE_RELEASE_REQUEST_NONCE=request_nonce,
        ZE_RELEASE_RELEASE_ID=release_id,
        ZE_RELEASE_VERIFICATION_MODE=verification_mode,
    )
    skill_snapshot = run_output / 'skill-snapshot.json'
    if AGENT in signed_release['packages']:
        environment['ZE_RELEASE_SKILL_SNAPSHOT'] = str(skill_snapshot)
    else:
        environment.pop('ZE_RELEASE_SKILL_SNAPSHOT', None)
    for key in _STRIPPED_CHILD_ENV_VARS:
        environment.pop(key, None)
    environment['NO_PROXY'] = '127.0.0.1,localhost,packages-preview.zerogamestudio.com'
    log = run_output / 'unity.log'
    launcher_mode = _resolve_launcher_mode(launcher)
    has_cli = unity is not None and Path(unity).is_file()
    if launcher_mode == 'cli' and not has_cli:
        raise RuntimeError('Unity CLI launcher requested (--unity-launcher cli) but unity executable was not found')

    used_launcher = 'unity-cli' if launcher_mode == 'cli' else 'direct-batchmode'
    cli_fallback_used = False
    t_unity = time.monotonic()

    if launcher_mode in ('auto', 'direct'):
        direct_cmd = _build_direct_unity_command(editor, project, log)
        raw_direct_log: str | None = None
        try:
            rc = _run_bounded_process(direct_cmd, env=environment, timeout=seconds + 15)
        finally:
            if log.is_file():
                raw_direct_log = log.read_text(encoding='utf-8', errors='replace')
            _redact_unity_log(log)
        if (rc != 0 or not proof.is_file()) and launcher_mode == 'auto' and has_cli and _should_fallback_to_unity_cli(raw_direct_log, proof):
            if log.is_file():
                try:
                    shutil.copyfile(log, run_output / 'unity-direct.log')
                except OSError:
                    pass
                log.unlink(missing_ok=True)
            cli_fallback_used = True
            used_launcher = 'unity-cli'
            cli_cmd = _build_cli_unity_command(Path(unity), editor, project, log, seconds)
            try:
                rc = _run_bounded_process(cli_cmd, env=environment, timeout=seconds + 15)
            finally:
                _redact_unity_log(log)
    else:
        cli_cmd = _build_cli_unity_command(Path(unity), editor, project, log, seconds)
        try:
            rc = _run_bounded_process(cli_cmd, env=environment, timeout=seconds + 15)
        finally:
            _redact_unity_log(log)

    unity_seconds = round(time.monotonic() - t_unity, 3)
    if rc or not proof.is_file():
        raise RuntimeError(f'Unity did not verify the release cohort (launcher={used_launcher}, exit {rc})')

    t_check = time.monotonic()
    receipt = json.loads(proof.read_text(encoding='utf-8'))
    sig_count = validate_receipt(
        receipt,
        expected,
        request_nonce=request_nonce,
        release_id=release_id,
        editor_version=editor_version,
        verification_mode=verification_mode,
    )
    receipt_seconds = round(time.monotonic() - t_check, 3)

    if not public:
        for name, record in signed_release['packages'].items():
            _cache_verified_archive(signed / name / record['asset'], record, blob_cache)

    t_skill = time.monotonic()
    skill_receipt = None
    if AGENT in signed_release['packages']:
        snapshot = json.loads(skill_snapshot.read_text(encoding='utf-8'))
        agent, = [row for row in snapshot['packages'] if row['name'] == AGENT]
        tool = Path(agent['resolvedPath']) / 'Tools~/sync_skill.py'
        arguments = [sys.executable, '-B', str(tool), '--project', str(project), '--snapshot', str(skill_snapshot)]
        if not public:
            arguments.append('--include-local-trials')
        skill_env = {k: v for k, v in os.environ.items() if k not in _STRIPPED_CHILD_ENV_VARS}
        for operation in ('--apply', '--check'):
            sres = subprocess.run([*arguments, operation], env=skill_env, capture_output=True, timeout=20,
                                  stdin=subprocess.DEVNULL,
                                  creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
            if sres.returncode:
                raise RuntimeError(f'Installed ZE Agent Skill {operation} failed (exit {sres.returncode})')
        skill_receipt = {'version': agent['version'], 'source': agent['source'], 'drift': False}
    skill_seconds = round(time.monotonic() - t_skill, 3)

    timings = {
        'mode': verification_mode,
        'launcher': used_launcher,
        'cliFallbackUsed': cli_fallback_used,
        'prepareSeconds': prepare_seconds,
        'unitySeconds': unity_seconds,
        'receiptVerifySeconds': receipt_seconds,
        'skillSeconds': skill_seconds,
        'signatureCount': sig_count,
    }
    return receipt, skill_receipt, timings


def verify(
    prepared,
    signed,
    output,
    unity,
    editor,
    public,
    seconds,
    *,
    warm_slot: Path | None = None,
    force_cold: bool = False,
    catalog_packages: dict | None = None,
    release_id: str | None = None,
    launcher: str = 'auto',
    request_nonce: str | None = None,
):
    total_start = time.monotonic()
    plan_path = prepared / 'release-input.json'
    plan = json.loads(plan_path.read_text(encoding='utf-8-sig'))
    signed_release = run(plan_path, signed, verify_only=True)
    if signed_release.get('schemaVersion') not in (2, 3):
        raise ValueError('Use a generic signed release cohort')
    output.mkdir(parents=True, exist_ok=False)
    editor_version = detect_editor_version(editor)
    eff_release_id = release_id or f"{plan['commit'][:12]}-{hashlib.sha256(plan_path.read_bytes()).hexdigest()[:12]}"

    chosen_mode, cold_reasons, structural_hashes = classify_verification_mode(
        plan,
        signed_release,
        signed,
        warm_slot=warm_slot,
        public=public,
        force_cold=force_cold,
        catalog_packages=catalog_packages,
        editor_version=editor_version,
    )

    fallback_used = False
    fallback_error = None
    actual_mode = chosen_mode

    def _run_cold_isolated(cold_dir: Path) -> tuple[dict, dict, dict]:
        cold_dir.mkdir(parents=True, exist_ok=True)
        return _run_unity_once(
            project=cold_dir / 'Project',
            upm_cache=cold_dir / 'cache',
            run_output=cold_dir,
            plan=plan,
            signed_release=signed_release,
            signed=signed,
            unity=unity,
            editor=editor,
            editor_version=editor_version,
            public=public,
            seconds=seconds,
            verification_mode='cold',
            release_id=eff_release_id,
            catalog_packages=catalog_packages,
            launcher=launcher,
            request_nonce=request_nonce,
        )

    ran_warm = False
    if chosen_mode == 'warm' and warm_slot is not None:
        try:
            with _warm_slot_lock(warm_slot, timeout_seconds=15.0):
                # Re-classify under lock so concurrent warm-slot updates never race classification.
                locked_mode, locked_reasons, locked_structural = classify_verification_mode(
                    plan, signed_release, signed,
                    warm_slot=warm_slot, public=public, force_cold=force_cold,
                    catalog_packages=catalog_packages, editor_version=editor_version,
                )
                if locked_mode != 'warm':
                    chosen_mode = locked_mode
                    cold_reasons = locked_reasons
                    actual_mode = 'cold'
                else:
                    try:
                        warm_run_dir = output / 'warm-attempt'
                        warm_run_dir.mkdir(parents=True, exist_ok=False)
                        receipt, skill_receipt, sub_timings = _run_unity_once(
                            project=warm_slot / 'Project',
                            upm_cache=warm_slot / 'upm-cache',
                            run_output=warm_run_dir,
                            plan=plan,
                            signed_release=signed_release,
                            signed=signed,
                            unity=unity,
                            editor=editor,
                            editor_version=editor_version,
                            public=public,
                            seconds=seconds,
                            verification_mode='warm',
                            release_id=eff_release_id,
                            catalog_packages=catalog_packages,
                            launcher=launcher,
                            request_nonce=request_nonce,
                        )
                        state_path = warm_slot / 'warm-slot-state.json'
                        prev = json.loads(state_path.read_text(encoding='utf-8-sig')) if state_path.is_file() else {}
                        merged_structural = dict(prev.get('structuralHashes') or {})
                        merged_structural.update(locked_structural)
                        _atomic_write_text(state_path, json.dumps({
                            'editorVersion': editor_version,
                            'lastReleaseId': eff_release_id,
                            'structuralHashes': merged_structural,
                        }, indent=2, sort_keys=True) + '\n')
                        ran_warm = True
                    except Exception as exc:
                        # Clean failed state + Project/ INSIDE the same held lock so we never race another owner!
                        (warm_slot / 'warm-slot-state.json').unlink(missing_ok=True)
                        shutil.rmtree(warm_slot / 'Project', ignore_errors=True)
                        fallback_used = True
                        fallback_error = str(exc)
                        actual_mode = 'cold'
                        cold_reasons = [*cold_reasons, f'warm-failed:{type(exc).__name__}']
        except _WarmSlotBusyError as exc:
            # Another healthy run owns the warm slot: fall back to cold WITHOUT touching warm_slot!
            fallback_used = True
            fallback_error = str(exc)
            actual_mode = 'cold'
            cold_reasons = [*cold_reasons, 'warm-slot-busy']

    if not ran_warm:
        cold_dir = (output / 'cold-fallback') if fallback_used else output
        receipt, skill_receipt, sub_timings = _run_cold_isolated(cold_dir)
        # Best-effort self-heal stale/corrupt/structural-drift warm slots after cold succeeds so the
        # next routine release re-enters warm mode instead of stalling in cold forever.
        if (warm_slot is not None
                and not fallback_used
                and not force_cold
                and not public
                and any(r.startswith(_RESETTABLE_WARM_COLD_PREFIXES) for r in cold_reasons)):
            try:
                with _warm_slot_lock(warm_slot, timeout_seconds=5.0):
                    (warm_slot / 'warm-slot-state.json').unlink(missing_ok=True)
                    shutil.rmtree(warm_slot / 'Project', ignore_errors=True)
            except _WarmSlotBusyError:
                pass

    if skill_receipt is not None:
        dump(output / 'skill-receipt.json', skill_receipt)
    accepted = output / 'unity-trust-receipt.json'
    dump(accepted, receipt)
    timings_report = {
        **sub_timings,
        'requestedMode': chosen_mode,
        'mode': actual_mode,
        'fallbackUsed': fallback_used,
        'coldReasons': cold_reasons,
        'totalSeconds': round(time.monotonic() - total_start, 3),
    }
    if fallback_error:
        timings_report['warmError'] = fallback_error
    dump(output / 'verify-timings.json', timings_report)
    return {
        'signatureCount': sub_timings['signatureCount'],
        'receipt': str(accepted),
        'registry': public,
        'verificationMode': actual_mode,
        'fallbackUsed': fallback_used,
        'coldReasons': cold_reasons,
        'timings': timings_report,
    }


_REMOTE_RUNNER_BOOTSTRAP = r'''
import base64, io, json, os, re, shutil, subprocess, sys, tarfile, tempfile
from pathlib import Path, PurePosixPath

VER_RE = re.compile(r'^(\d+)\.(\d+)\.(\d+)([a-z])(\d+)(?:c(\d+))?$')
def ver_key(v):
    m = VER_RE.fullmatch(v)
    if not m: return (0, 0, 0, '', 0, 0)
    return (int(m.group(1)), int(m.group(2)), int(m.group(3)), m.group(4), int(m.group(5)), int(m.group(6) or 0))

def discover_editor(explicit, preferred_version):
    if explicit:
        p = Path(explicit).expanduser()
        if not p.is_file():
            raise RuntimeError(f'Remote Unity Editor not found: {p}')
        return str(p.resolve())
    env_ed = os.environ.get('ZE_RELEASE_EDITOR', '').strip()
    if env_ed and Path(env_ed).expanduser().is_file():
        return str(Path(env_ed).expanduser().resolve())
    candidates = []
    roots = [
        (Path('/Applications/Unity/Hub/Editor'), Path('Unity.app/Contents/MacOS/Unity')),
        (Path.home() / 'Unity/Hub/Editor', Path('Editor/Unity')),
        (Path('/opt/unity/Editor'), Path('Editor/Unity')),
    ]
    for base, rel in roots:
        if not base.is_dir():
            continue
        for entry in base.iterdir():
            exe = entry / rel
            if exe.is_file() and VER_RE.fullmatch(entry.name):
                candidates.append((entry.name, exe.resolve()))
    if not candidates:
        raise RuntimeError('No Unity Editor found on remote host; pass --verify-editor or set ZE_RELEASE_EDITOR')
    if preferred_version:
        for v, exe in candidates:
            if v == preferred_version:
                return str(exe)
    candidates.sort(key=lambda item: ver_key(item[0]), reverse=True)
    return str(candidates[0][1])

raw_payload = sys.stdin.buffer.read()
with tempfile.TemporaryDirectory(prefix='ze-rel-verify-') as tmp:
    root = Path(tmp)
    with tarfile.open(fileobj=io.BytesIO(raw_payload), mode='r:*') as tf:
        for member in tf.getmembers():
            rel = PurePosixPath(member.name)
            if rel.is_absolute() or '..' in rel.parts or not rel.parts:
                raise RuntimeError(f'Refused unsafe tar member: {member.name}')
            if member.isdir():
                (root / Path(*rel.parts)).mkdir(parents=True, exist_ok=True)
            elif member.isfile():
                dst = root / Path(*rel.parts)
                dst.parent.mkdir(parents=True, exist_ok=True)
                with tf.extractfile(member) as src:
                    dst.write_bytes(src.read())
            else:
                raise RuntimeError(f'Refused non-regular tar member: {member.name}')
    cfg = json.loads((root / 'remote-config.json').read_text(encoding='utf-8'))
    editor = discover_editor(cfg.get('editor'), cfg.get('preferredEditorVersion'))
    out_dir = root / 'output'
    cmd = [
        sys.executable, '-B', str(root / 'tools/verify_release.py'),
        '--prepared', str(root / 'prepared'),
        '--signed', str(root / 'signed'),
        '--output', str(out_dir),
        '--editor', editor,
        '--seconds', str(int(cfg['seconds'])),
        '--unity-launcher', str(cfg.get('launcher') or 'auto'),
        '--release-id', str(cfg['releaseId']),
        '--request-nonce', str(cfg['requestNonce']),
    ]
    if cfg.get('warmSlot'):
        cmd.extend(['--warm-slot', str(cfg['warmSlot'])])
    if cfg.get('forceCold'):
        cmd.append('--force-cold')
    if cfg.get('public'):
        cmd.append('--public')
    if (root / 'catalog/before.mjs').is_file():
        cmd.extend(['--catalog', str(root / 'catalog/before.mjs')])
    unity_cli = shutil.which('unity')
    if unity_cli:
        cmd.extend(['--unity', unity_cli])
    proc = subprocess.run(cmd, capture_output=True, text=True)
    files = {}
    for rel_name in ('unity-trust-receipt.json', 'verify-timings.json', 'skill-receipt.json',
                     'unity.log', 'warm-attempt/unity.log', 'cold-fallback/unity.log'):
        fp = out_dir / rel_name
        if fp.is_file():
            files[rel_name] = base64.b64encode(fp.read_bytes()).decode('ascii')
    envelope = {
        'returncode': proc.returncode,
        'editor': editor,
        'stdout': proc.stdout[-4000:],
        'stderr': proc.stderr[-4000:],
        'files': files,
    }
    sys.stdout.write(json.dumps(envelope, separators=(',', ':')) + '\n')
'''


def _pack_remote_verify_bundle(
    *,
    prepared: Path,
    signed: Path,
    signed_release: dict,
    catalog_path: Path | None,
    config: dict,
    tools_dir: Path | None = None,
) -> bytes:
    source_dir = tools_dir or Path(__file__).resolve().parent
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode='w') as tf:
        def _add_bytes(arcname: str, data: bytes) -> None:
            info = tarfile.TarInfo(arcname)
            info.size = len(data)
            info.mode = 0o644
            tf.addfile(info, io.BytesIO(data))

        _add_bytes('remote-config.json', json.dumps(config, separators=(',', ':')).encode('utf-8'))
        for tool in _REMOTE_VERIFY_TOOLS:
            _add_bytes(f'tools/{tool}', (source_dir / tool).read_bytes())
        for fp in sorted(prepared.rglob('*')):
            if fp.is_file():
                rel = fp.relative_to(prepared).as_posix()
                _add_bytes(f'prepared/{rel}', fp.read_bytes())
        _add_bytes('signed/signed-release.json', (signed / 'signed-release.json').read_bytes())
        for name, record in sorted(signed_release.get('packages', {}).items()):
            asset = record['asset']
            _add_bytes(f'signed/{name}/{asset}', (signed / name / asset).read_bytes())
        if catalog_path is not None and catalog_path.is_file():
            _add_bytes('catalog/before.mjs', catalog_path.read_bytes())
    return buf.getvalue()


def verify_remote(
    prepared: Path,
    signed: Path,
    output: Path,
    verify_host: str,
    *,
    verify_editor: str | None = None,
    public: bool = False,
    seconds: int = 300,
    warm_slot_spec: str | None = 'auto',
    force_cold: bool = False,
    catalog_path: Path | None = None,
    release_id: str | None = None,
    launcher: str = 'auto',
    preferred_editor_version: str | None = None,
    ssh_runner=None,
) -> dict:
    """Run signed-archive Unity verification on a remote SSH host (e.g. M5) with local nonce & tree-hash verification."""
    host = str(verify_host or '').strip()
    if not SSH_HOST_RE.fullmatch(host):
        raise ValueError(f'Invalid --verify-host SSH target: {verify_host!r}')
    total_start = time.monotonic()
    plan_path = prepared / 'release-input.json'
    plan = json.loads(plan_path.read_text(encoding='utf-8-sig'))
    signed_release = run(plan_path, signed, verify_only=True)
    if signed_release.get('schemaVersion') not in (2, 3):
        raise ValueError('Use a generic signed release cohort')
    output.mkdir(parents=True, exist_ok=False)

    eff_release_id = release_id or f"{plan['commit'][:12]}-{hashlib.sha256(plan_path.read_bytes()).hexdigest()[:12]}"
    request_nonce = secrets.token_hex(16)
    expected: list[tuple[str, str, str, str, str, str, str]] = []
    for name, record in signed_release['packages'].items():
        version = signed_release['versions'][name]
        source = 'Registry' if public else 'LocalTarball'
        archive = signed / name / record['asset']
        tree_sha = delivered_tree_digest(archive)
        expected.append((name, version, source, plan['organizationKey'], plan['commit'], record['sha256'], tree_sha))

    cfg = {
        'editor': str(verify_editor).strip() if verify_editor else None,
        'preferredEditorVersion': (
            preferred_editor_version
            if preferred_editor_version and preferred_editor_version != UNKNOWN_EDITOR_VERSION
            else None
        ),
        'seconds': int(seconds),
        'launcher': _resolve_launcher_mode(launcher),
        'warmSlot': None if force_cold else (str(warm_slot_spec).strip() if warm_slot_spec else None),
        'forceCold': bool(force_cold),
        'public': bool(public),
        'releaseId': eff_release_id,
        'requestNonce': request_nonce,
    }
    tar_bytes = _pack_remote_verify_bundle(
        prepared=prepared,
        signed=signed,
        signed_release=signed_release,
        catalog_path=catalog_path,
        config=cfg,
    )
    ssh_cmd = [
        'ssh', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=10',
        '-o', 'ServerAliveInterval=5', '-o', 'ServerAliveCountMax=3',
        host, f'python3 -B -c {json.dumps(_REMOTE_RUNNER_BOOTSTRAP)}',
    ]
    if ssh_runner is not None:
        proc = ssh_runner(ssh_cmd, tar_bytes, int(seconds) + 90)
    else:
        proc = subprocess.run(
            ssh_cmd,
            input=tar_bytes,
            capture_output=True,
            timeout=int(seconds) + 90,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
        )
    if proc.returncode != 0:
        err_txt = (proc.stderr or b'').decode('utf-8', errors='replace').strip()
        raise RuntimeError(f'Remote Unity verification SSH failed on {host} (exit {proc.returncode}): {err_txt[-500:]}')

    stdout_lines = [ln for ln in (proc.stdout or b'').decode('utf-8', errors='replace').splitlines() if ln.strip()]
    if not stdout_lines:
        raise RuntimeError(f'Remote Unity verification on {host} returned empty output')
    envelope = json.loads(stdout_lines[-1])
    returned_files = envelope.get('files') or {}
    for rel_name, b64_data in returned_files.items():
        rel = PurePosixPath(rel_name)
        if rel.is_absolute() or '..' in rel.parts:
            raise ValueError(f'Refused unsafe returned artifact path: {rel_name}')
        dst = output / Path(*rel.parts)
        dst.parent.mkdir(parents=True, exist_ok=True)
        dst.write_bytes(base64.b64decode(b64_data))

    if int(envelope.get('returncode', 1)) != 0:
        detail = (envelope.get('stderr') or envelope.get('stdout') or '').strip()
        raise RuntimeError(f'Remote Unity verification failed on {host} (exit {envelope.get("returncode")}): {detail[-600:]}')

    accepted = output / 'unity-trust-receipt.json'
    if not accepted.is_file():
        raise RuntimeError(f'Remote Unity verification on {host} did not return unity-trust-receipt.json')
    receipt = json.loads(accepted.read_text(encoding='utf-8'))
    remote_editor = str(envelope.get('editor') or '')
    remote_editor_ver = detect_editor_version(remote_editor) if remote_editor else UNKNOWN_EDITOR_VERSION
    actual_mode = str(receipt.get('verificationMode') or '')
    if actual_mode not in ('warm', 'cold'):
        raise ValueError(f'Unexpected remote verificationMode: {actual_mode!r}')
    if force_cold and actual_mode != 'cold':
        raise ValueError('Remote Unity verification ignored --force-cold')

    # Fail-closed local validation against our controller-generated nonce, releaseId, and local archive tree hashes!
    sig_count = validate_receipt(
        receipt,
        expected,
        request_nonce=request_nonce,
        release_id=eff_release_id,
        editor_version=remote_editor_ver,
        verification_mode=actual_mode,
    )
    if not public:
        blob_cache = default_blob_cache_dir()
        for name, record in signed_release['packages'].items():
            _cache_verified_archive(signed / name / record['asset'], record, blob_cache)

    timings_path = output / 'verify-timings.json'
    timings_report = json.loads(timings_path.read_text(encoding='utf-8')) if timings_path.is_file() else {}
    timings_report.update({
        'remoteHost': host,
        'remoteEditor': remote_editor,
        'remoteEditorVersion': remote_editor_ver,
        'controllerTotalSeconds': round(time.monotonic() - total_start, 3),
    })
    _atomic_write_text(timings_path, json.dumps(timings_report, indent=2, ensure_ascii=False) + '\n')
    return {
        'signatureCount': sig_count,
        'receipt': str(accepted),
        'registry': public,
        'verificationMode': actual_mode,
        'fallbackUsed': bool(timings_report.get('fallbackUsed', False)),
        'coldReasons': list(timings_report.get('coldReasons') or []),
        'remoteHost': host,
        'timings': timings_report,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--prepared', type=Path, required=True)
    parser.add_argument('--signed', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--unity', type=Path, help='Optional Unity CLI fallback binary (not required for direct-batchmode)')
    parser.add_argument('--editor', type=Path, help='Local Unity Editor executable (required unless --verify-host is set)')
    parser.add_argument('--verify-host', default=os.environ.get('ZE_RELEASE_VERIFY_HOST'),
                        help='Optional remote SSH host (e.g. zgs-dev-macos-01) to run Unity verification off-box')
    parser.add_argument('--verify-editor', default=os.environ.get('ZE_RELEASE_VERIFY_EDITOR'),
                        help='Optional Unity Editor path on --verify-host (auto-discovered when omitted)')
    parser.add_argument('--unity-launcher', choices=UNITY_LAUNCHERS,
                        default=os.environ.get('ZE_RELEASE_UNITY_LAUNCHER', 'auto'),
                        help='Unity invocation launcher: auto (direct Editor batchmode with CLI fallback), direct, or cli')
    parser.add_argument('--seconds', type=int, default=300)
    parser.add_argument('--public', action='store_true', help='Verify the public HTTPS registry instead of local tarballs')
    parser.add_argument('--warm-slot',
                        help='Warm sign-verify slot (`auto` for per-Editor-version cache dir, `none`, or explicit path; auto-falls back to cold on high-risk or error)')
    parser.add_argument('--force-cold', action='store_true', help='Force cold isolated Unity verification')
    parser.add_argument('--catalog', type=Path, help='Optional baseline catalog for high-risk cold-fallback classification')
    parser.add_argument('--release-id', help='Optional release identifier bound into the Unity trust receipt')
    parser.add_argument('--request-nonce', help='Optional caller-bound nonce verified against the Unity trust receipt')
    args = parser.parse_args()
    if args.verify_host:
        pref_ver = detect_editor_version(args.editor) if args.editor else None
        result = verify_remote(
            args.prepared.resolve(),
            args.signed.resolve(),
            args.output.resolve(),
            args.verify_host,
            verify_editor=args.verify_editor,
            public=args.public,
            seconds=args.seconds,
            warm_slot_spec=args.warm_slot or 'auto',
            force_cold=args.force_cold,
            catalog_path=args.catalog.resolve() if args.catalog else None,
            release_id=args.release_id,
            launcher=args.unity_launcher,
            preferred_editor_version=pref_ver,
        )
    else:
        if not args.editor:
            parser.error('--editor is required when --verify-host is not set')
        catalog_packages = catalog_json(args.catalog.resolve())['packages'] if args.catalog else None
        result = verify(
            args.prepared.resolve(),
            args.signed.resolve(),
            args.output.resolve(),
            args.unity.resolve() if args.unity else None,
            args.editor.resolve(),
            args.public,
            args.seconds,
            warm_slot=resolve_warm_slot(args.warm_slot, args.editor),
            force_cold=args.force_cold,
            catalog_packages=catalog_packages,
            release_id=args.release_id,
            launcher=args.unity_launcher,
            request_nonce=args.request_nonce,
        )
    print(json.dumps(result))


if __name__ == '__main__':
    main()
