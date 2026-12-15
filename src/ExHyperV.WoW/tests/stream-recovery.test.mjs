import test from 'node:test';
import assert from 'node:assert/strict';
import { createConsoleRenderer } from '../scripts/console-wire.js';
import { createSocketStream } from '../scripts/console/socket-stream.js';
import { createTelemetryStream } from '../scripts/adapter/telemetry-stream.js';
import { renderRemotePage } from '../scripts/remote-page.js';

function replaceGlobal(t, name, value) {
  const old = Object.getOwnPropertyDescriptor(globalThis, name);
  Object.defineProperty(globalThis, name, { configurable: true, value });
  t.after(() => old ? Object.defineProperty(globalThis, name, old) : delete globalThis[name]);
}

const region = x => ({
  kind: 'video', encoding: 'png', width: 128, height: 1,
  rect: { x, y: 0, width: 1, height: 1 }, payload: new Uint8Array(4)
});

test('PNG backlog discards late decodes and releases queued bitmaps', async t => {
  let closed = 0, requested = 0;
  replaceGlobal(t, 'createImageBitmap', async () => ({ close() { closed++; } }));
  const renderer = createConsoleRenderer({}, {
    scheduleFrame: () => 1, cancelFrame() {}, onNeedKeyFrame() { requested++; }
  });
  t.after(() => renderer.destroy());
  for (let i = 0; i < 100; i++) renderer.enqueueVideo(region(i));
  await Promise.resolve();
  assert.equal(requested, 1);
  assert.equal(closed, 1);
  assert.equal(renderer.pendingQueueLength, 0);
  for (let i = 0; i < 17; i++) {
    renderer.enqueueVideo({ ...region(i), fullFrame: i === 0 });
    await Promise.resolve();
  }
  assert.equal(requested, 2);
  assert.equal(closed, 18);
  assert.equal(renderer.pendingQueueLength, 0);
});

test('H264 decoder pressure requests a key frame and drops dependent deltas', t => {
  let decoded = 0, requested = 0, closed = 0;
  replaceGlobal(t, 'EncodedVideoChunk', class {});
  replaceGlobal(t, 'VideoDecoder', class {
    decodeQueueSize = 0;
    configure() {}
    decode() { decoded++; this.decodeQueueSize = 100; }
    close() { closed++; }
  });
  const renderer = createConsoleRenderer({}, { onNeedKeyFrame() { requested++; } });
  t.after(() => renderer.destroy());
  for (const isKeyFrame of [true, false, false, true]) {
    renderer.enqueueVideo({ kind: 'h264', isKeyFrame, width: 64, height: 64, payload: new Uint8Array(8) });
  }
  assert.deepEqual([decoded, requested, closed], [2, 1, 1]);
});

test('a missing WebSocket close event cannot block the next session', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const stream = createSocketStream(/** @type {import("../types/console.js").ConsoleContext} */ ({
    options: {}, audioMic: { stopSessionMicrophone() {} }, inputClipboard: { clearPendingPointerMove() {} }
  }));
  const session = { ws: Object.assign(new EventTarget(), { readyState: 1, close() {} }) };
  stream.closeSessionSocket(session);
  let ready = false;
  session.closing.then(() => { ready = true; });
  t.mock.timers.tick(3000);
  await Promise.resolve();
  assert.equal(ready, true);
});

test('telemetry retries failed opens with capped backoff and always uses the latest subscription', async t => {
  const timers = [];
  replaceGlobal(t, 'setTimeout', (fn, delay) => timers.push({ fn, delay }));
  const runtime = {}, adapterState = { mode: 'live' }, sent = [];
  const socket = Object.assign(new EventTarget(), { readyState: 0, send: raw => sent.push(JSON.parse(raw)), close() {} });
  let attempts = 0;
  const stream = createTelemetryStream(/** @type {import("../types/adapter.js").AdapterContext} */ (/** @type {unknown} */ ({
    runtime, adapterState, connection: { hasToolset: () => true },
    client: { isConnected: true, async openWebSocket() {
      if (++attempts <= 7) throw Error('offline');
      return socket;
    } }
  })));
  const id = '12345678-1234-1234-1234-123456789abc';
  await stream.syncTelemetrySubscription({ host: true });
  for (const delay of [1000, 2000, 4000, 8000, 16000, 30000, 30000]) {
    const timer = timers.shift();
    assert.equal(timer.delay, delay);
    timer.fn();
    await Promise.resolve();
  }
  await stream.syncTelemetrySubscription({ vmIds: [id] });
  assert.equal(attempts, 8);
  socket.readyState = 1;
  socket.dispatchEvent(new Event('open'));
  assert.deepEqual(sent[0].vmIds, [id]);
  socket.dispatchEvent(new Event('close'));
  await stream.syncTelemetrySubscription({ host: true });
  timers.shift().fn();
  await Promise.resolve();
  assert.equal(sent[1].host, true);
  assert.deepEqual(sent[1].vmIds, []);
});

test('remote form preserves long passwords and sends root tokens only on explicit selection', async () => {
  const calls = [];
  let connect;
  const secret = 'A9-x'.repeat(12);
  const fields = {
    '#remoteSecretInput': { value: secret, addEventListener() {} },
    '#remoteRootTokenCheck': { checked: false },
    '#remoteConnectBtn': { addEventListener(_, fn) { connect = fn; } }
  };
  renderRemotePage({ querySelector: key => fields[key], querySelectorAll: () => [] }, {
    state: { profiles: [], status: 'error' }, connectToServer: args => calls.push(args)
  });
  await connect();
  fields['#remoteRootTokenCheck'].checked = true;
  await connect();
  assert.deepEqual(calls.map(c => [c.password, c.rootToken]), [[secret, ''], ['', secret]]);
});
