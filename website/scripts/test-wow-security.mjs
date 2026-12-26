import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { after, before, test } from 'node:test';
import { setImmediate as nextTurn } from 'node:timers/promises';
import { fileURLToPath, pathToFileURL } from 'node:url';

const websiteRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const exhypervWowRoot = path.resolve(websiteRoot, '../src/ExHyperV.WoW');
const exhypervCoreRoot = path.resolve(websiteRoot, '../src/ExHyperV.Core');

async function readWowDomainSource(entry, domain) {
  const scripts = path.join(exhypervWowRoot, 'scripts');
  const domainRoot = path.join(scripts, domain);
  const files = [
    path.join(scripts, entry),
    ...readdirSync(domainRoot, { recursive: true, withFileTypes: true })
      .filter((file) => file.isFile() && file.name.endsWith('.js'))
      .map((file) => path.join(file.parentPath, file.name))
  ];
  return (await Promise.all(files.map((file) => readFile(file, 'utf8')))).join('\n');
}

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
    removeEventListener: (type, fn) => {
      listeners.set(type, (listeners.get(type) || []).filter((listener) => listener !== fn));
    },
    querySelectorAll: () => [],
    querySelector: () => null,
    contains: () => false,
    closest: () => null,
    appendChild: () => {},
    replaceChildren: () => {},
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

function dispatch(target, type, event = {}) {
  return Promise.all((target.listeners.get(type) || []).map((fn) => fn({
    target, preventDefault() {}, stopPropagation() {}, stopImmediatePropagation() {}, ...event
  })));
}

function makeMarkupHost(id) {
  const host = makeFakeElement(id);
  let html = '';
  let children = [];
  Object.defineProperty(host, 'innerHTML', {
    get: () => html,
    set(value) {
      html = value;
      children = Array.from(value.matchAll(/<[a-z][^<>]*>/gi), ([tag]) => {
        const child = makeFakeElement();
        for (const [, name, attrValue] of tag.matchAll(/\s([\w-]+)="([^"]*)"/g)) child.setAttribute(name, attrValue);
        child.id = child.getAttribute('id') || '';
        child.disabled = /\sdisabled(?:\s|>)/.test(tag);
        child.hidden = /\shidden(?:\s|>)/.test(tag);
        return child;
      });
    }
  });
  host.querySelectorAll = (selector) => {
    if (selector.startsWith('#')) return children.filter((child) => child.id === selector.slice(1));
    const attr = /^\[([\w-]+)\]$/.exec(selector)?.[1];
    return attr ? children.filter((child) => child.getAttribute(attr) !== null) : [];
  };
  host.querySelector = (selector) => host.querySelectorAll(selector)[0] || null;
  return host;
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
    server: { middlewareMode: true, watch: null, ws: false, fs: { allow: [websiteRoot, exhypervWowRoot, exhypervCoreRoot] } },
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
  const prevStorage = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  try {
    globalThis.requestAnimationFrame = (cb) => cb();
    globalThis.cancelAnimationFrame = () => {};
    const elements = new Map();
    const getEl = (id) => {
      if (!elements.has(id)) elements.set(id, makeFakeElement(id));
      return elements.get(id);
    };
    const windowEvents = makeFakeElement('window');
    const winListeners = windowEvents.listeners;
    const parentWindow = { postMessageCalls: [], postMessage(msg, targetOrigin) { this.postMessageCalls.push({ msg, targetOrigin }); } };
    const siblingIframeWindow = { postMessage() {} };
    const emittedAppEvents = [];
    const storage = new Map();
    const localStorage = {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, String(value)),
      removeItem: (key) => storage.delete(key)
    };
    Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: localStorage });
    let appMsgHandler = null;

    globalThis.window = {
      ...windowEvents,
      parent: parentWindow,
      top: parentWindow,
      location: { origin: 'https://localhost:5189', search: '', protocol: 'https:', host: 'localhost:5189' },
      matchMedia: () => ({ matches: true, addEventListener: () => {} }),
      localStorage,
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
      }
    };
    globalThis.document = {
      ...makeFakeElement('document'),
      activeElement: null,
      documentElement: makeFakeElement('html'),
      body: makeFakeElement('body'),
      getElementById: getEl,
      querySelector: () => null,
      querySelectorAll: () => [],
      createElement: (tag) => makeFakeElement(tag)
    };

    await callback({ getEl, elements, winListeners, emittedAppEvents, parentWindow, siblingIframeWindow });
  } finally {
    globalThis.window = prevWin;
    globalThis.document = prevDoc;
    globalThis.requestAnimationFrame = prevRaf;
    globalThis.cancelAnimationFrame = prevCaf;
    if (prevStorage) Object.defineProperty(globalThis, 'localStorage', prevStorage);
    else delete globalThis.localStorage;
  }
}

async function bindWorkbenchMarkup(elements) {
  const markup = makeMarkupHost('workbench');
  markup.innerHTML = await readFile(path.join(exhypervWowRoot, 'components/WinUiWorkbench.astro'), 'utf8');
  for (const id of ['vmTurnOffConfirmModal', 'vmTurnOffConfirmTitle', 'vmTurnOffConfirmOkBtn', 'vmTurnOffConfirmCancelBtn']) {
    const element = markup.querySelector(`#${id}`);
    assert.ok(element, `Missing ${id} in workbench`);
    elements.set(id, element);
  }
  document.querySelectorAll = (selector) => markup.querySelectorAll(selector);
  return (action) => markup.querySelectorAll('[data-power-action]')
    .find((element) => element.getAttribute('data-power-action') === action);
}

test('workbench force-off waits for approval and host-forwarded console power uses its existing approval', async () => {
  await withWorkbench(async ({ elements, getEl, winListeners, emittedAppEvents }) => {
    const powerAction = await bindWorkbenchMarkup(elements);
    const remote = makeMarkupHost('pageRemote');
    elements.set(remote.id, remote);
    document.hidden = true;
    const vmId = '00000000-0000-0000-0000-000000000001';
    const powerCalls = [];
    let vmState = 'Running';
    let failStart = false;
    const prevFetch = globalThis.fetch;
    globalThis.fetch = async (url, init = {}) => {
      const json = (data) => new Response(JSON.stringify(data), { status: 200 });
      switch (new URL(url).pathname) {
        case '/api/v1/health':
          return json({ version: '2.0.0', authRequired: false });
        case '/api/v1/server/info':
          return json({ version: '2.0.0', authenticationMode: 'loopback', toolsets: ['vm'] });
        case '/api/v1/core/call': {
          const body = JSON.parse(init.body || '{}');
          if (body.apiId === 'M:ExHyperV.Services.VmQueryService.#ctor') {
            return json({ success: true, result: { $handle: 'query' } });
          }
          if (body.apiId === 'M:ExHyperV.Services.VmQueryService.GetVmListAsync') {
            return json({ success: true, result: [{ Id: vmId, Name: 'Live VM', State: vmState, Generation: 2, MemoryGiB: 4 }] });
          }
          if (body.apiId.includes('VmPowerService.ExecuteControlActionAsync')) {
            powerCalls.push(body.arguments);
            if (body.arguments.action === 'Start' && failStart) {
              return json({ success: false, error: 'Start failed' });
            }
            vmState = body.arguments.action === 'Start' ? 'Running' : 'PoweredOff';
          }
          return json({ success: true, result: { Success: true } });
        }
        default:
          return new Response(null, { status: 204 });
      }
    };

    window.__WOW_APP_CLIENT__.isEmbedded = true;
    localStorage.setItem('exhyperv.preferences.extensions.http://127.0.0.1:5191/loopback', JSON.stringify({ vmConsolePrefs: { [vmId]: { autoOpenConsole: true } } }));
    const nav = (name) => document.querySelectorAll('[data-nav-target]')
      .find((node) => node.getAttribute('data-nav-target') === name);
    try {
      uiAppMod.initUiDesignWorkbench();
      await dispatch(nav('remote'), 'click');
      await dispatch(remote.querySelector('#remoteModeLiveBtn'), 'click');
      remote.querySelector('#remoteUrlInput').value = 'http://127.0.0.1:5191';
      await dispatch(remote.querySelector('#remoteConnectBtn'), 'click');
      await dispatch(nav('vm'), 'click');
      assert.equal(getEl('vmTitleText').textContent, 'Live VM');

      const modal = getEl('vmTurnOffConfirmModal');
      assert.equal(modal.hidden, true);
      await dispatch(powerAction('turnoff'), 'click');
      assert.equal(modal.hidden, false);
      assert.match(getEl('vmTurnOffConfirmTitle').textContent, /Live VM/);
      assert.deepEqual(powerCalls, []);
      await dispatch(getEl('vmTurnOffConfirmCancelBtn'), 'click');
      assert.equal(modal.hidden, true);
      assert.deepEqual(powerCalls, []);

      await dispatch(powerAction('turnoff'), 'click');
      await dispatch(getEl('vmTurnOffConfirmOkBtn'), 'click');
      await nextTurn();
      assert.equal(modal.hidden, true);
      assert.deepEqual(powerCalls, [{ vmId, action: 'TurnOff' }]);

      const [receive] = winListeners.get('exhyperv:wow-message');
      for (const action of ['Start', 'TurnOff']) {
        receive({ detail: {
          from: 'host', channel: 'exhyperv:console-power', payload: { id: vmId, cid: 'console', requestId: action, action }
        } });
        await nextTurn();
        assert.equal(modal.hidden, true);
        const reply = emittedAppEvents.find(({ channel, payload }) => channel === 'exhyperv:console-power-reply' && payload.requestId === action);
        assert.equal(reply?.payload.ok, true);
      }
      assert.deepEqual(powerCalls, ['TurnOff', 'Start', 'TurnOff'].map((action) => ({ vmId, action })));
      assert.equal(emittedAppEvents.some(({ channel }) => channel === 'exhyperv:open-console'), false);

      failStart = true;
      await dispatch(getEl('vmPowerMainBtn'), 'click');
      await nextTurn();
      assert.deepEqual(powerCalls.at(-1), { vmId, action: 'Start' });
      assert.equal(emittedAppEvents.some(({ channel }) => channel === 'exhyperv:open-console'), false);

      failStart = false;
      await dispatch(getEl('vmPowerMainBtn'), 'click');
      await nextTurn();
      assert.deepEqual(powerCalls.at(-1), { vmId, action: 'Start' });
      const opened = emittedAppEvents.filter(({ channel }) => channel === 'exhyperv:open-console');
      assert.deepEqual(opened.map(({ payload }) => [payload.id, payload.running, payload.autoOpen]), [[vmId, true, true]]);
    } finally {
      try {
        const remoteNav = nav('remote');
        if (remoteNav?.listeners.has('click')) await dispatch(remoteNav, 'click');
        const disconnect = remote.querySelector('#remoteModeDemoBtn');
        if (disconnect) await dispatch(disconnect, 'click');
      } finally {
        globalThis.fetch = prevFetch;
      }
    }
  });
});

