import test from 'node:test';
import assert from 'node:assert/strict';
import { createServerClient } from '../scripts/server-client.js';
import { createServerAdapter } from '../scripts/server-adapter.js';
import { createHostOps } from '../scripts/adapter/host-ops.js';
import { createTelemetryStream } from '../scripts/adapter/telemetry-stream.js';
import { createConnection } from '../scripts/adapter/connection.js';

for (const next of ['https://second.invalid', 'https://first.invalid']) {
  test('late 401 cannot clear a newer session on ' + next, async t => {
    let respond;
    const stale = new Promise(resolve => { respond = resolve; });
    let expired = 0;
    const client = createServerClient({ onUnauthorized() { expired++; } });
    t.mock.method(globalThis, 'fetch', async url => {
      if (url.includes('/host/fs')) return stale;
      if (url.endsWith('/health')) return Response.json({ authRequired: true });
      if (url.endsWith('/login')) return Response.json({ token: 'session', sessionId: 'id' });
      return Response.json({ version: 'test' });
    });
    await client.connect({ url: 'https://first.invalid', password: 'password' });
    const pending = client.hostFs();
    await client.disconnect();
    await client.connect({ url: next, password: 'password' });
    respond(new Response('', { status: 401 }));
    await assert.rejects(pending);
    assert.equal(client.baseUrl, next);
    assert.equal(client.isConnected, true);
    assert.equal(expired, 0);
    await assert.rejects(client.hostFs());
    assert.equal(expired, 1);
    assert.equal(client.isConnected, false);
  });
}

test('switching hosts resets scopes before connect and demo and expiry clear state', async () => {
  const calls = [];
  const runtime = { networkPollGeneration: 0 };
  const adapterState = { mode: 'live', profiles: [], serverUrl: 'https://first.invalid' };
  const inflightVmDetails = new Map();
  function populate() {
    Object.assign(adapterState, { vmQueryHandle: 'query', vmGpuHandle: 'gpu', vmDetailsByVm: { old: {} },
      liveVms: [{}], liveHostSnapshot: {}, secureBootTemplates: [{}] });
    inflightVmDetails.set('old', Promise.resolve());
  }
  function cleared() {
    assert.equal(adapterState.vmQueryHandle, null);
    assert.equal(adapterState.vmGpuHandle, null);
    assert.deepEqual(adapterState.vmDetailsByVm, {});
    assert.deepEqual(adapterState.liveVms, []);
    assert.equal(adapterState.liveHostSnapshot, null);
    assert.equal(adapterState.secureBootTemplates, null);
    assert.equal(inflightVmDetails.size, 0);
  }
  const context = {
    adapterState, runtime,
    hooks: { onModeSwitched: mode => calls.push(mode) },
    client: {
      async disconnect() { calls.push('disconnect'); },
      async connect({ url }) { cleared(); calls.push('connect'); return { url, info: {} }; }
    },
    handleStore: { clearAllScopeHandles() { calls.push('clear'); } },
    vmQuery: { inflightVmDetails, async refreshVmList() {} },
    hostOps: { async refreshHostSnapshot() {} },
    telemetryStream: { closeTelemetrySocket() {}, stopLivePolling() {}, startLivePolling() {}, ensureVisibilitySyncBound() {} }
  };
  const conn = createConnection(/** @type {import("../types/adapter.js").AdapterContext} */ (/** @type {unknown} */ (context)));
  populate();
  await conn.connectToServer({ url: 'https://second.invalid' });
  assert.deepEqual(calls, ['clear', 'disconnect', 'connect', 'live']);
  populate();
  conn.handleUnauthorizedSession(Error('expired'));
  cleared();
  assert.equal(calls.at(-1), 'demo');
  populate();
  await conn.switchToDemoMode();
  cleared();
  assert.deepEqual(calls.slice(-3), ['clear', 'disconnect', 'demo']);
});

