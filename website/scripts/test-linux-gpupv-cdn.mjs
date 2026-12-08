import assert from 'node:assert/strict';
import { test } from 'node:test';
import workerMod from '../src/worker.js';

function createMemoryR2() {
  const store = new Map();
  return {
    store,
    async get(key) {
      const entry = store.get(key);
      if (!entry) return null;
      return {
        size: entry.bytes.byteLength,
        httpEtag: entry.etag,
        body: new ReadableStream({
          start(controller) {
            controller.enqueue(entry.bytes);
            controller.close();
          },
        }),
        async text() {
          return new TextDecoder().decode(entry.bytes);
        },
      };
    },
    async head(key) {
      const entry = store.get(key);
      if (!entry) return null;
      return {
        size: entry.bytes.byteLength,
        httpEtag: entry.etag,
      };
    },
    async put(key, value) {
      const bytes = value instanceof Uint8Array
        ? new Uint8Array(value)
        : typeof value === 'string'
          ? new TextEncoder().encode(value)
          : new Uint8Array(value);
      store.set(key, { bytes, etag: `"r2-${bytes.byteLength}"` });
    },
  };
}

function createMemoryEdgeCache() {
  const map = new Map();
  return {
    map,
    async match(req) {
      const entry = map.get(req.url);
      if (!entry) return undefined;
      return new Response(entry.bytes, { status: entry.status, headers: new Headers(entry.headers) });
    },
    async put(req, resp) {
      const bytes = new Uint8Array(await resp.arrayBuffer());
      map.set(req.url, { status: resp.status, headers: [...resp.headers.entries()], bytes });
    },
  };
}

function createCtx() {
  const pending = [];
  return {
    waitUntil(p) {
      pending.push(Promise.resolve(p));
    },
    async flush() {
      await Promise.all(pending.splice(0));
    },
  };
}

const VALID_SUMS = [
  '8590b08b8d69755a553482491b42525128a105c19991f0b1750aa14dc2277394  linuxpv-bundle-x86_64-v0.3.0.zip',
  '54a1f86657c90826f2964b7444b199f2c733d33b875cc910858068443402255a  linuxpv-bundle-aarch64-v0.3.0.zip',
  '',
].join('\n');

const FAKE_ZIP_BYTES = new Uint8Array([0x50, 0x4b, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0x64, 0x61, 0x74, 0x61]);

test('Linux GPU-PV SHA256SUMS proxies latest release, caches on Edge + R2, and falls back to R2 on upstream error', async () => {
  const origFetch = globalThis.fetch;
  const origCaches = globalThis.caches;
  const r2 = createMemoryR2();
  const edgeCache = createMemoryEdgeCache();
  const ctx = createCtx();
  const upstreamCalls = [];
  let failUpstream = false;

  globalThis.caches = { default: edgeCache };
  globalThis.fetch = async (url) => {
    upstreamCalls.push(String(url));
    if (failUpstream) {
      return new Response('Service Unavailable', { status: 503 });
    }
    return new Response(VALID_SUMS, { status: 200, headers: { 'Content-Type': 'text/plain' } });
  };

  try {
    const env = { WOW_PACKAGES: r2 };

    // 1. Cold fetch hits upstream GitHub latest/download/SHA256SUMS and warms Edge + R2
    const r1 = await workerMod.fetch(new Request('https://exhyperv.com/packages/linux-gpupv/SHA256SUMS'), env, ctx);
    await ctx.flush();
    assert.equal(r1.status, 200);
    assert.equal(r1.headers.get('X-ExHyperV-Source'), 'upstream');
    assert.match(r1.headers.get('Cache-Control') || '', /s-maxage=300/);
    assert.equal(await r1.text(), VALID_SUMS);
    assert.deepEqual(upstreamCalls, ['https://github.com/Justsenger/hyperv-linux-gpupv/releases/latest/download/SHA256SUMS']);
    assert.ok(r2.store.has('linux-gpupv/SHA256SUMS'));

    // 2. Second fetch hits Edge Cache with zero upstream calls (even from www.exhyperv.com)
    const r2Resp = await workerMod.fetch(new Request('https://www.exhyperv.com/packages/linux-gpupv/SHA256SUMS'), env, ctx);
    assert.equal(r2Resp.status, 200);
    assert.equal(await r2Resp.text(), VALID_SUMS);
    assert.equal(upstreamCalls.length, 1);

    // 3. HEAD returns 200 with empty body
    const headResp = await workerMod.fetch(new Request('https://exhyperv.com/packages/linux-gpupv/SHA256SUMS', { method: 'HEAD' }), env, ctx);
    assert.equal(headResp.status, 200);
    assert.equal((await headResp.arrayBuffer()).byteLength, 0);

    // 4. Cold edge cache + upstream 503 falls back to R2
    edgeCache.map.clear();
    failUpstream = true;
    const r3 = await workerMod.fetch(new Request('https://exhyperv.com/packages/linux-gpupv/SHA256SUMS'), env, ctx);
    assert.equal(r3.status, 200);
    assert.equal(r3.headers.get('X-ExHyperV-Source'), 'r2-fallback');
    assert.equal(await r3.text(), VALID_SUMS);
  } finally {
    globalThis.fetch = origFetch;
    globalThis.caches = origCaches;
  }
});