test('Demo power labels follow language changes and only a preferred cold start auto-opens the console', async () => {
  const loadModule = (file) => viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts', file));
  const { getLangPreference, setLangPreference } = await loadModule('i18n.js');
  const { createFixtureTransport } = await loadModule('fixture-transport.js');
  const previousLanguage = getLangPreference();
  try {
    for (const [preset, preference, expectOpen] of [
      ['off-gen1-x64', true, true], ['off-gen1-x64', false, false], ['saved-shielded', true, false]
    ]) {
      await withWorkbench(async ({ elements, getEl, emittedAppEvents }) => {
        const powerAction = await bindWorkbenchMarkup(elements);
        window.location.search = `?fixture=${preset}`;
        window.__WOW_APP_CLIENT__.isEmbedded = true;
        const { defaultVmId } = createFixtureTransport(preset);
        localStorage.setItem('exhyperv.preferences.extensions.demo', JSON.stringify({ vmConsolePrefs: { [defaultVmId]: { autoOpenConsole: preference } } }));
        setLangPreference('en', { syncStorage: false, emit: false });
        uiAppMod.initUiDesignWorkbench();

        const stateLabel = getEl('vmStateText');
        const start = getEl('vmPowerMainBtn');
        await dispatch(start, 'click');
        assert.equal(stateLabel.textContent, 'Running');
        const opened = emittedAppEvents.filter(({ channel }) => channel === 'exhyperv:open-console');
        assert.deepEqual(opened.map(({ payload }) => payload.id), expectOpen ? [defaultVmId] : []);

        for (const [action, en, zh] of [
          [null, 'Running', '运行中'], ['pause', 'Paused', '已暂停'], ['save', 'Saved', '已保存'], ['turnoff', 'Off', '已关机']
        ]) {
          setLangPreference('en', { syncStorage: false, emit: false });
          if (action) {
            if (stateLabel.textContent !== 'Running') await dispatch(start, 'click');
            await dispatch(powerAction(action), 'click');
            if (action === 'turnoff') await dispatch(getEl('vmTurnOffConfirmOkBtn'), 'click');
          }
          assert.equal(stateLabel.textContent, en);
          setLangPreference('zh-CN', { syncStorage: false, emit: false });
          assert.equal(stateLabel.textContent, zh);
        }
      });
    }
  } finally {
    setLangPreference(previousLanguage, { syncStorage: false, emit: false });
  }
});

test('VM list context selection resets device state and hydrates the new VM before opening its menu', async () => {
  const { createVmList } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-list.js'));
  await withWorkbench(async ({ elements }) => {
    const list = makeMarkupHost('vmListContainer');
    elements.set(list.id, list);
    document.createElement = () => makeMarkupHost('');
    let menu;
    const calls = [];
    document.body.appendChild = (element) => {
      menu = element;
      calls.push('menu');
    };
    const defaults = {
      selectedGpuIdx: 0, selectedDiskIdx: 0, selectedNetIdx: 0, storageMode: 'list', storageInlineEditIdx: null,
      nicMode: 'list', vtpmMode: 'main', vtpmSettingsTab: 'keys', vtpmConfirmDisable: false,
      gpuScenario: 'normal', gpuSelectedRebindId: '', ribbonComboOpen: false
    };
    const state = {
      searchQuery: '', selectedVmId: 'first', vmAddOpen: true,
      ...Object.fromEntries(Object.keys(defaults).map((key) => [key, 'previous-vm-value'])),
      gpuLiveSession: { release: () => calls.push('release GPU') },
      pcieProgress: { liveSession: { release: () => calls.push('release PCIe') } }
    };
    const appCtx = {
      state,
      activeVms: [{ id: 'first', name: 'First' }, { id: 'second', name: 'Second' }],
      serverAdapter: { isLive: true },
      escapeHtmlText: String,
      setPageTabsTrailingAction: (label, action) => calls.push(['clear tab action', label, action]),
      syncVmAddVisibility: () => calls.push(['add pane', state.vmAddOpen]),
      notifyParentHostState: () => calls.push(['notify', state.selectedVmId]),
      applyVmDetailToState: (id) => { state.hydratedVm = id; calls.push(['hydrate', id]); },
      activateDemoVm: (id) => { state.hydratedVm = id; calls.push(['demo', id]); },
      renderDashboardSummary: () => calls.push(['summary', state.hydratedVm]),
      renderActiveWorkspace: () => calls.push(['workspace', state.hydratedVm]),
      syncTelemetryTarget: () => calls.push(['telemetry', state.selectedVmId]),
      safeLoadVmDetails: async (id) => calls.push(['refresh', id]),
      toggleVmPower: () => calls.push(['power', state.selectedVmId, state.hydratedVm])
    };
    createVmList(appCtx);
    appCtx.renderVmList();

    const row = (id) => list.querySelectorAll('[data-vm-id]').find((element) => element.getAttribute('data-vm-id') === id);
    await dispatch(row('second'), 'contextmenu', { clientX: 10, clientY: 20 });
    assert.deepEqual(calls, ['release GPU', 'release PCIe', ['clear tab action', '', null], ['add pane', false],
      ['notify', 'second'], ['hydrate', 'second'], ['summary', 'second'], ['workspace', 'second'],
      ['telemetry', 'second'], ['refresh', 'second'], 'menu']);
    assert.deepEqual(Object.fromEntries(Object.keys(defaults).map((key) => [key, state[key]])), defaults);
    assert.equal(state.gpuLiveSession, null);
    assert.equal(state.pcieProgress, null);
    assert.match(list.innerHTML, /class="vm-listitem selected [^"]*" data-vm-id="second"/);

    const shortcut = menu.querySelector('[data-vm-ctx]');
    await dispatch(row('first'), 'click');
    calls.length = 0;
    await dispatch(shortcut, 'click');
    assert.deepEqual(calls, [['clear tab action', '', null], ['add pane', false], ['notify', 'second'], ['hydrate', 'second'],
      ['summary', 'second'], ['workspace', 'second'], ['telemetry', 'second'], ['refresh', 'second'], ['power', 'second', 'second']]);

    appCtx.serverAdapter.isLive = false;
    calls.length = 0;
    await dispatch(row('first'), 'contextmenu');
    assert.deepEqual(calls, [['clear tab action', '', null], ['add pane', false], ['notify', 'first'], ['demo', 'first'],
      ['summary', 'first'], ['workspace', 'first'], ['telemetry', 'first'], 'menu']);
  });
});

