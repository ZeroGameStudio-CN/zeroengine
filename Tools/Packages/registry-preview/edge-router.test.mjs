import {test} from 'node:test';
import assert from 'node:assert/strict';
import router, {handle} from './edge-router.mjs';
import release from './release-manifest.mjs';

const env = {ORIGIN_URL: 'https://private-origin.example', ORIGIN_KEY: 'test-only-origin-key'};
const core = 'com.zerogamestudio.zeroengine.console';
const coreCatalog = release.packages[core];
function metadata(name = core) {
  const catalog = release.packages[name];
  const versions = catalog.versions;
  return {name, 'dist-tags': catalog.tags ?? {pilot: Object.keys(versions).at(-1)},
    versions: Object.fromEntries(Object.entries(versions).map(([version, item]) => [version, {
      name, version, description: 'Preview', zgsPilot: {
        sourceCommit: item.sourceCommit,
        ...(item.sourceTree ? {sourceTree: item.sourceTree} : {}),
        ...(item.deliveryProfile ? {deliveryProfile: item.deliveryProfile} : {}),
        ...(item.deliveryPolicyVersion !== undefined ? {deliveryPolicyVersion: item.deliveryPolicyVersion} : {}),
        ...(item.fullSourceSha256 ? {fullSourceSha256: item.fullSourceSha256} : {}),
        ...(item.excludedFileCount !== undefined ? {excludedFileCount: item.excludedFileCount} : {}),
        ...(item.excludedFilesSha256 ? {excludedFilesSha256: item.excludedFilesSha256} : {}),
      },
      dependencies: item.dependencies,
      dist: {integrity: item.sha512, tarball: `${release.publicBase}/${name}/-/${item.asset}`}
    }]))};
}
const response = value => new Response(JSON.stringify(value), {headers: {'Content-Type': 'application/json'}});
const clean = value => JSON.parse(JSON.stringify(value));
const req = (path = `/${core}`, method = 'GET') => new Request(release.publicBase + path, {method});

test('public writes and unknown paths never reach a source', async () => {
  const fetcher = () => assert.fail('A rejected request reached an origin');
  assert.equal((await handle(req(`/${core}`, 'PUT'), env, fetcher)).status, 405);
  assert.equal((await handle(req('/-/user/private'), env, fetcher)).status, 404);
  assert.equal((await handle(req(`/${core}/not-published`), env, fetcher)).status, 404);
  assert.equal((await handle(req(`/${core}.extra`), env, fetcher)).status, 404);
});

test('verified primary metadata keeps URLs and strips client credentials', async () => {
  let count = 0;
  const input = new Request(release.publicBase + '/' + core, {headers: {Authorization: 'client-secret', Cookie: 'client-cookie'}});
  const result = await handle(input, env, async (url, init) => {
    count++; assert.equal(new URL(url).hostname, 'private-origin.example');
    assert.equal(init.headers['X-ZE-Origin-Key'], env.ORIGIN_KEY);
    assert.equal(init.headers.Authorization, undefined); assert.equal(init.headers.Cookie, undefined);
    assert.equal(init.redirect, 'manual');
    return response(metadata());
  });
  assert.equal(count, 1); assert.equal(result.headers.get('X-ZE-Package-Source'), 'worker01');
  assert.deepEqual(await result.json(), clean(metadata()));
});

test('an unreachable primary automatically uses the immutable GitHub metadata', async () => {
  const urls = [];
  const result = await handle(req(), env, async (url, init) => {
    urls.push(url);
    if (urls.length === 1) throw new Error('offline');
    assert.equal(url, coreCatalog.githubBase + coreCatalog.metadataAsset);
    assert.equal(init.headers['X-ZE-Origin-Key'], undefined);
    return response(metadata());
  });
  assert.equal(result.status, 200); assert.equal(result.headers.get('X-ZE-Package-Source'), 'github');
  assert.deepEqual(await result.json(), clean(metadata())); assert.equal(urls.length, 2);
});

test('origin authorization failures do not bypass access control via backup', async () => {
  let count = 0;
  const result = await handle(req(), env, async () => { count++; return new Response('', {status: 403}); });
  assert.equal(result.status, 403); assert.equal(count, 1);
});

