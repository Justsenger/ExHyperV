import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';

const websiteRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const exhypervWowRoot = path.resolve(websiteRoot, '../src/ExHyperV.WoW');

async function loadVite() {
  try {
    return await import('vite');
  } catch {
    const pnpmDir = path.join(websiteRoot, 'node_modules', '.pnpm');
    const viteEntry = readdirSync(pnpmDir).find((name) => name.startsWith('vite@'));
    if (!viteEntry) throw new Error('Could not locate vite in website/node_modules');
    const vitePath = path.join(pnpmDir, viteEntry, 'node_modules', 'vite', 'dist', 'node', 'index.js');
    return await import(pathToFileURL(vitePath).href);
  }
}

function makeFakeElement(id = '') {
  const listeners = new Map();
  const classes = new Set();
  const attrs = new Map();
  const style = new Proxy(
    { setProperty() {}, removeProperty() {}, getPropertyValue: () => '' },
    {
      get(target, prop) {
        return prop in target ? target[prop] : '';
      },
      set(target, prop, val) {
        target[prop] = val;
        return true;
      }
    }
  );
  return {
    id,
    hidden: false,
    disabled: false,
    value: '',
    innerHTML: '',
    textContent: '',
    dataset: {},
    style,
    listeners,
    classList: {
      add: (...tokens) => tokens.forEach((t) => classes.add(t)),
      remove: (...tokens) => tokens.forEach((t) => classes.delete(t)),
      toggle: (t, force) => {
        const next = force === undefined ? !classes.has(t) : Boolean(force);
        if (next) classes.add(t);
        else classes.delete(t);
        return next;
      },
      contains: (t) => classes.has(t)
    },
    setAttribute: (k, v) => attrs.set(k, String(v)),
    getAttribute: (k) => (attrs.has(k) ? attrs.get(k) : null),
    removeAttribute: (k) => attrs.delete(k),
    addEventListener: (type, fn) => {
      if (!listeners.has(type)) listeners.set(type, []);
      listeners.get(type).push(fn);
    },
    removeEventListener: () => {},
    querySelectorAll: () => [],
    querySelector: () => null,
    contains: () => false,
    closest: () => null,
    appendChild: () => {},
    remove: () => {},
    focus: () => {},
    select: () => {},
    getContext: () => ({
      font: '',
      fillStyle: '',
      strokeStyle: '',
      globalAlpha: 1,
      fillRect() {},
      clearRect() {},
      beginPath() {},
      arc() {},
      fill() {},
      stroke() {},
      save() {},
      restore() {},
      translate() {},
      scale() {},
      createLinearGradient: () => ({ addColorStop() {} }),
      createRadialGradient: () => ({ addColorStop() {} }),
      createImageData: (w = 1, h = 1) => ({ data: new Uint8ClampedArray(Math.max(1, w * h * 4)) }),
      putImageData() {},
      measureText: (t) => ({ width: String(t || '').length * 7 })
    }),
    toDataURL: () => 'data:image/png;base64,AA==',
    getBoundingClientRect: () => ({ left: 0, top: 0, right: 800, bottom: 600, width: 800, height: 600 })
  };
}

function assertSafeHtml(html, contextLabel) {
  assert.ok(
    !html.includes('<img src=x') && !html.includes('<script'),
    `[${contextLabel}] Unescaped HTML tag injection detected in output`
  );
  assert.ok(
    !html.includes('" autofocus') && !html.includes("' autofocus"),
    `[${contextLabel}] Unescaped attribute breakout detected in output`
  );
}

let viteServer;
let checkpointMod;
let devicesMod;
let computeMod;
let uiAppMod;
let serverClientMod;
let consoleWireMod;

before(async () => {
  globalThis.requestAnimationFrame ??= (cb) => cb();
  globalThis.cancelAnimationFrame ??= () => {};
  const vite = await loadVite();
  viteServer = await vite.createServer({
    root: websiteRoot,
    cacheDir: path.join(os.tmpdir(), 'exhyperv-vite-sec-test-cache'),
    optimizeDeps: { noDiscovery: true },
    server: { middlewareMode: true, watch: null, ws: false, fs: { allow: [websiteRoot, exhypervWowRoot] } },
    appType: 'custom',
    logLevel: 'silent'
  });
  checkpointMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-checkpoint-designs.js'));
  devicesMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-devices.js'));
  computeMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-compute.js'));
  uiAppMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-app.js'));
  serverClientMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-client.js'));
  consoleWireMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));
});

after(async () => {
  await viteServer?.close();
});