test('boot-order pointer cancellation detaches handlers and resets a drag without reordering or saving', async () => {
  const { createVmSettingsTabs } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-tabs.js'));
  const { isVmPoweredOff, isVmPoweredOffOrRunning } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/vm-state.js'));
  await withWorkbench(async () => {
    const host = makeMarkupHost('boot');
    const vm = { id: 'vm', generation: 2, state: 'PoweredOff' };
    const initialOrder = ['disk', 'network'].map((id) => ({ id, name: id, description: id, glyph: '' }));
    const saves = [];
    const appCtx = {
      getVm: () => vm, isVmPoweredOff, isVmPoweredOffOrRunning, escapeHtmlText: String,
      showNotice: () => {},
      state: { bootEntries: structuredClone(initialOrder), bootEntriesByVm: { [vm.id]: structuredClone(initialOrder) } },
      serverAdapter: { isLive: true, state: {}, saveVmBootOrder: async (id, order) => saves.push([id, order]) }
    };
    createVmSettingsTabs(appCtx);
    appCtx.renderBootTab(host);
    const cards = host.querySelectorAll('[data-boot-idx]');
    host.querySelectorAll('[data-boot-row]').forEach((row, index) => {
      row.getBoundingClientRect = () => ({ top: index * 30, height: 20 });
      row.querySelector = () => cards[index];
    });
    const [first, second] = cards;
    second.setPointerCapture = () => {};

    for (const dragging of [false, true]) {
      await dispatch(second, 'pointerdown', { pointerId: 1, button: 0, clientY: 30 });
      if (dragging) {
        await dispatch(window, 'pointermove', { pointerId: 1, clientY: 0 });
        assert.equal(second.classList.contains('is-dragging'), true);
        assert.match(first.style.transform, /translateY/);
      }
      await dispatch(window, 'pointercancel', { pointerId: 1 });
      for (const type of ['pointermove', 'pointerup', 'pointercancel']) assert.equal(window.listeners.get(type)?.length, 0);
      assert.equal(second.classList.contains('is-dragging'), false);
      for (const card of cards) {
        assert.equal(card.style.transform, '');
        assert.equal(card.style.transition, '');
      }
      assert.deepEqual(appCtx.state.bootEntries, initialOrder);
      assert.deepEqual(appCtx.state.bootEntriesByVm[vm.id], initialOrder);
      assert.deepEqual(saves, []);
    }

    await dispatch(second, 'pointerdown', { pointerId: 2, button: 0, clientY: 30 });
    await dispatch(window, 'pointerup', { pointerId: 2 });
    assert.deepEqual(appCtx.state.bootEntries, initialOrder);
    assert.deepEqual(saves, []);

    await dispatch(second, 'pointerdown', { pointerId: 3, button: 0, clientY: 30 });
    await dispatch(window, 'pointermove', { pointerId: 3, clientY: 0 });
    await dispatch(window, 'pointerup', { pointerId: 3 });
    const reordered = [initialOrder[1], initialOrder[0]];
    assert.deepEqual(appCtx.state.bootEntries, reordered);
    assert.deepEqual(appCtx.state.bootEntriesByVm[vm.id], reordered);
    assert.deepEqual(saves, [[vm.id, reordered]]);
  });
});

test('Secure Boot templates can enable Secure Boot in two writes and a template lock still allows turning it off', async () => {
  const { createVmSettingsTabs } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-tabs.js'));
  const { isVmPoweredOff } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/vm-state.js'));
  const host = makeMarkupHost('security');
  const vm = { id: 'vm', generation: 2, state: 'PoweredOff' };
  const calls = [];
  const labels = [];
  const adv = { secureBoot: false, secureBootTemplate: 'Microsoft Windows' };
  const reason = 'Template is locked';
  const fields = {
    'Security.SecureBoot': { available: true, canModify: true },
    'Security.SecureBootTemplate': { available: true, canModify: false, isHardUnsupported: true, reason }
  };
  const appCtx = {
    getVm: () => vm, isVmPoweredOff, escapeHtmlText: String, KNOWN_SB_TEMPLATES: {},
    bindSettingsHostControls: () => {}, showNotice: () => {},
    renderSettingLabelHtml: (_title, _description, disabledReason, tone) => { labels.push([disabledReason, tone]); return ''; },
    state: { navTarget: 'vm', activeTabKey: 'advanced', advancedSubKey: 'security', advSettings: adv },
    serverAdapter: {
      isLive: true,
      state: { vmDetailsByVm: { [vm.id]: { sec: {}, conditions: { fields } } } },
      saveSecuritySetting: async (...args) => calls.push(args)
    }
  };
  createVmSettingsTabs(appCtx);
  appCtx.renderSecurityTab(host);
  const pill = (value) => host.querySelectorAll('[data-security-sb-val]')
    .find((element) => element.getAttribute('data-security-sb-val') === value);
  const template = 'Microsoft Windows';
  assert.equal(pill(template).disabled, false);
  assert.deepEqual(labels[0], ['', 'action']);
  await dispatch(pill(template), 'click');
  assert.deepEqual(calls, [[vm.id, 'secureBoot', true], [vm.id, 'secureBootTemplate', template]]);
  assert.equal(adv.secureBoot, true);
  assert.equal(pill(template).disabled, true);
  assert.equal(pill('off').disabled, false);
  assert.deepEqual(labels.at(-3), [reason, 'hard']);
  await dispatch(pill('off'), 'click');
  assert.deepEqual(calls.at(-1), [vm.id, 'secureBoot', false]);
  assert.equal(pill(template).disabled, false);
});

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

  const adapterSource = await readWowDomainSource('server-adapter.js', 'adapter');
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
    readWowDomainSource('ui-design-console.js', 'console')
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

test('23-VmState fail-closed matrix gates isVmPoweredOff, isVmPoweredOffOrRunning, resolveVmStoragePowerState, and mapVmInstance', async () => {
  const vmStateMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/vm-state.js'));
  const settingsCoreMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-core.js'));
  const storageHelpersMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/devices/storage-helpers.js'));
  const { createServerAdapter } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));

  const all23States = [
    'Unknown', 'Other', 'Running', 'PoweredOff', 'ShuttingDown', 'NotApplicable',
    'Saved', 'InTest', 'Deferred', 'Suspended', 'Starting', 'WaitingToStart',
    'MergingDisks', 'Saving', 'Stopping', 'Processing', 'Suspending', 'Resuming',
    'FastSaved', 'FastSaving', 'ForceShuttingDown', 'ForceRestarting', 'Hibernated'
  ];
  assert.equal(all23States.length, 23);
  assert.deepEqual([...vmStateMod.CANONICAL_VM_STATES], all23States);

  for (const st of all23States) {
    const vm = { id: `vm-${st}`, state: st, running: false };
    const expectOff = st === 'PoweredOff';
    const expectOffOrRun = st === 'PoweredOff' || st === 'Running';
    assert.equal(settingsCoreMod.isVmPoweredOff(vm), expectOff, `isVmPoweredOff(${st})`);
    assert.equal(settingsCoreMod.isVmPoweredOffOrRunning(vm), expectOffOrRun, `isVmPoweredOffOrRunning(${st})`);
    const storageState = storageHelpersMod.resolveVmStoragePowerState(vm);
    assert.equal(storageState === 'PoweredOff', expectOff, `resolveVmStoragePowerState(${st}) => ${storageState}`);
    assert.equal(storageState === 'Running', st === 'Running', `resolveVmStoragePowerState Running(${st})`);
  }

  // Aliases and whitespace/separator variants
  for (const offAlias of ['Off', 'off', 'poweredoff', 'Powered Off', 'powered_off', 'powered-off', '  PoweredOff  ']) {
    assert.equal(settingsCoreMod.isVmPoweredOff({ state: offAlias }), true, `alias ${offAlias} should be powered off`);
    assert.equal(settingsCoreMod.isVmPoweredOff({ stateRaw: offAlias }), true, `stateRaw alias ${offAlias} should be powered off`);
    assert.equal(storageHelpersMod.resolveVmStoragePowerState({ stateRaw: offAlias }), 'PoweredOff');
  }

  // Fail-closed for missing, empty, unknown, Chinese-only stateText, conflicting flags, Paused, and *Critical states
  const failClosedSamples = [
    null,
    undefined,
    {},
    { state: '' },
    { state: null },
    { state: undefined },
    { state: 'Unknown' },
    { stateRaw: 'Unknown' },
    { stateText: '已关机' },
    { state: 'PoweredOff', _empty: true },
    { state: 'PoweredOff', running: true },
    { state: 'PoweredOff', saved: true },
    { state: 'PoweredOff', paused: true },
    { state: 'Paused' },
    { state: 'OffCritical' },
    { state: 'RunningCritical' },
    { state: 'SavedCritical' },
    { state: '', stateRaw: 'Saved' }
  ];
  for (const sample of failClosedSamples) {
    assert.equal(settingsCoreMod.isVmPoweredOff(sample), false, `must fail closed for ${JSON.stringify(sample)}`);
    assert.notEqual(storageHelpersMod.resolveVmStoragePowerState(sample), 'PoweredOff', `storage must fail closed for ${JSON.stringify(sample)}`);
  }
  assert.equal(storageHelpersMod.resolveVmStoragePowerState({ state: 'Unknown' }), 'Unknown');
  assert.equal(storageHelpersMod.resolveVmStoragePowerState({}), 'Unknown');
  assert.equal(storageHelpersMod.resolveVmStoragePowerState({ state: 'FastSaved' }), 'Saved');
  assert.equal(storageHelpersMod.resolveVmStoragePowerState({ state: 'Hibernated' }), 'Saved');
  assert.equal(storageHelpersMod.resolveVmStoragePowerState({ state: 'Suspended' }), 'Paused');
  assert.equal(settingsCoreMod.isVmPoweredOffOrRunning({ state: 'Running', running: true }), true);
  assert.equal(settingsCoreMod.isVmPoweredOffOrRunning({ state: 'Saved', running: false }), false);
  assert.equal(settingsCoreMod.isVmPoweredOffOrRunning({ state: 'Unknown', running: false }), false);

  // Verify server-adapter mapVmInstance writes canonical vm.state alongside stateRaw and covers transitional RUNNING_STATES
  const prevFetch = globalThis.fetch;
  try {
    let findCalls = 0;
    let failFind = true;
    globalThis.fetch = async (url, init = {}) => {
      const u = new URL(url);
      if (u.pathname === '/api/v1/health') return new Response(JSON.stringify({ version: '2.0.0', authRequired: false }), { status: 200 });
      if (u.pathname === '/api/v1/server/info') return new Response(JSON.stringify({ version: '2.0.0', authenticationMode: 'loopback', toolsets: ['vm'] }), { status: 200 });
      if (u.pathname === '/api/v1/core/call') {
        const body = JSON.parse(init.body || '{}');
        if (body.apiId === 'M:ExHyperV.Services.VmQueryService.#ctor') {
          return new Response(JSON.stringify({ success: true, result: { $handle: 'hq-matrix' } }), { status: 200 });
        }
        if (body.apiId === 'M:ExHyperV.Services.VmQueryService.GetVmListAsync') {
          return new Response(JSON.stringify({
            success: true,
            result: [
              { Id: '11111111-1111-1111-1111-111111111111', Name: 'off-vm', State: 'Off', IsRunning: false },
              { Id: '22222222-2222-2222-2222-222222222222', Name: 'fs-vm', State: 'FastSaving', IsRunning: false },
              { Id: '33333333-3333-3333-3333-333333333333', Name: 'md-vm', State: 'MergingDisks', IsRunning: false },
              { Id: '44444444-4444-4444-4444-444444444444', Name: 'pr-vm', State: 'Processing', IsRunning: false },
              { Id: '55555555-5555-5555-5555-555555555555', Name: 'no-state-vm', IsRunning: false }
            ]
          }), { status: 200 });
        }
        if (body.apiId === 'M:ExHyperV.Services.VmQueryFields.Find(System.String)') {
          findCalls += 1;
          if (failFind) {
            return new Response(JSON.stringify({ success: false, error: 'transient failure' }), { status: 200 });
          }
          return new Response(JSON.stringify({ success: true, result: { $handle: `fld-${findCalls}` } }), { status: 200 });
        }
        return new Response(JSON.stringify({ success: true, result: null }), { status: 200 });
      }
      return new Response(null, { status: 204 });
    };

    const adapter = createServerAdapter({});
    try {
      await adapter.connectToServer({ url: 'http://127.0.0.1:5191' });
      const byName = Object.fromEntries(adapter.state.liveVms.map((v) => [v.name, v]));
      assert.equal(byName['off-vm'].state, 'PoweredOff');
      assert.equal(byName['off-vm'].stateRaw, 'Off');
      assert.equal(byName['off-vm'].running, false);
      assert.equal(byName['fs-vm'].state, 'FastSaving');
      assert.equal(byName['fs-vm'].running, true);
      assert.equal(byName['md-vm'].state, 'MergingDisks');
      assert.equal(byName['md-vm'].running, true);
      assert.equal(byName['pr-vm'].state, 'Processing');
      assert.equal(byName['pr-vm'].running, true);
      assert.equal(byName['no-state-vm'].state, 'Unknown');
      assert.equal(byName['no-state-vm'].stateRaw, 'Unknown');

      // Unknown setting keys must reject explicitly instead of silently succeeding
      await assert.rejects(() => adapter.savePowerSetting('11111111-1111-1111-1111-111111111111', 'bogusKey', true), /不支持的设置项/);
      await assert.rejects(() => adapter.saveConsoleSetting('11111111-1111-1111-1111-111111111111', 'bogusKey', true), /不支持的设置项/);
      await assert.rejects(() => adapter.saveCompatSetting('11111111-1111-1111-1111-111111111111', 'bogusKey', true), /不支持的设置项/);
      await assert.rejects(() => adapter.saveSecuritySetting('11111111-1111-1111-1111-111111111111', 'bogusKey', true), /不支持的设置项/);

      // vmQueryFieldHandlesPromise resets on transient failure so subsequent loadVmDetails retries
      await adapter.loadVmDetails('11111111-1111-1111-1111-111111111111', true);
      const callsAfterFirstFail = findCalls;
      assert.ok(callsAfterFirstFail > 0);
      failFind = false;
      await adapter.loadVmDetails('11111111-1111-1111-1111-111111111111', true);
      assert.ok(findCalls > callsAfterFirstFail, 'ensureVmQueryFields must retry after transient empty/failed result');
    } finally {
      await adapter.switchToDemoMode();
    }
  } finally {
    globalThis.fetch = prevFetch;
  }
});