test('Linux GPU-PV bundle asset caches immutably in Edge + R2, validates ZIP header, and rejects unsafe paths', async () => {
  const origFetch = globalThis.fetch;
  const origCaches = globalThis.caches;
  const r2 = createMemoryR2();
  const edgeCache = createMemoryEdgeCache();
  const ctx = createCtx();
  const upstreamCalls = [];
  let badPayload = false;

  globalThis.caches = { default: edgeCache };
  globalThis.fetch = async (url, init = {}) => {
    upstreamCalls.push(`${init.method || 'GET'} ${url}`);
    if (badPayload) {
      return new Response('<html>not a zip</html>', { status: 200, headers: { 'Content-Type': 'text/html' } });
    }
    return new Response(init.method === 'HEAD' ? null : FAKE_ZIP_BYTES, {
      status: 200,
      headers: { 'Content-Type': 'application/octet-stream', 'Content-Length': String(FAKE_ZIP_BYTES.byteLength) },
    });
  };

  try {
    const env = { WOW_PACKAGES: r2 };

    // 1. Unsafe or non-allowlisted asset names return 404 with zero upstream calls
    for (const bad of ['../secret.zip', 'hyperv-linux-gpupv-source.zip', 'linuxpv-bundle-mips-v0.3.0.zip', 'sub/linuxpv-bundle-x86_64-v0.3.0.zip']) {
      const res = await workerMod.fetch(new Request(`https://exhyperv.com/packages/linux-gpupv/${bad}`), env, ctx);
      assert.equal(res.status, 404, `Expected 404 for ${bad}`);
    }
    assert.equal(upstreamCalls.length, 0);

    // 2. Method guard
    const postRes = await workerMod.fetch(
      new Request('https://exhyperv.com/packages/linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip', { method: 'POST' }),
      env,
      ctx,
    );
    assert.equal(postRes.status, 405);

    // 3. Invalid upstream non-ZIP payload returns 502 and does not poison R2
    badPayload = true;
    const badRes = await workerMod.fetch(
      new Request('https://exhyperv.com/packages/linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip'),
      env,
      ctx,
    );
    await ctx.flush();
    assert.equal(badRes.status, 502);
    assert.equal(r2.store.has('linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip'), false);

    // 4. Valid upstream ZIP populates R2 + Edge Cache
    badPayload = false;
    const okRes = await workerMod.fetch(
      new Request('https://exhyperv.com/packages/linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip'),
      env,
      ctx,
    );
    await ctx.flush();
    assert.equal(okRes.status, 200);
    assert.equal(okRes.headers.get('Content-Type'), 'application/zip');
    assert.equal(okRes.headers.get('Content-Length'), String(FAKE_ZIP_BYTES.byteLength));
    assert.match(okRes.headers.get('Cache-Control') || '', /immutable/);
    assert.deepEqual(new Uint8Array(await okRes.arrayBuffer()), FAKE_ZIP_BYTES);
    assert.equal(
      upstreamCalls.at(-1),
      'GET https://github.com/Justsenger/hyperv-linux-gpupv/releases/download/v0.3.0/linuxpv-bundle-x86_64-v0.3.0.zip',
    );
    assert.ok(r2.store.has('linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip'));

    // 5. Cold Edge Cache serves from R2 with zero upstream fetches
    edgeCache.map.clear();
    const callsBeforeR2 = upstreamCalls.length;
    const r2Res = await workerMod.fetch(
      new Request('https://exhyperv.com/packages/linux-gpupv/linuxpv-bundle-x86_64-v0.3.0.zip'),
      env,
      ctx,
    );
    await ctx.flush();
    assert.equal(r2Res.status, 200);
    assert.equal(r2Res.headers.get('X-ExHyperV-Source'), 'r2');
    assert.deepEqual(new Uint8Array(await r2Res.arrayBuffer()), FAKE_ZIP_BYTES);
    assert.equal(upstreamCalls.length, callsBeforeR2);
  } finally {
    globalThis.fetch = origFetch;
    globalThis.caches = origCaches;
  }
});