test('checkpoint workbench escapes untrusted snapshot names, IDs, dates, and confirm dialogs', () => {
  const prevDoc = globalThis.document;
  try {
    const elements = new Map();
    globalThis.document = {
      getElementById: (id) => {
        if (!elements.has(id)) elements.set(id, makeFakeElement(id));
        return elements.get(id);
      },
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: () => {}
    };
    const xss = `<img src=x onerror=alert(1)>"' autofocus onfocus=alert(2)`;
    const host = makeFakeElement('cpHost');
    const state = {
      checkpointNodes: [
        { id: `snap-${xss}`, parentId: null, name: `Snap ${xss}`, date: `2026-${xss}`, type: 'Snapshot' },
        { id: 'cur-1', parentId: `snap-${xss}`, name: `Current ${xss}`, date: '2026-12-01 12:00:00', type: 'Current' }
      ],
      checkpointSelectedId: `snap-${xss}`,
      checkpointMenuOpenId: 'cur-1',
      checkpointNewName: xss,
      checkpointConfirmDeleteId: `snap-${xss}`
    };
    checkpointMod.renderCheckpointWorkbench(host, { state, initialNodes: state.checkpointNodes });
    assertSafeHtml(host.innerHTML, 'checkpoint-create-and-confirm');

    state.checkpointMenuOpenId = `snap-${xss}`;
    state.checkpointRenaming = true;
    checkpointMod.renderCheckpointWorkbench(host, { state, initialNodes: state.checkpointNodes });
    assertSafeHtml(host.innerHTML, 'checkpoint-rename');
  } finally {
    globalThis.document = prevDoc;
  }
});

test('device workbench escapes single quotes and guest IPv4/IPv6 strings in network cards', () => {
  assert.equal(devicesMod.escapeDeviceHtml(`a'b"c<d>&e`), 'a&#39;b&quot;c&lt;d&gt;&amp;e');

  const prevDoc = globalThis.document;
  try {
    const elements = new Map();
    globalThis.document = {
      getElementById: (id) => {
        if (!elements.has(id)) elements.set(id, makeFakeElement(id));
        return elements.get(id);
      },
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: () => {}
    };
    const xss = `<img src=x onerror=alert(1)>"' autofocus onfocus=alert(2)`;
    const host = makeFakeElement('netHost');
    const vm = {
      id: 'vm-xss',
      name: `VM ${xss}`,
      running: true,
      generation: 2,
      ipWhenRunning: xss,
      adapters: []
    };
    const state = {
      nicByVm: {
        'vm-xss': [
          {
            id: `nic-${xss}`,
            name: `NIC ${xss}`,
            switchName: `Switch ${xss}`,
            connected: true,
            isLegacy: false,
            isStaticMac: true,
            mac: '00155D010203',
            ipv4: xss,
            ipv6: xss,
            vlanEnabled: false,
            vlanMode: 'Access',
            vlanId: 1
          }
        ]
      },
      nicExpandedByVm: { 'vm-xss': { 0: true } }
    };
    devicesMod.renderNetworkWorkbench(host, {
      state,
      vm,
      switches: [{ name: `Switch ${xss}`, mode: 'External' }],
      readOnly: true,
      renderSettingLabelHtml: (t, d) => `<span>${devicesMod.escapeDeviceHtml(t)}</span>`,
      renderTitleFirstKvItemHtml: ({ title, value }) =>
        `<div>${devicesMod.escapeDeviceHtml(title)}:${devicesMod.escapeDeviceHtml(value)}</div>`,
      onChanged: () => {}
    });
    assertSafeHtml(host.innerHTML, 'device-network-workbench');
  } finally {
    globalThis.document = prevDoc;
  }
});