test('advSettings rollback, unknown key rejection, click guard, compute rollback, and cross-VM isolation', async () => {
  const { createVmSettingsCore } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-core.js'));

  let activeVmId = 'vm-a';
  const vmA = { id: 'vm-a', name: 'VM-A', state: 'PoweredOff', running: false, cores: 4 };
  const vmB = { id: 'vm-b', name: 'VM-B', state: 'PoweredOff', running: false, cores: 2 };
  const notices = [];
  let renderCalls = 0;
  let rejectPendingSave = null;

  const appCtx = {
    winEl: makeFakeElement('win'),
    escapeHtmlText: (s) => String(s ?? ''),
    bindInlinePathActions: () => {},
    emitConsoleSync: () => {},
    renderActiveWorkspace: () => { renderCalls += 1; },
    showNotice: (msg, severity = 'success', opts = null) => notices.push({ msg, severity, opts }),
    getVm: () => (activeVmId === 'vm-a' ? vmA : vmB),
    state: {
      advSettings: { batteryPassthrough: false, hibernation: false, fakeUnknown: false },
      advSettingsByVm: {
        'vm-a': { batteryPassthrough: false, hibernation: false, fakeUnknown: false },
        'vm-b': { batteryPassthrough: true, hibernation: true, fakeUnknown: false }
      }
    },
    serverAdapter: {
      isLive: true,
      savePowerSetting: () => new Promise((_, reject) => { rejectPendingSave = reject; })
    }
  };
  createVmSettingsCore(appCtx);

  const mkSwitch = (key, extraClasses = [], attrs = {}, disabledAncestor = false) => {
    const sw = makeFakeElement(`sw-${key}`);
    sw.hasAttribute = (k) => sw.getAttribute(k) !== null;
    sw.setAttribute('data-setting-key', key);
    sw.setAttribute('aria-checked', 'false');
    for (const cls of extraClasses) sw.classList.add(cls);
    for (const [k, v] of Object.entries(attrs)) sw.setAttribute(k, v);
    if (disabledAncestor) sw.closest = (sel) => (sel.includes('.isa-card.is-disabled') ? {} : null);
    return sw;
  };

  // Click guard blocks .disabled, .is-locked, .is-disabled, aria-disabled="true", [disabled], and disabled ancestor card
  const guardedSwitches = [
    mkSwitch('batteryPassthrough', ['disabled']),
    mkSwitch('batteryPassthrough', ['is-locked']),
    mkSwitch('batteryPassthrough', ['is-disabled']),
    mkSwitch('batteryPassthrough', [], { 'aria-disabled': 'true' }),
    mkSwitch('batteryPassthrough', [], { disabled: '' }),
    mkSwitch('batteryPassthrough', [], {}, true)
  ];
  const guardHost = {
    querySelectorAll: (sel) => (sel === '.winui-switch' ? guardedSwitches : [])
  };
  appCtx.bindSettingsHostControls(guardHost);
  for (const sw of guardedSwitches) {
    sw.listeners.get('click')[0]();
    assert.equal(sw.classList.contains('on'), false, 'disabled/locked switch must ignore click');
  }
  assert.equal(rejectPendingSave, null, 'disabled switch must not trigger live save');

  // Unsupported settings roll back locally and show an informational notice.
  const unknownSw = mkSwitch('fakeUnknown');
  appCtx.bindSettingsHostControls({ querySelectorAll: (sel) => (sel === '.winui-switch' ? [unknownSw] : []) });
  unknownSw.listeners.get('click')[0]();
  assert.equal(appCtx.state.advSettings.fakeUnknown, false);
  assert.equal(appCtx.state.advSettingsByVm['vm-a'].fakeUnknown, false);
  assert.equal(unknownSw.classList.contains('on'), false);
  assert.equal(appCtx.hasVmWriteInFlight('vm-a'), false);
  assert.equal(rejectPendingSave, null);
  assert.equal(notices.at(-1)?.severity, 'info');
  assert.match(notices.at(-1)?.msg, /fakeUnknown/);

  // Cross-VM isolation: start write on VM A, switch active VM to VM B, reject VM A's write
  const liveSw = mkSwitch('batteryPassthrough');
  appCtx.bindSettingsHostControls({ querySelectorAll: (sel) => (sel === '.winui-switch' ? [liveSw] : []) });
  liveSw.listeners.get('click')[0]();
  assert.equal(appCtx.state.advSettingsByVm['vm-a'].batteryPassthrough, true);
  assert.equal(appCtx.hasVmWriteInFlight('vm-a'), true);

  // Switch active VM to VM B (whose batteryPassthrough is true)
  activeVmId = 'vm-b';
  appCtx.state.advSettings = { ...appCtx.state.advSettingsByVm['vm-b'] };
  const rendersBeforeReject = renderCalls;
  await new Promise((r) => setTimeout(r, 0));
  rejectPendingSave(new Error('无法删除设备'));
  await new Promise((r) => setTimeout(r, 10));

  assert.equal(appCtx.state.advSettingsByVm['vm-a'].batteryPassthrough, false, 'VM A cache must roll back');
  assert.equal(appCtx.state.advSettingsByVm['vm-b'].batteryPassthrough, true, 'VM B cache must stay untouched');
  assert.equal(appCtx.state.advSettings.batteryPassthrough, true, 'Active VM B advSettings must stay untouched');
  assert.equal(renderCalls, rendersBeforeReject, 'Must not force-rerender VM B view on VM A write rejection');
  assert.equal(appCtx.hasVmWriteInFlight('vm-a'), false, 'In-flight write counter must clear after rejection');

  // Same-VM rollback on failure
  activeVmId = 'vm-a';
  appCtx.state.advSettings = { ...appCtx.state.advSettingsByVm['vm-a'] };
  rejectPendingSave = null;
  const sameVmSw = mkSwitch('hibernation');
  appCtx.bindSettingsHostControls({ querySelectorAll: (sel) => (sel === '.winui-switch' ? [sameVmSw] : []) });
  sameVmSw.listeners.get('click')[0]();
  assert.equal(appCtx.state.advSettings.hibernation, true);
  assert.equal(appCtx.state.advSettingsByVm['vm-a'].hibernation, true);
  await new Promise((r) => setTimeout(r, 0));
  rejectPendingSave(new Error('休眠保存失败'));
  await new Promise((r) => setTimeout(r, 10));
  assert.equal(appCtx.state.advSettings.hibernation, false);
  assert.equal(appCtx.state.advSettingsByVm['vm-a'].hibernation, false);
  assert.equal(sameVmSw.classList.contains('on'), false);

  // Compute rollback, double-click prevention & cross-VM isolation
  const prevDoc = globalThis.document;
  try {
    let applyBtn = makeFakeElement('computeApplyBtn');
    let revertBtn = makeFakeElement('computeRevertBtn');
    globalThis.document = {
      getElementById: (id) => (id === 'computeApplyBtn' ? applyBtn : id === 'computeRevertBtn' ? revertBtn : null),
      querySelector: () => null,
      querySelectorAll: () => []
    };
    const computeHost = makeFakeElement('computeHost');
    const sharedProcFields = [{ id: 'Count', value: '4', savedValue: '4' }];
    const cState = {
      selectedVmId: 'vm-a',
      hostLogicalCores: 16,
      computeByVm: {
        'vm-a': {
          saved: { Count: 4, Reservation: 0, Limit: 100, RelativeWeight: 100 },
          draft: { Count: 8, Reservation: 0, Limit: 100, RelativeWeight: 100 }
        },
        'vm-b': {
          saved: { Count: 2, Reservation: 0, Limit: 100, RelativeWeight: 100 },
          draft: { Count: 2, Reservation: 0, Limit: 100, RelativeWeight: 100 }
        }
      }
    };
    let onAppliedCalls = 0;
    let rejectCompute = null;
    const renderCompute = (targetVm) => {
      applyBtn = makeFakeElement('computeApplyBtn');
      revertBtn = makeFakeElement('computeRevertBtn');
      computeMod.renderComputeSection(computeHost, {
        state: cState,
        vm: targetVm,
        getVm: () => (cState.selectedVmId === 'vm-a' ? vmA : vmB),
        processorFields: sharedProcFields,
        onApplied: () => {
          onAppliedCalls += 1;
          return new Promise((_, reject) => { rejectCompute = reject; });
        },
        showNotice: (msg, severity) => notices.push({ msg, severity })
      });
    };

    // Same-VM compute rollback + double-click block
    renderCompute(vmA);
    const clickHandler = applyBtn.listeners.get('click')[0];
    clickHandler();
    assert.equal(onAppliedCalls, 1);
    assert.equal(applyBtn.disabled, true, 'Apply button must be disabled while request is in flight');
    clickHandler();
    assert.equal(onAppliedCalls, 1, 'Double click while in flight must be ignored');
    rejectCompute(new Error('核心数写入失败'));
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(cState.computeByVm['vm-a'].saved.Count, 4);
    assert.equal(cState.computeByVm['vm-a'].draft.Count, 8);
    assert.equal(vmA.cores, 4);
    assert.equal(sharedProcFields[0].value, '4');
    assert.equal(sharedProcFields[0].savedValue, '4');

    // Cross-VM compute rollback
    onAppliedCalls = 0;
    renderCompute(vmA);
    applyBtn.listeners.get('click')[0]();
    assert.equal(onAppliedCalls, 1);
    cState.selectedVmId = 'vm-b';
    sharedProcFields[0].value = '2';
    sharedProcFields[0].savedValue = '2';
    rejectCompute(new Error('跨 VM 失败'));
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(cState.computeByVm['vm-a'].saved.Count, 4);
    assert.equal(vmA.cores, 4);
    assert.equal(cState.computeByVm['vm-b'].saved.Count, 2);
    assert.equal(sharedProcFields[0].value, '2', 'Active VM B processorFields must not be overwritten by VM A rollback');
  } finally {
    globalThis.document = prevDoc;
  }
});

