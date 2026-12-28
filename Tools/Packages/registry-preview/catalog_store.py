"""Catalog v4 immutable content-addressed object store (R2 / local CAS) for ZeroEngine Registry.

Eliminates Worker script bloat (612 KB embedded manifest) and the 512 KiB single-package
metadata limit by publishing immutable content-addressed objects and flipping one small
atomic `current` pointer with CAS generation + optional HMAC signature verification.

Immutable object layout:
  blobs/sha256/<sha256>                    - exact signed .tgz bytes
  versions/<pkg>/<ver>/<rec-sha>.json      - O(1) single-version npm metadata JSON
  packages/<pkg>/<meta-sha>.json           - complete per-package metadata JSON
  catalog/<gen:010d>/<root-sha>.json       - complete Catalog v4 snapshot JSON
  indexes/<root-sha>/all.json              - pre-built /-/all index JSON
  indexes/<root-sha>/search.json           - pre-built /-/v1/search index JSON
  current                                  - single mutable atomic CAS pointer JSON
"""
from __future__ import annotations

import argparse
from copy import deepcopy
from datetime import datetime, timezone
import hashlib
import hmac
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import tempfile
import urllib.error
import urllib.parse
import urllib.request
import uuid

from publish_release import PUBLIC, SUMMARY, check_version, verify_bytes
from sign_release import PACKAGE, VERSION, catalog_json

SCHEMA_VERSION = 4
SHA256_RE = re.compile(r'^[a-f0-9]{64}$')
NO_PROXY = urllib.request.build_opener(urllib.request.ProxyHandler({}))


class CasConflictError(RuntimeError):
    """Raised when an atomic CAS pointer update fails due to concurrent modification."""


def canonical_json_bytes(value) -> bytes:
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(',', ':'), allow_nan=False) + '\n').encode('utf-8')


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sign_pointer_payload(pointer: dict, hmac_key: str) -> str:
    unsigned = {k: v for k, v in pointer.items() if k != 'signature'}
    payload = canonical_json_bytes(unsigned)
    return hmac.new(hmac_key.encode('utf-8'), payload, hashlib.sha256).hexdigest()


def verify_pointer_signature(pointer: dict, hmac_key: str) -> bool:
    sig = pointer.get('signature')
    if not isinstance(sig, str) or not SHA256_RE.fullmatch(sig):
        return False
    expected = sign_pointer_payload(pointer, hmac_key)
    return hmac.compare_digest(sig, expected)


def _safe_key(key: str) -> str:
    norm = key.replace('\\', '/').lstrip('/')
    parsed = PurePosixPath(norm)
    if not norm or parsed.is_absolute() or '..' in parsed.parts or ':' in norm:
        raise ValueError('Invalid CAS object key: ' + repr(key))
    return parsed.as_posix()


class LocalCasBackend:
    """Filesystem-backed CAS store with atomic CAS `current` pointer semantics."""

    def __init__(self, root: Path):
        self.root = Path(root).resolve()
        self.root.mkdir(parents=True, exist_ok=True)

    def _path(self, key: str) -> Path:
        return self.root / _safe_key(key)

    def get(self, key: str) -> tuple[bytes, str] | None:
        path = self._path(key)
        if not path.is_file():
            return None
        data = path.read_bytes()
        return data, sha256_bytes(data)

    def exists(self, key: str) -> bool:
        return self._path(key).is_file()

    def put_immutable(self, key: str, data: bytes, *, content_type: str = 'application/octet-stream') -> str:
        path = self._path(key)
        digest = sha256_bytes(data)
        if path.is_file():
            existing = sha256_bytes(path.read_bytes())
            if existing != digest:
                raise ValueError(f'Immutable CAS object conflict at {key}: {existing} != {digest}')
            return digest
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_name(f'.{path.name}.{uuid.uuid4().hex}.tmp')
        try:
            with tmp.open('xb') as stream:
                stream.write(data)
                stream.flush()
                os.fsync(stream.fileno())
            os.replace(tmp, path)
        finally:
            tmp.unlink(missing_ok=True)
        return digest

    def cas_put_current(self, data: bytes, expected_etag: str | None) -> str:
        path = self._path('current')
        current_etag = sha256_bytes(path.read_bytes()) if path.is_file() else None
        if expected_etag is None:
            if current_etag is not None:
                raise CasConflictError('CAS conflict: current pointer already exists')
        elif current_etag != expected_etag:
            raise CasConflictError(f'CAS conflict: expected current etag {expected_etag}, found {current_etag}')
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_name(f'.current.{uuid.uuid4().hex}.tmp')
        try:
            with tmp.open('xb') as stream:
                stream.write(data)
                stream.flush()
                os.fsync(stream.fileno())
            os.replace(tmp, path)
        finally:
            tmp.unlink(missing_ok=True)
        return sha256_bytes(data)