test('wrong provenance falls back, and an unverified backup fails closed', async () => {
  const bad = metadata(); bad.versions[Object.keys(coreCatalog.versions)[0]].zgsPilot.sourceCommit = 'invalid';
  let count = 0;
  const recovered = await handle(req(), env, async () => response(++count === 1 ? bad : metadata()));
  assert.equal(recovered.headers.get('X-ZE-Package-Source'), 'github');
  const failed = await handle(req(), env, async () => response(bad));
  assert.equal(failed.status, 503);
});

test('invalid artifact bytes are never delivered from either source', async () => {
  const item = Object.values(coreCatalog.versions)[0]; let count = 0;
  const result = await handle(req(`/${core}/-/${item.asset}`), env,
    async () => { count++; return new Response('corrupt'); });
  assert.equal(result.status, 503); assert.equal(count, 2);
});

test('search and all use zero upstream calls, while the version and HEAD still use normal fallback', async () => {
  const fetcher = async url => {
    if (url.startsWith(env.ORIGIN_URL)) return new Response('', {status: 503});
    const name = Object.keys(release.packages).find(name => {
      const catalog = release.packages[name];
      return url === catalog.githubBase + catalog.metadataAsset;
    });
    return response(metadata(name));
  };
  const noFetch = () => assert.fail('Package discovery used an upstream request');
  const search = await handle(req('/-/v1/search?text=anything'), env, noFetch);
  assert.equal(search.headers.get('X-ZE-Package-Source'), 'catalog');
  assert.deepEqual((await search.json()).objects.map(item => item.package.name), Object.keys(release.packages));
  const version = Object.keys(coreCatalog.versions)[0];
  assert.equal((await (await handle(req(`/${core}/${version}`), env, fetcher)).json()).version, version);
  assert.deepEqual(Object.keys(await (await handle(req('/-/all'), env, noFetch)).json()).slice(1), Object.keys(release.packages));
  const head = await handle(req('/-/ping', 'HEAD'), env, fetcher);
  assert.equal(head.status, 200); assert.equal(await head.text(), '');
});

test('a frontend with mismatched dependency metadata is never served', async () => {
  const name = core + '.quantum';
  const bad = metadata(name);
  Object.values(bad.versions)[0].dependencies = {[core]: 'wrong-version'};
  const result = await handle(req(`/${name}`), env, async () => response(bad));
  assert.equal(result.status, 503);
});

test('all v3 delivery provenance fields are validated and exposed in /-/all', async () => {
  const pkg = 'com.zerogamestudio.zeroengine.render.urp';
  const v3Version = Object.keys(release.packages[pkg].versions).find(v => release.packages[pkg].versions[v].deliveryProfile);
  assert.ok(v3Version, 'expected a v3 catalog version for render.urp');
  const expected = release.packages[pkg].versions[v3Version];

  const allResp = await handle(req('/-/all'), env, () => assert.fail('must not fetch'));
  const allJson = await allResp.json();
  const indexedPilot = allJson[pkg].versions[v3Version].zgsPilot;
  assert.equal(indexedPilot.deliveryProfile, expected.deliveryProfile);
  assert.equal(indexedPilot.deliveryPolicyVersion, expected.deliveryPolicyVersion);
  assert.equal(indexedPilot.fullSourceSha256, expected.fullSourceSha256);
  assert.equal(indexedPilot.excludedFileCount, expected.excludedFileCount);
  assert.equal(indexedPilot.excludedFilesSha256, expected.excludedFilesSha256);

  for (const [field, badValue] of [
    ['deliveryProfile', 'consumer-v1'],
    ['deliveryPolicyVersion', 99],
    ['fullSourceSha256', '0'.repeat(64)],
    ['excludedFileCount', 7],
    ['excludedFilesSha256', 'f'.repeat(64)],
  ]) {
    const tampered = metadata(pkg);
    tampered.versions[v3Version].zgsPilot[field] = badValue;
    const res = await handle(req(`/${pkg}`), env, async () => response(tampered));
    assert.equal(res.status, 503, `expected 503 when ${field} is tampered`);
  }
});

test('Cloudflare entry ignores ExecutionContext as a fetch implementation', async () => {
  const original = globalThis.fetch;
  globalThis.fetch = async () => response(metadata());
  try { assert.equal((await router.fetch(req(), env, {waitUntil() {}})).status, 200); }
  finally { globalThis.fetch = original; }
});