test('server-client attaches structured error fields and shared notice details modal syncs Host/VM copy, Escape, and banner close', async () => {
  // 1. Structured error fields (camelCase and PascalCase)
  const prevFetch = globalThis.fetch;
  try {
    let replyBody = null;
    globalThis.fetch = async (url) => {
      const u = new URL(url);
      if (u.pathname === '/api/v1/health') return new Response(JSON.stringify({ version: '2.0', authRequired: false }), { status: 200 });
      if (u.pathname === '/api/v1/server/info') return new Response(JSON.stringify({ version: '2.0', authenticationMode: 'loopback', toolsets: ['core', 'vm'] }), { status: 200 });
      return new Response(JSON.stringify(replyBody), { status: 200 });
    };
    const client = serverClientMod.createServerClient();
    await client.connect({ url: 'http://127.0.0.1:5191' });

    replyBody = {
      success: false,
      error: '虚拟机运行时无法删除虚拟电池',
      errorDetail: '第一行摘要\n第二行根因详情',
      errorKind: 'InvalidState',
      diagnosticCode: 'VmMustBePoweredOff',
      diagnosticArgs: ['test', 'Running'],
      code: '0x80041001',
      errorSource: 'HyperV.Wmi'
    };
    await assert.rejects(
      () => client.call('M:ExHyperV.Test.FailCamel'),
      (err) => {
        assert.equal(err.summary, '虚拟机运行时无法删除虚拟电池');
        assert.equal(err.detail, '第一行摘要\n第二行根因详情');
        assert.equal(err.errorKind, 'InvalidState');
        assert.equal(err.diagnosticCode, 'VmMustBePoweredOff');
        assert.deepEqual(err.diagnosticArgs, ['test', 'Running']);
        assert.equal(err.code, '0x80041001');
        assert.equal(err.errorSource, 'HyperV.Wmi');
        assert.deepEqual(err.payload, replyBody);
        return true;
      }
    );

    replyBody = {
      Success: false,
      Error: '拒绝访问',
      ErrorDetail: '完整堆栈详情',
      ErrorKind: 'AccessDenied',
      DiagnosticCode: 'AccessDenied',
      DiagnosticArgs: ['vm-1'],
      Code: 32769,
      ErrorSource: 'Core'
    };
    await assert.rejects(
      () => client.call('M:ExHyperV.Test.FailPascal'),
      (err) => {
        assert.equal(err.summary, '拒绝访问');
        assert.equal(err.detail, '完整堆栈详情');
        assert.equal(err.errorKind, 'AccessDenied');
        assert.equal(err.diagnosticCode, 'AccessDenied');
        assert.deepEqual(err.diagnosticArgs, ['vm-1']);
        assert.equal(err.code, 32769);
        assert.equal(err.errorSource, 'Core');
        assert.deepEqual(err.payload, replyBody);
        return true;
      }
    );
  } finally {
    globalThis.fetch = prevFetch;
  }

  // 2. Fallback error cleaning merges orphan leading period, scrubs forbidden punctuation, and picks root-cause line
  const noticeMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/notice-modal.js'));
  const rawWmiError =
    '“test”无法删除设备“Virtual Battery”: %%2147749889 (0x80041001)\n' +
    '。(虚拟机 ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\n' +
    '当虚拟机正在运行时，“test”无法删除设备“Virtual Battery”；请先关机·再试。';
  const formatted = noticeMod.formatNoticePayload(rawWmiError);
  assert.ok(formatted.summary.startsWith('当虚拟机正在运行时'), `expected root-cause summary, got: ${formatted.summary}`);
  assert.equal(/[\u003b\uff1b\u00b7]/.test(formatted.summary), false, 'summary must scrub forbidden punctuation');
  assert.equal(/[\u003b\uff1b\u00b7]/.test(formatted.detail), false, 'detail must scrub forbidden punctuation');
  assert.equal(/\n。/.test(formatted.detail), false, 'detail must merge orphan leading period');
  assert.equal(formatted.hasDetails, true);

  // 3. Shared modal between VM and Host updates lastNoticeFullText, resets copy label, closes on Escape & banner close
  const hostStateMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/host/state.js'));
  const hostEventsMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/host/events.js'));
  const prevDoc = globalThis.document;
  const prevNav = globalThis.navigator;
  const copiedTexts = [];
  try {
    const els = new Map();
    const docListeners = new Map();
    const getEl = (id) => {
      if (!els.has(id)) els.set(id, makeFakeElement(id));
      return els.get(id);
    };
    getEl('vmNoticeDetailsModal').hidden = true;
    globalThis.document = {
      getElementById: getEl,
      querySelector: () => null,
      querySelectorAll: () => [],
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: (type, fn) => {
        if (!docListeners.has(type)) docListeners.set(type, []);
        docListeners.get(type).push(fn);
      }
    };
    Object.defineProperty(globalThis, 'navigator', {
      configurable: true,
      value: { clipboard: { writeText: async (txt) => { copiedTexts.push(txt); } } }
    });

    noticeMod.bindNoticeDetailsModal(globalThis.document, { copyResetMs: 25 });
    // First open a VM notice error
    noticeMod.openNoticeDetailsModal('VM 之前的错误详情');
    assert.equal(getEl('vmNoticeDetailsModal').hidden, false);
    assert.equal(noticeMod.getLastNoticeFullText(), 'VM 之前的错误详情');

    // Now open a Host notice via Host events handler (#hostNoticeDetailsBtn)
    hostStateMod.hostState.notice = {
      severity: 'error',
      text: '宿主机交换机创建失败',
      detail: '宿主机交换机创建失败\n目标物理网卡已被其他外部交换机占用'
    };
    const pageHost = getEl('pageHost');
    hostEventsMod.initHostPage({});
    const hostClickHandler = pageHost.listeners.get('click')[0];
    hostClickHandler({
      target: { closest: (sel) => (sel === '#hostNoticeDetailsBtn' ? {} : null) },
      stopPropagation() {}
    });

    assert.equal(getEl('vmNoticeDetailsModal').hidden, false);
    assert.equal(
      getEl('vmNoticeDetailsText').textContent,
      '宿主机交换机创建失败\n目标物理网卡已被其他外部交换机占用'
    );

    // Click 复制全文 — must copy HOST error (not previous VM error!) and auto-reset label
    const copyBtn = getEl('vmNoticeCopyAllBtn');
    await copyBtn.listeners.get('click')[0]();
    assert.equal(copiedTexts.at(-1), '宿主机交换机创建失败\n目标物理网卡已被其他外部交换机占用');
    assert.equal(copyBtn.textContent, '已复制');
    await new Promise((r) => setTimeout(r, 45));
    assert.equal(copyBtn.textContent, '复制全文');

    // Pressing Escape must close the details modal
    for (const fn of docListeners.get('keydown') || []) {
      fn({ key: 'Escape', preventDefault() {} });
    }
    assert.equal(getEl('vmNoticeDetailsModal').hidden, true);

    // Re-open via Host notice and close via #hostNoticeCloseBtn — modal must auto-close too
    hostClickHandler({
      target: { closest: (sel) => (sel === '#hostNoticeDetailsBtn' ? {} : null) },
      stopPropagation() {}
    });
    assert.equal(getEl('vmNoticeDetailsModal').hidden, false);
    hostClickHandler({
      target: { closest: (sel) => (sel === '#hostNoticeCloseBtn' ? {} : null) },
      stopPropagation() {}
    });
    assert.equal(getEl('vmNoticeDetailsModal').hidden, true);
    assert.equal(hostStateMod.hostState.notice, null);
  } finally {
    hostStateMod.hostState.notice = null;
    globalThis.document = prevDoc;
    if (prevNav === undefined) delete globalThis.navigator;
    else Object.defineProperty(globalThis, 'navigator', { configurable: true, value: prevNav });
  }
});

