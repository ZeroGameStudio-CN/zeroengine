import release from './release-manifest.mjs';

const MAX_METADATA = 512 * 1024;
const MAX_V4_OBJECT = 64 * 1024 * 1024;
const SHA256_RE = /^[a-f0-9]{64}$/;
const snapshotCache = new Map();

function routeLegacy(path) {
  for (const [name, catalog] of Object.entries(release.packages)) {
    if (path === `/${name}` || path === `/${name}/`) return {kind: 'metadata', name};
    for (const [version, item] of Object.entries(catalog.versions)) {
      if (path === `/${name}/${version}`) return {kind: 'version', name, version};
      if (path === `/${name}/-/${item.asset}`) return {kind: 'tarball', name, item};
    }
  }
  if (path === '/-/ping') return {kind: 'ping'};
  if (path === '/-/all') return {kind: 'all'};
  if (path === '/-/v1/search') return {kind: 'search'};
  return null;
}

function routeV4(path, snapshot) {
  if (path === '/-/ping') return {kind: 'ping'};
  if (path === '/-/all') return {kind: 'all'};
  if (path === '/-/v1/search') return {kind: 'search'};
  const trimmed = path.replace(/^\/+/, '').replace(/\/+$/, '');
  if (!trimmed) return null;
  const parts = trimmed.split('/');
  const name = parts[0];
  const catalog = snapshot.packages?.[name];
  if (!catalog) return null;
  if (parts.length === 1) return {kind: 'metadata', name, catalog};
  if (parts.length === 2) {
    const version = parts[1];
    const item = catalog.versions?.[version];
    return item ? {kind: 'version', name, version, item, catalog} : null;
  }
  if (parts.length === 3 && parts[1] === '-') {
    const asset = parts[2];
    for (const [version, item] of Object.entries(catalog.versions ?? {})) {
      if (item.asset === asset) return {kind: 'tarball', name, version, item, catalog};
    }
  }
  return null;
}

async function bytes(response, maximum) {
  const reader = response.body?.getReader();
  if (!reader) return new Uint8Array();
  const chunks = []; let size = 0;
  try {
    for (;;) {
      const {done, value} = await reader.read();
      if (done) break;
      size += value.byteLength;
      if (size > maximum) throw new Error('response-too-large');
      chunks.push(value);
    }
  } catch (error) { await reader.cancel(); throw error; }
  const result = new Uint8Array(size); let offset = 0;
  for (const chunk of chunks) { result.set(chunk, offset); offset += chunk.byteLength; }
  return result;
}

async function sha256Hex(data) {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', data));
  return Array.from(digest, value => value.toString(16).padStart(2, '0')).join('');
}

function canonicalSort(value) {
  if (Array.isArray(value)) return value.map(canonicalSort);
  if (value && typeof value === 'object') {
    const out = {};
    for (const key of Object.keys(value).sort()) out[key] = canonicalSort(value[key]);
    return out;
  }
  return value;
}

async function verifyPointerHmac(pointer, env) {
  const keyText = env?.CATALOG_HMAC_KEY;
  if (!keyText) {
    // Fail closed unless unsigned mode is explicitly opted in AND pointer has no signature.
    return env?.ALLOW_UNSIGNED_CATALOG === '1' && !pointer?.signature;
  }
  if (typeof pointer?.signature !== 'string' || !SHA256_RE.test(pointer.signature)) return false;
  const unsigned = {};
  for (const [k, v] of Object.entries(pointer)) {
    if (k !== 'signature') unsigned[k] = v;
  }
  const payload = new TextEncoder().encode(JSON.stringify(canonicalSort(unsigned)) + '\n');
  const key = await crypto.subtle.importKey(
    'raw', new TextEncoder().encode(keyText), {name: 'HMAC', hash: 'SHA-256'}, false, ['sign'],
  );
  const mac = new Uint8Array(await crypto.subtle.sign('HMAC', key, payload));
  const expected = Array.from(mac, b => b.toString(16).padStart(2, '0')).join('');
  if (expected.length !== pointer.signature.length) return false;
  let diff = 0;
  for (let i = 0; i < expected.length; i++) diff |= expected.charCodeAt(i) ^ pointer.signature.charCodeAt(i);
  return diff === 0;
}

function requireSha256(digest, label) {
  if (typeof digest !== 'string' || !SHA256_RE.test(digest)) {
    throw new Error(`missing-or-invalid-sha256:${label}`);
  }
  return digest;
}