async function withWorkbench(callback) {
  const prevWin = globalThis.window;
  const prevDoc = globalThis.document;
  const prevRaf = globalThis.requestAnimationFrame;
  const prevCaf = globalThis.cancelAnimationFrame;
  try {
    globalThis.requestAnimationFrame = (cb) => cb();
    globalThis.cancelAnimationFrame = () => {};
    const elements = new Map();
    const getEl = (id) => {
      if (!elements.has(id)) elements.set(id, makeFakeElement(id));
      return elements.get(id);
    };
    const winListeners = new Map();
    const parentWindow = { postMessageCalls: [], postMessage(msg, targetOrigin) { this.postMessageCalls.push({ msg, targetOrigin }); } };
    const siblingIframeWindow = { postMessage() {} };
    const emittedAppEvents = [];
    let appMsgHandler = null;

    globalThis.window = {
      parent: parentWindow,
      top: parentWindow,
      location: { origin: 'https://localhost:5189', search: '', protocol: 'https:', host: 'localhost:5189' },
      matchMedia: () => ({ matches: true, addEventListener: () => {} }),
      requestAnimationFrame: (cb) => cb(),
      cancelAnimationFrame: () => {},
      setTimeout,
      clearTimeout,
      __WOW_APP_CLIENT__: {
        onAppMessage(fn) {
          appMsgHandler = fn;
        },
        emitAppEvent(channel, payload) {
          emittedAppEvents.push({ channel, payload });
        }
      },
      addEventListener(type, fn) {
        if (!winListeners.has(type)) winListeners.set(type, []);
        winListeners.get(type).push(fn);
      },
      removeEventListener: () => {}
    };
    globalThis.document = {
      activeElement: null,
      documentElement: makeFakeElement('html'),
      body: makeFakeElement('body'),
      getElementById: getEl,
      querySelector: () => null,
      querySelectorAll: () => [],
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: () => {}
    };

    await callback({ getEl, winListeners, emittedAppEvents, parentWindow, siblingIframeWindow });
  } finally {
    globalThis.window = prevWin;
    globalThis.document = prevDoc;
    globalThis.requestAnimationFrame = prevRaf;
    globalThis.cancelAnimationFrame = prevCaf;
  }
}

test('ui-design-app escapes UEFI boot entries, guest network addresses, KV items, and rejects non-parent postMessage', async () => {
  await withWorkbench(async ({ winListeners, emittedAppEvents, parentWindow, siblingIframeWindow }) => {
    uiAppMod.initUiDesignWorkbench();

    // 1. Spoofed postMessage from sibling iframe (same origin, wrong event.source) MUST be ignored.
    const beforeCalls = emittedAppEvents.length;
    for (const fn of winListeners.get('message') || []) {
      fn({
        origin: 'https://localhost:5189',
        source: siblingIframeWindow,
        data: { protocol: 'win11-app/v1', type: 'w11:init' }
      });
    }
    assert.equal(
      emittedAppEvents.length,
      beforeCalls,
      'postMessage from non-parent window must be ignored'
    );

    // Legitimate postMessage from window.parent MUST be accepted.
    for (const fn of winListeners.get('message') || []) {
      fn({
        origin: 'https://localhost:5189',
        source: parentWindow,
        data: { protocol: 'win11-app/v1', type: 'w11:init' }
      });
    }
    assert.ok(emittedAppEvents.length > beforeCalls, 'postMessage from window.parent should sync state');

    // 2. Test XSS escaping across ui-design-app.js and scripts/app/*.js templates via source regression checks.
    const appSource = await readFile(path.join(exhypervWowRoot, 'scripts/ui-design-app.js'), 'utf8');
    const appSliceDir = path.join(exhypervWowRoot, 'scripts/app');
    const appSliceSources = await Promise.all(
      readdirSync(appSliceDir)
        .filter((f) => f.endsWith('.js'))
        .map((f) => readFile(path.join(appSliceDir, f), 'utf8'))
    );
    const allAppSource = [appSource, ...appSliceSources].join('\n');
    assert.ok(
      appSource.includes(".replace(/'/g, '&#39;')") || appSource.includes('.replaceAll("\'", "&#39;")'),
      'escapeHtmlText in ui-design-app.js must escape single quotes'
    );
    assert.ok(
      !allAppSource.includes('<span class="boot-order-name">${b.name}</span>'),
      'renderBootTab must escape b.name and b.description'
    );
    assert.ok(
      !allAppSource.includes('data-kv-copy="${it.copyVal}"'),
      'renderKvGridHtml must escape it.copyVal and it.value'
    );
    assert.ok(
      !allAppSource.includes('data-kv-copy="${copyVal}"'),
      'renderTitleFirstKvItemHtml must escape copyVal and title'
    );
    assert.ok(
      !allAppSource.includes('value: firstIpv4, copyVal: firstIpv4 }') ||
        !allAppSource.includes('<span class="dt-kv-v ${it.mono ? \'is-mono\' : \'\'}">${it.value}</span>'),
      'Guest IPv4/IPv6 values in KV items must be HTML-escaped'
    );

    // 3. Console ticket reply forwards supportedEncodings and exhyperv-console preserves protocol/rights.
    assert.ok(
      appSource.includes('supportedEncodings: conn?.supportedEncodings'),
      'exhyperv:console-ticket-reply in ui-design-app.js must forward supportedEncodings'
    );
    const consoleAstro = await readFile(path.join(websiteRoot, 'src/pages/apps/exhyperv-console.astro'), 'utf8');
    assert.ok(
      consoleAstro.includes('supportedEncodings'),
      'exhyperv-console.astro must forward supportedEncodings from ticket reply'
    );
  });
});