test('R2 CAS v4 serves O(1) version, >512KiB metadata, verified tarballs, indexes, and fails closed on HMAC/digest tamper', async () => {
  const enc = new TextEncoder();
  const store = new Map();
  const bucket = {
    async get(key) {
      const data = store.get(key);
      if (!data) return null;
      return {async arrayBuffer() { return data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength); }};
    },
  };
  async function sha256(bytes) {
    const d = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
    return Array.from(d, b => b.toString(16).padStart(2, '0')).join('');
  }
  function canonicalSort(v) {
    if (Array.isArray(v)) return v.map(canonicalSort);
    if (v && typeof v === 'object') {
      const o = {};
      for (const k of Object.keys(v).sort()) o[k] = canonicalSort(v[k]);
      return o;
    }
    return v;
  }
  function canonicalBytes(v) { return enc.encode(JSON.stringify(canonicalSort(v)) + '\n'); }
  async function signPointer(ptr, keyText) {
    const unsigned = {...ptr}; delete unsigned.signature;
    const key = await crypto.subtle.importKey('raw', enc.encode(keyText), {name: 'HMAC', hash: 'SHA-256'}, false, ['sign']);
    const mac = new Uint8Array(await crypto.subtle.sign('HMAC', key, canonicalBytes(unsigned)));
    return Array.from(mac, b => b.toString(16).padStart(2, '0')).join('');
  }

  const pkg = 'com.zerogamestudio.zeroengine.big';
  const ver = '1.2.3';
  const asset = `${pkg}-${ver}.tgz`;
  const tarballBytes = enc.encode('signed-r2-tarball-payload');
  const tarballSha = await sha256(tarballBytes);
  const blobKey = `blobs/sha256/${tarballSha}`;
  store.set(blobKey, tarballBytes);

  const verDoc = {
    name: pkg, version: ver, description: 'Big pkg',
    dist: {integrity: 'sha512-test', tarball: `${release.publicBase}/${pkg}/-/${asset}`},
    zgsPilot: {sourceCommit: 'a'.repeat(40)},
  };
  const verBytes = canonicalBytes(verDoc);
  const verSha = await sha256(verBytes);
  const verKey = `versions/${pkg}/${ver}/${verSha}.json`;
  store.set(verKey, verBytes);

  // Oversized metadata (>512 KiB) to prove R2 CAS eliminates the legacy 512 KiB single-package ceiling.
  const largeDoc = {name: pkg, 'dist-tags': {latest: ver}, versions: {[ver]: verDoc}, padding: 'x'.repeat(600 * 1024)};
  const metaBytes = canonicalBytes(largeDoc);
  assert.ok(metaBytes.byteLength > 512 * 1024);
  const metaSha = await sha256(metaBytes);
  const metaKey = `packages/${pkg}/${metaSha}.json`;
  store.set(metaKey, metaBytes);

  const snapshot = {
    schemaVersion: 4, generation: 1, publicBase: release.publicBase, updatedAt: '2026-12-28T12:00:00Z',
    packages: {
      [pkg]: {
        metaKey, metaSha256: metaSha, tags: {latest: ver}, summary: {description: 'Big pkg'},
        versions: {[ver]: {asset, bytes: tarballBytes.byteLength, sha256: tarballSha, sha512: 'sha512-test',
          sourceCommit: 'a'.repeat(40), blobKey, recordKey: verKey, recordSha256: verSha}},
      },
    },
  };
  const snapBytes = canonicalBytes(snapshot);
  const rootSha = await sha256(snapBytes);
  const rootKey = `catalog/0000000001/${rootSha}.json`;
  store.set(rootKey, snapBytes);

  const allBytes = canonicalBytes({_updated: 0, [pkg]: {name: pkg, versions: {[ver]: verDoc}, 'dist-tags': {latest: ver}}});
  const allSha = await sha256(allBytes);
  const allKey = `indexes/${rootSha}/all.json`;
  store.set(allKey, allBytes);

  const searchBytes = canonicalBytes({objects: [{package: {name: pkg, version: ver}}], total: 1, time: snapshot.updatedAt});
  const searchSha = await sha256(searchBytes);
  const searchKey = `indexes/${rootSha}/search.json`;
  store.set(searchKey, searchBytes);

  const hmacKey = 'unit-test-hmac-secret';
  const pointer = {
    schemaVersion: 4, generation: 1, rootSha256: rootSha, rootKey, previousRootSha256: '',
    releaseId: 'rel-001', updatedAt: snapshot.updatedAt, publicBase: release.publicBase,
    indexes: {allKey, allSha256: allSha, searchKey, searchSha256: searchSha},
  };
  pointer.signature = await signPointer(pointer, hmacKey);
  store.set('current', canonicalBytes(pointer));

  const r2Env = {ZE_CATALOG_R2: bucket, CATALOG_HMAC_KEY: hmacKey};
  const noFetch = () => assert.fail('R2 CAS must not invoke upstream fetcher');

  const vResp = await handle(req(`/${pkg}/${ver}`), r2Env, noFetch);
  assert.equal(vResp.status, 200);
  assert.equal(vResp.headers.get('X-ZE-Package-Source'), 'r2-cas');
  assert.equal((await vResp.json()).version, ver);

  const mResp = await handle(req(`/${pkg}`), r2Env, noFetch);
  assert.equal(mResp.status, 200);
  assert.ok((await mResp.json()).padding.length === 600 * 1024);

  const tResp = await handle(req(`/${pkg}/-/${asset}`), r2Env, noFetch);
  assert.equal(tResp.status, 200);
  assert.equal(tResp.headers.get('ETag'), `"${tarballSha}"`);
  assert.equal(await tResp.text(), 'signed-r2-tarball-payload');

  const allResp = await handle(req('/-/all'), r2Env, noFetch);
  assert.equal(allResp.status, 200);
  assert.ok((await allResp.json())[pkg]);

  // Tamper HMAC or omit CATALOG_HMAC_KEY -> 503 fail closed
  const badHmacEnv = {ZE_CATALOG_R2: bucket, CATALOG_HMAC_KEY: 'wrong-key'};
  assert.equal((await handle(req(`/${pkg}/${ver}`), badHmacEnv, noFetch)).status, 503);
  const missingKeyEnv = {ZE_CATALOG_R2: bucket};
  assert.equal((await handle(req(`/${pkg}/${ver}`), missingKeyEnv, noFetch)).status, 503);

  // Tamper version object bytes -> 503 fail closed
  store.set(verKey, enc.encode('{"tampered":true}'));
  assert.equal((await handle(req(`/${pkg}/${ver}`), r2Env, noFetch)).status, 503);
});