test('Worker enforces API CORS allowlist and splits api/demo host routing', async () => {
  const r2 = createMemoryR2();
  await r2.put('gpu-compat/v5/index.json', JSON.stringify({ source: 'r2-snapshot', rows: [] }));
  const env = { WOW_PACKAGES: r2 };

  const allowedGet = await workerMod.fetch(
    new Request('https://api.exhyperv.com/api/gpu-compat.json', {
      headers: { Origin: 'https://exhyperv.com' },
    }),
    env,
  );
  assert.equal(allowedGet.status, 200);
  assert.equal(allowedGet.headers.get('Access-Control-Allow-Origin'), 'https://exhyperv.com');
  assert.match(allowedGet.headers.get('Vary') || '', /Origin/);

  const disallowedGet = await workerMod.fetch(
    new Request('https://api.exhyperv.com/api/gpu-compat.json', {
      headers: { Origin: 'https://evil.example' },
    }),
    env,
  );
  assert.equal(disallowedGet.status, 200);
  assert.equal(disallowedGet.headers.get('Access-Control-Allow-Origin'), null);

  const preflight = await workerMod.fetch(
    new Request('https://api.exhyperv.com/api/gpu-report', {
      method: 'OPTIONS',
      headers: { Origin: 'https://exhyperv.com' },
    }),
    env,
  );
  assert.equal(preflight.status, 204);
  assert.equal(preflight.headers.get('Access-Control-Allow-Origin'), 'https://exhyperv.com');

  const apiHome = await workerMod.fetch(new Request('https://api.exhyperv.com/'), env);
  assert.equal(apiHome.status, 404);

  const demoRoot = await workerMod.fetch(new Request('https://demo.exhyperv.com/'), env);
  assert.equal(demoRoot.status, 302);
  assert.equal(demoRoot.headers.get('Location'), 'https://demo.exhyperv.com/desktop/');

  const demoDocs = await workerMod.fetch(new Request('https://demo.exhyperv.com/docs/gpu/'), env);
  assert.equal(demoDocs.status, 302);
  assert.equal(demoDocs.headers.get('Location'), 'https://exhyperv.com/docs/gpu/');

  const demoCheck = await workerMod.fetch(new Request('https://demo.exhyperv.com/check.ps1'), env);
  assert.equal(demoCheck.status, 302);
  assert.equal(demoCheck.headers.get('Location'), 'https://check.exhyperv.com/');

  const checkEnv = {
    ASSETS: {
      async fetch(req) {
        assert.equal(new URL(req.url).pathname, '/check.ps1');
        return new Response('# ExHyperV GPU Probe\nWrite-Host ok\n', {
          status: 200,
          headers: { 'Content-Type': 'text/plain; charset=utf-8' },
        });
      },
    },
  };
  const checkRoot = await workerMod.fetch(new Request('https://check.exhyperv.com/'), checkEnv);
  assert.equal(checkRoot.status, 200);
  assert.equal(checkRoot.headers.get('Content-Type'), 'text/plain; charset=utf-8');
  assert.match(await checkRoot.text(), /ExHyperV GPU Probe/);

  const checkHead = await workerMod.fetch(new Request('https://check.exhyperv.com/', { method: 'HEAD' }), checkEnv);
  assert.equal(checkHead.status, 200);
  assert.equal(checkHead.headers.get('Content-Type'), 'text/plain; charset=utf-8');

  const checkPost = await workerMod.fetch(new Request('https://check.exhyperv.com/', { method: 'POST' }), checkEnv);
  assert.equal(checkPost.status, 405);

  const checkMissing = await workerMod.fetch(new Request('https://check.exhyperv.com/other'), checkEnv);
  assert.equal(checkMissing.status, 404);
});