async function readCasVerifiedBytes(store, key, expectedSha256, maxBytes = MAX_V4_OBJECT, {allowUnverifiedPointer = false} = {}) {
  const buf = await store.getBytes(key, !allowUnverifiedPointer);
  if (!buf) return null;
  if (buf.byteLength > maxBytes) throw new Error('cas-object-too-large');
  if (!allowUnverifiedPointer) {
    const reqDigest = requireSha256(expectedSha256, key);
    const actual = await sha256Hex(buf);
    if (actual !== reqDigest) throw new Error('cas-digest-mismatch');
  }
  return buf;
}

function openCasStore(env) {
  if (env?.ZE_CATALOG_R2) {
    const bucket = env.ZE_CATALOG_R2;
    return {
      source: 'r2-cas',
      hasBlobs: true,
      async getBytes(key) {
        const obj = await bucket.get(key);
        return obj ? new Uint8Array(await obj.arrayBuffer()) : null;
      },
    };
  }
  if (env?.ZE_CATALOG_KV) {
    const kv = env.ZE_CATALOG_KV;
    return {
      source: 'kv-cas',
      hasBlobs: false,
      async getBytes(key, immutable = true) {
        const buf = await kv.get(key, immutable ? {type: 'arrayBuffer', cacheTtl: 31536000} : {type: 'arrayBuffer'});
        return buf ? new Uint8Array(buf) : null;
      },
    };
  }
  return null;
}

function validateMetadata(value, name, {versions, tags}, publicBase = release.publicBase) {
  if (value?.name !== name || !value.versions) throw new Error('invalid-metadata');
  for (const [version, expected] of Object.entries(versions)) {
    const actual = value.versions[version];
    if (actual?.name !== name || actual.version !== version || actual.zgsPilot?.sourceCommit !== expected.sourceCommit ||
        actual.dist?.integrity !== expected.sha512 ||
        actual.dist?.tarball !== `${publicBase}/${name}/-/${expected.asset}`)
      throw new Error('metadata-provenance-mismatch');
    if (expected.sourceTree && actual.zgsPilot?.sourceTree !== expected.sourceTree)
      throw new Error('metadata-tree-mismatch');
    if (expected.deliveryProfile && actual.zgsPilot?.deliveryProfile !== expected.deliveryProfile)
      throw new Error('metadata-delivery-profile-mismatch');
    if (expected.deliveryPolicyVersion !== undefined && actual.zgsPilot?.deliveryPolicyVersion !== expected.deliveryPolicyVersion)
      throw new Error('metadata-delivery-policy-version-mismatch');
    if (expected.fullSourceSha256 && actual.zgsPilot?.fullSourceSha256 !== expected.fullSourceSha256)
      throw new Error('metadata-full-source-mismatch');
    if (expected.excludedFileCount !== undefined && actual.zgsPilot?.excludedFileCount !== expected.excludedFileCount)
      throw new Error('metadata-excluded-count-mismatch');
    if (expected.excludedFilesSha256 && actual.zgsPilot?.excludedFilesSha256 !== expected.excludedFilesSha256)
      throw new Error('metadata-excluded-files-mismatch');
    if (expected.dependencies) {
      const dependencies = Object.entries(actual.dependencies ?? {});
      if (dependencies.length !== Object.keys(expected.dependencies).length ||
          dependencies.some(([dependency, version]) => expected.dependencies[dependency] !== version))
        throw new Error('metadata-dependency-mismatch');
    }
  }
  // A new version is routable only after its immutable backup has been admitted.
  value.versions = Object.fromEntries(Object.keys(versions).map(version => [version, value.versions[version]]));
  value['dist-tags'] = Object.fromEntries(Object.entries(tags ?? value['dist-tags'] ?? {}).filter(([, version]) => Object.hasOwn(versions, version)));
  return value;
}

function json(value) { return new TextEncoder().encode(JSON.stringify(value)); }
async function request(fetcher, url, headers, timeout, redirect) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeout);
  try {
    const response = await fetcher(url, {method: 'GET', headers, signal: controller.signal, redirect});
    return {response, done: () => clearTimeout(timer)};
  } catch (error) { clearTimeout(timer); throw error; }
}

async function verifyTarball(response, item) {
  const data = await bytes(response, item.bytes);
  const hash = await sha256Hex(data);
  if (data.byteLength !== item.bytes || hash !== item.sha256) throw new Error('tarball-integrity-mismatch');
  return data;
}

