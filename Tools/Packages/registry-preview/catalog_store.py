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
) -> dict:
    """Atomically stage immutable objects and flip `current` pointer via CAS.

    `entries`: list of {'name', 'version', 'record', 'metadata', optional 'archivePath'}.
    """
    if not entries:
        raise ValueError('Cannot commit an empty Catalog v4 release')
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
        if archive_path is not None:
            raw = Path(archive_path).read_bytes()
            verify_bytes(raw, record)
            backend.put_immutable(blob_key, raw, content_type='application/gzip')
        elif not backend.exists(blob_key):
            raise ValueError(f'Missing immutable tarball blob for {name}@{ver}: {blob_key}')

        ver_bytes = canonical_json_bytes(meta)
        ver_sha = sha256_bytes(ver_bytes)
        ver_key = f'versions/{name}/{ver}/{ver_sha}.json'
        backend.put_immutable(ver_key, ver_bytes, content_type='application/json')

        record['blobKey'] = blob_key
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
    mig = sub.add_parser('migrate', help='Migrate embedded release-manifest.mjs to a local Catalog v4 CAS directory')
    mig.add_argument('--manifest', type=Path, required=True)
    mig.add_argument('--store-dir', type=Path, required=True)
    mig.add_argument('--hmac-key-env', default='ZE_CATALOG_HMAC_KEY')
    st = sub.add_parser('status', help='Read current Catalog v4 pointer from a local CAS directory')
    st.add_argument('--store-dir', type=Path, required=True)
    args = parser.parse_args()
    backend = LocalCasBackend(args.store_dir)
    if args.cmd == 'migrate':
        key = os.environ.get(args.hmac_key_env) or None
        ptr = migrate_manifest_to_v4(args.manifest.resolve(), backend, hmac_key=key)
        print(json.dumps(ptr, indent=2, ensure_ascii=False))
    else:
        ptr, etag = read_current(backend)
        print(json.dumps({'pointer': ptr, 'etag': etag}, indent=2, ensure_ascii=False))


if __name__ == '__main__':
    main()