class R2ApiBackend:
    """Cloudflare R2 REST API backend (account API token) with conditional CAS headers."""

    def __init__(self, account_id: str, bucket: str, api_token: str, *, base_url: str = 'https://api.cloudflare.com/client/v4'):
        if not account_id or not bucket or not api_token:
            raise ValueError('R2ApiBackend requires account_id, bucket, and api_token')
        self.account_id = account_id
        self.bucket = bucket
        self.api_token = api_token
        self.base_url = base_url.rstrip('/')

    def _object_url(self, key: str) -> str:
        safe = _safe_key(key)
        encoded = '/'.join(urllib.parse.quote(part, safe='') for part in safe.split('/'))
        return f'{self.base_url}/accounts/{self.account_id}/r2/buckets/{self.bucket}/objects/{encoded}'

    def _headers(self, extra: dict[str, str] | None = None) -> dict[str, str]:
        headers = {'Authorization': f'Bearer {self.api_token}'}
        if extra:
            headers.update(extra)
        return headers

    def get(self, key: str) -> tuple[bytes, str] | None:
        req = urllib.request.Request(self._object_url(key), headers=self._headers(), method='GET')
        try:
            with NO_PROXY.open(req, timeout=30) as resp:
                data = resp.read()
                etag = (resp.headers.get('ETag') or '').strip('"') or sha256_bytes(data)
                return data, etag
        except urllib.error.HTTPError as exc:
            if exc.code == 404:
                return None
            raise

    def exists(self, key: str) -> bool:
        req = urllib.request.Request(self._object_url(key), headers=self._headers(), method='HEAD')
        try:
            with NO_PROXY.open(req, timeout=20):
                return True
        except urllib.error.HTTPError as exc:
            if exc.code == 404:
                return False
            raise

    def put_immutable(self, key: str, data: bytes, *, content_type: str = 'application/octet-stream') -> str:
        digest = sha256_bytes(data)
        req = urllib.request.Request(
            self._object_url(key),
            data=data,
            headers=self._headers({'Content-Type': content_type, 'If-None-Match': '*'}),
            method='PUT',
        )
        try:
            with NO_PROXY.open(req, timeout=60):
                return digest
        except urllib.error.HTTPError as exc:
            if exc.code == 412:
                existing = self.get(key)
                if existing and sha256_bytes(existing[0]) == digest:
                    return digest
                raise ValueError(f'Immutable R2 object mismatch at {key}') from None
            raise

    def cas_put_current(self, data: bytes, expected_etag: str | None) -> str:
        cond = {'If-None-Match': '*'} if expected_etag is None else {'If-Match': f'"{expected_etag}"'}
        req = urllib.request.Request(
            self._object_url('current'),
            data=data,
            headers=self._headers({'Content-Type': 'application/json', **cond}),
            method='PUT',
        )
        try:
            with NO_PROXY.open(req, timeout=30) as resp:
                return (resp.headers.get('ETag') or '').strip('"') or sha256_bytes(data)
        except urllib.error.HTTPError as exc:
            if exc.code in (409, 412):
                raise CasConflictError(f'R2 CAS conflict updating current pointer (HTTP {exc.code})') from None
            raise


def load_hmac_key(*, key_file: Path | None = None, env_var: str = 'ZE_CATALOG_HMAC_KEY') -> str | None:
    """Resolve HMAC signing key from env var or local restricted key file without echoing secrets."""
    val = os.environ.get(env_var, '').strip()
    if val:
        return val
    candidates: list[Path] = []
    if key_file is not None:
        candidates.append(Path(key_file))
    local_app = os.environ.get('LOCALAPPDATA', '').strip()
    if local_app:
        candidates.append(Path(local_app) / 'ZgsZeRegistry' / 'catalog-hmac.key')
    candidates.append(Path.home() / '.config' / 'zgs-ze-registry' / 'catalog-hmac.key')
    for path in candidates:
        if path.is_file() and not path.is_symlink():
            text = path.read_text(encoding='utf-8').strip()
            if text:
                return text
    return None


def _normalized_wrangler_env() -> dict[str, str]:
    env = dict(os.environ)
    env['CI'] = 'true'
    env['WRANGLER_SEND_METRICS'] = 'false'
    env['WRANGLER_HIDE_BANNER'] = 'true'
    for var in ('HTTP_PROXY', 'HTTPS_PROXY', 'http_proxy', 'https_proxy'):
        raw = env.get(var, '').strip()
        if raw and '://' not in raw:
            env[var] = 'http://' + raw
    return env