test('server-client unwraps background OperationResult, surfaces failures, delivers events.events, and URI-encodes IDs', async () => {
  const prevFetch = globalThis.fetch;
  try {
    const requestedPaths = [];
    let pollCount = 0;
    let mode = 'success';

    globalThis.fetch = async (url, init = {}) => {
      const parsed = new URL(url);
      requestedPaths.push(`${init.method || 'GET'} ${parsed.pathname}${parsed.search}`);
      const jsonResp = (status, obj) => ({
        ok: status >= 200 && status < 300,
        status,
        headers: { get: () => 'application/json' },
        text: async () => JSON.stringify(obj),
        json: async () => obj
      });

      if (parsed.pathname === '/api/v1/health') {
        return jsonResp(200, { status: 'ok', version: '2.0', authRequired: false });
      }
      if (parsed.pathname === '/api/v1/server/info') {
        return jsonResp(200, { version: '2.0', authenticationMode: 'loopback', readOnly: false, toolsets: ['core', 'vm'] });
      }
      if (parsed.pathname === '/api/v1/core/call') {
        pollCount = 0;
        return jsonResp(202, { operationId: 'op-123' });
      }
      if (parsed.pathname === '/api/v1/operations/op-123' && (init.method || 'GET') === 'GET') {
        pollCount++;
        if (pollCount === 1) {
          return jsonResp(200, {
            operationId: 'op-123',
            state: 'Running',
            result: null,
            events: { events: [{ sequence: 1, name: 'progress', arguments: [42] }], dropped: 0, remaining: 0 }
          });
        }
        if (mode === 'success') {
          return jsonResp(200, {
            operationId: 'op-123',
            state: 'Completed',
            result: {
              success: true,
              result: { success: true, data: { createdVmId: 'vm-ok-99' } },
              errorKind: null,
              error: null
            },
            events: { events: [], dropped: 0, remaining: 0 }
          });
        }
        return jsonResp(200, {
          operationId: 'op-123',
          state: 'Failed',
          result: {
            success: false,
            result: null,
            errorKind: 'OperationFailed',
            error: '虚拟磁盘创建失败'
          },
          events: { events: [], dropped: 0, remaining: 0 }
        });
      }
      return jsonResp(204, null);
    };

    const client = serverClientMod.createServerClient();
    await client.connect({ url: 'http://127.0.0.1:5191' });

    const progressBatches = [];
    const unwrapped = await client.call('M:ExHyperV.Test.CreateAsync', {}, {
      background: true,
      onProgress: (evts) => progressBatches.push(evts)
    });
    assert.equal(progressBatches.length, 1, 'onProgress should receive events.events batch');
    assert.deepEqual(unwrapped, { createdVmId: 'vm-ok-99' }, 'background call must unwrap inner OperationResult.result');

    mode = 'failed';
    await assert.rejects(
      () => client.call('M:ExHyperV.Test.CreateAsync', {}, { background: true }),
      /虚拟磁盘创建失败/,
      'failed background operation must reject with server error message'
    );

    await client.releaseObject('bad/../../path');
    assert.ok(
      requestedPaths.some((p) => p === 'DELETE /api/v1/objects/bad%2F..%2F..%2Fpath'),
      'releaseObject must URI-encode objectId path segment'
    );
  } finally {
    globalThis.fetch = prevFetch;
  }
});

test('every Core API ID referenced in server-adapter.js exists in ExHyperV.Core API.json / catalog.json', async () => {
  const [apiJsonRaw, catalogRaw] = await Promise.all([
    readFile(path.resolve(websiteRoot, '../src/ExHyperV.Core/Contracts/API.json'), 'utf8'),
    readFile(path.resolve(websiteRoot, '../src/ExHyperV.Core/Contracts/catalog.json'), 'utf8')
  ]);
  const apiDoc = JSON.parse(apiJsonRaw);
  const catalogDoc = JSON.parse(catalogRaw);
  const validUids = new Set([
    ...Object.keys(catalogDoc.types || {}),
    ...Object.keys(catalogDoc.members || {})
  ]);
  for (const uid of Object.keys(catalogDoc.types || {})) {
    if (uid.startsWith('T:')) validUids.add(`M:${uid.slice(2)}.#ctor`);
  }
  for (const t of apiDoc.types || []) {
    validUids.add(t.uid);
    // Default parameterless constructors on concrete classes may be invoked by #ctor even when implicit in C#
    if (t.uid?.startsWith('T:')) {
      validUids.add(`M:${t.uid.slice(2)}.#ctor`);
    }
    for (const m of t.members || []) {
      validUids.add(m.uid);
    }
  }

  const adapterSource = await readFile(path.join(exhypervWowRoot, 'scripts/server-adapter.js'), 'utf8');
  const matches = [...adapterSource.matchAll(/['"]([TMPEF]:ExHyperV\.[^'"]+)['"]/g)].map((m) => m[1]);
  assert.ok(matches.length > 20, 'Should extract API IDs from server-adapter.js');
  const missing = matches.filter((id) => !validUids.has(id));
  assert.deepEqual(missing, [], `server-adapter.js contains invalid or outdated Core API IDs: ${missing.join(', ')}`);
});