test('a host refresh finishing after logout cannot repopulate the snapshot', async t => {
  const snapshots = [];
  const adapter = createServerAdapter({ onHostUpdated: snapshot => snapshots.push(snapshot) });
  let resume;
  const blocked = new Promise(resolve => { resume = resolve; });
  t.mock.method(globalThis, 'fetch', async url => {
    if (url.endsWith('/health')) return Response.json({ authRequired: false });
    if (url.endsWith('/info')) return Response.json({ toolsets: [] });
    await blocked;
    return Response.json({ success: true, result: null });
  });
  await adapter.connectToServer({ url: 'https://first.invalid' });
  adapter.state.serverInfo.toolsets = ['host'];
  const refresh = adapter.refreshHostSnapshot();
  await adapter.switchToDemoMode();
  resume();
  await refresh;
  assert.equal(adapter.state.liveHostSnapshot, null);
  assert.deepEqual(snapshots, []);
});

function deferredRead() {
  let finish;
  const promise = new Promise(resolve => { finish = () => resolve(null); });
  return { promise, finish };
}

function pollingContext() {
  const updates = [];
  const scopes = [];
  const context = {
    client: { isConnected: true, connectionGeneration: 1, baseUrl: 'https://first.invalid', async call() { return null; } },
    adapterState: { mode: 'live', liveHostSnapshot: {}, liveVms: [] },
    runtime: { networkPollGeneration: 0, networkPoll: null, lastSlowPollAt: 0 },
    connection: { hasToolset: () => true },
    hooks: { onHostUpdated: snapshot => updates.push(snapshot), getSyncContext: () => ({ navTarget: 'vm' }) },
    vmQuery: { async refreshVmList() { return []; } },
    handleStore: { replaceScopeHandles: key => scopes.push(key) },
    networkMappers: { mapNetworkInventory: () => ({}) }
  };
  return { context: /** @type {import('../types/adapter.js').AdapterContext} */ (/** @type {unknown} */ (context)), updates, scopes };
}

for (const nextUrl of ['https://first.invalid', 'https://second.invalid']) {
  test('action refresh cannot publish to a newer connection on ' + nextUrl, async () => {
    const { context, updates, scopes } = pollingContext();
    const read = deferredRead();
    context.client.call = () => read.promise;
    const pending = createHostOps(context).executeHostAction('refreshNetwork');
    Object.assign(context.client, { connectionGeneration: 2, baseUrl: nextUrl });
    const next = { name: 'new snapshot' };
    Object.assign(context.adapterState, { liveHostSnapshot: next });
    read.finish();
    assert.equal(await pending, false);
    assert.equal(context.adapterState.liveHostSnapshot, next);
    assert.deepEqual(scopes, []);
    assert.deepEqual(updates, []);
  });
}

test('old network poll cannot clear the new poll or replace network handles', async () => {
  const { context, scopes } = pollingContext();
  const { runtime } = context;
  const first = deferredRead(), second = deferredRead();
  const ops = createHostOps(context);
  context.client.call = () => first.promise;
  ops.pollNetworkInventory();
  const old = runtime.networkPoll;
  runtime.networkPollGeneration++;
  runtime.networkPoll = null;
  context.client.call = () => second.promise;
  ops.pollNetworkInventory();
  const current = runtime.networkPoll;
  first.finish();
  await old;
  assert.equal(runtime.networkPoll, current);
  assert.deepEqual(scopes, []);
  second.finish();
  await current;
  assert.equal(runtime.networkPoll, null);
  assert.deepEqual(scopes, ['hostNetwork']);
});

test('a stalled slow poll neither blocks nor clears the next host poll', async () => {
  const { context } = pollingContext();
  const first = deferredRead(), second = deferredRead();
  let calls = 0;
  context.hostOps = createHostOps(context);
  context.hostOps.refreshHostSnapshot = () => (++calls === 1 ? first : second).promise;
  const stream = createTelemetryStream(context);
  const tick = () => stream.syncActiveContext({ forceSlow: true });
  tick();
  stream.stopLivePolling();
  tick();
  assert.equal(calls, 2);
  first.finish();
  await new Promise(resolve => setImmediate(resolve));
  tick();
  assert.equal(calls, 2);
  second.finish();
  await new Promise(resolve => setImmediate(resolve));
  tick();
  assert.equal(calls, 3);
});