class WranglerKvBackend:
    """Cloudflare Workers KV backend powered by Wrangler CLI OAuth + atomic bulk uploads.

    Stores UTF-8 JSON Catalog v4 objects (metadata, snapshots, indexes, signed `current` pointer)
    in Cloudflare Workers KV Free Tier while `.tgz` blobs stay on Worker01 + GitHub Release.
    """

    stores_blobs = False

    def __init__(self, namespace_id: str, node: Path | str, wrangler: Path | str, *, env: dict[str, str] | None = None):
        if not namespace_id or not re.fullmatch(r'[a-f0-9]{32}', namespace_id):
            raise ValueError('WranglerKvBackend requires a 32-hex Cloudflare KV namespace ID')
        self.namespace_id = namespace_id
        self.node = str(node)
        self.wrangler = str(wrangler)
        self._env = dict(env) if env is not None else _normalized_wrangler_env()
        self._pending_bulk: dict[str, str] = {}
        self._cache: dict[str, bytes] = {}
        self._cflags = getattr(subprocess, 'CREATE_NO_WINDOW', 0)

    def _run(self, args: list[str], *, timeout: int = 90) -> subprocess.CompletedProcess:
        return subprocess.run(
            [self.node, self.wrangler, *args],
            env=self._env,
            stdin=subprocess.DEVNULL,
            capture_output=True,
            timeout=timeout,
            creationflags=self._cflags,
        )

    def get(self, key: str) -> tuple[bytes, str] | None:
        safe = _safe_key(key)
        if safe != 'current' and safe in self._cache:
            data = self._cache[safe]
            return data, sha256_bytes(data)
        res = self._run(['kv', 'key', 'get', safe, '--namespace-id', self.namespace_id, '--remote', '--text'])
        if res.returncode != 0:
            err = (res.stderr or b'').decode('utf-8', 'replace') + (res.stdout or b'').decode('utf-8', 'replace')
            if '404' in err or 'Not Found' in err or 'could not be found' in err or '10009' in err:
                return None
            raise RuntimeError(f'Wrangler KV get failed for {safe} (rc={res.returncode}): {err.strip()[-600:]}')
        data = res.stdout
        if safe != 'current':
            self._cache[safe] = data
        return data, sha256_bytes(data)

    def exists(self, key: str) -> bool:
        safe = _safe_key(key)
        if safe in self._pending_bulk or safe in self._cache:
            return True
        return self.get(safe) is not None

    def put_immutable(self, key: str, data: bytes, *, content_type: str = 'application/json') -> str:
        safe = _safe_key(key)
        text = data.decode('utf-8')
        digest = sha256_bytes(data)
        if safe in self._pending_bulk:
            if sha256_bytes(self._pending_bulk[safe].encode('utf-8')) != digest:
                raise ValueError(f'Immutable KV object conflict at {safe}')
            return digest
        self._pending_bulk[safe] = text
        self._cache[safe] = data
        return digest

    def flush_immutables(self) -> int:
        if not self._pending_bulk:
            return 0
        items = [{'key': k, 'value': v} for k, v in sorted(self._pending_bulk.items())]
        total = len(items)
        with tempfile.TemporaryDirectory(prefix='ze-kv-bulk-') as td:
            # Chunk safely under Cloudflare KV bulk payload limits (~50 MiB / 10,000 keys)
            batch: list[dict] = []
            batch_bytes = 0
            idx = 0
            for item in items:
                est = len(item['key'].encode('utf-8')) + len(item['value'].encode('utf-8')) + 64
                if batch and (len(batch) >= 80 or batch_bytes + est > 1_200_000):
                    self._flush_batch(Path(td) / f'batch-{idx}.json', batch)
                    idx += 1
                    batch = []
                    batch_bytes = 0
                batch.append(item)
                batch_bytes += est
            if batch:
                self._flush_batch(Path(td) / f'batch-{idx}.json', batch)
        self._pending_bulk.clear()
        return total

    def _flush_batch(self, path: Path, batch: list[dict]) -> None:
        path.write_text(json.dumps(batch, ensure_ascii=False), encoding='utf-8')
        last_err = ''
        for attempt in range(3):
            res = self._run(['kv', 'bulk', 'put', str(path), '--namespace-id', self.namespace_id, '--remote'], timeout=120)
            if res.returncode == 0:
                return
            last_err = ((res.stderr or b'') + (res.stdout or b'')).decode('utf-8', 'replace').strip()[-600:]
            if attempt < 2 and ('fetch failed' in last_err.lower() or 'timeout' in last_err.lower() or '502' in last_err or '503' in last_err):
                continue
            break
        raise RuntimeError(f'Wrangler KV bulk put failed (rc={res.returncode}): {last_err}')

    def cas_put_current(self, data: bytes, expected_etag: str | None) -> str:
        # Always upload all referenced immutable objects BEFORE flipping `current` pointer!
        self.flush_immutables()
        live = self.get('current')
        live_etag = live[1] if live is not None else None
        if expected_etag is None:
            if live_etag is not None:
                raise CasConflictError('KV CAS conflict: current pointer already exists')
        elif live_etag != expected_etag:
            raise CasConflictError(f'KV CAS conflict: expected current etag {expected_etag}, found {live_etag}')
        with tempfile.TemporaryDirectory(prefix='ze-kv-ptr-') as td:
            ptr_file = Path(td) / 'current.json'
            ptr_file.write_bytes(data)
            res = self._run(
                ['kv', 'key', 'put', 'current', '--path', str(ptr_file), '--namespace-id', self.namespace_id, '--remote'],
                timeout=60,
            )
            if res.returncode != 0:
                err = ((res.stderr or b'') + (res.stdout or b'')).decode('utf-8', 'replace')
                raise RuntimeError(f'Wrangler KV current pointer commit failed (rc={res.returncode}): {err.strip()[-600:]}')
        return sha256_bytes(data)