test('normalizeServerUrl, pickField, and parseConsoleBinaryPacket resist malformed, prototype-polluting, and fuzzed inputs', () => {
  for (const badUrl of [
    'javascript:alert(1)',
    'data:text/html,hi',
    'http://admin:pass@127.0.0.1:5191',
    'http://127.0.0.1:5191/subpath',
    'http://127.0.0.1:5191?token=abc',
    'http://127.0.0.1:5191#frag'
  ]) {
    assert.throws(() => serverClientMod.normalizeServerUrl(badUrl), `Must reject ambiguous/unsafe URL: ${badUrl}`);
  }
  assert.equal(serverClientMod.normalizeServerUrl('http://127.0.0.1:5191/'), 'http://127.0.0.1:5191');

  const protoPayload = JSON.parse('{"__proto__":{"polluted":true},"constructor":"bad","safeKey":42}');
  assert.equal(serverClientMod.pickField(protoPayload, 'toString'), undefined);
  assert.equal(serverClientMod.pickField(protoPayload, '__proto__'), undefined);
  assert.equal(serverClientMod.pickField(protoPayload, 'constructor'), undefined);
  assert.equal(serverClientMod.pickField(protoPayload, 'safeKey'), 42);

  // Truncated v1 BGRA video frame claiming 100x100 rect with only 40 bytes total must be rejected.
  const badBgra = new Uint8Array(40);
  const bgraView = new DataView(badBgra.buffer);
  badBgra[0] = 0x45;
  badBgra[1] = 0x58;
  badBgra[2] = 1; // video
  badBgra[3] = 1; // fullFrame
  badBgra[4] = 0; // bgra
  bgraView.setUint16(22, 100, true);
  bgraView.setUint16(24, 100, true);
  bgraView.setUint16(30, 100, true);
  bgraView.setUint16(32, 100, true);
  assert.equal(consoleWireMod.parseConsoleBinaryPacket(badBgra, 1), null, 'Truncated v1 BGRA frame must return null');

  // Audio packet with invalid sampleRate (-48000 or 9999999) or 0 channels must be rejected in v1 and v2.
  for (const rate of [-48000, 0, 2999, 9999999]) {
    const badAudio = new Uint8Array(26);
    const audioView = new DataView(badAudio.buffer);
    badAudio[0] = 0x45;
    badAudio[1] = 0x58;
    badAudio[2] = 2; // audio
    badAudio[4] = 1; // s16le
    badAudio[5] = 2; // 2 channels
    audioView.setInt32(6, rate, true);
    assert.equal(consoleWireMod.parseConsoleBinaryPacket(badAudio, 1), null, `Invalid sampleRate ${rate} in v1`);
    assert.equal(consoleWireMod.parseConsoleBinaryPacket(badAudio, 2), null, `Invalid sampleRate ${rate} in v2`);
  }

  // Deterministic fuzzing of 500 pseudo-random binary packets across v1 and v2.
  let seed = 0x12345678;
  const nextByte = () => {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return (seed >>> 16) & 0xff;
  };
  for (let i = 0; i < 500; i++) {
    const len = i % 220;
    const buf = new Uint8Array(len);
    for (let j = 0; j < len; j++) buf[j] = nextByte();
    if (len >= 3 && i % 2 === 0) {
      buf[0] = 0x45;
      buf[1] = 0x58;
      buf[2] = (i % 5) + 1;
    }
    for (const ver of [1, 2]) {
      const parsed = consoleWireMod.parseConsoleBinaryPacket(buf, ver);
      if (parsed !== null) {
        assert.ok(['video', 'audio', 'h264'].includes(parsed.kind));
      }
    }
  }
});