test('settings tabs enforce missing power/security/console/compat/memory/processor locks and 4s poll preserves in-flight writes', async () => {
  const { createVmSettingsCore } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-core.js'));
  const { createVmSettingsTabs } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-tabs.js'));
  const { createVmSettingsProcessor } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-processor.js'));
  const { MEMORY_SECTIONS, PROCESSOR_SECTIONS } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-data.js'));

  const prevDoc = globalThis.document;
  try {
    const els = new Map();
    const getEl = (id) => {
      if (!els.has(id)) els.set(id, makeFakeElement(id));
      return els.get(id);
    };
    globalThis.document = {
      activeElement: null,
      getElementById: getEl,
      querySelector: () => null,
      querySelectorAll: () => [],
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: () => {}
    };

    const vm = { id: 'vm-live-1', name: 'live', generation: 2, gen: 2, versionText: '版本 12.3', state: 'Running', running: true, cores: 4, memoryGb: 4 };
    const detailMap = {
      'vm-live-1': {
        enableHibernation: false,
        turnOffOnGuestRestart: false,
        battery: { Enabled: true, Available: true },
        sec: null,
        vtpm: null,
        consoleSupportEnabled: null,
        lockOnDisconnect: null,
        displayResolution: null,
        pcie: { BootPciExpress: false, BootPciExpressAvailable: false },
        allowFullScsiCommandSet: false,
        numLock: false
      }
    };
    const appCtx = {
      winEl: makeFakeElement('win'),
      KNOWN_SB_TEMPLATES: {},
      escapeHtmlText: (s) => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'),
      bindInlinePathActions: () => {},
      setPageTabsTrailingAction: () => {},
      getVmAutoOpenConsole: () => false,
      getVmDefaultConsoleMode: () => 'RdpBasic',
      getEffectiveVmCores: () => 4,
      getMemoryField: (id) => MEMORY_SECTIONS.flatMap((s) => s.fields || []).find((f) => f.id === id),
      getProcessorField: (id) => PROCESSOR_SECTIONS.flatMap((s) => s.fields || []).find((f) => f.id === id),
      getVm: () => vm,
      showNotice: () => {},
      state: {
        navTarget: 'vm',
        activeTabKey: 'advanced',
        advancedSubKey: 'power',
        consoleSubTab: 'basic',
        hostCpuModel: 'AMD Ryzen 9 7950X',
        vmAddHostArch: 'x64',
        advSettings: {
          hibernation: false,
          turnOffOnRestart: false,
          batteryPassthrough: true,
          consoleSupport: false,
          lockOnDisconnect: false,
          resolution: '默认',
          resolutionKnown: false,
          shielding: false,
          vbsOptOut: null,
          fullScsi: false,
          numLock: false
        },
        advSettingsByVm: {},
        pcieSettingsByVm: {},
        isaByVm: { 'vm-live-1': { saved: { nested: false, legacyOs: false, migrationEnabled: false, migrationMode: 'MinimumFeatureSet', cpuBrand: '' }, draft: { nested: false, legacyOs: false, migrationEnabled: false, migrationMode: 'MinimumFeatureSet', cpuBrand: '' } } },
        procStatesByVm: {},
        memStatesByVm: {}
      },
      serverAdapter: {
        isLive: true,
        state: {
          mode: 'live',
          liveHostSnapshot: { sys: { arch: 'x64', cpu: 'AMD Ryzen 9 7950X', memoryGb: 32 } },
          vmDetailsByVm: detailMap
        }
      }
    };
    createVmSettingsCore(appCtx);
    createVmSettingsTabs(appCtx);
    createVmSettingsProcessor(appCtx);

    const host = makeFakeElement('vmSettingsHost');

    // Power tab on Running: batteryPassthrough & hibernation locked, turnOffOnRestart editable
    appCtx.renderPowerTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="hibernation"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="batteryPassthrough"/);
    assert.doesNotMatch(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="turnOffOnRestart"/);

    // Power tab on Saved: all three locked
    vm.state = 'Saved';
    vm.running = false;
    appCtx.renderPowerTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="turnOffOnRestart"/);

    // Power tab on PoweredOff with battery.Available === false and null reads
    vm.state = 'PoweredOff';
    detailMap['vm-live-1'].battery = { Enabled: false, Available: false };
    detailMap['vm-live-1'].enableHibernation = null;
    detailMap['vm-live-1'].turnOffOnGuestRestart = null;
    appCtx.renderPowerTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="batteryPassthrough"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="hibernation"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="turnOffOnRestart"/);

    // Security tab with detail.sec == null must lock switches even when PoweredOff
    appCtx.renderSecurityTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-security-key="encryptState"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-security-key="shielding"/);

    // Console tab with null consoleSupportEnabled / lockOnDisconnect / resolutionKnown=false must lock
    appCtx.renderConsoleTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="consoleSupport"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="lockOnDisconnect"/);
    assert.match(host.innerHTML, /id="consoleResApplyBtn"[^>]*disabled/);

    // Compat tab: BootPciExpressAvailable=false locks bootVpci; missing sec/vbs locks fullScsi even when PoweredOff
    appCtx.renderCompatTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-compat-key="bootVpci"/);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-compat-key="fullScsi"/);

    // Memory tab: static Weight editable on Gen2 Running; static Startup locked on Gen1 Running; SGX locked on non-Intel host
    const dynField = appCtx.getMemoryField('DynamicMemoryEnabled');
    const prevDyn = dynField.value;
    dynField.value = false;
    vm.state = 'Running';
    vm.running = true;
    vm.generation = 2;
    vm.gen = 2;
    appCtx.renderMemorySection(host, MEMORY_SECTIONS[0]);
    assert.doesNotMatch(host.innerHTML, /data-mem-slider-input="Weight"[\s\S]{0,200}disabled/);
    assert.doesNotMatch(host.innerHTML, /data-mem-slider-input="Startup"[\s\S]{0,200}disabled/);
    vm.generation = 1;
    vm.gen = 1;
    appCtx.renderMemorySection(host, MEMORY_SECTIONS[0]);
    assert.match(host.innerHTML, /data-mem-slider-input="Startup"[\s\S]{0,200}disabled/);
    vm.state = 'Saved';
    vm.running = false;
    appCtx.renderMemorySection(host, MEMORY_SECTIONS[0]);
    assert.match(host.innerHTML, /data-mem-slider-input="Weight"[\s\S]{0,200}disabled/);
    dynField.value = prevDyn;

    const sgxSec = MEMORY_SECTIONS.find((s) => s.titleEnShort === 'Security');
    if (sgxSec) {
      vm.state = 'PoweredOff';
      vm.generation = 2;
      vm.gen = 2;
      const sgxF = appCtx.getMemoryField('SgxEnabled');
      const prevSgx = sgxF.value;
      const prevSgxSaved = sgxF.savedValue;
      sgxF.value = false;
      sgxF.savedValue = false;
      appCtx.renderMemorySection(host, sgxSec);
      assert.match(host.innerHTML, /class="winui-switch[^"]*disabled"[^>]*data-mem-field-id="SgxEnabled"/);
      sgxF.value = prevSgx;
      sgxF.savedValue = prevSgxSaved;
    }

    // Processor Topology smtPills & distPills disabled when Running
    const topoSec = PROCESSOR_SECTIONS.find((s) => s.titleEnShort === 'Topology');
    vm.state = 'Running';
    vm.running = true;
    appCtx.renderProcessorSection(host, topoSec);
    assert.match(host.innerHTML, /data-topo-smt="Inherit"\s+disabled/);
    assert.match(host.innerHTML, /data-topo-dist="SmallToLarge"\s+disabled/);

    // Processor Freq: PerfCpuFreqCapMhz locked on Running, PerfCpuFreqMinMhz editable on Running and locked on Saved
    const freqSec = PROCESSOR_SECTIONS.find((s) => s.titleEnShort === 'Freq');
    appCtx.renderProcessorSection(host, freqSec);
    assert.match(host.innerHTML, /data-freq-slider-input="PerfCpuFreqCapMhz"[\s\S]{0,280}disabled/);
    assert.doesNotMatch(host.innerHTML, /data-freq-slider-input="PerfCpuFreqMinMhz"[\s\S]{0,280}disabled/);
    vm.state = 'Saved';
    vm.running = false;
    appCtx.renderProcessorSection(host, freqSec);
    assert.match(host.innerHTML, /data-freq-slider-input="PerfCpuFreqMinMhz"[\s\S]{0,280}disabled/);

    // Processor ISA: ARM64 hard-locks nested virtualization when off and adds .disabled on .winui-switch
    vm.state = 'PoweredOff';
    vm.running = false;
    appCtx.serverAdapter.state.liveHostSnapshot.sys.arch = 'arm64';
    appCtx.state.isaVariant = 'single-row-equal';
    appCtx.renderProcessorSection(host, PROCESSOR_SECTIONS[2]);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked"[^>]*data-isa-toggle="nested"/);

    // runLazyHostRender surfaces load failures instead of leaving a silent blank screen
    const lazyNotices = [];
    appCtx.settingsRenderToken = 7;
    appCtx.showNotice = (msg, sev) => lazyNotices.push({ msg, sev });
    const lazyHost = makeFakeElement('lazyHost');
    appCtx.runLazyHostRender(lazyHost, 7, null, () => Promise.reject(new Error('chunk load failed')), () => {});
    await new Promise((r) => setTimeout(r, 10));
    assert.match(lazyHost.innerHTML, /chunk load failed/);
    assert.equal(lazyNotices.at(-1)?.sev, 'error');

    // applyVmDetailToState preserves optimistic in-flight advSettings keys
    const { createVmDataSync } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-data-sync.js'));
    appCtx.activeVms = [vm];
    appCtx.state.selectedVmId = 'vm-live-1';
    appCtx.state._hydratedVmId = 'vm-live-1';
    appCtx.state.storageItemsByVm = {};
    appCtx.state.gpuAssignmentsByVm = {};
    appCtx.state.bootEntriesByVm = {};
    appCtx.state.checkpointNodesByVm = {};
    appCtx.state.checkpointEnabledByVm = {};
    appCtx.state.serialPortsByVm = {};
    appCtx.state.networkAdaptersByVm = {};
    appCtx.state.pcieDevicesByVm = {};
    appCtx.state.vtpmByVm = {};
    appCtx.state.affinityReselectByVm = {};
    appCtx.state.advSettings = { ...appCtx.state.advSettings, hibernation: true };
    appCtx.state.advSettingsByVm['vm-live-1'] = { ...appCtx.state.advSettings, hibernation: true };
    appCtx.readCachedVmConsoleFeatures = () => ({ consoleClipboard: true, consoleAudioOutput: true, consoleAudioInput: true });
    createVmDataSync(appCtx);
    const releaseWrite = appCtx.beginVmWrite('vm-live-1', 'hibernation');
    appCtx.applyVmDetailToState('vm-live-1', { ...detailMap['vm-live-1'], enableHibernation: false });
    assert.equal(appCtx.state.advSettings.hibernation, true, 'in-flight optimistic advSettings must not be clobbered by 4s poll');
    assert.equal(appCtx.state.advSettingsByVm['vm-live-1'].hibernation, true);
    releaseWrite();
    appCtx.applyVmDetailToState('vm-live-1', { ...detailMap['vm-live-1'], enableHibernation: false });
    assert.equal(appCtx.state.advSettings.hibernation, false, 'after write completes, server state should apply');
  } finally {
    globalThis.document = prevDoc;
  }
});