class KvApiBackend:
    """Cloudflare Workers KV REST API backend (account API token) for headless CI/automation."""

    stores_blobs = False

    def __init__(self, account_id: str, namespace_id: str, api_token: str, *, base_url: str = 'https://api.cloudflare.com/client/v4'):
        if not account_id or not namespace_id or not api_token:
            raise ValueError('KvApiBackend requires account_id, namespace_id, and api_token')
        self.account_id = account_id
        self.namespace_id = namespace_id
        self.api_token = api_token
        self.base_url = base_url.rstrip('/')
        self._pending_bulk: dict[str, str] = {}
        self._cache: dict[str, bytes] = {}

    def _value_url(self, key: str) -> str:
        encoded = urllib.parse.quote(_safe_key(key), safe='')
        return f'{self.base_url}/accounts/{self.account_id}/storage/kv/namespaces/{self.namespace_id}/values/{encoded}'

    def _bulk_url(self) -> str:
        return f'{self.base_url}/accounts/{self.account_id}/storage/kv/namespaces/{self.namespace_id}/bulk'

    def _headers(self, extra: dict[str, str] | None = None) -> dict[str, str]:
        headers = {'Authorization': f'Bearer {self.api_token}'}
        if extra:
            headers.update(extra)
        return headers

    def get(self, key: str) -> tuple[bytes, str] | None:
        safe = _safe_key(key)
        if safe != 'current' and safe in self._cache:
            data = self._cache[safe]
            return data, sha256_bytes(data)
        req = urllib.request.Request(self._value_url(safe), headers=self._headers(), method='GET')
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                data = resp.read()
                if safe != 'current':
                    self._cache[safe] = data
                return data, sha256_bytes(data)
        except urllib.error.HTTPError as exc:
            if exc.code == 404:
                return None
            raise

    def exists(self, key: str) -> bool:
        safe = _safe_key(key)
        return safe in self._pending_bulk or safe in self._cache or self.get(safe) is not None

    def put_immutable(self, key: str, data: bytes, *, content_type: str = 'application/json') -> str:
        safe = _safe_key(key)
        text = data.decode('utf-8')
        digest = sha256_bytes(data)
        if safe in self._pending_bulk and sha256_bytes(self._pending_bulk[safe].encode('utf-8')) != digest:
            raise ValueError(f'Immutable KV object conflict at {safe}')
        self._pending_bulk[safe] = text
        self._cache[safe] = data
        return digest

    def flush_immutables(self) -> int:
        if not self._pending_bulk:
            return 0
        items = [{'key': k, 'value': v} for k, v in sorted(self._pending_bulk.items())]
        payload = json.dumps(items, ensure_ascii=False).encode('utf-8')
        req = urllib.request.Request(self._bulk_url(), data=payload, headers=self._headers({'Content-Type': 'application/json'}), method='PUT')
        with urllib.request.urlopen(req, timeout=90) as resp:
            body = json.loads(resp.read().decode('utf-8'))
            if not body.get('success', False):
                raise RuntimeError('Cloudflare KV bulk API failed: ' + str(body.get('errors')))
        self._pending_bulk.clear()
        return len(items)

    def cas_put_current(self, data: bytes, expected_etag: str | None) -> str:
        self.flush_immutables()
        live = self.get('current')
        live_etag = live[1] if live is not None else None
        if expected_etag is None:
            if live_etag is not None:
                raise CasConflictError('KV CAS conflict: current pointer already exists')
        elif live_etag != expected_etag:
            raise CasConflictError(f'KV CAS conflict: expected current etag {expected_etag}, found {live_etag}')
        req = urllib.request.Request(self._value_url('current'), data=data, headers=self._headers({'Content-Type': 'application/json'}), method='PUT')
        with urllib.request.urlopen(req, timeout=30):
            return sha256_bytes(data)


def _version_semver_key(ver: str) -> tuple:
    core, _, pre = ver.partition('-')
    nums = tuple(int(p) for p in core.split('.'))
    if not pre:
        return (nums, 1, ())
    parts = tuple((0, int(p)) if p.isdigit() else (1, p) for p in pre.split('.'))
    return (nums, 0, parts)