test('VM overview rail and selected detail cards escape device metadata exactly once', async () => {
  const data = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-data.js'));
  const suffix = "<img src=x onerror=\"marker\">&'";
  const escaped = '&lt;img src=x onerror=&quot;marker&quot;&gt;&amp;&#39;';
  await withWorkbench(async ({ getEl }) => {
    const overview = getEl('vmOverviewAltHost');
    const buttons = new Map();
    overview.querySelectorAll = (selector) => {
      if (selector !== '[data-tc-select]') return [];
      buttons.clear();
      for (const kind of ['disk', 'net', 'gpu']) {
        const btn = makeFakeElement();
        btn.setAttribute('data-tc-select', kind + ':0');
        buttons.set(kind, btn);
      }
      return [...buttons.values()];
    };
    const disk = data.INITIAL_STORAGE_ITEMS[0];
    const adapter = data.VM_ITEMS[0].adapters[0];
    const gpu = data.INITIAL_GPU_ASSIGNMENTS[0];
    const originals = [disk, adapter, gpu];
    data.INITIAL_STORAGE_ITEMS[0] = { ...disk, path: 'path' + suffix, displayName: 'disk' + suffix, capacityText: 'capacity' + suffix };
    data.VM_ITEMS[0].adapters[0] = { ...adapter, name: 'adapter' + suffix, switchName: 'switch' + suffix, isConnected: true };
    data.INITIAL_GPU_ASSIGNMENTS[0] = { ...gpu, name: 'gpu' + suffix };
    try {
      uiAppMod.initUiDesignWorkbench();
      const rail = overview.innerHTML.split('<div class="tc-right-card">')[0];
      for (const name of ['disk', 'path', 'switch', 'gpu']) assert.ok(rail.includes(name + escaped), name);
      assert.doesNotMatch(rail, /<img src=x|onerror="marker"|&amp;lt;img/);
      for (const [kind, labels] of [['disk', ['disk', 'path', 'capacity']], ['net', ['switch']], ['gpu', ['gpu']]]) {
        buttons.get(kind).listeners.get('click')[0]();
        const detail = overview.innerHTML.split('<div class="tc-right-card">')[1];
        for (const name of labels) assert.ok(detail.includes(name + escaped), kind + ' ' + name);
        assert.doesNotMatch(overview.innerHTML, /<img src=x|onerror="marker"|&amp;lt;img/);
      }
    } finally {
      [data.INITIAL_STORAGE_ITEMS[0], data.VM_ITEMS[0].adapters[0], data.INITIAL_GPU_ASSIGNMENTS[0]] = originals;
    }
  });
});

test('only desktop-forwarded console requests receive power and ticket replies', async () => {
  await withWorkbench(async ({ winListeners, emittedAppEvents }) => {
    uiAppMod.initUiDesignWorkbench();
    const [receive] = winListeners.get('exhyperv:wow-message');
    for (const [channel, reply] of [['console-power', 'console-power-reply'], ['console-need-ticket', 'console-ticket-reply']]) {
      const detail = { channel: 'exhyperv:' + channel, payload: { cid: 'console', requestId: '123' } };
      const count = emittedAppEvents.length;
      for (const from of ['sibling', undefined]) receive({ detail: { ...detail, from } });
      assert.equal(emittedAppEvents.length, count);
      receive({ detail: { ...detail, from: 'host' } });
      assert.equal(emittedAppEvents.at(-1).channel, 'exhyperv:' + reply);
      assert.equal(emittedAppEvents.at(-1).payload.cid, 'console');
    }
  });
});

test('console rejects malformed and oversized cursor and clipboard messages', () => {
  const cursor = png => consoleWireMod.resolveRemoteCursorStyle({ visible: true, width: 16, height: 16, png });
  for (const png of ['AAAA");color:red', 'A=AA', 'AAA\n', {}, 'A'.repeat(1024 * 1024 + 4)]) {
    assert.equal(cursor(png), 'default');
  }
  assert.match(cursor('AA=='), /data:image\/png;base64,AA==/);
  const { decodeClipboardTextMessage, encodeClipboardTextMessage } = consoleWireMod;
  assert.equal(decodeClipboardTextMessage(encodeClipboardTextMessage('中文\n📋')), '中文\n📋');
  assert.equal(decodeClipboardTextMessage({ formats: [{ id: 13, data: 'A'.repeat(4 * Math.ceil(32 * 1024 ** 2 / 3) + 4) }] }), null);
});