test('server conditions snapshot overrides local view gates and surfaces server reasons across settings and devices', async () => {
  const { createVmSettingsCore } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-core.js'));
  const { createVmSettingsTabs } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-tabs.js'));
  const { createVmSettingsProcessor } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-settings-processor.js'));
  const { MEMORY_SECTIONS, PROCESSOR_SECTIONS } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-data.js'));
  const storageHelpersMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/devices/storage-helpers.js'));

  const prevDoc = globalThis.document;
  try {
    const els = new Map();
    const getEl = (id) => {
      if (!els.has(id)) els.set(id, makeFakeElement(id));
      return els.get(id);
    };
    globalThis.document = {
      activeElement: null,
      getElementById: getEl,
      querySelector: () => null,
      querySelectorAll: () => [],
      createElement: (tag) => makeFakeElement(tag),
      addEventListener: () => {}
    };

    const vm = { id: 'vm-cond-1', name: 'cond', generation: 2, gen: 2, versionText: '版本 12.3', state: 'PoweredOff', cores: 4, memoryGb: 4 };
    const detail = {
      enableHibernation: false,
      turnOffOnGuestRestart: false,
      battery: { Enabled: false, Available: true },
      sec: { SecureBootEnabled: true, Shielded: false, EncryptEnabled: false },
      vtpm: { TpmEnabled: true, Shielded: false, VirtualizationBasedSecurityOptOut: true, BindToHostTpm: false, MigrationDisabled: false },
      consoleSupportEnabled: true,
      lockOnDisconnect: false,
      displayResolution: { ResolutionType: 4, Width: 0, Height: 0, isKnownResolution: true },
      pcie: { BootPciExpress: false, BootPciExpressAvailable: true },
      allowFullScsiCommandSet: false,
      numLock: false,
      conditions: {
        vmId: 'vm-cond-1',
        state: 'PoweredOff',
        generation: 2,
        configurationVersion: '12.3',
        vmRevision: 'feedface12345678',
        fields: {
          'Power.EnableHibernation': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定休眠原因', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Boot.BootOrder': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定引导顺序', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Console.BasicEnabled': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定控制台开关', requiredState: 'PoweredOff', isHardUnsupported: true },
          'Compat.NumLock': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定小键盘', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Security.Shielding': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定受防护模式', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Mmio.Settings': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定 MMIO 配置', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Processor.SmtMode': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定超线程', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Serial.Ports': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定串口', requiredState: 'PoweredOff', isHardUnsupported: false },
          'Security.Tpm': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定 vTPM', requiredState: 'PoweredOff', isHardUnsupported: true },
          'Network.AddSynthetic': { available: true, canModify: false, reasonCode: 'Policy', reasonArgs: [], reason: '后端锁定添加网卡', requiredState: 'PoweredOff', isHardUnsupported: false }
        }
      }
    };
    const appCtx = {
      winEl: makeFakeElement('win'),
      KNOWN_SB_TEMPLATES: {},
      escapeHtmlText: (s) => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'),
      bindInlinePathActions: () => {},
      setPageTabsTrailingAction: () => {},
      getVmAutoOpenConsole: () => false,
      getVmDefaultConsoleMode: () => 'RdpBasic',
      getEffectiveVmCores: () => 4,
      getMemoryField: (id) => MEMORY_SECTIONS.flatMap((s) => s.fields || []).find((f) => f.id === id),
      getProcessorField: (id) => PROCESSOR_SECTIONS.flatMap((s) => s.fields || []).find((f) => f.id === id),
      getVm: () => vm,
      showNotice: () => {},
      state: {
        navTarget: 'vm',
        activeTabKey: 'advanced',
        advancedSubKey: 'power',
        consoleSubTab: 'basic',
        hostCpuModel: 'Intel Core i9',
        vmAddHostArch: 'x64',
        bootEntries: [{ id: 'b1', name: 'Disk', description: 'OS', glyph: '&#xEDA2;' }],
        advSettings: {
          hibernation: false, turnOffOnRestart: false, batteryPassthrough: false,
          consoleSupport: true, lockOnDisconnect: false, resolution: '默认', resolutionKnown: true,
          secureBoot: true, secureBootTemplate: 'Microsoft Windows', shielding: false, encryptState: false,
          tpmEnabled: true, vbsOptOut: true, bindHostTpm: false, migratableDisabled: false,
          fullScsi: false, numLock: false
        },
        advSettingsByVm: {},
        pcieSettingsByVm: {},
        procStatesByVm: {},
        memStatesByVm: {},
        serialPortsByVm: {},
        vtpmByVm: {}
      },
      serverAdapter: {
        isLive: true,
        state: {
          mode: 'live',
          liveHostSnapshot: { sys: { arch: 'x64', cpu: 'Intel Core i9', memoryGb: 32 } },
          vmDetailsByVm: { 'vm-cond-1': detail }
        }
      }
    };
    createVmSettingsCore(appCtx);
    createVmSettingsTabs(appCtx);
    createVmSettingsProcessor(appCtx);

    const host = makeFakeElement('vmSettingsHost');

    // PoweredOff VM would locally allow all of these, but server snapshot must win and display server reason
    appCtx.renderPowerTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="hibernation"/);
    assert.ok(host.innerHTML.includes('后端锁定休眠原因'));

    appCtx.renderBootTab(host);
    assert.ok(host.innerHTML.includes('is-locked'));
    assert.ok(host.innerHTML.includes('后端锁定引导顺序'));

    appCtx.renderConsoleTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="consoleSupport"/);
    assert.ok(host.innerHTML.includes('后端锁定控制台开关'));

    appCtx.renderCompatTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-setting-key="numLock"/);
    assert.ok(host.innerHTML.includes('后端锁定小键盘'));

    appCtx.renderSecurityTab(host);
    assert.match(host.innerHTML, /class="winui-switch[^"]*disabled is-locked" data-security-key="shielding"/);
    assert.ok(host.innerHTML.includes('后端锁定受防护模式'));

    const mmioSec = MEMORY_SECTIONS.find((s) => s.titleEnShort === 'MMIO');
    if (mmioSec) {
      appCtx.renderMemorySection(host, mmioSec);
      assert.ok(host.innerHTML.includes('后端锁定 MMIO 配置'));
    }

    const topoSec = PROCESSOR_SECTIONS.find((s) => s.titleEnShort === 'Topology');
    appCtx.renderProcessorSection(host, topoSec);
    assert.match(host.innerHTML, /data-topo-smt="Inherit"\s+disabled/);
    assert.ok(host.innerHTML.includes('后端锁定超线程'));

    const serialContext = {
      state: appCtx.state,
      vm,
      isLive: true,
      serverAdapter: appCtx.serverAdapter,
      INITIAL_SERIAL_PORTS: [{ portNumber: 1, name: 'COM 1', pipePath: '' }],
      renderTitleFirstKvItemHtml: ({ title, stateText }) => `<div>${title}:${stateText}</div>`,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml
    };
    devicesMod.renderSerialWorkbench(host, serialContext);
    assert.ok(host.innerHTML.includes('后端锁定串口'));
    detail.conditions.fields['Serial.Ports'].reason = 'COM "1" & "2"';
    Object.assign(appCtx.state, { serialMode: 'config', serialEditVmId: vm.id, serialEditPortNumber: 1 });
    devicesMod.renderSerialWorkbench(host, serialContext);
    assert.match(host.innerHTML, /id="serialSubDebugSwitch"[^>]*title="COM &quot;1&quot; &amp; &quot;2&quot;"/);

    appCtx.extensions = { visible: () => true, available: () => false, reason: () => 'A & "B"' };
    appCtx.renderConsoleTab(host);
    assert.match(host.innerHTML, /data-console-subtab="external" disabled title="A &amp; &quot;B&quot;"/);

    devicesMod.renderVtpmWorkbench(host, {
      state: appCtx.state,
      vm,
      isLive: true,
      serverAdapter: appCtx.serverAdapter,
      renderTitleFirstKvItemHtml: ({ title, stateText }) => `<div>${title}:${stateText}</div>`,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml
    });
    assert.ok(host.innerHTML.includes('后端锁定 vTPM'));

    devicesMod.renderNetworkWorkbench(host, {
      state: appCtx.state,
      vm,
      isLive: true,
      serverAdapter: appCtx.serverAdapter,
      renderTitleFirstKvItemHtml: ({ title, stateText }) => `<div>${title}:${stateText}</div>`,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml
    });
    assert.ok(host.innerHTML.includes('后端锁定添加网卡'));

    // Visual polish assertions: Demo 1,863.0 GB renders as 1.8 TiB; disabled topology CSS dims value text
    const meta = storageHelpersMod.resolveStorageTypeMeta({
      driveType: 'HardDisk',
      diskType: 'Physical',
      sizeText: '1,863.0 GB',
      controllerType: 'SCSI',
      controllerNumber: 0,
      controllerLocation: 2
    });
    assert.equal(meta.sizeDisplay, '1.8 TiB');

    const topoCss = await readFile(path.join(exhypervWowRoot, 'styles/ui-design/06-energy-slider-and-isa.css'), 'utf8');
    assert.match(topoCss, /\.topo-slider-card\.is-disabled\s+\.energy-num-input\.compact-num[\s\S]{0,200}--TextFillColorDisabledBrush/);
  } finally {
    globalThis.document = prevDoc;
  }
});