test('KV CAS v4 serves metadata/indexes from edge KV with cacheTtl and tarballs from Worker01 with GitHub failover', async () => {
  const enc = new TextEncoder();
  const store = new Map();
  const getOpts = [];
  const kv = {
    async get(key, opts) {
      getOpts.push({key, opts});
      const data = store.get(key);
      if (!data) return null;
      return data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength);
    },
  };
  async function sha256(bytes) {
    const d = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
    return Array.from(d, b => b.toString(16).padStart(2, '0')).join('');
  }
  function canonicalSort(v) {
    if (Array.isArray(v)) return v.map(canonicalSort);
    if (v && typeof v === 'object') {
      const o = {};
      for (const k of Object.keys(v).sort()) o[k] = canonicalSort(v[k]);
      return o;
    }
    return v;
  }
  function canonicalBytes(v) { return enc.encode(JSON.stringify(canonicalSort(v)) + '\n'); }
  async function signPointer(ptr, keyText) {
    const unsigned = {...ptr}; delete unsigned.signature;
    const key = await crypto.subtle.importKey('raw', enc.encode(keyText), {name: 'HMAC', hash: 'SHA-256'}, false, ['sign']);
    const mac = new Uint8Array(await crypto.subtle.sign('HMAC', key, canonicalBytes(unsigned)));
    return Array.from(mac, b => b.toString(16).padStart(2, '0')).join('');
  }

  const pkg = 'com.zerogamestudio.zeroengine.kvdemo';
  const ver = '2.0.0';
  const asset = `${pkg}-${ver}.tgz`;
  const tarballBytes = enc.encode('signed-kv-mode-tarball-payload');
  const tarballSha = await sha256(tarballBytes);

  const verDoc = {
    name: pkg, version: ver, description: 'KV demo',
    dist: {integrity: 'sha512-kv', tarball: `${release.publicBase}/${pkg}/-/${asset}`},
    zgsPilot: {sourceCommit: 'b'.repeat(40)},
  };
  const verBytes = canonicalBytes(verDoc);
  const verSha = await sha256(verBytes);
  const verKey = `versions/${pkg}/${ver}/${verSha}.json`;
  store.set(verKey, verBytes);

  const metaDoc = {name: pkg, 'dist-tags': {latest: ver}, versions: {[ver]: verDoc}};
  const metaBytes = canonicalBytes(metaDoc);
  const metaSha = await sha256(metaBytes);
  const metaKey = `packages/${pkg}/${metaSha}.json`;
  store.set(metaKey, metaBytes);

  const ghBase = 'https://github.com/ZeroGameStudio-CN/zeroengine/releases/download/ze-kv-test/';
  const snapshot = {
    schemaVersion: 4, generation: 1, publicBase: release.publicBase, updatedAt: '2026-12-28T15:00:00Z',
    packages: {
      [pkg]: {
        metaKey, metaSha256: metaSha, tags: {latest: ver}, summary: {description: 'KV demo'}, githubBase: ghBase,
        versions: {[ver]: {asset, bytes: tarballBytes.byteLength, sha256: tarballSha, sha512: 'sha512-kv',
          sourceCommit: 'b'.repeat(40), githubBase: ghBase, recordKey: verKey, recordSha256: verSha}},
      },
    },
  };
  const snapBytes = canonicalBytes(snapshot);
  const rootSha = await sha256(snapBytes);
  const rootKey = `catalog/0000000001/${rootSha}.json`;
  store.set(rootKey, snapBytes);

  const allBytes = canonicalBytes({_updated: 0, [pkg]: metaDoc});
  const allSha = await sha256(allBytes);
  const allKey = `indexes/${rootSha}/all.json`;
  store.set(allKey, allBytes);

  const searchBytes = canonicalBytes({objects: [{package: {name: pkg, version: ver}}], total: 1, time: snapshot.updatedAt});
  const searchSha = await sha256(searchBytes);
  const searchKey = `indexes/${rootSha}/search.json`;
  store.set(searchKey, searchBytes);

  const hmacKey = 'kv-test-hmac-secret';
  const pointer = {
    schemaVersion: 4, generation: 1, rootSha256: rootSha, rootKey, previousRootSha256: '',
    releaseId: 'rel-kv-1', updatedAt: snapshot.updatedAt, publicBase: release.publicBase,
    indexes: {allKey, allSha256: allSha, searchKey, searchSha256: searchSha},
  };
  pointer.signature = await signPointer(pointer, hmacKey);
  store.set('current', canonicalBytes(pointer));

  const kvEnv = {...env, ZE_CATALOG_KV: kv, CATALOG_HMAC_KEY: hmacKey};
  const noFetch = () => assert.fail('KV metadata endpoints must not call upstream');

  const ping = await handle(req('/-/ping'), kvEnv, noFetch);
  assert.equal(ping.status, 200);
  assert.equal(ping.headers.get('X-ZE-Package-Source'), 'kv-cas');

  const allResp = await handle(req('/-/all'), kvEnv, noFetch);
  assert.equal(allResp.status, 200);
  assert.equal(allResp.headers.get('X-ZE-Package-Source'), 'kv-cas');
  assert.ok((await allResp.json())[pkg]);

  const vResp = await handle(req(`/${pkg}/${ver}`), kvEnv, noFetch);
  assert.equal(vResp.status, 200);
  assert.equal(vResp.headers.get('X-ZE-Package-Source'), 'kv-cas');
  assert.equal((await vResp.json()).version, ver);

  // Pointer read must NOT set cacheTtl, whereas immutable objects MUST set 1y cacheTtl
  const ptrCall = getOpts.find(c => c.key === 'current');
  const immCall = getOpts.find(c => c.key === verKey);
  assert.equal(ptrCall.opts.cacheTtl, undefined);
  assert.equal(immCall.opts.cacheTtl, 31536000);

  // Tarball serves from Worker01 primary, and automatically fails over to GitHub if Worker01 is offline
  const tPrimary = await handle(req(`/${pkg}/-/${asset}`), kvEnv, async url => {
    assert.ok(url.startsWith(env.ORIGIN_URL));
    return new Response(tarballBytes);
  });
  assert.equal(tPrimary.status, 200);
  assert.equal(tPrimary.headers.get('X-ZE-Package-Source'), 'worker01');
  assert.equal(tPrimary.headers.get('ETag'), `"${tarballSha}"`);

  const urls = [];
  const tFailover = await handle(req(`/${pkg}/-/${asset}`), kvEnv, async url => {
    urls.push(url);
    if (urls.length === 1) throw new Error('worker01-power-outage');
    assert.equal(url, ghBase + asset);
    return new Response(tarballBytes);
  });
  assert.equal(tFailover.status, 200);
  assert.equal(tFailover.headers.get('X-ZE-Package-Source'), 'github');
  assert.equal(await tFailover.text(), 'signed-kv-mode-tarball-payload');
});