test('both apps pin the shell origin and console URL inputs use the tested origin validator', async () => {
  const [main, consoleApp, controller] = await Promise.all([
    readFile(path.join(websiteRoot, 'src/pages/apps/exhyperv.astro'), 'utf8'),
    readFile(path.join(websiteRoot, 'src/pages/apps/exhyperv-console.astro'), 'utf8'),
    readFile(path.join(exhypervWowRoot, 'scripts/ui-design-console.js'), 'utf8')
  ]);
  for (const source of [main, consoleApp]) assert.match(source, /createWowClient\(\{\s*shellOrigin: window\.location\.origin/);
  assert.match(consoleApp, /normalizeServerUrl\(raw\.serverUrl\)/);
  assert.match(consoleApp, /normalizeServerUrl\(msg\.payload\.serverUrl\)/);
  assert.match(controller, /session\.serverUrl = normalizeServerUrl\(conn\.serverUrl\)/);
  assert.match(controller, /new URL\([^\n]+, session\.serverUrl\)/);
});

test('guest clipboard input requires the negotiated capability and session permission', async () => {
  const { canReceiveGuestClipboard } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-console.js'));
  const enabled = { mode: 'enhanced', protocol: 2, capabilities: { clipboardAvailable: true }, rights: ['Clipboard'] };
  assert.equal(canReceiveGuestClipboard(enabled), true);
  assert.equal(canReceiveGuestClipboard({ ...enabled, protocol: 1, rights: undefined }), true);
  for (const changes of [
    { mode: 'basic' }, { watchOnly: true }, { capabilities: null }, { capabilities: { clipboardAvailable: false } },
    { rights: ['Watch'] }, { adv: { consoleClipboard: false } }, { vm: { clipboardEnabled: false } }
  ]) assert.equal(canReceiveGuestClipboard({ ...enabled, ...changes }), false);
});

test('server-adapter handles HTTP 401 disconnect, stale handle retry, and Core API contracts', async () => {
  const { createServerAdapter } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));
  const prevFetch = globalThis.fetch;
  try {
    let queryHandleSeq = 0;
    let failFirstQueryCall = false;
    let trigger401 = false;
    const callRecords = [];

    globalThis.fetch = async (url, init = {}) => {
      const u = new URL(url);
      if (u.pathname === '/api/v1/health') {
        return new Response(JSON.stringify({ version: '2.0.0', authRequired: true }), { status: 200 });
      }
      if (u.pathname === '/api/v1/auth/login') {
        return new Response(JSON.stringify({ token: 'sess-tok-1', sessionId: 'sid-1' }), { status: 200 });
      }
      if (u.pathname === '/api/v1/server/info') {
        return new Response(JSON.stringify({ version: '2.0.0', authenticationMode: 'password', toolsets: ['vm', 'host'] }), { status: 200 });
      }
      if (trigger401) {
        return new Response(JSON.stringify({ error: '会话已撤销' }), { status: 401 });
      }
      if (u.pathname === '/api/v1/core/call') {
        const body = JSON.parse(init.body || '{}');
        callRecords.push(body);
        if (body.apiId === 'M:ExHyperV.Services.VmQueryService.#ctor') {
          return new Response(JSON.stringify({ success: true, result: { $handle: `hq-${++queryHandleSeq}` } }), { status: 200 });
        }
        if (body.apiId === 'M:ExHyperV.Services.VmQueryService.GetVmListAsync') {
          if (failFirstQueryCall) {
            failFirstQueryCall = false;
            return new Response(JSON.stringify({ error: '对象编号已失效，请重新取得 Core 对象。', errorKind: 'InvalidArgument' }), { status: 400 });
          }
          return new Response(JSON.stringify({ success: true, result: [] }), { status: 200 });
        }
        if (body.apiId.includes('CpuAffinityService.SaveAsync')) {
          return new Response(JSON.stringify({ success: true, result: { Status: 'Failed', Error: '所选逻辑核心超出拓扑范围' } }), { status: 200 });
        }
        if (body.apiId.includes('HostOpenHclService.SetFirmwareLoadFromFileEnabled')) {
          return new Response(JSON.stringify({ success: true, result: { Item1: false, Item2: '注册表写入被拒绝' } }), { status: 200 });
        }
        return new Response(JSON.stringify({ success: true, result: { Success: true } }), { status: 200 });
      }
      return new Response(null, { status: 204 });
    };

    const switched = [];
    const adapter = createServerAdapter({
      onModeSwitched: (mode, meta) => switched.push({ mode, meta })
    });
    await adapter.connectToServer({ url: 'http://127.0.0.1:5191', password: 'secret' });
    assert.equal(adapter.isLive, true);
    assert.equal(adapter.state.vmQueryHandle, 'hq-1');

    // Stale handle auto-invalidates and retries once
    failFirstQueryCall = true;
    await adapter.refreshVmList();
    assert.equal(adapter.state.vmQueryHandle, 'hq-2');

    // Contract checks
    await assert.rejects(() => adapter.saveCpuAffinity('00000000-0000-0000-0000-000000000001', [0, 1]), /所选逻辑核心超出拓扑范围/);
    await assert.rejects(() => adapter.executeHostAction('openHclFirmware', { enabled: true }), /注册表写入被拒绝/);
    await adapter.setVmBootNumLock('00000000-0000-0000-0000-000000000001', true);
    const numLockCall = callRecords.find((c) => c.apiId.includes('SetBootNumLockAsync'));
    assert.deepEqual(numLockCall?.arguments, { vmId: '00000000-0000-0000-0000-000000000001', enable: true });

    // HTTP 401 automatically disconnects and switches back to demo mode
    trigger401 = true;
    await adapter.refreshVmList();
    assert.equal(adapter.isLive, false);
    assert.equal(adapter.state.mode, 'demo');
    assert.equal(switched.at(-1)?.meta?.reason, 'unauthorized');
  } finally {
    globalThis.fetch = prevFetch;
  }
});