def build_index_documents(snapshot: dict) -> tuple[dict, dict]:
    """Build deterministic /-/all and /-/v1/search documents from a Catalog v4 snapshot."""
    public_base = snapshot['publicBase']
    all_doc = {'_updated': 0}
    search_objects = []
    for name, catalog in sorted(snapshot['packages'].items()):
        summary = catalog.get('summary') or {}
        versions = {}
        for ver, item in catalog['versions'].items():
            pilot = {'sourceCommit': item['sourceCommit']}
            for field in ('sourceTree', 'deliveryProfile', 'deliveryPolicyVersion',
                          'fullSourceSha256', 'excludedFileCount', 'excludedFilesSha256'):
                if field in item and item[field] is not None:
                    pilot[field] = item[field]
            versions[ver] = {
                'name': name,
                'version': ver,
                **summary,
                'dependencies': item.get('dependencies') or {},
                'zgsPilot': pilot,
                'dist': {
                    'integrity': item['sha512'],
                    'tarball': f'{public_base}/{name}/-/{item["asset"]}',
                },
            }
        tags = catalog.get('tags') or {'preview': list(versions)[-1]}
        all_doc[name] = {
            'name': name,
            **summary,
            'versions': versions,
            'dist-tags': tags,
        }
        latest_ver = tags.get('latest') or tags.get('preview') or list(versions)[-1]
        search_objects.append({
            'package': {
                'name': name,
                'version': latest_ver,
                'description': summary.get('description'),
                'links': {'npm': f'{public_base}/{name}'},
            }
        })
    search_doc = {
        'objects': search_objects,
        'total': len(search_objects),
        'time': snapshot.get('updatedAt') or '2026-11-17T00:00:00Z',
    }
    return all_doc, search_doc


def read_current(backend, *, hmac_key: str | None = None) -> tuple[dict | None, str | None]:
    raw = backend.get('current')
    if raw is None:
        return None, None
    data, etag = raw
    pointer = json.loads(data.decode('utf-8'))
    if pointer.get('schemaVersion') != SCHEMA_VERSION:
        raise ValueError(f"Unsupported Catalog pointer schemaVersion: {pointer.get('schemaVersion')}")
    if hmac_key is not None and not verify_pointer_signature(pointer, hmac_key):
        raise ValueError('Catalog current pointer HMAC signature verification failed')
    return pointer, etag


def read_snapshot(backend, pointer: dict) -> dict:
    got = backend.get(pointer['rootKey'])
    if got is None:
        raise ValueError('Missing catalog snapshot object: ' + pointer['rootKey'])
    data, _ = got
    if sha256_bytes(data) != pointer['rootSha256']:
        raise ValueError('Catalog snapshot digest mismatch for ' + pointer['rootKey'])
    return json.loads(data.decode('utf-8'))


def stage_signed_blobs(backend, signed_root: Path, signed_release: dict) -> dict[str, dict]:
    """Upload immutable signed .tgz blobs into blobs/sha256/<sha256> without mutating `current`."""
    staged = {}
    for name, record in sorted(signed_release['packages'].items()):
        archive_path = signed_root / name / record['asset']
        raw = archive_path.read_bytes()
        verify_bytes(raw, record)
        blob_key = f"blobs/sha256/{record['sha256']}"
        backend.put_immutable(blob_key, raw, content_type='application/gzip')
        staged[name] = {'blobKey': blob_key, 'sha256': record['sha256'], 'bytes': len(raw)}
    return staged