async function readPackage(selected, env, fetcher, catalogMap = release.packages, publicBase = release.publicBase) {
  const {name, item} = selected;
  const catalog = catalogMap[name];
  const path = item ? `/${name}/-/${item.asset}` : `/${name}`;
  async function decode(response) {
    if (!response.ok) throw new Error('source-unavailable');
    if (item) return verifyTarball(response, item);
    return validateMetadata(JSON.parse(new TextDecoder().decode(await bytes(response, MAX_METADATA))), name, catalog, publicBase);
  }
  try {
    const operation = await request(fetcher, new URL(path, env.ORIGIN_URL).href,
      {'X-ZE-Origin-Key': env.ORIGIN_KEY, 'Accept': item ? 'application/octet-stream' : 'application/json'}, 3000, 'manual');
    try {
      const origin = operation.response;
      if (origin.status === 401 || origin.status === 403) return {status: 403};
      return {data: await decode(origin), source: 'worker01'};
    } finally { operation.done(); }
  } catch {
    try {
      const fallbackBase = item?.githubBase ?? catalog.githubBase;
      if (!fallbackBase) return {status: 503};
      const operation = await request(fetcher, fallbackBase + (item?.asset ?? catalog.metadataAsset),
        {'Accept': 'application/octet-stream'}, 8000, 'follow');
      try {
        return {data: await decode(operation.response), source: 'github'};
      } finally { operation.done(); }
    } catch { return {status: 503}; }
  }
}

function buildIndex(kind) {
  // Discovery comes from the deployed admission catalog. A search for the whole
  // feed must not make one (or two on fallback) upstream calls per package.
  const entries = Object.entries(release.packages);
  if (kind === 'all') {
    return {_updated: 0, ...Object.fromEntries(entries.map(([name, catalog]) => {
      const versions = Object.fromEntries(Object.entries(catalog.versions).map(([version, item]) => [version, {
        name, version, ...catalog.summary, dependencies: item.dependencies ?? {},
        zgsPilot: {
          sourceCommit: item.sourceCommit,
          ...(item.sourceTree ? {sourceTree: item.sourceTree} : {}),
          ...(item.deliveryProfile ? {deliveryProfile: item.deliveryProfile} : {}),
          ...(item.deliveryPolicyVersion !== undefined ? {deliveryPolicyVersion: item.deliveryPolicyVersion} : {}),
          ...(item.fullSourceSha256 ? {fullSourceSha256: item.fullSourceSha256} : {}),
          ...(item.excludedFileCount !== undefined ? {excludedFileCount: item.excludedFileCount} : {}),
          ...(item.excludedFilesSha256 ? {excludedFilesSha256: item.excludedFilesSha256} : {}),
        },
        dist: {integrity: item.sha512, tarball: `${release.publicBase}/${name}/-/${item.asset}`}
      }]));
      return [name, {name, ...catalog.summary, versions, 'dist-tags': catalog.tags ?? {preview: Object.keys(versions).at(-1)}}];
    }))};
  }
  const objects = entries.map(([name, catalog]) => ({package: {
    name, version: catalog.tags?.latest ?? catalog.tags?.preview ?? Object.keys(catalog.versions).at(-1),
    description: catalog.summary?.description, links: {npm: `${release.publicBase}/${name}`}
  }}));
  return {objects, total: objects.length, time: release.updatedAt ?? '2026-11-17T00:00:00.000Z'};
}