test('H.264 resolution switch resets decoder queue and worker enforces VOTE_HMAC_SECRET & 405 digest guard', async () => {
  const prevVideoDecoder = globalThis.VideoDecoder;
  const prevChunk = globalThis.EncodedVideoChunk;
  const prevWindow = globalThis.window;
  try {
    let decoderCb = null;
    let resetCalls = 0;
    let audioClosed = 0;
    globalThis.EncodedVideoChunk = class { constructor(init) { Object.assign(this, init); } };
    globalThis.VideoDecoder = class {
      constructor(cb) { decoderCb = cb; this.state = 'configured'; }
      configure() { this.state = 'configured'; }
      decode() {}
      reset() { resetCalls++; }
      close() { this.state = 'closed'; }
    };
    globalThis.window = {
      AudioContext: class {
        constructor() { this.currentTime = 0; this.state = 'running'; this.destination = {}; }
        createBuffer() { return { duration: 0.02, getChannelData: () => new Float32Array(4) }; }
        createBufferSource() { return { connect() {}, start() {} }; }
        close() { audioClosed++; return Promise.resolve(); }
      }
    };
    const displayed = [];
    const canvas = { width: 0, height: 0, getContext: () => ({ drawImage() {}, clearRect() {}, putImageData() {} }) };
    const renderer = consoleWireMod.createConsoleRenderer(canvas, {
      scheduleFrame: (cb) => { cb(); return 0; },
      cancelFrame: () => {},
      onDisplayed: (seq) => displayed.push(seq)
    });
    const keyPayload = new Uint8Array([0, 0, 0, 1, 0x67, 0x4d, 0x40, 0x1f, 0, 0, 0, 1, 0x65, 1]);
    renderer.enqueueVideo({ kind: 'h264', isKeyFrame: true, sequence: 10, width: 800, height: 600, timestampUs: 0, payload: keyPayload });
    renderer.enqueueVideo({ kind: 'h264', isKeyFrame: false, sequence: 11, width: 800, height: 600, timestampUs: 16000, payload: new Uint8Array([0, 0, 0, 1, 0x41, 1]) });
    // Switch resolution before seq 10 & 11 finish decoding
    renderer.enqueueVideo({ kind: 'h264', isKeyFrame: true, sequence: 50, width: 1280, height: 720, timestampUs: 32000, payload: keyPayload });
    assert.equal(resetCalls, 1);
    decoderCb.output({ displayWidth: 1280, displayHeight: 720, close() {} });
    assert.deepEqual(displayed, [50], 'onDisplayed must report new resolution keyframe sequence 50, not stale 10');

    renderer.playAudio({ kind: 'audio', sampleFormat: 's16le', channels: 1, sampleRate: 48000, samples: new Uint8Array(8) }, false);
    renderer.reset();
    assert.equal(audioClosed, 1, 'renderer.reset() must close active AudioContext');
  } finally {
    globalThis.VideoDecoder = prevVideoDecoder;
    globalThis.EncodedVideoChunk = prevChunk;
    globalThis.window = prevWindow;
  }

  const workerMod = await import('../src/worker.js');
  const prodMissingSecret = await workerMod.default.fetch(
    new Request('https://preview.exhyperv.com/api/gpu-report', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}'
    }),
    {}
  );
  assert.equal(prodMissingSecret.status, 503);

  const localDevAllowed = await workerMod.default.fetch(
    new Request('http://127.0.0.1:8787/api/gpu-report', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}'
    }),
    {}
  );
  assert.equal(localDevAllowed.status, 202);

  const postDigest = await workerMod.default.fetch(
    new Request('https://exhyperv.com/packages/survivalcraft-api.sha256', { method: 'POST' }),
    { WOW_PACKAGES: { head: async () => null } }
  );
  assert.equal(postDigest.status, 405);

  const gpuEmbedSrc = await readFile(path.join(websiteRoot, 'src/components/docs/GpuCompatibilityEmbed.astro'), 'utf8');
  assert.ok(gpuEmbedSrc.includes(".replaceAll('<', '\\\\u003c')"), 'GpuCompatibilityEmbed must escape < in inline JSON script');
});