def commit_release_v4(
    backend,
    *,
    entries: list[dict],
    release_id: str,
    signed_root: Path | None = None,
    public_base: str = PUBLIC,
    hmac_key: str | None = None,
    store_blobs: bool | None = None,
    github_base: str | None = None,
) -> dict:
    """Atomically stage immutable objects and flip `current` pointer via CAS.

    `entries`: list of {'name', 'version', 'record', 'metadata', optional 'archivePath'}.
    When `store_blobs` is False (e.g. Workers KV metadata-only mode), `.tgz` blobs remain on
    Worker01 + immutable GitHub Releases while all metadata, indexes, and the signed pointer live in CAS.
    """
    if not entries:
        raise ValueError('Cannot commit an empty Catalog v4 release')
    if store_blobs is None:
        store_blobs = getattr(backend, 'stores_blobs', True)
    current_ptr, current_etag = read_current(backend, hmac_key=hmac_key)
    if current_ptr is not None:
        prev_snapshot = read_snapshot(backend, current_ptr)
        next_gen = int(current_ptr['generation']) + 1
        prev_root_sha = current_ptr['rootSha256']
    else:
        prev_snapshot = {'schemaVersion': SCHEMA_VERSION, 'publicBase': public_base, 'packages': {}}
        next_gen = 1
        prev_root_sha = ''

    if prev_snapshot.get('publicBase') != public_base:
        raise ValueError('Catalog v4 publicBase differs from previous snapshot')

    snapshot = deepcopy(prev_snapshot)
    snapshot['schemaVersion'] = SCHEMA_VERSION
    snapshot['generation'] = next_gen
    snapshot['previousRootSha256'] = prev_root_sha
    snapshot['releaseId'] = release_id
    snapshot['updatedAt'] = datetime.now(timezone.utc).isoformat(timespec='seconds').replace('+00:00', 'Z')

    # 1. Stage immutable blobs and per-version metadata JSON
    touched_packages: dict[str, dict] = {}
    for entry in entries:
        name = entry['name']
        ver = entry['version']
        record = deepcopy(entry['record'])
        meta = deepcopy(entry['metadata'])
        if not PACKAGE.fullmatch(name) or not VERSION.fullmatch(ver) or record['asset'] != f'{name}-{ver}.tgz':
            raise ValueError('Invalid Catalog v4 package release identity: ' + str(name))
        check_version(name, ver, meta, record)

        product = snapshot['packages'].setdefault(name, {'versions': {}, 'tags': {}, 'summary': {}})
        if ver in product['versions']:
            raise ValueError(f'Preserve already admitted immutable version {name}@{ver}')

        archive_path = entry.get('archivePath')
        if archive_path is None and signed_root is not None:
            cand = signed_root / name / record['asset']
            if cand.is_file():
                archive_path = cand
        blob_key = f"blobs/sha256/{record['sha256']}"
        if store_blobs:
            if archive_path is not None:
                raw = Path(archive_path).read_bytes()
                verify_bytes(raw, record)
                backend.put_immutable(blob_key, raw, content_type='application/gzip')
            elif not backend.exists(blob_key):
                raise ValueError(f'Missing immutable tarball blob for {name}@{ver}: {blob_key}')
            record['blobKey'] = blob_key
        elif github_base:
            record['githubBase'] = github_base
        if github_base and not product.get('githubBase'):
            product['githubBase'] = github_base

        ver_bytes = canonical_json_bytes(meta)
        ver_sha = sha256_bytes(ver_bytes)
        ver_key = f'versions/{name}/{ver}/{ver_sha}.json'
        backend.put_immutable(ver_key, ver_bytes, content_type='application/json')

        record['recordKey'] = ver_key
        record['recordSha256'] = ver_sha
        product['versions'][ver] = record
        product['summary'] = {key: meta[key] for key in SUMMARY if key in meta}
        channel = 'preview' if '-' in ver else 'latest'
        old_tag = product['tags'].get(channel)
        if old_tag is None or _version_semver_key(old_tag) < _version_semver_key(ver):
            product['tags'][channel] = ver

        # Load prior full package metadata if not yet loaded
        if name not in touched_packages:
            existing_versions = {}
            prev_pkg = prev_snapshot.get('packages', {}).get(name)
            if prev_pkg and prev_pkg.get('metaKey'):
                got = backend.get(prev_pkg['metaKey'])
                if got is None or sha256_bytes(got[0]) != prev_pkg.get('metaSha256'):
                    raise ValueError(f'Previous immutable metadata missing or corrupt for {name}')
                existing_doc = json.loads(got[0].decode('utf-8'))
                existing_versions = dict(existing_doc.get('versions') or {})
            touched_packages[name] = {
                'name': name,
                **product['summary'],
                'versions': existing_versions,
                'dist-tags': dict(product['tags']),
            }
        touched_packages[name].update(product['summary'])
        touched_packages[name]['versions'][ver] = meta
        touched_packages[name]['dist-tags'] = dict(product['tags'])

    # 2. Validate cohort dependency closure across all admitted packages
    for name, product in snapshot['packages'].items():
        for ver, rec in product['versions'].items():
            for dep, pin in (rec.get('dependencies') or {}).items():
                if PACKAGE.fullmatch(dep) and pin not in snapshot['packages'].get(dep, {}).get('versions', {}):
                    raise ValueError(f'Candidate dependency is not admitted: {name}@{ver} needs {dep}@{pin}')

    # 3. Validate immutability of every previously admitted version
    for name, old_pkg in prev_snapshot.get('packages', {}).items():
        new_pkg = snapshot['packages'].get(name)
        if new_pkg is None:
            raise ValueError(f'Previously admitted package removed: {name}')
        for ver, old_rec in old_pkg.get('versions', {}).items():
            new_rec = new_pkg['versions'].get(ver)
            if new_rec != old_rec:
                raise ValueError(f'Previously admitted version altered: {name}@{ver}')

    # 4. Write updated immutable per-package metadata documents
    for name, doc in touched_packages.items():
        pkg_bytes = canonical_json_bytes(doc)
        pkg_sha = sha256_bytes(pkg_bytes)
        pkg_key = f'packages/{name}/{pkg_sha}.json'
        backend.put_immutable(pkg_key, pkg_bytes, content_type='application/json')
        snapshot['packages'][name]['metaKey'] = pkg_key
        snapshot['packages'][name]['metaSha256'] = pkg_sha

    # 5. Write immutable Catalog v4 snapshot + pre-built /-/all & /-/v1/search indexes
    snap_bytes = canonical_json_bytes(snapshot)
    root_sha = sha256_bytes(snap_bytes)
    root_key = f'catalog/{next_gen:010d}/{root_sha}.json'
    backend.put_immutable(root_key, snap_bytes, content_type='application/json')

    all_doc, search_doc = build_index_documents(snapshot)
    all_bytes = canonical_json_bytes(all_doc)
    search_bytes = canonical_json_bytes(search_doc)
    all_key = f'indexes/{root_sha}/all.json'
    search_key = f'indexes/{root_sha}/search.json'
    all_sha = backend.put_immutable(all_key, all_bytes, content_type='application/json')
    search_sha = backend.put_immutable(search_key, search_bytes, content_type='application/json')

    # 6. Build and atomically CAS-commit `current` pointer
    pointer = {
        'schemaVersion': SCHEMA_VERSION,
        'generation': next_gen,
        'rootSha256': root_sha,
        'rootKey': root_key,
        'previousRootSha256': prev_root_sha,
        'releaseId': release_id,
        'updatedAt': snapshot['updatedAt'],
        'publicBase': public_base,
        'indexes': {
            'allKey': all_key,
            'allSha256': all_sha,
            'searchKey': search_key,
            'searchSha256': search_sha,
        },
    }
    if hmac_key is not None:
        pointer['signature'] = sign_pointer_payload(pointer, hmac_key)
    backend.cas_put_current(canonical_json_bytes(pointer), current_etag)
    return pointer


