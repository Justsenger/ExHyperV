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

test('Worker enforces API CORS allowlist and splits api/demo/check host routing', async () => {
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

  const removedLinuxCdn = await workerMod.fetch(new Request('https://api.exhyperv.com/packages/linux-gpupv/SHA256SUMS'), env);
  assert.equal(removedLinuxCdn.status, 404);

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