async function handleCas(requestInput, env, fetcher, store) {
  const pathname = new URL(requestInput.url).pathname;
  let pointer;
  try {
    const rawPtr = await readCasVerifiedBytes(store, 'current', null, 64 * 1024, {allowUnverifiedPointer: true});
    if (!rawPtr) return new Response('Catalog pointer missing', {status: 503, headers: {'Cache-Control': 'no-store'}});
    pointer = JSON.parse(new TextDecoder().decode(rawPtr));
    if (pointer?.schemaVersion !== 4 || !SHA256_RE.test(pointer.rootSha256 ?? '') || !pointer.rootKey) {
      throw new Error('invalid-pointer');
    }
    if (!(await verifyPointerHmac(pointer, env))) {
      throw new Error('pointer-hmac-invalid');
    }
  } catch {
    return new Response('Verified catalog pointer unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
  }

  if (pathname === '/-/ping') {
    return reply(requestInput, {kind: 'ping'}, json({}), store.source);
  }
  if (pathname === '/-/all') {
    try {
      const data = await readCasVerifiedBytes(store, pointer.indexes.allKey, pointer.indexes.allSha256);
      if (!data) throw new Error('missing-all-index');
      return reply(requestInput, {kind: 'all'}, data, store.source);
    } catch {
      return new Response('Verified catalog index unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
    }
  }
  if (pathname === '/-/v1/search') {
    try {
      const data = await readCasVerifiedBytes(store, pointer.indexes.searchKey, pointer.indexes.searchSha256);
      if (!data) throw new Error('missing-search-index');
      return reply(requestInput, {kind: 'search'}, data, store.source);
    } catch {
      return new Response('Verified search index unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
    }
  }

  let snapshot = snapshotCache.get(pointer.rootSha256);
  if (!snapshot) {
    try {
      const snapBytes = await readCasVerifiedBytes(store, pointer.rootKey, pointer.rootSha256);
      if (!snapBytes) throw new Error('missing-snapshot');
      snapshot = JSON.parse(new TextDecoder().decode(snapBytes));
      if (snapshotCache.size >= 8) snapshotCache.clear();
      snapshotCache.set(pointer.rootSha256, snapshot);
    } catch {
      return new Response('Verified catalog snapshot unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
    }
  }

  const selected = routeV4(pathname, snapshot);
  if (!selected) return new Response('Not found', {status: 404});

  if (selected.kind === 'version') {
    try {
      const data = await readCasVerifiedBytes(store, selected.item.recordKey, selected.item.recordSha256);
      if (!data) throw new Error('missing-version-record');
      return reply(requestInput, selected, data, store.source);
    } catch {
      return new Response('Verified package version unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
    }
  }

  if (selected.kind === 'metadata') {
    try {
      const data = await readCasVerifiedBytes(store, selected.catalog.metaKey, selected.catalog.metaSha256);
      if (!data) throw new Error('missing-package-metadata');
      return reply(requestInput, selected, data, store.source);
    } catch {
      return new Response('Verified package metadata unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
    }
  }

  if (selected.kind === 'tarball') {
    if (store.hasBlobs) {
      const blobKey = selected.item.blobKey ?? `blobs/sha256/${selected.item.sha256}`;
      try {
        const data = await readCasVerifiedBytes(store, blobKey, selected.item.sha256, selected.item.bytes);
        if (data && data.byteLength === selected.item.bytes) {
          return reply(requestInput, selected, data, store.source);
        }
      } catch {
        // Fall through to Worker01/GitHub verified fallback if blob is missing or corrupted.
      }
    }
    if (env.ORIGIN_URL || selected.item.githubBase || selected.catalog.githubBase) {
      const fallback = await readPackage(selected, env, fetcher, snapshot.packages, snapshot.publicBase);
      if (fallback.status === 403)
        return new Response('Origin access denied', {status: 403, headers: {'Cache-Control': 'no-store'}});
      if (!fallback.status)
        return reply(requestInput, selected, fallback.data, fallback.source);
    }
    return new Response('Verified package source unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
  }
  return new Response('Not found', {status: 404});
}

export async function handle(requestInput, env, fetcher = fetch) {
  if (!['GET', 'HEAD'].includes(requestInput.method)) return new Response('Method not allowed', {status: 405});
  const casStore = openCasStore(env);
  if (casStore) {
    return handleCas(requestInput, env, fetcher, casStore);
  }
  const selected = routeLegacy(new URL(requestInput.url).pathname);
  if (!selected) return new Response('Not found', {status: 404});
  if (selected.kind === 'all' || selected.kind === 'search') {
    return reply(requestInput, selected, json(buildIndex(selected.kind)), 'catalog');
  }
  const result = await readPackage({...selected, name: selected.name ?? Object.keys(release.packages)[0]}, env, fetcher);
  if (result.status === 403)
    return new Response('Origin access denied', {status: 403, headers: {'Cache-Control': 'no-store'}});
  if (result.status)
    return new Response('Verified package source unavailable', {status: 503, headers: {'Cache-Control': 'no-store'}});
  const data = selected.item ? result.data : json(selected.kind === 'metadata' ? result.data :
    selected.kind === 'version' ? result.data.versions[selected.version] : {});
  return reply(requestInput, selected, data, result.source);
}

function reply(requestInput, selected, data, source) {
  const headers = {'Content-Type': selected.kind === 'tarball' ? 'application/octet-stream' : 'application/json',
    'Content-Length': String(data.byteLength), 'X-Content-Type-Options': 'nosniff', 'X-ZE-Package-Source': source,
    'Cache-Control': selected.kind === 'tarball' ? 'public, max-age=31536000, immutable' : 'no-store'};
  if (selected.kind === 'tarball') headers.ETag = `"${selected.item.sha256}"`;
  return new Response(requestInput.method === 'HEAD' ? null : data, {headers});
}

export default {fetch(request, env) { return handle(request, env); }};