def rollback_pointer(
    backend,
    *,
    target_root_key: str,
    target_root_sha256: str,
    release_id: str,
    hmac_key: str | None = None,
) -> dict:
    """Monotonically advance generation pointing back to a verified prior immutable catalog snapshot."""
    current_ptr, current_etag = read_current(backend, hmac_key=hmac_key)
    if current_ptr is None:
        raise ValueError('Cannot rollback without an existing current pointer')
    got = backend.get(target_root_key)
    if got is None or sha256_bytes(got[0]) != target_root_sha256:
        raise ValueError('Target rollback catalog snapshot is missing or digest differs')
    all_key = f'indexes/{target_root_sha256}/all.json'
    search_key = f'indexes/{target_root_sha256}/search.json'
    all_got = backend.get(all_key)
    search_got = backend.get(search_key)
    if all_got is None or search_got is None:
        raise ValueError('Target rollback indexes are missing')
    snap = json.loads(got[0].decode('utf-8'))
    next_gen = int(current_ptr['generation']) + 1
    pointer = {
        'schemaVersion': SCHEMA_VERSION,
        'generation': next_gen,
        'rootSha256': target_root_sha256,
        'rootKey': target_root_key,
        'previousRootSha256': current_ptr['rootSha256'],
        'releaseId': release_id,
        'rolledBackFrom': current_ptr['rootSha256'],
        'updatedAt': datetime.now(timezone.utc).isoformat(timespec='seconds').replace('+00:00', 'Z'),
        'publicBase': snap['publicBase'],
        'indexes': {
            'allKey': all_key,
            'allSha256': sha256_bytes(all_got[0]),
            'searchKey': search_key,
            'searchSha256': sha256_bytes(search_got[0]),
        },
    }
    if hmac_key is not None:
        pointer['signature'] = sign_pointer_payload(pointer, hmac_key)
    backend.cas_put_current(canonical_json_bytes(pointer), current_etag)
    return pointer