test('Demo mode ?fixture=saved-shielded and ?fixture=off-gen1-x64 render cleanly and wire authoritative fixture conditions', async () => {
  const fixtureMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/fixture-transport.js'));
  const vmCondMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/vm-conditions.js'));
  const dataMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-data.js'));
  const { createVmDataSync } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/app/vm-data-sync.js'));

  // 1. ?fixture=saved-shielded full workbench boot
  await withWorkbench(async ({ getEl }) => {
    globalThis.window.location.search = '?fixture=saved-shielded';
    uiAppMod.initUiDesignWorkbench();
    assert.equal(globalThis.window.__exhypervFixturePreset, 'saved-shielded');
    assert.equal(getEl('vmTitleText').textContent, 'Shielded-Corp-01');
    assert.equal(getEl('vmStateText').textContent, '已保存');
    assert.ok(getEl('vmOverviewAltHost').innerHTML.length > 0, 'saved-shielded overview should render non-empty HTML');
  });

  // 2. ?fixture=off-gen1-x64 full workbench boot
  await withWorkbench(async ({ getEl }) => {
    globalThis.window.location.search = '?fixture=off-gen1-x64';
    uiAppMod.initUiDesignWorkbench();
    assert.equal(globalThis.window.__exhypervFixturePreset, 'off-gen1-x64');
    assert.equal(getEl('vmTitleText').textContent, 'Legacy-ERP-Gen1');
    assert.equal(getEl('vmStateText').textContent, '已关机');
    assert.ok(getEl('vmOverviewAltHost').innerHTML.length > 0, 'off-gen1-x64 overview should render non-empty HTML');
  });

  // 2b. ?fixture=suspended-gen2 full workbench boot
  await withWorkbench(async ({ getEl }) => {
    globalThis.window.location.search = '?fixture=suspended-gen2';
    uiAppMod.initUiDesignWorkbench();
    assert.equal(globalThis.window.__exhypervFixturePreset, 'suspended-gen2');
    assert.equal(getEl('vmTitleText').textContent, 'Ubuntu-Lab-Paused');
    assert.equal(getEl('vmStateText').textContent, '已暂停');
    assert.ok(getEl('vmOverviewAltHost').innerHTML.length > 0, 'suspended-gen2 overview should render non-empty HTML');
  });

  // 3. vm-data-sync exposes authoritative fixture detail.conditions in Demo mode and invalidates stale snapshot on state change
  for (const [presetId, expectedState, fieldKey, expectedCanModify] of [
    ['saved-shielded', 'Saved', 'Security.SecureBoot', false],
    ['off-gen1-x64', 'PoweredOff', 'Network.AddLegacy', true]
  ]) {
    const transport = fixtureMod.createFixtureTransport(presetId);
    const vms = dataMod.createDemoVmsForFixture(presetId);
    const primaryVm = vms.find((v) => v.id === transport.defaultVmId) || vms[0];
    assert.equal(primaryVm.state, expectedState);
    const mockCtx = {
      activeVms: vms,
      fixtureTransport: transport,
      EMPTY_LIVE_VM: { id: '', _empty: true },
      demoSnapshots: {
        advSettings: {},
        bootEntries: [],
        memoryFields: {},
        processorFields: {}
      },
      getProcessorField: () => null,
      state: {
        selectedVmId: primaryVm.id,
        fixturePresetId: presetId,
        demoVmDetailsByVm: {},
        storageItemsByVm: {},
        networkAdaptersByVm: {},
        gpuAssignmentsByVm: {},
        serialPortsByVm: {},
        pcieDevicesByVm: {},
        pcieSettingsByVm: {},
        vtpmByVm: {},
        computeByVm: {},
        memoryByVm: {},
        isaByVm: {},
        bootEntriesByVm: {},
        checkpointNodesByVm: {},
        checkpointEnabledByVm: {},
        advSettingsByVm: {}
      },
      serverAdapter: {
        isLive: false,
        state: { mode: 'demo', vmDetailsByVm: {} }
      }
    };
    createVmDataSync(mockCtx);
    mockCtx.activateDemoVm(primaryVm.id);

    const detail = mockCtx.getVmDetail(primaryVm.id);
    assert.ok(detail?.conditions?.fields, `${presetId}: Demo getVmDetail must include fixture conditions`);
    const cond = vmCondMod.getVmFieldCondition(primaryVm, detail, fieldKey);
    assert.equal(cond.source, 'server', `${presetId}: ${fieldKey} must use authoritative fixture snapshot`);
    assert.equal(cond.canModify, expectedCanModify, `${presetId}: ${fieldKey} canModify mismatch`);

    // Simulate Demo power toggle: stale static snapshot must clear when vm.state diverges
    primaryVm.state = expectedState === 'PoweredOff' ? 'Running' : 'PoweredOff';
    primaryVm.running = primaryVm.state === 'Running';
    primaryVm.saved = false;
    primaryVm.paused = false;
    mockCtx.syncDemoVmDetailConditions(primaryVm);
    assert.equal(detail.conditions, null, `${presetId}: stale static conditions must clear after Demo power change`);
    const dynamicCond = vmCondMod.getVmFieldCondition(primaryVm, detail, 'Power.BatteryEnabled');
    assert.equal(dynamicCond.source, 'local', `${presetId}: after power change must fall back to dynamic local evaluator`);
  }
});