def migrate_manifest_to_v4(
    manifest_path: Path,
    backend,
    *,
    release_id: str = 'migrate-v3-to-v4',
    hmac_key: str | None = None,
) -> dict:
    """Bootstrap Generation 1 Catalog v4 objects + `current` pointer from an embedded release-manifest.mjs."""
    legacy = catalog_json(manifest_path)
    public_base = legacy['publicBase']
    snapshot = {
        'schemaVersion': SCHEMA_VERSION,
        'generation': 1,
        'previousRootSha256': '',
        'releaseId': release_id,
        'updatedAt': legacy.get('updatedAt') or datetime.now(timezone.utc).isoformat(timespec='seconds').replace('+00:00', 'Z'),
        'publicBase': public_base,
        'packages': {},
    }
    for name, catalog in sorted(legacy['packages'].items()):
        summary = catalog.get('summary') or {}
        tags = catalog.get('tags') or {'preview': list(catalog['versions'])[-1]}
        pkg_versions_meta = {}
        pkg_versions_rec = {}
        for ver, item in catalog['versions'].items():
            rec = deepcopy(item)
            pilot = {'sourceCommit': item['sourceCommit']}
            for field in ('sourceTree', 'deliveryProfile', 'deliveryPolicyVersion',
                          'fullSourceSha256', 'excludedFileCount', 'excludedFilesSha256'):
                if field in item and item[field] is not None:
                    pilot[field] = item[field]
            meta = {
                'name': name,
                'version': ver,
                **summary,
                'dependencies': item.get('dependencies') or {},
                'zgsPilot': pilot,
                'dist': {
                    'integrity': item['sha512'],
                    'tarball': f'{public_base}/{name}/-/{item["asset"]}',
                },
            }
            ver_bytes = canonical_json_bytes(meta)
            ver_sha = sha256_bytes(ver_bytes)
            ver_key = f'versions/{name}/{ver}/{ver_sha}.json'
            backend.put_immutable(ver_key, ver_bytes, content_type='application/json')
            rec['blobKey'] = f"blobs/sha256/{item['sha256']}"
            rec['recordKey'] = ver_key
            rec['recordSha256'] = ver_sha
            if 'githubBase' not in rec and catalog.get('githubBase'):
                rec['githubBase'] = catalog['githubBase']
            pkg_versions_rec[ver] = rec
            pkg_versions_meta[ver] = meta
        pkg_doc = {'name': name, **summary, 'versions': pkg_versions_meta, 'dist-tags': tags}
        pkg_bytes = canonical_json_bytes(pkg_doc)
        pkg_sha = sha256_bytes(pkg_bytes)
        pkg_key = f'packages/{name}/{pkg_sha}.json'
        backend.put_immutable(pkg_key, pkg_bytes, content_type='application/json')
        snapshot['packages'][name] = {
            'summary': summary,
            'tags': tags,
            'githubBase': catalog.get('githubBase'),
            'metadataAsset': catalog.get('metadataAsset'),
            'metaKey': pkg_key,
            'metaSha256': pkg_sha,
            'versions': pkg_versions_rec,
        }

    snap_bytes = canonical_json_bytes(snapshot)
    root_sha = sha256_bytes(snap_bytes)
    root_key = f'catalog/0000000001/{root_sha}.json'
    backend.put_immutable(root_key, snap_bytes, content_type='application/json')
    all_doc, search_doc = build_index_documents(snapshot)
    all_key = f'indexes/{root_sha}/all.json'
    search_key = f'indexes/{root_sha}/search.json'
    all_sha = backend.put_immutable(all_key, canonical_json_bytes(all_doc), content_type='application/json')
    search_sha = backend.put_immutable(search_key, canonical_json_bytes(search_doc), content_type='application/json')
    pointer = {
        'schemaVersion': SCHEMA_VERSION,
        'generation': 1,
        'rootSha256': root_sha,
        'rootKey': root_key,
        'previousRootSha256': '',
        'releaseId': release_id,
        'updatedAt': snapshot['updatedAt'],
        'publicBase': public_base,
        'indexes': {
            'allKey': all_key,
            'allSha256': all_sha,
            'searchKey': search_key,
            'searchSha256': search_sha,
        },
    }
    if hmac_key is not None:
        pointer['signature'] = sign_pointer_payload(pointer, hmac_key)
    backend.cas_put_current(canonical_json_bytes(pointer), None)
    return pointer


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='cmd', required=True)
    for name, help_text in (
        ('migrate', 'Migrate embedded release-manifest.mjs to a Catalog v4 CAS backend (local dir or Cloudflare KV)'),
        ('status', 'Read current Catalog v4 pointer from a CAS backend'),
    ):
        p = sub.add_parser(name, help=help_text)
        p.add_argument('--store-dir', type=Path)
        p.add_argument('--kv-namespace-id')
        p.add_argument('--node', default='node')
        p.add_argument('--wrangler', default=os.environ.get('ZE_RELEASE_WRANGLER'))
        p.add_argument('--hmac-key-env', default='ZE_CATALOG_HMAC_KEY')
        p.add_argument('--hmac-key-file', type=Path)
        if name == 'migrate':
            p.add_argument('--manifest', type=Path, required=True)
            p.add_argument('--release-id', default='migrate-v3-to-v4')
    args = parser.parse_args()
    if args.kv_namespace_id:
        if not args.wrangler:
            parser.error('--kv-namespace-id requires --wrangler or ZE_RELEASE_WRANGLER')
        backend = WranglerKvBackend(args.kv_namespace_id, args.node, args.wrangler)
    elif args.store_dir:
        backend = LocalCasBackend(args.store_dir)
    else:
        parser.error('Specify either --store-dir or --kv-namespace-id')
    key = load_hmac_key(key_file=args.hmac_key_file, env_var=args.hmac_key_env)
    if args.cmd == 'migrate':
        ptr = migrate_manifest_to_v4(args.manifest.resolve(), backend, release_id=args.release_id, hmac_key=key)
        print(json.dumps(ptr, indent=2, ensure_ascii=False))
    else:
        ptr, etag = read_current(backend, hmac_key=key)
        print(json.dumps({'pointer': ptr, 'etag': etag}, indent=2, ensure_ascii=False))


if __name__ == '__main__':
    main()
