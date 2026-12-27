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
    if (!viteEntry) {
      throw new Error('Could not locate vite in website/node_modules');
    }
    const vitePath = path.join(pnpmDir, viteEntry, 'node_modules', 'vite', 'dist', 'node', 'index.js');
    return await import(pathToFileURL(vitePath).href);
  }
}

let viteServer;
let exhvConfigMod;
let registryMod;
let storeMod;
let kernelMod;
let contractsMod;
let protocolMod;
let syscallProxyMod;
let commandsMod;
let iframeRuntimeMod;
let settingsAppMod;
let placeholderAppMod;
let appsIndexMod;
let overlaysMod;
let virtualHwMod;
let virtualStorageMod;
let win11FsSkeletonMod;
let uiHostMod;

before(async () => {
  const vite = await loadVite();
  viteServer = await vite.createServer({
    root: websiteRoot,
    cacheDir: path.join(os.tmpdir(), 'exhyperv-vite-test-cache'),
    optimizeDeps: { noDiscovery: true },
    server: { middlewareMode: true, watch: null, ws: false, fs: { allow: [websiteRoot, exhypervWowRoot] } },
    appType: 'custom',
    logLevel: 'silent',
  });
  const hostConfigMod = await viteServer.ssrLoadModule('/src/shells/win11/host-config.ts');
  exhvConfigMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'data/exhyperv-desktop-config.ts'));
  hostConfigMod.configureWinDesktopHost(exhvConfigMod.EXHYPERV_HOST_CONFIG);

  registryMod = await viteServer.ssrLoadModule('/src/shells/win11/shell/registry.ts');
  storeMod = await viteServer.ssrLoadModule('/src/shells/win11/shell/store.ts');
  kernelMod = await viteServer.ssrLoadModule('/src/wow/kernel/index.ts');
  contractsMod = await viteServer.ssrLoadModule('/src/wow/contracts/index.ts');
  protocolMod = await viteServer.ssrLoadModule('/src/wow/runtime/protocol.ts');
  syscallProxyMod = await viteServer.ssrLoadModule('/src/wow/runtime/syscall-proxy.ts');
  commandsMod = await viteServer.ssrLoadModule('/src/shells/win11/apps/commands.ts');
  iframeRuntimeMod = await viteServer.ssrLoadModule('/src/wow/runtime/iframe-runtime.ts');
  settingsAppMod = await viteServer.ssrLoadModule('/src/shells/win11/apps/settings-app.ts');
  placeholderAppMod = await viteServer.ssrLoadModule('/src/shells/win11/apps/placeholder-app.ts');
  appsIndexMod = await viteServer.ssrLoadModule('/src/shells/win11/apps/index.ts');
  overlaysMod = await viteServer.ssrLoadModule('/src/shells/win11/shared/overlays.ts');
  virtualHwMod = await viteServer.ssrLoadModule('/src/wow/hal/hardware.ts');
  virtualStorageMod = await viteServer.ssrLoadModule('/src/shells/win11/system/virtual-storage.ts');
  win11FsSkeletonMod = await viteServer.ssrLoadModule('/src/shells/win11/system/win11-fs-skeleton.ts');
  uiHostMod = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-host.js'));
});

after(async () => {
  await viteServer?.close();
});

test('getAppRegistry manifests conform to runtime and capability contracts', () => {
  const { getAppRegistry, getManifestById, hasAppCapability, getAppDisplayName } = registryMod;
  const { APP_COMMANDS } = commandsMod;

  const apps = getAppRegistry();
  const ids = apps.map((app) => app.id);
  assert.equal(new Set(ids).size, ids.length, 'App IDs must be unique');

  for (const app of apps) {
    assert.ok(['builtin', 'iframe', 'command'].includes(app.runtime), `Invalid runtime on ${app.id}`);
    assert.ok(['system', 'app', 'utility', 'game'].includes(app.category), `Invalid category on ${app.id}`);
    if (app.runtime === 'iframe') {
      assert.ok(app.iframe?.entryUrl, `iframe app ${app.id} must define iframe.entryUrl`);
    }
    if (app.runtime === 'command') {
      assert.equal(typeof APP_COMMANDS[app.id], 'function', `command app ${app.id} must register a command handler`);
    }
  }

  const exhv = getManifestById('exhyperv');
  assert.equal(exhv?.runtime, 'iframe');
  assert.equal(exhv?.systemTrusted, true);
  assert.equal(hasAppCapability(exhv, 'app-messaging'), true);
  assert.equal(hasAppCapability(exhv, 'hardware-probe'), false);
  assert.equal(hasAppCapability(exhv, 'shell-control'), false);

  const fsManifest = getManifestById('fullscreen');
  assert.equal(getAppDisplayName(fsManifest, { isFullscreen: false }), '全屏体验');
  assert.equal(getAppDisplayName(fsManifest, { isFullscreen: true }), '退出全屏');
});

test('shell store enforces command filtering, singleton focus, title updates, and maximize rules', () => {
  const processes = kernelMod.createProcessManager(() => {});
  const store = storeMod.createShellStore(processes);
  const vp = { width: 1280, height: 800 };

  assert.equal(store.openApp('fullscreen', vp), null, 'command app must not open a window');
  assert.equal(store.openApp('non-existent', vp), null);

  const tmWid = store.openApp('task-manager', vp);
  assert.ok(typeof tmWid === 'number');
  assert.equal(store.state.windows.length, 1);

  const exhvWid = store.openApp('exhyperv', vp, { vm: 'test' });
  assert.ok(typeof exhvWid === 'number');
  assert.equal(store.state.windows.length, 2);
  assert.equal(store.state.activeWid, exhvWid);

  // Singleton re-focuses existing window instead of spawning a second window
  const exhvWidAgain = store.openApp('exhyperv', vp, { vm: 'updated' });
  assert.equal(exhvWidAgain, exhvWid);
  assert.equal(store.state.windows.length, 2);
  assert.deepEqual(store.state.windows.find((w) => w.wid === exhvWid)?.launchArgs, { vm: 'updated' });

  // Dynamic title update and empty reset
  store.setWindowTitle(exhvWid, 'ExHyperV - test');
  assert.equal(store.state.windows.find((w) => w.wid === exhvWid)?.title, 'ExHyperV - test');
  store.setWindowTitle(exhvWid, '   ');
  assert.equal(store.state.windows.find((w) => w.wid === exhvWid)?.title, 'ExHyperV');

  // maximizable: false blocks maximize
  const win = store.state.windows.find((w) => w.wid === exhvWid);
  win.maximizable = false;
  store.toggleMaximizeWindow(exhvWid, vp);
  assert.equal(win.maximized, false);
});

test('syscallProxy enforces capability declarations and validates wow/v1 parameters', async () => {
  const { syscallProxy } = syscallProxyMod;
  const { ERROR } = contractsMod;

  const granted = new Set(['app-messaging', 'hardware-probe']);
  const calls = [];
  const handler = syscallProxy(
    {
      'fs.pickOpen': () => null,
      'fs.pickSave': () => null,
      'fs.listDir': () => [],
      'fs.readFile': () => null,
      'fs.writeFile': () => null,
      'storage.get': () => null,
      'storage.set': () => undefined,
      'storage.remove': () => undefined,
      'storage.clear': () => undefined,
      'notify.show': () => true,
      'hw.getSnapshot': () => ({ cpu: { shortName: 'X', logicalCores: 8 }, memory: { totalGb: 16 } }),
      'hw.refresh': () => ({}),
      'shell.openFile': () => null,
      'shell.openApp': (p) => {
        calls.push(['shell.openApp', p]);
        return 'inst-2';
      },
      'window.title': () => undefined,
      'window.control': () => undefined,
      'app.send': () => true,
      'app.call': () => null,
      'app.event': (p) => calls.push(['app.event', p]),
      'data.open': () => undefined,
    },
    async (cap) => granted.has(cap),
  );

  const signal = new AbortController().signal;
  await handler('app.event', { channel: 'exhyperv:host-sync', payload: { ok: true } }, [], signal);
  assert.deepEqual(calls, [['app.event', { channel: 'exhyperv:host-sync', payload: { ok: true } }]]);

  await assert.rejects(
    () => handler('shell.openApp', { appId: 'settings' }, [], signal),
    (err) => err?.code === ERROR.denied,
  );
  await assert.rejects(
    () => handler('unknown.method', {}, [], signal),
    (err) => err?.code === ERROR.unknown,
  );
  await assert.rejects(
    () => handler('app.event', { channel: '' }, [], signal),
    (err) => err?.code === ERROR.invalid,
  );
});

test('mountIframeApp and createWowClient complete MessageChannel handshake, queue messages, and gate capabilities', async () => {
  const prevWindow = globalThis.window;
  const prevDocument = globalThis.document;
  const prevLocation = globalThis.location;
  const prevParent = globalThis.parent;
  try {
    const hostWinListeners = new Map();
    const clientWinListeners = new Map();
    const hostOrigin = 'https://exhyperv.example';
    let createdFrame = null;
    let clientWindowProxy = null;

    const addListener = (map, type, fn) => {
      if (!map.has(type)) map.set(type, new Set());
      map.get(type).add(fn);
    };
    const removeListener = (map, type, fn) => map.get(type)?.delete(fn);
    const dispatchMessage = (map, data, origin, source, ports = []) => {
      map.get('message')?.forEach((fn) => fn({ data, origin, source, ports }));
    };

    const hostWindow = {
      location: { origin: hostOrigin, href: `${hostOrigin}/desktop/` },
      addEventListener: (type, fn) => addListener(hostWinListeners, type, fn),
      removeEventListener: (type, fn) => removeListener(hostWinListeners, type, fn),
      postMessage(msg, _targetOrigin, ports = []) {
        dispatchMessage(hostWinListeners, msg, hostOrigin, clientWindowProxy, ports);
      },
    };

    class FakeIframe extends EventTarget {
      attributes = new Map();
      className = '';
      title = '';
      src = '';
      contentWindow = {
        postMessage(msg, targetOrigin, ports = []) {
          dispatchMessage(clientWinListeners, msg, targetOrigin, hostWindow, ports);
        },
      };
      setAttribute(name, val) {
        this.attributes.set(name, val);
      }
      toggleAttribute(name, force) {
        if (force) this.attributes.set(name, '');
        else this.attributes.delete(name);
      }
      remove() {
        this.src = 'about:blank';
      }
    }

    const fakeDocument = {
      referrer: `${hostOrigin}/desktop/`,
      querySelectorAll: () => [],
      addEventListener: () => {},
      removeEventListener: () => {},
      createElement(tag) {
        assert.equal(tag, 'iframe');
        createdFrame = new FakeIframe();
        clientWindowProxy = createdFrame.contentWindow;
        return createdFrame;
      },
    };

    globalThis.location = hostWindow.location;
    globalThis.window = hostWindow;
    globalThis.document = fakeDocument;
    globalThis.parent = hostWindow;

    const containerChildren = [];
    const fakeContainer = {
      replaceChildren(...nodes) {
        containerChildren.splice(0, containerChildren.length, ...nodes);
      },
    };

    const processes = kernelMod.createProcessManager(() => {});
    const hwService = virtualHwMod.createVirtualHardwareService(processes.snapshot);
    const calls = [];
    const appEvents = [];
    const manifest = registryMod.getManifestById('exhyperv');

    const lifecycle = iframeRuntimeMod.mountIframeApp({
      container: fakeContainer,
      entryUrl: manifest.iframe.entryUrl,
      title: manifest.name,
      className: 'w11-win-iframe',
      passQuery: true,
      boot: () => ({
        appId: 'exhyperv',
        pid: 1002,
        wid: 2,
        instanceId: 'inst-exhv-2',
        theme: 'dark',
        volume: 65,
        focused: true,
        minimized: false,
      }),
      authorize: async (cap) => (manifest.capabilities ?? []).includes(cap),
      observeGuest: () => () => {},
      ownPort: () => () => {},
      releaseInput: () => {},
      methods: {
        'fs.pickOpen': () => null,
        'fs.pickSave': () => null,
        'fs.listDir': () => [],
        'fs.readFile': () => null,
        'fs.writeFile': () => null,
        'storage.get': () => null,
        'storage.set': () => undefined,
        'storage.remove': () => undefined,
        'storage.clear': () => undefined,
        'notify.show': () => true,
        'hw.getSnapshot': () => hwService.getSnapshot(),
        'hw.refresh': async () => hwService.getSnapshot(),
        'shell.openFile': () => null,
        'shell.openApp': (p) => {
          calls.push({ op: 'openApp', appId: p.appId });
          return 'inst-3';
        },
        'window.title': (p) => calls.push({ op: 'setWindowTitle', title: p.title }),
        'window.control': (p) => calls.push({ op: 'windowControl', action: p.action }),
        'app.send': () => true,
        'app.call': () => null,
        'app.event': (p) => appEvents.push({ channel: p.channel, payload: p.payload }),
        'data.open': () => undefined,
      },
    });

    assert.equal(containerChildren[0], createdFrame);
    assert.equal(
      createdFrame.src,
      `${hostOrigin}/apps/exhyperv/?theme=dark&volume=65&pid=1002&appId=exhyperv`,
    );

    // Messages sent before MessageChannel handshake completes are queued
    lifecycle.onMessage('exhyperv:gpu-candidate', { variant: 'layered' });

    // Switch window globals briefly for client-side createWowClient handshake inside iframe
    const clientWindow = {
      location: { origin: hostOrigin, href: createdFrame.src },
      addEventListener: (type, fn) => addListener(clientWinListeners, type, fn),
      removeEventListener: (type, fn) => removeListener(clientWinListeners, type, fn),
    };
    globalThis.window = clientWindow;
    globalThis.parent = hostWindow;

    const themes = [];
    const clientMessages = [];
    const clientHw = [];
    let bootInfo = null;

    createdFrame.dispatchEvent(new Event('load'));
    const client = protocolMod.createWowClient({
      shellOrigin: hostOrigin,
      onInit: (info) => {
        bootInfo = info;
      },
      onThemeChange: (t) => themes.push(t),
      onEvent: (name, val) => {
        if (name === 'message') clientMessages.push(val);
        if (name === 'hardware') clientHw.push(val);
      },
    });

    await new Promise((r) => setTimeout(r, 20));
    assert.equal(bootInfo?.appId, 'exhyperv');
    assert.deepEqual(themes, ['dark']);
    assert.deepEqual(clientMessages, [{ channel: 'exhyperv:gpu-candidate', payload: { variant: 'layered' }, from: undefined }]);

    hwService.tick();
    const tickedSnap = hwService.getSnapshot();
    lifecycle.onHardwareUpdate(tickedSnap);
    lifecycle.onThemeChange('light');
    await new Promise((r) => setTimeout(r, 20));
    assert.ok(clientHw.some((h) => h.cpu?.usagePct === tickedSnap.cpu.usagePct));
    assert.deepEqual(themes, ['dark', 'light']);

    await assert.rejects(
      () => client.getHwSnapshot(),
      (err) => err?.code === contractsMod.ERROR.denied,
      'getHwSnapshot must be blocked without hardware-probe',
    );

    await assert.rejects(
      () => client.openApp('settings'),
      (err) => err?.code === contractsMod.ERROR.denied,
      'openApp must be blocked without shell-control',
    );
    assert.equal(calls.some((c) => c.op === 'openApp'), false);

    await client.windowControl('minimize');
    assert.deepEqual(calls.at(-1), { op: 'windowControl', action: 'minimize' });

    await client.request('app.event', { channel: 'exhyperv:gpu-sync', payload: { variant: 'layered' } });
    assert.deepEqual(appEvents, [{ channel: 'exhyperv:gpu-sync', payload: { variant: 'layered' } }]);

    client.destroy();
    assert.equal(clientWinListeners.get('message')?.size ?? 0, 0);
    globalThis.window = hostWindow;
    lifecycle.destroy();
    assert.equal(createdFrame.src, 'about:blank');
    assert.equal(hostWinListeners.get('message')?.size ?? 0, 0);
  } finally {
    globalThis.window = prevWindow;
    globalThis.document = prevDocument;
    globalThis.location = prevLocation;
    globalThis.parent = prevParent;
  }
});

test('builtin settings and placeholder apps implement WinAppModule cleanly', () => {
  let theme = 'dark';
  let iconSize = 'medium';
  const listeners = new Map();

  const fakeContainer = {
    innerHTML: '',
    closest: () => null,
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, new Set());
      listeners.get(type).add(fn);
    },
    removeEventListener(type, fn) {
      const set = listeners.get(type);
      if (!set) return;
      set.delete(fn);
      if (set.size === 0) listeners.delete(type);
    },
  };

  const shell = {
    getTheme: () => theme,
    setTheme: (t) => {
      theme = t;
    },
    getVolume: () => 65,
    setVolume: () => {},
    getBrightness: () => 100,
    setBrightness: () => {},
    getIconSize: () => iconSize,
    setIconSize: (s) => {
      iconSize = s;
    },
    resetDesktopLayout: () => {},
    getWindows: () => [],
    openApp: () => null,
    closeWindow: () => {},
    focusWindow: () => {},
    minimizeWindow: () => {},
    toggleMaximizeWindow: () => {},
    setWindowTitle: () => {},
    isFullscreen: () => false,
    toggleFullscreen: () => {},
    renderAppIcon: (iconKey) => `<svg data-icon="${iconKey}"></svg>`,
    getVirtualHardware: () => ({
      cpu: { logicalCores: 8, utilizationPct: 12, speedGhz: 3.2 },
      memory: { realDeviceGb: 16, usedMb: 4096, totalMb: 16384 },
      storage: { activePct: 0, rateHistory: [], readKb: 0, writeKb: 0, probe: null },
    }),
    getMachineName: () => exhvConfigMod.EXHYPERV_HOST_CONFIG.machineName,
    getInstalledApps: () => [],
    getWallpaperId: () => 'bloom-dark',
    setWallpaperId: () => {},
    getCustomWallpaperUrl: () => null,
    setCustomWallpaperUrl: () => {},
    getAccentColor: () => '#0078d4',
    setAccentColor: () => {},
    getMicaEnabled: () => true,
    setMicaEnabled: () => {},
    refreshVirtualHardware: async () => ({}),
    refreshVirtualStorage: async () => ({}),
    getHardwareReport: () => null,
    refreshHardwareReport: async () => ({}),
  };

  const settingsLife = settingsAppMod.settingsApp.mount({
    pid: 1003,
    wid: 3,
    instanceId: 'inst-1003',
    appId: 'settings',
    manifest: registryMod.getManifestById('settings'),
    container: fakeContainer,
    shell,
  });

  assert.ok(fakeContainer.innerHTML.includes('w11-settings-shell'));
  assert.ok(fakeContainer.innerHTML.includes('主页') || fakeContainer.innerHTML.includes('推荐'));
  const clickHandlers = [...(listeners.get('click') ?? [])];
  assert.ok(clickHandlers.length >= 1);
  const clickHandler = clickHandlers[0];

  clickHandler({
    target: {
      closest: (sel) => (sel === '[data-action]' ? { dataset: { action: 'theme-light' } } : null),
    },
  });
  assert.equal(theme, 'light');

  clickHandler({
    target: {
      closest: (sel) => (sel === '[data-action]' ? { dataset: { action: 'icon-large' } } : null),
    },
  });
  assert.equal(iconSize, 'large');

  settingsLife.onThemeChange();
  assert.ok(fakeContainer.innerHTML.includes('data-settings-theme="light"'));
  settingsLife.onMessage?.('navigate', 'taskbar');
  assert.ok(fakeContainer.innerHTML.includes('个性化') || fakeContainer.innerHTML.includes('w11-taskbar-preferences'));
  settingsLife.destroy();
  assert.equal(listeners.size, 0);

  const stubContainer = { innerHTML: '' };
  placeholderAppMod.placeholderApp.mount({
    pid: 1004,
    wid: 4,
    instanceId: 'inst-1004',
    appId: 'this-pc',
    manifest: registryMod.getManifestById('this-pc'),
    container: stubContainer,
    shell,
  });
  assert.ok(stubContainer.innerHTML.includes('此电脑'));
  assert.ok(stubContainer.innerHTML.includes('PID 1004'));
});

test('Astro workers can run inside the isolated desktop', async () => {
  const headers = await readFile(path.join(websiteRoot, 'public/_headers'), 'utf8');
  assert.match(headers, /^\/_astro\/\*\r?\n[ \t]+Cross-Origin-Embedder-Policy: credentialless\r?$/m);
});

test('public/_headers permits same-origin framing under /apps/* and /wow/apps/* while denying global framing', async () => {
  const headersText = await readFile(path.join(websiteRoot, 'public/_headers'), 'utf8');
  assert.match(headersText, /\/\*\s+[\s\S]*X-Frame-Options:\s*DENY/);
  assert.match(headersText, /\/desktop\/\*\s+[\s\S]*Cross-Origin-Opener-Policy:\s*same-origin[\s\S]*Cross-Origin-Embedder-Policy:\s*credentialless/);
  assert.match(headersText, /\/apps\/\*\s+[\s\S]*!\s*X-Frame-Options[\s\S]*Content-Security-Policy:\s*frame-ancestors 'self'[\s\S]*Cross-Origin-Embedder-Policy:\s*credentialless/);
  assert.match(headersText, /\/wow\/apps\/\*\s+[\s\S]*!\s*X-Frame-Options[\s\S]*Content-Security-Policy:\s*frame-ancestors 'self'[\s\S]*Cross-Origin-Embedder-Policy:\s*credentialless/);
  assert.match(headersText, /\/wow\/sw\.js\s+[\s\S]*Cache-Control:\s*no-cache/);
});

test('ExHyperV desktop host config skips OOBE/lock by default and Worker streams R2 Survivalcraft package', async () => {
  const { EXHYPERV_HOST_CONFIG } = await import('../../src/ExHyperV.WoW/data/exhyperv-desktop-config.ts');
  assert.equal(EXHYPERV_HOST_CONFIG.defaultUnlocked, true);
  assert.equal(EXHYPERV_HOST_CONFIG.bootAppId, 'exhyperv');

  const workerMod = await import('../src/worker.js');
  const payload = new TextEncoder().encode('mock-survivalcraft-archive');
  const expectedSha = Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', payload)))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');

  const mockBucket = {
    async head(key) {
      if (key !== 'survivalcraft-api.wow') return null;
      return { size: payload.byteLength, etag: 'v1', httpEtag: '"v1"' };
    },
    async get(key) {
      if (key !== 'survivalcraft-api.wow') return null;
      return {
        size: payload.byteLength,
        etag: 'v1',
        httpEtag: '"v1"',
        body: new ReadableStream({
          start(controller) {
            controller.enqueue(payload);
            controller.close();
          },
        }),
      };
    },
  };
  const env = {
    WOW_PACKAGES: mockBucket,
    ASSETS: {
      async fetch(req) {
        return new Response(`asset:${new URL(req.url).pathname}`, { status: 200 });
      },
    },
  };

  const shaRes = await workerMod.default.fetch(new Request('https://exhyperv.com/packages/survivalcraft-api.sha256'), env);
  assert.equal(shaRes.status, 200);
  assert.equal((await shaRes.text()).trim(), expectedSha);

  const headRes = await workerMod.default.fetch(new Request('https://exhyperv.com/packages/survivalcraft-api.wow', { method: 'HEAD' }), env);
  assert.equal(headRes.status, 200);
  assert.equal(headRes.headers.get('Content-Length'), String(payload.byteLength));

  const pkgRes = await workerMod.default.fetch(new Request('https://exhyperv.com/packages/survivalcraft-api.wow'), env);
  assert.equal(pkgRes.status, 200);
  assert.equal(new Uint8Array(await pkgRes.arrayBuffer()).byteLength, payload.byteLength);

  const assetRes = await workerMod.default.fetch(new Request('https://exhyperv.com/docs/'), env);
  assert.equal(await assetRes.text(), 'asset:/docs/');
});

test('virtualHardwareService shares identical live snapshots across taskManagerApp and iframe apps', () => {
  const prevWindow = globalThis.window;
  const prevDocument = globalThis.document;
  try {
    const winListeners = new Map();
    const intervals = new Map();
    let nextTimerId = 10;
    const clearedTimers = [];
    const fakeWindow = {
      isSecureContext: false,
      location: { origin: 'https://exhyperv.example' },
      setInterval: (fn) => {
        const id = ++nextTimerId;
        intervals.set(id, fn);
        return id;
      },
      clearInterval: (id) => {
        clearedTimers.push(id);
        intervals.delete(id);
      },
      setTimeout: () => 1,
      addEventListener: (type, fn) => {
        if (!winListeners.has(type)) winListeners.set(type, new Set());
        winListeners.get(type).add(fn);
      },
      removeEventListener: (type, fn) => winListeners.get(type)?.delete(fn),
    };
    const createdEls = [];
    const autoSlotSelectors = new Set([
      '[data-tm-topbar]',
      '[data-tm-content]',
      '[data-tm-nav-toggle]',
      '.w11-tm-title-search-input',
      '.w11-tm-title-search-clear',
      '.w11-win-controls',
      '.w11-win-title',
      '.w11-win-titlebar',
      '.w11-tm-modal-foot',
      '.w11-tm-modal-x',
      '[data-run-input]',
    ]);
    const createMockEl = (tag = 'div') => {
      const elListeners = new Map();
      const children = [];
      const slots = new Map();
      const el = {
        tagName: tag.toUpperCase(),
        className: '',
        innerHTML: '',
        textContent: '',
        type: '',
        hidden: false,
        value: '',
        scrollTop: 0,
        offsetWidth: 800,
        offsetHeight: 600,
        dataset: {},
        style: { setProperty: () => {}, removeProperty: () => {} },
        classList: { toggle: () => {}, add: () => {}, remove: () => {}, contains: () => false },
        appendChild(child) {
          children.push(child);
          return child;
        },
        append(...nodes) {
          children.push(...nodes);
        },
        insertBefore(node) {
          children.push(node);
          return node;
        },
        remove() {},
        focus() {},
        select() {},
        setAttribute() {},
        contains: (other) => other === el || children.includes(other),
        closest: () => null,
        getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
        querySelector(sel) {
          if (!autoSlotSelectors.has(sel)) return null;
          if (!slots.has(sel)) {
            const sub = createMockEl('div');
            if (sel === '.w11-tm-title-search-input' || sel === '[data-run-input]') sub.tagName = 'INPUT';
            slots.set(sel, sub);
          }
          return slots.get(sel);
        },
        querySelectorAll: () => [],
        addEventListener: (type, fn) => elListeners.set(type, fn),
        removeEventListener: (type) => elListeners.delete(type),
        _listeners: elListeners,
        _slots: slots,
      };
      return el;
    };

    const titlebarEl = createMockEl('div');
    const winEl = createMockEl('div');
    winEl.querySelector = (sel) => (sel === '.w11-win-titlebar' ? titlebarEl : createMockEl('div'));

    globalThis.window = fakeWindow;
    globalThis.document = {
      activeElement: null,
      createElement: (tag) => {
        const el = createMockEl(tag);
        createdEls.push(el);
        return el;
      },
      querySelectorAll: () => [],
      addEventListener: () => {},
      removeEventListener: () => {},
    };

    const processes = kernelMod.createProcessManager(() => {});
    const hwService = virtualHwMod.createVirtualHardwareService(processes.snapshot);
    const receivedSnaps = [];
    const unsub = hwService.subscribe((snap) => receivedSnaps.push(snap));
    assert.equal(intervals.size, 2, 'subscribe starts shared tick + lag probe timers');

    hwService.tick();
    assert.equal(receivedSnaps.length, 1);
    const sharedSnap = receivedSnaps[0];
    assert.equal(sharedSnap.cpu.history.length, 60);
    assert.equal(sharedSnap.memory.history.length, 60);
    assert.equal(sharedSnap.gpus[0].pts3d.length, 60);

    const fakeContainer = createMockEl('div');
    fakeContainer.closest = (sel) => (sel === '.w11-window' ? winEl : null);

    const openedApps = [];
    const terminatedPids = [];
    const windows = [
      { wid: 2, instanceId: 'inst-exhv-2', pid: 1002, appId: 'exhyperv', title: 'ExHyperV', iconKey: 'exhyperv', minimized: false },
    ];
    const procList = [
      { pid: 1002, appId: 'exhyperv', views: [2] },
    ];

    const shell = {
      getTheme: () => 'dark',
      setTheme: () => {},
      getVolume: () => 65,
      setVolume: () => {},
      getBrightness: () => 100,
      setBrightness: () => {},
      getIconSize: () => 'medium',
      setIconSize: () => {},
      resetDesktopLayout: () => {},
      getMachineName: () => exhvConfigMod.EXHYPERV_HOST_CONFIG.machineName,
      getHostBootAppId: () => exhvConfigMod.EXHYPERV_HOST_CONFIG.bootAppId,
      getStartupHostItems: () => exhvConfigMod.EXHYPERV_HOST_CONFIG.startupItems,
      getInstalledApps: () => registryMod.getAppRegistry(),
      getAppManifest: (appId) => registryMod.getManifestById(appId),
      getAppUsageHistory: () => ({ since: Date.now(), apps: [] }),
      getAppData: () => null,
      setAppData: () => {},
      renderAppIcon: (iconKey) => `<svg data-icon="${iconKey}"></svg>`,
      getWindows: () => windows,
      getProcesses: () => procList,
      terminateProcess: (pid) => terminatedPids.push(pid),
      openApp: (id) => {
        openedApps.push(id);
        return 1003;
      },
      closeWindow: () => {},
      focusWindow: () => {},
      minimizeWindow: () => {},
      toggleMaximizeWindow: () => {},
      setWindowTitle: () => {},
      isFullscreen: () => false,
      toggleFullscreen: () => {},
      getVirtualHardware: () => hwService.getSnapshot(),
      refreshVirtualHardware: async () => hwService.getSnapshot(),
      refreshVirtualStorage: async () => ({}),
      getHardwareReport: () => null,
      refreshHardwareReport: async () => ({}),
    };

    const lifecycle = appsIndexMod.mountAppInstance({
      pid: 1001,
      wid: 1,
      instanceId: 'inst-tm-1',
      appId: 'task-manager',
      manifest: registryMod.getManifestById('task-manager'),
      container: fakeContainer,
      resources: {
        pid: 1001,
        assertLive: () => {},
        manage: () => () => {},
        observeGuest: () => () => {},
      },
      shell,
    });

    const tmShellEl = createdEls[0];
    const contentEl = tmShellEl.querySelector('[data-tm-content]');
    const clickHandler = tmShellEl._listeners.get('click');
    const titleSearchWrap = createdEls.find((e) => e.className === 'w11-tm-title-search');
    const titleSearchInput = titleSearchWrap.querySelector('.w11-tm-title-search-input');

    // Switch to Performance tab and verify shared CPU % from VirtualHardwareSnapshot
    clickHandler({
      target: { closest: (sel) => (sel === '[data-tm-tab]' ? { dataset: { tmTab: 'performance' } } : null) },
    });
    assert.ok(contentEl.innerHTML.includes(`${sharedSnap.cpu.usagePct}%`));

    // Pushing an updated snapshot updates Task Manager view
    hwService.tick();
    const nextSnap = hwService.getSnapshot();
    lifecycle.onHardwareUpdate(nextSnap);
    assert.ok(contentEl.innerHTML.includes(`${nextSnap.cpu.usagePct}%`));

    // Switch back to Processes tab and verify manifest-driven process metadata
    clickHandler({
      target: { closest: (sel) => (sel === '[data-tm-tab]' ? { dataset: { tmTab: 'processes' } } : null) },
    });
    assert.ok(contentEl.innerHTML.includes('ExHyperV'));
    assert.ok(contentEl.innerHTML.includes('win-1002'));
    assert.ok(contentEl.innerHTML.includes('0.0 MB'));

    // Search by publisher from APP_REGISTRY.telemetry.publisher
    titleSearchInput.value = 'ExHyperV Project';
    titleSearchInput._listeners.get('input')?.();
    assert.ok(contentEl.innerHTML.includes('ExHyperV'));
    assert.ok(!contentEl.innerHTML.includes('Google Chrome'));

    // New task opens modal and launches via ctx.shell.openApp on submit
    clickHandler({
      target: { closest: (sel) => (sel === '[data-tm-cmd]' ? { dataset: { tmCmd: 'new-task' } } : null) },
    });
    const dialogEl = createdEls.find((e) => e.className === 'w11-tm-modal');
    assert.ok(dialogEl, 'new-task should open Run New Task dialog');
    dialogEl.querySelector('[data-run-input]').value = 'exhyperv';
    const primaryOkBtn = createdEls.find((e) => e.tagName === 'BUTTON' && e.className.includes('is-primary'));
    primaryOkBtn._listeners.get('click')?.();
    assert.deepEqual(openedApps, ['exhyperv']);

    // Select real process and End Task via ctx.shell.terminateProcess
    clickHandler({
      target: { closest: (sel) => (sel === '[data-tm-proc]' ? { dataset: { tmProc: 'win-1002' } } : null) },
    });
    clickHandler({
      target: { closest: (sel) => (sel === '[data-tm-cmd]' ? { dataset: { tmCmd: 'end-task' } } : null) },
    });
    assert.deepEqual(terminatedPids, [1002]);

    // Command dispatch works uniformly
    let fsToggled = false;
    assert.equal(
      appsIndexMod.executeCommandApp('fullscreen', { ...shell, toggleFullscreen: () => { fsToggled = true; } }),
      true,
    );
    assert.equal(fsToggled, true);

    lifecycle.destroy();
    unsub();
    assert.equal(intervals.size, 0, 'unsubscribing stops shared ticker');
    assert.ok(clearedTimers.length >= 1);
  } finally {
    globalThis.window = prevWindow;
    globalThis.document = prevDocument;
  }
});

test('ExHyperV WoW uses standalone local-machine mock hardware without connecting to WoW HAL', () => {
  const prevWindow = globalThis.window;
  const prevDocument = globalThis.document;
  try {
    const pageListeners = new Map();
    const fakePageHost = {
      hidden: false,
      dataset: {},
      innerHTML: '',
      contains: () => false,
      addEventListener: (type, fn) => pageListeners.set(type, fn),
      querySelectorAll: () => [],
      querySelector: () => null,
    };
    const fakeWinListeners = new Map();
    const fakeWindow = {
      __WIN11_HARDWARE__: {
        cpu: { displayName: { value: 'Browser Override CPU' }, logicalCores: 4 },
        gpus: [{ id: 'gpu-0', name: 'Browser WebGL Adapter', webglVersion: 'WebGL 2.0' }],
      },
      addEventListener(type, fn) {
        if (!fakeWinListeners.has(type)) fakeWinListeners.set(type, new Set());
        fakeWinListeners.get(type).add(fn);
      },
      removeEventListener(type, fn) {
        fakeWinListeners.get(type)?.delete(fn);
      },
    };
    globalThis.window = fakeWindow;
    globalThis.document = {
      activeElement: null,
      addEventListener: () => {},
      getElementById: (id) => (id === 'pageHost' ? fakePageHost : null),
    };

    assert.equal(uiHostMod.applyVirtualHardwareToHost, undefined);
    assert.equal(uiHostMod.buildVirtualGpuEntries, undefined);

    uiHostMod.initHostPage();
    assert.equal(fakeWinListeners.has('win11:hardware'), false);
    // Hardware details live across the overview resource subviews (env / cpu / gpu / storage).
    uiHostMod.setHostOverviewCandidate({ overviewResource: 'env' });
    assert.ok(fakePageHost.innerHTML.includes('>SMMU<') && fakePageHost.innerHTML.includes('系统直通策略'));
    uiHostMod.setHostOverviewCandidate({ overviewResource: 'cpu', mockThreads: '12' });
    const cpuHtml = fakePageHost.innerHTML;
    assert.ok(cpuHtml.includes('Snapdragon') && cpuHtml.includes('X1E80100'));
    uiHostMod.setHostOverviewCandidate({ overviewResource: 'gpu' });
    const gpuHtml = fakePageHost.innerHTML;
    assert.ok(gpuHtml.includes('Qualcomm(R) Adreno(TM) X1-85 GPU'));
    uiHostMod.setHostOverviewCandidate({ overviewResource: 'storage', mockStoragePreset: 'default' });
    const storageHtml = fakePageHost.innerHTML;
    assert.ok(storageHtml.includes('WDC CH SN530 SDBPTPZ-1T00-1024'));
    for (const html of [cpuHtml, gpuHtml, storageHtml]) {
      assert.ok(!html.includes('Browser Override CPU'));
      assert.ok(!html.includes('Browser WebGL Adapter'));
      assert.ok(!html.includes('浏览器受限'));
      assert.ok(!html.includes('WebGL'));
      assert.ok(!html.includes('RTX 4090'));
    }
  } finally {
    globalThis.window = prevWindow;
    globalThis.document = prevDocument;
  }
});

test('host storage overview renders 100% physical disk usage without overcommit or planned capacity', () => {
  const prevWindow = globalThis.window;
  const prevDocument = globalThis.document;
  try {
    const fakePageHost = {
      hidden: false,
      dataset: {},
      innerHTML: '',
      contains: () => false,
      addEventListener: () => {},
      querySelectorAll: () => [],
      querySelector: () => null,
    };
    globalThis.window = {
      addEventListener: () => {},
      removeEventListener: () => {},
    };
    globalThis.document = {
      activeElement: null,
      addEventListener: () => {},
      getElementById: (id) => (id === 'pageHost' ? fakePageHost : null),
    };

    uiHostMod.setHostOverviewCandidate({ storageStyle: 'capacity-hero', mockVmCount: '2' });
    assert.ok(fakePageHost.innerHTML.includes('224.4 / 867.0 GB'));
    assert.ok(fakePageHost.innerHTML.includes('75.0 GB / 1.82 TB'));
    assert.ok(fakePageHost.innerHTML.includes('56.0 GB'));
    assert.ok(!fakePageHost.innerHTML.includes('host-storage-seg-group'));
    assert.ok(!fakePageHost.innerHTML.includes('host-storage-limit-wall'));
    assert.ok(!fakePageHost.innerHTML.includes('超出实体'));
    assert.ok(!fakePageHost.innerHTML.includes('上限'));
    assert.ok(!fakePageHost.innerHTML.includes('host-share-reading-sub">空闲'));

    uiHostMod.setHostOverviewCandidate({ storageStyle: 'capacity-hero', mockVmCount: '16' });
    assert.ok(!fakePageHost.innerHTML.includes('host-storage-limit-wall'));
    assert.ok(!fakePageHost.innerHTML.includes('host-storage-overflow-zone'));
    assert.ok(!fakePageHost.innerHTML.includes('超出实体'));

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'high-usage' });
    assert.ok(fakePageHost.innerHTML.includes('444.0 / 476.9 GB'));
    assert.ok(fakePageHost.innerHTML.includes('Samsung PM9A1 NVMe 512GB'));

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'passthrough-mix' });
    assert.ok(fakePageHost.innerHTML.includes('Samsung SSD 990 PRO 2TB'));
    assert.ok(fakePageHost.innerHTML.includes('1.82 / 1.82 TB'));
    assert.ok(fakePageHost.innerHTML.includes('已脱机'));

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'host-only' });
    assert.equal(uiHostMod.getHostOverviewCandidate().mockVmCount, '0');
    assert.match(fakePageHost.innerHTML, /<div class="host-led-legend host-led-vm-scroll">\s*<\/div>/);

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'enterprise-6disk' });
    assert.ok(fakePageHost.innerHTML.includes('Solidigm D5-P5316 QLC Enterprise 7.68TB'));

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'default', overviewResource: 'storage', mockVmCount: '4', colorScheme: 'cool-warm-bipolar', colorOrder: 'host-first-desc' });
    assert.ok(fakePageHost.innerHTML.includes('#4CC2FF'));
    assert.ok(fakePageHost.innerHTML.includes('#F2B649'));

    uiHostMod.setHostOverviewCandidate({ colorOrder: 'vm-desc-host-right' });
    const hostSegIdx = fakePageHost.innerHTML.indexOf('data-storage-key="__host__"');
    const vmSegIdx = fakePageHost.innerHTML.indexOf('data-storage-key="vm:');
    assert.ok(vmSegIdx >= 0 && hostSegIdx > vmSegIdx, 'vm-desc-host-right places VM bars before Host bar');

    uiHostMod.setHostOverviewCandidate({ colorOrder: 'host-first-desc', storageSpeed: 'header-pill', storageSpeedIdle: 'hide-idle', mockStoragePreset: 'default' });
    assert.ok(fakePageHost.innerHTML.includes('host-storage-rate-pill is-active'));

    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'idle-silent' });
    assert.ok(!fakePageHost.innerHTML.includes('host-storage-rate-pill'));

    uiHostMod.setHostOverviewCandidate({ storageSpeedIdle: 'always' });
    assert.ok(fakePageHost.innerHTML.includes('host-storage-rate-pill is-quiet'));
    assert.ok(fakePageHost.innerHTML.includes('0 KB/s'));

    uiHostMod.setHostOverviewCandidate({ storageSpeed: 'footer-row', storageSpeedIdle: 'hide-idle', mockStoragePreset: 'default' });
    assert.ok(fakePageHost.innerHTML.includes('host-storage-hero-foot'));

    uiHostMod.setHostOverviewCandidate({ storageSpeed: 'dual-bar' });
    assert.ok(fakePageHost.innerHTML.includes('host-storage-hero-io'));

    uiHostMod.setHostOverviewCandidate({
      overviewResource: 'net',
      mockVmCount: '4',
      netStressPreset: 'default',
      colorScheme: 'fluent-distinct',
      topoCardStyle: 'fluent-unified',
      topoEdgeMode: 'consumer-color',
      topoChrome: 'subtle-frame'
    });
    assert.ok(fakePageHost.innerHTML.includes('is-style-fluent-unified'));
    assert.ok(fakePageHost.innerHTML.includes('is-chrome-subtle'));
    assert.ok(fakePageHost.innerHTML.includes('>桥接<'));
    assert.ok(fakePageHost.innerHTML.includes('宿主机系统') && !fakePageHost.innerHTML.includes('宿主机 OS') && !fakePageHost.innerHTML.includes('5 端口'));
    const baseTopo = uiHostMod.buildHostNetworkTopology();
    assert.equal(baseTopo.layoutMode, 'host-center');
    assert.equal(baseTopo.cols.length, 3, 'collapses redundant direct-NIC copies into a clean 3-column layout');
    assert.equal(baseTopo.nicNodes.length, 2, 'keeps only bridged L2 physical NICs upstream outside Host OS');
    assert.ok(baseTopo.nicNodes.every((n) => !n.nic.ipv4), 'bridged L2 physical NICs do not hold unbound IPv4 addresses');
    assert.equal(baseTopo.switchNodes.length, 8, 'showcases all 8 virtual switch archetypes in unified Col 2');
    assert.ok(
      fakePageHost.innerHTML.includes('>桥接<') &&
      fakePageHost.innerHTML.includes('>NAT<') &&
      fakePageHost.innerHTML.includes('>内网<') &&
      fakePageHost.innerHTML.includes('>隔离<') &&
      !fakePageHost.innerHTML.includes('>外部桥接<') &&
      !fakePageHost.innerHTML.includes('>仅内部<') &&
      !fakePageHost.innerHTML.includes('>专用隔离<'),
      'renders concise scheme-C 2-3 char switch badges (桥接 / NAT / 内网 / 隔离) across all archetypes'
    );
    assert.ok(baseTopo.hostNode && baseTopo.switchNodes[0] && baseTopo.hostNode.x < baseTopo.switchNodes[0].x);
    assert.ok(!baseTopo.edges.some((e) => e.kind === 'host-uplink'), 'eliminates redundant self-to-self direct NIC wires');
    const allHostPortIds = baseTopo.hostNode.ports.map((p) => p.id);
    assert.deepEqual(
      allHostPortIds,
      [
        'hostdirect:nic-tun',
        'hostport:sw-ext',
        'hostdirect:nic-wifi',
        'hostdirect:nic-cell',
        'hostport:sw-default',
        'hostport:sw-wsl',
        'hostport:sw-winnat',
        'hostport:sw-ics',
        'hostport:sw-internal'
      ],
      'sorts every Host OS interface uniformly by ascending interface metric'
    );
    assert.ok(
      fakePageHost.innerHTML.includes('>默认出口<') &&
      !fakePageHost.innerHTML.includes('主出口') &&
      !fakePageHost.innerHTML.includes('跃点 25') &&
      !fakePageHost.innerHTML.includes('跃点 5000') &&
      !fakePageHost.innerHTML.includes('跃点 5500'),
      'displays concise 默认出口 badge on primary exit without raw metric numbers on card surfaces'
    );
    const extSwitchNode = baseTopo.switchNodes.find((s) => s.sw.id === 'sw-ext');
    const switchToHostEdge = baseTopo.edges.find((e) => e.kind === 'switch-to-host');
    assert.ok(
      extSwitchNode && switchToHostEdge && switchToHostEdge.x1 === extSwitchNode.portInX && switchToHostEdge.x2 < switchToHostEdge.x1,
      'switch-to-host connects smoothly from the switch left port edge back to Host OS'
    );
    const internalSwNode = baseTopo.switchNodes.find((s) => s.sw.id === 'sw-internal');
    const isoSwNode = baseTopo.switchNodes.find((s) => s.sw.id === 'sw-iso');
    const isoTargetYs = baseTopo.rightNodes.flatMap((r) => r.ports.filter((p) => p.switchId === 'sw-iso').map((p) => p.anchorY));
    assert.ok(
      internalSwNode && isoSwNode && isoTargetYs.length === 2 &&
      isoSwNode.y >= internalSwNode.y + internalSwNode.h + 18,
      'places dedicated Private switch cleanly below Internal switch'
    );
    assert.ok(baseTopo.edges.some((e) => e.kind === 'host-nat-out' && e.fromId === 'host-os' && e.toId === 'sw:sw-default'), 'Host OS routes solid NAT edge forward into Default Switch');
    assert.ok(baseTopo.edges.some((e) => e.kind === 'host-internal' && e.fromId === 'host-os' && e.toId === 'sw:sw-internal'), 'Internal no-NAT switch connects vEthernet port via dedicated host-internal L2 edge');
    assert.ok(baseTopo.edges.some((e) => e.kind === 'switch-to-host' && e.fromId === 'sw:sw-ext' && e.toId === 'host-os'), 'External vSwitch connects shared vEthernet port into Host OS via smooth return path');
    assert.ok(!baseTopo.edges.some((e) => e.kind === 'nat'), 'eliminates backwards dashed NAT shortcuts');
    const ethFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, 'nic:nic-eth');
    assert.ok(ethFocus.activeNodes.has('sw:sw-ext') && ethFocus.activeNodes.has('host-os') && !ethFocus.activeNodes.has('sw:sw-default'), 'bridged Ethernet focus stops at Host OS shared port without spilling into Default Switch');
    const hostOsFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, 'host-os');
    assert.ok(hostOsFocus.activeEdges.has('edge:sw:sw-ext:hostport:sw-ext') && hostOsFocus.activeEdges.has('edge:host-os:sw:sw-default'), 'host-os focus highlights both shared vEthernet ports and NAT forwarding');
    const natFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, 'sw:sw-default');
    assert.ok(
      natFocus.activeNodes.has('hostdirect:nic-tun') &&
      !natFocus.activeNodes.has('hostport:sw-ext') &&
      natFocus.secondaryNodes.size === 0 &&
      natFocus.secondaryEdges.size === 0,
      'NAT focus highlights only the active primary default exit without pulling in backup bridges as dashed wires'
    );
    const internalSwFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, 'sw:sw-internal');
    assert.ok(
      internalSwFocus.activeNodes.has('hostport:sw-internal') &&
      internalSwFocus.activeNodes.has('vm:test') &&
      !internalSwFocus.activeNodes.has('nic:nic-eth') &&
      !internalSwFocus.activeNodes.has('sw:sw-ext') &&
      !internalSwFocus.activeNodes.has('hostdirect:nic-tun') &&
      !internalSwFocus.activeNodes.has('hostdirect:nic-wifi'),
      'Internal no-NAT switch focus stays isolated to its vEthernet port and VM without falsely highlighting Host internet exits'
    );
    assert.ok(fakePageHost.innerHTML.includes('stroke="#6CCB5F"'), 'consumer-color paints Switch -> test edge in Fluent green');
    assert.ok(fakePageHost.innerHTML.includes('以太网') && fakePageHost.innerHTML.includes('Wi-Fi') && fakePageHost.innerHTML.includes('蜂窝网络') && fakePageHost.innerHTML.includes('虚拟隧道'), 'uses clean standard media badges on adapters');
    assert.ok(!fakePageHost.innerHTML.includes('三层隧道') && !fakePageHost.innerHTML.includes('蜂窝 5G'), 'removes imprecise L3 tunnel and hardcoded 5G assumptions');
    assert.ok(fakePageHost.innerHTML.includes('↑ 1.4 Mbps ↓ 6.2 Mbps') && fakePageHost.innerHTML.includes('↑ 4.4 Mbps ↓ 17.8 Mbps') && fakePageHost.innerHTML.includes('↑ 400 Kbps ↓ 1.6 Mbps') && !fakePageHost.innerHTML.includes('420K'), 'renders full independent numeric values, realistic conservation math, and complete units on every rate');
    const pillsMarkup = fakePageHost.innerHTML.match(/<g class="host-topo-pills-layer">([\s\S]*?)<\/svg>/)?.[1] || '';
    assert.ok(!/(Kbps|Mbps|Gbps|宿主共用|NAT 转发|宿主内网)/.test(pillsMarkup), 'removes all floating pill labels from wires so curves stay clean and uniform');
    assert.ok(
      !fakePageHost.innerHTML.includes('marker-end') &&
      !fakePageHost.innerHTML.includes('hostTopoArrow') &&
      !fakePageHost.innerHTML.includes('hostTopoInternalArrow'),
      'renders arrow-free symmetric connector wires with endpoint dots on both ends'
    );
    assert.ok(
      Array.isArray(baseTopo.hostNode.internalRoutes) &&
      baseTopo.hostNode.internalRoutes.length === 1 &&
      fakePageHost.innerHTML.includes('host-topo-internal-svg') &&
      natFocus.activeEdges.has('edge:host-route:hostdirect:nic-tun') &&
      fakePageHost.innerHTML.includes('data-topo-edit="sw-ext"') &&
      !fakePageHost.innerHTML.includes('data-topo-edit="sw-default"') &&
      !fakePageHost.innerHTML.includes('sock:nic:nic-eth'),
      'renders active Host OS internal routing bus, exposes gear edit button only on WMI switches, and omits pull-out sockets on already-bridged uplinks'
    );
    assert.ok(
      baseTopo.switchNodes.every((s) => s.h === 64) &&
      !fakePageHost.innerHTML.includes('桥接上联，宿主共享') &&
      !fakePageHost.innerHTML.includes('宿主 HCN 自动 NAT 转发') &&
      fakePageHost.innerHTML.includes('>HCN<') &&
      fakePageHost.innerHTML.includes('>WinNAT<') &&
      fakePageHost.innerHTML.includes('>ICS<'),
      'renders switches as compact 64px 2-row nodes displaying concise NAT engine tags (HCN/WinNAT/ICS) on Row 2 left only'
    );
    assert.ok(
      fakePageHost.innerHTML.includes('host-topo-container') &&
      fakePageHost.innerHTML.includes('host-topo-port-card') &&
      !/00:15:5D/.test(fakePageHost.innerHTML) &&
      !/ens3\d/.test(fakePageHost.innerHTML) &&
      !fakePageHost.innerHTML.includes('静态 MAC') &&
      fakePageHost.innerHTML.includes('Hyper-V Network Adapter') &&
      fakePageHost.innerHTML.includes('Legacy Network Adapter') &&
      !fakePageHost.innerHTML.includes('>旧版网卡<') &&
      !fakePageHost.innerHTML.includes('>SR-IOV<') &&
      !fakePageHost.innerHTML.includes('2.5 Gbps') &&
      !fakePageHost.innerHTML.includes('接入端口') &&
      fakePageHost.innerHTML.includes('VLAN 10') &&
      fakePageHost.innerHTML.includes('0 Kbps') &&
      fakePageHost.innerHTML.includes('Hyper-V Virtual Ethernet Adapter') &&
      fakePageHost.innerHTML.includes('虚拟网卡') &&
      !fakePageHost.innerHTML.includes('连入 Default Switch') &&
      !fakePageHost.innerHTML.includes('宿主机 NAT 转发网关') &&
      !fakePageHost.innerHTML.includes('>NAT 网关<'),
      'uses authentic Hyper-V VM adapter names/capabilities and shares unified 3-row Host/VM adapter cards without extra VM MAC fields'
    );
    const win11Node = baseTopo.rightNodes.find((r) => r.nodeId === 'vm:win11-arm64');
    const win11IsoPort = win11Node?.ports.find((p) => p.switchId === 'sw-iso');
    const win11DefaultPort = win11Node?.ports.find((p) => p.switchId === 'sw-default');
    assert.ok(win11IsoPort && win11DefaultPort, 'win11-arm64 exposes distinct iso and default vNIC ports');
    const vmIsoPortFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, win11IsoPort.id);
    assert.ok(
      vmIsoPortFocus.activeNodes.has(win11IsoPort.id) &&
      vmIsoPortFocus.activeNodes.has('vm:win11-arm64') &&
      vmIsoPortFocus.activeNodes.has('sw:sw-iso') &&
      !vmIsoPortFocus.activeNodes.has(win11DefaultPort.id) &&
      !vmIsoPortFocus.activeNodes.has('sw:sw-default'),
      'clicking a single VM port traces only that port and switch without lighting up sibling ports on the same VM'
    );
    const hostTunPortFocus = uiHostMod.computeHostTopoFocusSets(baseTopo, 'hostdirect:nic-tun');
    assert.ok(
      hostTunPortFocus.activeNodes.has('hostdirect:nic-tun') &&
      hostTunPortFocus.activeNodes.has('sw:sw-default') &&
      hostTunPortFocus.activeNodes.has('sw:sw-winnat') &&
      hostTunPortFocus.activeNodes.has('sw:sw-ics') &&
      !hostTunPortFocus.activeNodes.has('hostdirect:nic-wifi') &&
      !hostTunPortFocus.activeNodes.has('sw:sw-ext') &&
      !hostTunPortFocus.activeNodes.has('sw:sw-internal'),
      'clicking a single Host port traces downstream NAT switches without lighting up unrelated sibling Host ports or non-NAT internal switches'
    );

    uiHostMod.setHostOverviewCandidate({ topoChrome: 'borderless-cols' });
    assert.ok(fakePageHost.innerHTML.includes('is-chrome-borderless'));
    assert.ok(fakePageHost.innerHTML.includes('host-topo-col-title'));

    uiHostMod.setHostOverviewCandidate({ topoCardStyle: 'fluent-legend' });
    assert.ok(fakePageHost.innerHTML.includes('is-topo-legend-layout'));
    assert.ok(fakePageHost.innerHTML.includes('data-topo-legend="host-os"'));
    assert.ok(fakePageHost.innerHTML.includes('data-topo-legend="vm:test"'));

    uiHostMod.setHostOverviewCandidate({ topoEdgeMode: 'switch-mode' });
    assert.ok(!fakePageHost.innerHTML.includes('stroke="#6CCB5F"'), 'switch-mode reverts VM edge color to switch mode accent');

    uiHostMod.setHostOverviewCandidate({ topoCardStyle: 'fluent-unified', topoEdgeMode: 'consumer-color', netStressPreset: 'heavy-switch' });
    const heavySwitchTopo = uiHostMod.buildHostNetworkTopology();
    assert.equal(heavySwitchTopo.switchNodes.length, 8, 'heavy-switch generates 3 Bridge + 3 NAT + 2 Isolated switches in unified Col 3');
    const lastBridgeSwitchBottom = Math.max(...heavySwitchTopo.switchNodes.filter((s) => s.sw.mode === 'Bridge').map((s) => s.y + s.h));
    const firstNatSwitch = heavySwitchTopo.switchNodes.find((s) => s.sw.mode === 'NAT');
    assert.ok(heavySwitchTopo.hostNode.y >= lastBridgeSwitchBottom + 18, 'Host OS container sits below all multi-bridge switches');
    assert.ok(firstNatSwitch && firstNatSwitch.y >= lastBridgeSwitchBottom + 28, 'downstream NAT switches sit below all multi-bridge switches');
    const bridgeShareCount = heavySwitchTopo.hostNode.ports.filter((p) => p.role === 'switch-share').length;
    const shareEdges = heavySwitchTopo.edges.filter((e) => e.kind === 'switch-to-host');
    assert.ok(
      bridgeShareCount > 0 &&
      shareEdges.length === bridgeShareCount &&
      shareEdges.every((e) => !Number.isFinite(e.laneX) && !Number.isFinite(e.underY) && e.label === '' && e.x2 < e.x1),
      'switch-to-host taps use direct pill-free left-side Bezier curves into Host OS ports'
    );

    uiHostMod.setHostOverviewCandidate({ netStressPreset: 'heavy-tunnel' });
    const heavyTunnelTopo = uiHostMod.buildHostNetworkTopology();
    assert.ok(
      heavyTunnelTopo.nicNodes.length === 1 && heavyTunnelTopo.hostNode.ports.length === 10,
      'heavy-tunnel places all 8 direct/tunnel interfaces directly inside Host OS without duplicate left cards'
    );

    uiHostMod.setHostOverviewCandidate({ netStressPreset: 'empty-mix' });
    const emptyMixTopo = uiHostMod.buildHostNetworkTopology();
    assert.equal(emptyMixTopo.rightNodes.length, 0);
    assert.ok(fakePageHost.innerHTML.includes('暂无虚拟机'), '0-VM stress test renders clean empty-column placeholder card');

    uiHostMod.setHostOverviewCandidate({ mockNetDirectCount: '10', mockNetBridgeCount: '4', mockNetNatCount: '4', mockNetIsoCount: '4', mockNetVmCount: '12' });
    const maxStressTopo = uiHostMod.buildHostNetworkTopology();
    assert.equal(maxStressTopo.nicNodes.length, 4);
    assert.equal(maxStressTopo.hostNode.ports.length, 17);
    assert.equal(maxStressTopo.switchNodes.length, 12);
    assert.equal(maxStressTopo.rightNodes.length, 12);
    assert.ok(!fakePageHost.innerHTML.includes('999999'), 'mock throughput formatting avoids JS float precision artifacts');
    uiHostMod.setHostOverviewCandidate({ mockNetDirectCount: '3', mockNetBridgeCount: '1', mockNetNatCount: '1', mockNetIsoCount: '1', mockNetVmCount: '12' });
    const twelveVmTopo = uiHostMod.buildHostNetworkTopology();
    assert.ok(twelveVmTopo.hostNode.y > 120, '12-VM stress centers Host/NIC/Switch stacks vertically against taller VM column');
  } finally {
    uiHostMod.setHostOverviewCandidate({ mockStoragePreset: 'default', storageStyle: 'capacity-hero', storageSpeed: 'off', storageSpeedIdle: 'hide-idle', netStressPreset: 'default', topoCardStyle: 'fluent-unified', topoEdgeMode: 'switch-mode', topoChrome: 'subtle-frame', colorScheme: 'fluent-distinct', colorOrder: 'host-first-desc', mockVmCount: '4' });
    globalThis.window = prevWindow;
    globalThis.document = prevDocument;
  }
});

test('Live network inventory preserves unplugged bindings, separate host ports and disconnected VM targets', async () => {
  const adapter = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));
  const nic = (id, fields) => adapter.mapHostInterface({
    ConnectionId: id, Name: id, MediaKind: 'Wired', LinkUp: true, Description: 'same hardware', ...fields
  });
  const usb = nic('{ABC}', { LinkUp: false });
  const lan = nic('LAN', { InterfaceMetric: 25, Ipv4Addresses: ['169.254.201.143'], HasApipa: true, HasDefaultRoute: false });
  const wifi = nic('WLAN', { InterfaceMetric: 5000, HasDefaultRoute: true, EffectiveRouteMetric: 10000, IsPrimaryExit: true });
  const hostPorts = [nic('P1', { InterfaceMetric: 15 }), nic('P2', {})];
  const makeSwitch = (id, mode, uplinks, ports) => ({
    id, name: id, mode, switchKind: mode === 'Bridge' ? 'External' : 'Internal', uplinks,
    hostPorts: ports, allowManagementOs: ports.length > 0, endpoints: [], natEngine: 'None'
  });
  const empty = { id: 'guest2', name: 'test', running: false, adapters: [] };
  const guest = { id: 'guest1', name: 'test', running: true, adapters: [
    { deviceId: 'n1', title: 'NIC', isConnected: false, switchId: 'ext', vlanText: 'VLAN 5' }
  ] };
  try {
    uiHostMod.applyLiveHostSnapshot({ nics: [usb, lan, wifi], switches: [
      makeSwitch('ext', 'Bridge', [usb], []), makeSwitch('lab', 'Isolated', [], hostPorts),
      { ...makeSwitch('broken', 'Unknown', [], []), stateError: '端口读取失败' }
    ], liveVms: [guest, empty] });
    const topo = uiHostMod.buildHostNetworkTopology();
    assert.deepEqual(topo.nicNodes.map(n => n.nic.id), ['abc']);
    assert.ok(topo.edges.some(e => e.fromId === 'nic:abc' && e.toId === 'sw:ext' && !e.active));
    assert.equal(topo.edges.filter(e => e.kind === 'switch-to-host').length, 0);
    assert.equal(topo.edges.filter(e => e.toId === 'sw:lab').length, 2);
    assert.equal(topo.rightNodes.find(n => n.nodeId === 'vm:guest2').ports.length, 0);
    const port = topo.rightNodes.find(n => n.nodeId === 'vm:guest1').ports[0];
    assert.equal(port.switchId, null);
    assert.equal(port.switchName, 'ext');
    assert.ok(!topo.edges.some(e => e.toPortId === port.id));
    assert.match(topo.hostNode.ports.find(p => p.id === 'hostdirect:lan').ipText, /APIPA/);
    assert.equal(topo.hostNode.ports.find(p => p.id === 'hostdirect:lan').metricText, '');
    assert.equal(topo.hostNode.ports.find(p => p.id === 'hostport:p1').metricText, '');
    assert.equal(topo.hostNode.ports.find(p => p.id === 'hostport:p2').metric, null);
    assert.equal(topo.hostNode.ports.find(p => p.id === 'hostdirect:wlan').metricText, '默认出口');
    assert.deepEqual(topo.hostNode.ports.map(p => p.id), ['hostdirect:wlan', 'hostdirect:lan', 'hostport:p1', 'hostport:p2']);
    assert.deepEqual(topo.hostNode.ports.filter(p => p.isPrimaryExit).map(p => p.id), ['hostdirect:wlan']);
    assert.ok(!uiHostMod.computeHostTopoFocusSets(topo, 'hostdirect:lan').activeEdges.size);
    assert.equal(topo.switchNodes.find(n => n.sw.id === 'broken').footLeft, '端口读取失败');
  } finally { uiHostMod.resetHostToDemo(); }
});

test('VM inventory polling keeps identity and target while a detached or removed adapter changes', async () => {
  const { createServerAdapter } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));
  const gateway = createServerAdapter();
  gateway.state.mode = 'live';
  gateway.state.vmQueryHandle = 'query';
  Object.defineProperty(gateway.client, 'isConnected', { value: true });
  const raw = { Id: 'vm', Name: 'test', NetworkAdapters: [
    { DeviceId: '{A1}', SwitchId: '{B1}', SwitchName: 'test switch', IsConnected: false, IsLegacy: true,
      IpAddresses: ['192.0.2.1', '2001:db8::1'], VlanMode: 'Access', AccessVlanId: 8 }
  ] };
  gateway.client.call = async () => [raw];
  const [vm] = await gateway.refreshVmList();
  assert.deepEqual(vm.adapters.map(a => [a.deviceId, a.switchId, a.isConnected, a.isLegacy, a.vlanText]), [['a1', 'b1', false, true, 'VLAN 8']]);
  assert.deepEqual(vm.adapters[0].ipv4, ['192.0.2.1']);
  delete raw.NetworkAdapters;
  assert.equal((await gateway.refreshVmList())[0].adapters.length, 1);
  raw.NetworkAdapters = [];
  assert.equal((await gateway.refreshVmList())[0].adapters.length, 0);
});

test('Live readings retain genuine zero, missing samples and gigabit peaks', async () => {
  const { mapHostInterface, applyNetworkReading } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));
  const nic = mapHostInterface({ ConnectionId: '{ABCD}', ConnectionProfileName: 'Office' });
  assert.equal(nic.id, 'abcd');
  assert.equal(nic.ipv4, '');
  assert.deepEqual(nic.sendPts, []);
  const sample = (state, time, rate) => applyNetworkReading(nic, {
    sample: { state, observedAtUtc: time },
    throughput: rate == null ? null : { bytesSentPerSec: rate, bytesReceivedPerSec: rate }
  });
  sample('WarmingUp', '1');
  sample('Valid', '2', 0);
  assert.equal(nic.sendRate, '0 Kbps');
  sample('Unavailable', '3');
  assert.equal(nic.sendRate, '--');
  sample('Valid', '4', 312500000);
  sample('Valid', '4', 312500000);
  assert.deepEqual(nic.sendPts, [null, 0, null, 2500]);
  const { networkTraceSvg } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/network-chart.js'));
  const svg = networkTraceSvg(nic.sendPts, 2500);
  assert.equal((svg.match(/<circle/g) || []).length, 2);
  assert.ok(!svg.includes('<polyline'));
});

test('Live VM adapter details accept scalar and array addresses and expose only display controls', async () => {
  const devices = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-devices.js'));
  const host = { innerHTML: '', querySelectorAll: () => [] };
  const state = { liveExpandedNic: { 'guest/n1': true } };
  const vm = { id: 'guest', running: true, adapters: [{ deviceId: 'n1', name: 'NIC', isConnected: true,
    macAddress: '', ipv4: '192.0.2.1', ipv6: ['2001:db8::1', '2001:db8::2'] }] };
  devices.renderNetworkWorkbench(host, { isLive: true, vm, state, renderTitleFirstKvItemHtml: v => v.stateText });
  assert.match(host.innerHTML, /192\.0\.2\.1/);
  assert.match(host.innerHTML, /2001:db8::1，2001:db8::2/);
  assert.doesNotMatch(host.innerHTML, /只读/);
  assert.doesNotMatch(host.innerHTML, /data-nic-(apply|remove|open-policy)/);
});

test('createTmTooltipController preserves visible tooltip across preserveDuring DOM rebuilds without flickering', () => {
  const prevWindow = globalThis.window;
  const prevDocument = globalThis.document;
  let scheduledCb = null;

  function makeNode(tag, attrs = {}) {
    const listeners = new Map();
    const children = [];
    const classes = new Set();
    const node = {
      tagName: tag.toUpperCase(),
      className: '',
      classList: {
        add: (...tokens) => tokens.forEach((t) => classes.add(t)),
        remove: (...tokens) => tokens.forEach((t) => classes.delete(t)),
        contains: (token) => classes.has(token),
        toggle(token, force) {
          const next = force === undefined ? !classes.has(token) : Boolean(force);
          if (next) classes.add(token);
          else classes.delete(token);
          return next;
        },
      },
      hidden: false,
      innerHTML: '',
      style: {},
      dataset: { ...attrs },
      offsetWidth: 800,
      offsetHeight: 600,
      isConnected: true,
      parentElement: null,
      get childElementCount() {
        return this.innerHTML ? 1 : 0;
      },
      appendChild(child) {
        child.parentElement = node;
        child.isConnected = node.isConnected;
        children.push(child);
        return child;
      },
      remove() {
        node.isConnected = false;
      },
      contains(other) {
        if (other === node) return true;
        return children.includes(other);
      },
      closest(sel) {
        if (sel === '[data-tm-tip]' && node.dataset.tmTip) return node;
        return node.parentElement ? node.parentElement.closest(sel) : null;
      },
      getBoundingClientRect() {
        return { left: 0, top: 0, width: 800, height: 600 };
      },
      addEventListener(type, fn) {
        listeners.set(type, fn);
      },
      removeEventListener(type) {
        listeners.delete(type);
      },
      dispatch(type, evt) {
        listeners.get(type)?.(evt);
      },
      querySelectorAll() {
        return children.filter((c) => Boolean(c.dataset?.tmTip));
      },
      _children: children,
    };
    return node;
  }

  const hostEl = makeNode('div');
  let currentHitTarget = null;

  globalThis.window = {
    setTimeout(fn) {
      scheduledCb = fn;
      return 1;
    },
    clearTimeout() {
      scheduledCb = null;
    },
  };
  globalThis.document = {
    createElement(tag) {
      return makeNode(tag);
    },
    elementFromPoint() {
      return currentHitTarget;
    },
  };

  try {
    const tipCtrl = overlaysMod.createTooltipController(hostEl);
    const tipEl = hostEl._children[0];
    assert.equal(tipEl.hidden, true);

    const memBar1 = makeNode('div', { tmTip: '内存组合', tmTipKey: 'mem-used', tmTipBody: '使用中(4,024 MB)' });
    hostEl.appendChild(memBar1);
    currentHitTarget = memBar1;

    // Hover and trigger 320ms timer
    hostEl.dispatch('pointerover', { target: memBar1, clientX: 220, clientY: 180 });
    assert.ok(typeof scheduledCb === 'function');
    const fireTimer = scheduledCb;
    scheduledCb = null;
    fireTimer();
    assert.equal(tipEl.hidden, false);
    assert.ok(tipEl.innerHTML.includes('4,024 MB'));

    // Simulate periodic renderContent() replacing DOM node under cursor
    let memBar2;
    tipCtrl.preserveDuring(() => {
      memBar1.isConnected = false;
      hostEl._children.splice(hostEl._children.indexOf(memBar1), 1);
      memBar2 = makeNode('div', { tmTip: '内存组合', tmTipKey: 'mem-used', tmTipBody: '使用中(4,031 MB)' });
      hostEl.appendChild(memBar2);
      currentHitTarget = memBar2;
    });

    // Tooltip stays open without hiding and updates live text in place
    assert.equal(tipEl.hidden, false);
    assert.ok(tipEl.innerHTML.includes('4,031 MB'));

    // Synthetic pointerover from Chromium on the newly inserted node must NOT hide or reset tooltip
    hostEl.dispatch('pointerover', { target: memBar2, clientX: 220, clientY: 180 });
    assert.equal(tipEl.hidden, false);
    assert.equal(scheduledCb, null);

    tipCtrl.destroy();
  } finally {
    globalThis.window = prevWindow;
    globalThis.document = prevDocument;
  }
});

test('explorerApp mounts Win11 File Explorer shell for this-pc and explorer manifests', () => {
  const manifest = registryMod.getManifestById('this-pc');
  assert.equal(manifest?.runtime, 'builtin');
  assert.equal(manifest?.window.seamlessTitlebar, true);

  const makeStubEl = () => {
    const el = {
      innerHTML: '',
      textContent: '',
      value: '',
      hidden: false,
      disabled: false,
      dataset: {},
      style: { setProperty() {}, removeProperty() {} },
      classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
      addEventListener() {},
      removeEventListener() {},
      setAttribute() {},
      removeAttribute() {},
      getAttribute: () => null,
      appendChild() {},
      insertBefore() {},
      remove() {},
      focus() {},
      select() {},
      getBoundingClientRect: () => ({ left: 0, top: 0, right: 800, bottom: 600, width: 800, height: 600 }),
      querySelector: () => null,
      querySelectorAll: () => [],
      closest: () => null,
    };
    return el;
  };
  const shellStub = makeStubEl();
  const slotMap = new Map();
  shellStub.listeners = new Map();
  shellStub.addEventListener = (type, fn) => {
    shellStub.listeners.set(type, fn);
  };
  shellStub.querySelector = (sel) => {
    if (!slotMap.has(sel)) {
      const el = makeStubEl();
      el.querySelector = () => makeStubEl();
      slotMap.set(sel, el);
    }
    return slotMap.get(sel);
  };
  const prevWindow = globalThis.window;
  if (!globalThis.window) {
    globalThis.window = {
      addEventListener() {},
      removeEventListener() {},
      setTimeout: globalThis.setTimeout,
      clearTimeout: globalThis.clearTimeout,
      innerWidth: 1280,
      innerHeight: 800,
    };
  }
  const prevDocument = globalThis.document;
  if (!globalThis.document) {
    globalThis.document = {
      addEventListener() {},
      removeEventListener() {},
      createElement: () => makeStubEl(),
      body: makeStubEl(),
      activeElement: null,
    };
  }

  const container = {
    innerHTML: '',
    listeners: new Map(),
    addEventListener(type, fn) {
      this.listeners.set(type, fn);
    },
    removeEventListener(type) {
      this.listeners.delete(type);
    },
    querySelector(sel) {
      return sel === '[data-exp-shell]' ? shellStub : makeStubEl();
    },
    querySelectorAll() {
      return [];
    },
    closest() {
      return null;
    },
  };

  const storageSvc = virtualStorageMod.createVirtualStorageService({
    resources: {
      pid: 0,
      assertLive: () => {},
      manage: () => () => {},
      observeGuest: () => () => {},
    },
    getDesktopShortcuts: () => [],
  });

  const lifecycle = appsIndexMod.mountAppInstance({
    pid: 1099,
    wid: 99,
    instanceId: 'inst-1099',
    appId: 'this-pc',
    manifest,
    container,
    resources: {
      pid: 1099,
      assertLive: () => {},
      manage: () => () => {},
      observeGuest: () => () => {},
    },
    shell: {
      getTheme: () => 'dark',
      getVirtualStorage: () => storageSvc,
      getVirtualHardware: () => ({
        storage: { activePct: 0, rateHistory: [], readKb: 0, writeKb: 0, probe: null },
      }),
      getMachineName: () => exhvConfigMod.EXHYPERV_HOST_CONFIG.machineName,
      setWindowTitle: () => {},
      closeWindow: () => {},
    },
  });

  assert.ok(container.innerHTML.includes('w11-exp-shell'));
  assert.ok(container.innerHTML.includes('w11-exp-navbar'));
  assert.ok(container.innerHTML.includes('w11-exp-cmdbar'));
  assert.ok(container.innerHTML.includes('w11-exp-navpane'));

  // Navigate via sidebar to 此电脑 (this-pc) to verify Devices & Drives view
  const clickFn = shellStub.listeners.get('click') || container.listeners.get('click');
  clickFn?.({
    target: { closest: (sel) => (sel === '[data-exp-nav]' ? { dataset: { expNav: 'this-pc' } } : null) },
  });
  const renderedHtml = [container.innerHTML, ...Array.from(slotMap.values(), (el) => el.innerHTML)].join('\n');
  assert.ok(renderedHtml.includes('设备和驱动器'));
  assert.ok(renderedHtml.includes('本地磁盘 (C:)'));
  assert.ok(!renderedHtml.includes('蝴蝶泉边'));
  assert.ok(!renderedHtml.includes('练习题'));

  lifecycle.destroy?.();
  if (!prevWindow) delete globalThis.window;
  else globalThis.window = prevWindow;
  if (!prevDocument) delete globalThis.document;
  else globalThis.document = prevDocument;
});

test('win11-fs-skeleton provides rich multi-level Windows 11 C: folder tree', () => {
  const nodes = win11FsSkeletonMod.createWin11FsNodes();
  const cDrive = nodes['drive-c'];
  assert.ok(cDrive, 'drive-c node must exist');
  const cChildNames = new Set((cDrive.children ?? []).map((id) => nodes[id]?.name));
  for (const expected of ['Windows', 'Program Files', 'ProgramData', 'Users']) {
    assert.ok(cChildNames.has(expected), `C:\\ should include ${expected}`);
  }

  const allNames = new Set(Object.values(nodes).map((n) => n.name));
  for (const deepExpected of ['System32', 'WinSxS']) {
    assert.ok(allNames.has(deepExpected), `C: skeleton should include ${deepExpected}`);
  }

  // Verify parent/child linkage integrity for real hierarchy nodes (excluding virtual shortcut roots like home/gallery/libraries)
  const virtualRoots = new Set(['home', 'gallery', 'libraries']);
  for (const node of Object.values(nodes)) {
    if (virtualRoots.has(node.id)) continue;
    for (const childId of node.children ?? []) {
      assert.ok(nodes[childId], `Missing child node ${childId} under ${node.id}`);
      assert.equal(nodes[childId].parentId, node.id);
    }
  }
});

test('mergeWin11SkeletonText merges gzipped Explorer c-skeleton.txt.gz cleanly', async () => {
  const { gunzipSync } = await import('node:zlib');
  const gzBuf = await readFile(path.join(websiteRoot, 'public', 'win11', 'explorer', 'c-skeleton.txt.gz'));
  const rawText = gunzipSync(gzBuf).toString('utf8');

  const nodes = win11FsSkeletonMod.createWin11FsNodes();
  const added = win11FsSkeletonMod.mergeWin11SkeletonText(nodes, rawText);
  assert.ok(added > 250000, `Expected > 250000 merged dir+file entries, got ${added}`);
  assert.ok(nodes['u-admin'], 'Existing sanitized Users\\Administrator node must be preserved');
  assert.ok((nodes['c-windows']?.children?.length ?? 0) > 20, 'Windows folder should have full subdirs');

  // Lazily hydrate System32 files and verify realistic file count + icons
  const sys32Id = (nodes['c-windows']?.children ?? []).find((cid) => nodes[cid]?.name === 'System32');
  assert.ok(sys32Id, 'System32 node must exist under Windows');
  const hydrated = win11FsSkeletonMod.hydrateWin11FolderFiles(nodes, sys32Id);
  assert.ok(hydrated > 4000, `Expected > 4000 System32 files hydrated, got ${hydrated}`);
  assert.ok((nodes[sys32Id]?.children?.length ?? 0) > 4500, 'System32 should have 4500+ total items');
  assert.equal(win11FsSkeletonMod.hydrateWin11FolderFiles(nodes, sys32Id), 0);

  // Verify idempotency when merged a second time
  const addedSecond = win11FsSkeletonMod.mergeWin11SkeletonText(nodes, rawText);
  assert.equal(addedSecond, 0);
});

test('console-wire resolves host cursor CSS strings and safely guards oversize or hidden pointers', async () => {
  const wire = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));
  assert.equal(wire.resolveRemoteCursorStyle(null), null);
  assert.equal(wire.resolveRemoteCursorStyle({ type: 'cursor', visible: false }), null);
  assert.equal(
    wire.resolveRemoteCursorStyle({ type: 'cursor', visible: true, width: 32, height: 32, hotX: 40, hotY: -3, png: 'AQI=' }),
    'url("data:image/png;base64,AQI=") 31 0, default',
  );
  assert.equal(
    await wire.resolveRemoteCursorStyle({ type: 'cursor', visible: true, width: 192, height: 192, hotX: 10, hotY: 10, png: 'AQI=' }),
    'default',
  );
  assert.equal(wire.hostDisplayScalePercent(1), 100);
  assert.equal(wire.hostDisplayScalePercent(1.5), 150);
  assert.equal(wire.hostDisplayScalePercent(2.25), 225);
  assert.equal(wire.hostDisplayScalePercent(4), 300);
  assert.equal(wire.resolveEnhancedDesktopScale(0, 1280, 2), 125);
  assert.equal(wire.resolveEnhancedDesktopScale(0, 1920, 2), 200);
  assert.equal(wire.resolveEnhancedDesktopScale(175, 1280, 2), 175);
  assert.equal(wire.resolveEnhancedDesktopScale(600, 1280, 1), 500);
  assert.deepEqual(wire.computeAutoViewportResolution(960, 540, 2), { width: 1920, height: 1080 });
  assert.deepEqual(wire.computeAutoViewportResolution(1280, 720, 1.5), { width: 1920, height: 1080 });
  assert.deepEqual(wire.computeExactSurfaceCssDimensions(1920, 1080, 960, 540, 2), { width: 960, height: 540, crisp: true });
  const hiDpiCursor = wire.computeNormalizedCursorMetrics(64, 64, 10, 6, 2, 200);
  assert.equal(hiDpiCursor.dipWidth, 32);
  assert.equal(hiDpiCursor.dipHotX, 5);
  assert.equal(hiDpiCursor.dipHotY, 3);
  assert.equal(
    wire.resolveRemoteCursorStyle(
      { type: 'cursor', visible: true, width: 64, height: 64, hotX: 10, hotY: 6, png: 'AQI=' },
      { devicePixelRatio: 2, guestScale: 200 },
    ),
    'image-set(url("data:image/png;base64,AQI=") 2x) 5 3, default',
  );
});

test('console-wire decodes H.264 type-3 packets, swaps unaligned BGRA fast, and selects optimal encodings', async () => {
  const wire = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));

  // 1. Packet type 3 parsing + SPS codec extraction
  const annexB = new Uint8Array([0x00, 0x00, 0x00, 0x01, 0x67, 0x4d, 0x40, 0x1f, 0x00, 0x00, 0x00, 0x01, 0x65, 0x88]);
  const h264Buf = new ArrayBuffer(34 + annexB.length);
  const h264Bytes = new Uint8Array(h264Buf);
  const h264View = new DataView(h264Buf);
  h264Bytes[0] = 0x45;
  h264Bytes[1] = 0x58;
  h264Bytes[2] = 3;
  h264Bytes[3] = 3; // keyFrame + hardware
  h264Bytes[4] = 0;
  h264View.setBigInt64(6, 77n, true);
  h264View.setBigInt64(14, 16667n, true);
  h264View.setUint16(22, 1920, true);
  h264View.setUint16(24, 1080, true);
  h264View.setUint32(26, 16667, true);
  h264Bytes.set(annexB, 34);

  const parsedH264 = wire.parseConsoleBinaryPacket(h264Buf);
  assert.equal(parsedH264?.kind, 'h264');
  assert.equal(parsedH264?.isKeyFrame, true);
  assert.equal(parsedH264?.isHardware, true);
  assert.equal(parsedH264?.sequence, 77);
  assert.equal(parsedH264?.timestampUs, 16667);
  assert.equal(parsedH264?.width, 1920);
  assert.equal(parsedH264?.height, 1080);
  assert.equal(wire.extractH264CodecFromAnnexB(parsedH264.payload), 'avc1.4d401f');
  assert.equal(wire.extractH264CodecFromAnnexB(new Uint8Array([0, 0, 1, 0x67, 0x42, 0xe0, 0x1e, 0])), 'avc1.42e01e');

  // 2. Fast 32-bit BGRA -> RGBA swap on unaligned offset-34 payload
  const bgraPacket = new Uint8Array(34 + 8);
  bgraPacket[0] = 0x45;
  bgraPacket[1] = 0x58;
  bgraPacket[2] = 1;
  bgraPacket[3] = 1;
  bgraPacket[4] = 0;
  const pv = new DataView(bgraPacket.buffer);
  pv.setBigInt64(6, 1n, true);
  pv.setBigInt64(14, 0n, true);
  pv.setUint16(22, 2, true);
  pv.setUint16(24, 1, true);
  pv.setUint16(30, 2, true);
  pv.setUint16(32, 1, true);
  bgraPacket.set([10, 20, 30, 0, 40, 50, 60, 128], 34); // BGRA -> RGBA with A=255
  const parsedBgra = wire.parseConsoleBinaryPacket(bgraPacket);
  assert.equal(parsedBgra.payload.byteOffset, 34);

  const rgbaOut = new Uint8ClampedArray(8);
  wire.swapBgraToRgba32(parsedBgra.payload, new Uint32Array(rgbaOut.buffer), 2, new Uint8Array(rgbaOut.buffer));
  assert.deepEqual(Array.from(rgbaOut), [30, 20, 10, 255, 60, 50, 40, 255]);

  // 3. Encoding auto-selection + backward compatibility with older server
  assert.equal(wire.isLoopbackHost('http://127.0.0.1:5191'), true);
  assert.equal(wire.isLoopbackHost('http://localhost:5191'), true);
  assert.equal(wire.isLoopbackHost('http://[::1]:5191'), true);
  assert.equal(wire.isLoopbackHost('https://192.168.1.50:5191'), false);

  assert.equal(wire.selectInitialConsoleEncoding({ serverUrl: 'http://127.0.0.1:5191', preference: 'auto', hasWebCodecs: true, hasDecompressionStream: true }), 'bgra');
  assert.equal(wire.selectInitialConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'bgra', hasWebCodecs: true, hasDecompressionStream: true }), 'bgra');
  // Without known server capabilities yet (could be old ExHyperV.Server.exe), remote starts safely on deflate
  assert.equal(wire.selectInitialConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', hasWebCodecs: true, hasDecompressionStream: true }), 'deflate');
  assert.equal(wire.selectInitialConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', serverSupportedEncodings: ['bgra', 'deflate', 'png', 'h264'], hasWebCodecs: true, hasDecompressionStream: true }), 'h264');

  assert.equal(wire.selectNegotiatedConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', capabilities: { supportedEncodings: ['bgra', 'deflate', 'png', 'h264'] }, hasWebCodecs: true, hasDecompressionStream: true }), 'h264');
  assert.equal(wire.selectNegotiatedConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', capabilities: { supportedEncodings: ['bgra', 'deflate', 'png', 'h264'] }, hasWebCodecs: false, hasDecompressionStream: true }), 'deflate');
  assert.equal(wire.selectNegotiatedConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', capabilities: { supportedEncodings: ['bgra', 'deflate', 'png', 'h264'] }, hasWebCodecs: false, hasDecompressionStream: false }), 'png');
  assert.equal(wire.selectNegotiatedConsoleEncoding({ serverUrl: 'https://192.168.1.50:5191', preference: 'auto', capabilities: {}, hasWebCodecs: true, hasDecompressionStream: true }), 'deflate');

  // 4. DPR physical scaling
  assert.deepEqual(wire.computeScaledSurfaceCssDimensions(1920, 1080, 'physical', 2), { width: 960, height: 540, crisp: true });
  assert.deepEqual(wire.computeScaledSurfaceCssDimensions(1024, 768, '200%', 2), { width: 2048, height: 1536, crisp: true });
});

test('createConsoleRenderer coalesces BGRA frames non-blockingly and handles WebCodecs H.264 + fallback', async () => {
  const wire = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));
  const prevImageData = globalThis.ImageData;
  const prevVideoDecoder = globalThis.VideoDecoder;
  const prevEncodedChunk = globalThis.EncodedVideoChunk;

  try {
    globalThis.ImageData = class MockImageData {
      constructor(a, b, c) {
        if (a instanceof Uint8ClampedArray) {
          this.data = a;
          this.width = b;
          this.height = c;
        } else {
          this.width = a;
          this.height = b;
          this.data = new Uint8ClampedArray(a * b * 4);
        }
      }
    };

    const scheduledCallbacks = [];
    const putCalls = [];
    const drawImageCalls = [];
    const fakeCtx = {
      putImageData(imgData, x, y) {
        putCalls.push({ x, y, width: imgData.width, height: imgData.height, firstRgba: Array.from(imgData.data.slice(0, 4)) });
      },
      drawImage(img, x, y, w, h) {
        drawImageCalls.push({ id: img.id, x, y, w, h });
      },
      clearRect() {}
    };
    const fakeCanvas = { width: 0, height: 0, getContext: () => fakeCtx };

    const decoderEvents = { configured: [], decoded: [], closedCount: 0 };
    let decoderCallbacks = null;
    globalThis.EncodedVideoChunk = class MockEncodedVideoChunk {
      constructor(init) {
        Object.assign(this, init);
      }
    };
    globalThis.VideoDecoder = class MockVideoDecoder {
      constructor(cb) {
        decoderCallbacks = cb;
        this.state = 'configured';
      }
      configure(cfg) {
        decoderEvents.configured.push(cfg);
      }
      decode(chunk) {
        decoderEvents.decoded.push(chunk);
      }
      close() {
        this.state = 'closed';
        decoderEvents.closedCount++;
      }
    };

    const codecErrors = [];
    const renderer = wire.createConsoleRenderer(fakeCanvas, {
      scheduleFrame: (fn) => {
        scheduledCallbacks.push(fn);
        return scheduledCallbacks.length;
      },
      cancelFrame: () => {},
      onCodecError: (codec, err) => codecErrors.push({ codec, err })
    });

    // Enqueue partial BGRA then superseded by fullFrame BGRA before rAF runs
    renderer.enqueueVideo({
      kind: 'video',
      encoding: 'bgra',
      fullFrame: false,
      width: 4,
      height: 4,
      rect: { x: 0, y: 0, width: 1, height: 1 },
      payload: new Uint8Array([1, 2, 3, 255])
    });
    renderer.enqueueVideo({
      kind: 'video',
      encoding: 'bgra',
      fullFrame: true,
      width: 4,
      height: 4,
      rect: { x: 0, y: 0, width: 4, height: 4 },
      payload: new Uint8Array(4 * 4 * 4).fill(9)
    });
    // Contained dirty rect followed by covering dirty rect
    renderer.enqueueVideo({
      kind: 'video',
      encoding: 'bgra',
      fullFrame: false,
      width: 4,
      height: 4,
      rect: { x: 1, y: 1, width: 1, height: 1 },
      payload: new Uint8Array([10, 20, 30, 255])
    });
    renderer.enqueueVideo({
      kind: 'video',
      encoding: 'bgra',
      fullFrame: false,
      width: 4,
      height: 4,
      rect: { x: 0, y: 0, width: 2, height: 2 },
      payload: new Uint8Array([11, 22, 33, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255])
    });

    assert.equal(putCalls.length, 0, 'enqueueVideo must defer painting to rAF');
    scheduledCallbacks.shift()();
    assert.equal(putCalls.length, 2, 'only latest fullFrame + covering dirty rect should be drawn');
    assert.deepEqual(putCalls[0], { x: 0, y: 0, width: 4, height: 4, firstRgba: [9, 9, 9, 255] });
    assert.deepEqual(putCalls[1], { x: 0, y: 0, width: 2, height: 2, firstRgba: [33, 22, 11, 255] });

    // A delta before the keyframe is skipped. The keyframe configures VideoDecoder and outputs frames.
    renderer.enqueueVideo({
      kind: 'h264',
      isKeyFrame: false,
      width: 128,
      height: 128,
      timestampUs: 1000,
      payload: new Uint8Array([0, 0, 0, 1, 0x41, 1])
    });
    assert.equal(decoderEvents.configured.length, 0);

    renderer.enqueueVideo({
      kind: 'h264',
      isKeyFrame: true,
      width: 128,
      height: 128,
      timestampUs: 2000,
      payload: new Uint8Array([0, 0, 0, 1, 0x67, 0x42, 0xe0, 0x1e, 0, 0, 0, 1, 0x65, 1])
    });
    assert.equal(decoderEvents.configured[0].codec, 'avc1.42e01e');
    assert.equal(decoderEvents.decoded.length, 1);

    // Emit two decoded VideoFrames before rAF + 1 idle lossless BGRA compensation frame after
    const closedFrames = [];
    decoderCallbacks.output({ id: 'f1', displayWidth: 128, displayHeight: 128, close: () => closedFrames.push('f1') });
    decoderCallbacks.output({ id: 'f2', displayWidth: 128, displayHeight: 128, close: () => closedFrames.push('f2') });
    assert.deepEqual(closedFrames, ['f1'], 'superseded H.264 VideoFrame must close immediately');

    renderer.enqueueVideo({
      kind: 'video',
      encoding: 'bgra',
      fullFrame: false,
      width: 128,
      height: 128,
      rect: { x: 8, y: 8, width: 1, height: 1 },
      payload: new Uint8Array([5, 6, 7, 255])
    });

    putCalls.length = 0;
    scheduledCallbacks.shift()();
    assert.deepEqual(drawImageCalls, [{ id: 'f2', x: 0, y: 0, w: 128, h: 128 }]);
    assert.deepEqual(closedFrames, ['f1', 'f2']);
    assert.equal(putCalls.length, 1);
    assert.deepEqual(putCalls[0].firstRgba, [7, 6, 5, 255]);

    // Codec error triggers fallback callback cleanly
    decoderCallbacks.error(new Error('decode failed'));
    assert.equal(codecErrors.length, 1);
    assert.equal(codecErrors[0].codec, 'h264');
    renderer.destroy();
  } finally {
    globalThis.ImageData = prevImageData;
    globalThis.VideoDecoder = prevVideoDecoder;
    globalThis.EncodedVideoChunk = prevEncodedChunk;
  }
});

test('console-wire encodes and decodes UTF-16LE clipboard text and Type 3 PCM audio input packets', async () => {
  const wire = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));
  const msg = wire.encodeClipboardTextMessage('Hello\n世界!');
  assert.equal(msg.type, 'clipboard');
  assert.equal(msg.formats.length, 1);
  assert.equal(msg.formats[0].id, 13);
  assert.equal(msg.formats[0].name, null);
  const rawClip = Buffer.from(msg.formats[0].data, 'base64');
  assert.equal(rawClip.length % 2, 0);
  assert.equal(rawClip[rawClip.length - 1], 0);
  assert.equal(rawClip[rawClip.length - 2], 0);
  assert.equal(wire.decodeClipboardTextMessage(msg), 'Hello\n世界!');
  assert.equal(wire.decodeClipboardTextMessage({ formats: [{ id: 8, data: 'AA==' }] }), null);

  const s16Packet = wire.encodeConsoleAudioInputPacket(
    { sampleRate: 48000, channels: 2, sampleFormat: 'Signed16LittleEndian' },
    [new Float32Array(441).fill(0.5)],
    44100,
    123456n,
  );
  assert.ok(s16Packet instanceof Uint8Array);
  assert.equal(s16Packet[0], 0x45);
  assert.equal(s16Packet[1], 0x58);
  assert.equal(s16Packet[2], 3);
  assert.equal(s16Packet[3], 0);
  assert.equal(s16Packet[4], 1);
  assert.equal(s16Packet[5], 2);
  const s16View = new DataView(s16Packet.buffer, s16Packet.byteOffset, s16Packet.byteLength);
  assert.equal(s16View.getInt32(6, true), 48000);
  assert.equal(s16View.getBigInt64(10, true), 123456n);
  assert.equal((s16Packet.length - 18) % 4, 0);

  const f32Packet = wire.encodeConsoleAudioInputPacket(
    { sampleRate: 44100, channels: 1, sampleFormat: 'Float32LittleEndian' },
    [new Float32Array([0.25, -0.25]), new Float32Array([0.25, -0.25])],
    44100,
    0n,
  );
  assert.ok(f32Packet instanceof Uint8Array);
  assert.equal(f32Packet[4], 2);
  assert.equal(f32Packet[5], 1);
  assert.equal(f32Packet.length, 18 + 8);
});

test('console v2 reconstructs moves from the displayed base and rejects malformed or mandatory extensions', async () => {
  const wire = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/console-wire.js'));
  const packet = (sequence, full, dirty, moves) => {
    const header = 40 + dirty.length * 8 + moves.length * 12;
    const bytes = new Uint8Array(header + dirty.reduce((n, r) => n + r.values.length * 4, 0));
    const v = new DataView(bytes.buffer);
    bytes.set([69, 88, 4, Number(full), 0, 2]);
    v.setUint32(6, bytes.length, true);
    v.setBigInt64(10, BigInt(sequence), true);
    v.setBigInt64(18, BigInt(sequence - 1), true);
    v.setUint16(26, 5, true); v.setUint16(28, 1, true);
    v.setUint16(30, dirty.length, true); v.setUint16(32, moves.length, true); v.setUint32(34, header, true);
    let meta = 40, data = header;
    function fields(numbers) { for (const value of numbers) { v.setUint16(meta, value, true); meta += 2; } }
    for (const r of dirty) {
      fields([r.x, 0, r.values.length, 1]);
      for (const b of r.values) { bytes.set([b, b, b, 255], data); data += 4; }
    }
    for (const [from, to, width] of moves) fields([from, 0, to, 0, width, 1]);
    return bytes;
  };
  const pixels = new Uint8Array(5);
  const context = {
    putImageData(image, x, y, sx = 0, sy = 0, width = image.width) {
      for (let i = sx; i < sx + width; i++) pixels[x + i] = image.data[i * 4];
    },
    getImageData() { return { width: 5, data: Uint8Array.from([...pixels].flatMap(v => [v, v, v, 255])) }; }
  };
  let refreshed = 0;
  const displayed = [];
  const renderer = wire.createConsoleRenderer({ getContext: () => context }, {
    onDisplayed: n => displayed.push(n), onNeedKeyFrame: () => refreshed++
  });
  const full = packet(1, true, [{ x: 0, values: [1, 2, 3, 4, 5] }], []);
  const delta = packet(2, false, [{ x: 0, values: [9] }, { x: 4, values: [8] }], [[2, 1, 2], [1, 3, 1]]);
  assert.equal(wire.parseConsoleBinaryPacket(full), null);
  renderer.enqueueVideo(wire.parseConsoleBinaryPacket(full, 2));
  renderer.enqueueVideo(wire.parseConsoleBinaryPacket(delta, 2));
  assert.deepEqual([...pixels], [9, 3, 4, 2, 8]);
  assert.deepEqual(displayed, [1, 2]);
  renderer.enqueueVideo(wire.parseConsoleBinaryPacket(packet(5, false, [], []), 2));
  assert.equal(refreshed, 1);
  for (const offset of [3, 4, 5, 6, 30, 32, 34, 38, 40, 56]) {
    const bad = delta.slice(); bad[offset] = 255;
    assert.equal(wire.parseConsoleBinaryPacket(bad, 2), null, 'field at ' + offset);
  }
  assert.equal(wire.parseConsoleBinaryPacket(delta.subarray(0, -1), 2), null);

  // When drawImage + OffscreenCanvas exist, region moves blit on GPU scratch canvas without getImageData readback.
  const prevOffscreen = globalThis.OffscreenCanvas;
  try {
    const drawOps = [];
    let readbackCount = 0;
    const scratchCtx = {
      drawImage(...args) { drawOps.push(['scratch', ...args]); }
    };
    globalThis.OffscreenCanvas = class {
      constructor(w, h) { this.width = w; this.height = h; }
      getContext() { return scratchCtx; }
    };
    const gpuCanvas = {
      width: 5,
      height: 1,
      getContext: () => ({
        putImageData() {},
        getImageData() { readbackCount++; return { width: 5, data: new Uint8ClampedArray(20) }; },
        drawImage(...args) { drawOps.push(['main', ...args]); }
      })
    };
    const gpuRenderer = wire.createConsoleRenderer(gpuCanvas);
    gpuRenderer.enqueueVideo(wire.parseConsoleBinaryPacket(full, 2));
    gpuRenderer.enqueueVideo(wire.parseConsoleBinaryPacket(delta, 2));
    assert.equal(readbackCount, 0);
    assert.equal(drawOps.filter(([target]) => target === 'scratch').length, 1);
    assert.equal(drawOps.filter(([target]) => target === 'main').length, 2);
    gpuRenderer.destroy();
  } finally {
    globalThis.OffscreenCanvas = prevOffscreen;
  }
});

test('console client negotiates scoped v2 and preserves requested rights when connecting to v1', async () => {
  const { requestConsoleConnection } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/server-adapter.js'));
  const issued = [];
  const client = {
    serverInfo: { authenticationMode: 'password' },
    issueWsTicket: async scope => { issued.push(scope); return { ticket: 'test', serverUrl: 'https://server.test' }; },
    consoleBackends: async () => ({ backends: [{ backendId: 'RdpBasic', rights: ['Watch', 'Control'] }] })
  };
  assert.equal((await requestConsoleConnection(client, 'vm', 'basic')).protocol, 1);
  assert.deepEqual(issued, [{}]);
  await assert.rejects(requestConsoleConnection(client, 'vm', 'basic', true));
  await assert.rejects(requestConsoleConnection(client, 'vm', 'external'));
  assert.equal(issued.length, 1);
  client.serverInfo.consoleProtocolVersions = [1, 2];
  assert.equal((await requestConsoleConnection(client, 'vm', 'basic', true)).protocol, 2);
  assert.deepEqual(issued[1], { vmId: 'vm', backendId: 'RdpBasic', channel: 'console', requestedRights: ['Watch'] });
  assert.deepEqual((await requestConsoleConnection(client, 'vm', 'basic', false, ['Watch'])).rights, ['Watch']);
  client.issueWsTicket = async () => { throw Error('denied'); };
  await assert.rejects(requestConsoleConnection(client, 'vm', 'basic'), /denied/);
});

test('console controller resets frame dimensions across Basic to Enhanced switch and blocks pre-first-frame guest inputs', async () => {
  const {
    createConsoleController,
    hasSessionFrame,
    isSessionDisplayReady,
    resetSessionStreamState
  } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-console.js'));

  const unitSession = { liveMode: true, connState: 'connected', liveStreamActive: true, frameWidth: 1024, frameHeight: 768 };
  assert.equal(isSessionDisplayReady(unitSession), true);
  resetSessionStreamState(unitSession);
  assert.equal(unitSession.frameWidth, 0);
  assert.equal(unitSession.frameHeight, 0);
  assert.equal(unitSession.liveStreamActive, false);
  unitSession.connState = 'connected';
  unitSession.liveStreamActive = true;
  assert.equal(hasSessionFrame(unitSession), false);
  assert.equal(isSessionDisplayReady(unitSession), false);
  assert.equal(isSessionDisplayReady({ liveMode: false, vm: { serverMode: 'demo' }, connState: 'connected', liveStreamActive: true, frameWidth: 0, frameHeight: 0 }), true);

  const prevDocument = globalThis.document;
  const prevWindow = globalThis.window;
  const prevWebSocket = globalThis.WebSocket;
  const prevVideoDecoder = globalThis.VideoDecoder;
  const prevEncodedVideoChunk = globalThis.EncodedVideoChunk;
  const prevRaf = globalThis.requestAnimationFrame;
  const prevCancelRaf = globalThis.cancelAnimationFrame;

  const elements = new Map();
  const docListeners = new Map();
  const winListeners = new Map();
  const sockets = [];
  let rafSeq = 0;

  function makeClassList() {
    const set = new Set();
    return {
      toggle(name, force) { if (force === undefined) { if (set.has(name)) set.delete(name); else set.add(name); } else if (force) set.add(name); else set.delete(name); },
      add(name) { set.add(name); },
      remove(name) { set.delete(name); },
      contains(name) { return set.has(name); }
    };
  }

  function makeElement(id = '') {
    const listeners = new Map();
    const attrs = new Map();
    const el = {
      id,
      hidden: false,
      disabled: false,
      style: { setProperty() {} },
      dataset: {},
      textContent: '',
      innerHTML: '',
      value: '',
      classList: makeClassList(),
      parentElement: { hidden: false },
      addEventListener(type, fn) {
        if (!listeners.has(type)) listeners.set(type, []);
        listeners.get(type).push(fn);
      },
      dispatch(type, event = {}) {
        const ev = { target: el, preventDefault() {}, stopPropagation() {}, ...event };
        for (const fn of listeners.get(type) || []) fn(ev);
      },
      click() { this.dispatch('click'); },
      focus() {},
      hasAttribute(name) { return attrs.has(name); },
      setAttribute(name, val) { attrs.set(name, String(val)); },
      getAttribute(name) { return attrs.get(name) ?? null; },
      closest() { return null; },
      replaceChildren() {},
      getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
      querySelector() { return makeElement(`${id}:child`); },
      querySelectorAll() { return []; }
    };
    if (id === 'consoleLiveCanvas') {
      el.width = 0;
      el.height = 0;
      el.getContext = () => ({
        createImageData: (w, h) => ({ data: new Uint8ClampedArray(w * h * 4) }),
        putImageData(_img) { el.width = el.width || 1024; },
        clearRect() {}
      });
    }
    return el;
  }

  function elById(id) {
    if (!elements.has(id)) elements.set(id, makeElement(id));
    return elements.get(id);
  }

  const basicModeItem = makeElement('mode-basic');
  basicModeItem.setAttribute('data-console-session', 'basic');
  const enhancedModeItem = makeElement('mode-enhanced');
  enhancedModeItem.setAttribute('data-console-session', 'enhanced');
  elById('consoleModeFlyout').querySelectorAll = (sel) => (sel === '[data-console-session]' ? [basicModeItem, enhancedModeItem] : []);

  class MockWebSocket {
    static OPEN = 1;
    static CLOSED = 3;
    constructor(url) {
      this.url = url;
      this.readyState = MockWebSocket.OPEN;
      this.bufferedAmount = 0;
      this.sent = [];
      this._listeners = new Map();
      sockets.push(this);
    }
    addEventListener(type, fn) {
      if (!this._listeners.has(type)) this._listeners.set(type, []);
      this._listeners.get(type).push(fn);
    }
    removeEventListener(type, fn) {
      const list = this._listeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    }
    send(data) { this.sent.push(JSON.parse(String(data))); }
    close() {
      this.readyState = MockWebSocket.CLOSED;
      for (const fn of this._listeners.get('close') || []) fn({});
    }
    emitJson(obj) { this.onmessage?.({ data: JSON.stringify(obj) }); }
    emitFrame(width, height, seq) {
      const buf = new ArrayBuffer(34 + width * height * 4);
      const view = new DataView(buf);
      const u8 = new Uint8Array(buf);
      u8[0] = 0x45; u8[1] = 0x58; u8[2] = 1; u8[3] = 1; u8[4] = 0; u8[5] = 0;
      view.setBigInt64(6, BigInt(seq), true);
      view.setBigInt64(14, 0n, true);
      view.setUint16(22, width, true);
      view.setUint16(24, height, true);
      view.setUint16(30, width, true);
      view.setUint16(32, height, true);
      this.onmessage?.({ data: buf });
    }
  }

  globalThis.document = {
    getElementById: elById,
    addEventListener(type, fn) {
      if (!docListeners.has(type)) docListeners.set(type, []);
      docListeners.get(type).push(fn);
    }
  };
  globalThis.window = {
    devicePixelRatio: 1,
    innerWidth: 1920,
    innerHeight: 1080,
    addEventListener(type, fn) {
      if (!winListeners.has(type)) winListeners.set(type, []);
      winListeners.get(type).push(fn);
    }
  };
  globalThis.WebSocket = MockWebSocket;
  globalThis.requestAnimationFrame = () => ++rafSeq;
  globalThis.cancelAnimationFrame = () => {};

  const dispatchDoc = (type, ev) => {
    for (const fn of docListeners.get(type) || []) fn({ preventDefault() {}, ...ev });
  };

  let controller;
  try {
    controller = createConsoleController({
      getVm: () => ({ id: 'vm-1', name: 'Win11', running: true, generation: 2, mode: 'basic', serverMode: 'live', serverUrl: 'http://127.0.0.1:5191' }),
      getAllVms: () => [],
      getAdvSettings: () => ({ consoleSupport: true }),
      getServerConnection: async (_vm, mode) => ({
        mode: 'live',
        serverUrl: 'http://127.0.0.1:5191',
        backendId: mode === 'enhanced' ? 'RdpEnhanced' : 'RdpBasic',
        protocol: 1
      })
    });

    controller.open();
    await new Promise((r) => setTimeout(r, 0));
    assert.equal(sockets.length, 1);

    const basicWs = sockets[0];
    basicWs.emitJson({ type: 'state', state: 'Connected' });
    basicWs.emitFrame(1024, 768, 1);

    const surface = elById('consoleScreenSurface');
    const cadBtn = elById('consoleCadBtn');
    const shotBtn = elById('consoleShotBtn');
    const emptyState = elById('consoleEmptyState');
    const emptyTitle = elById('consoleEmptyTitle');
    const liveCanvas = elById('consoleLiveCanvas');

    surface.dispatch('mousedown', { button: 0, clientX: 500, clientY: 300 });
    dispatchDoc('keydown', { code: 'Space', key: ' ' });
    assert.ok(basicWs.sent.some((m) => m.type === 'pointer' && m.down === true));
    assert.ok(basicWs.sent.some((m) => m.type === 'key' && m.down === true));

    // Switch Basic -> Enhanced: old frame dimensions must reset and pre-first-frame inputs must stay gated.
    enhancedModeItem.click();
    await new Promise((r) => setTimeout(r, 0));
    assert.equal(sockets.length, 2);
    const enhancedWs = sockets[1];
    assert.match(enhancedWs.url, /backend=RdpEnhanced/);

    enhancedWs.emitJson({ type: 'state', state: 'Connected' });
    assert.equal(emptyState.hidden, false);
    assert.equal(emptyTitle.textContent, '正在连接…');
    assert.equal(liveCanvas.hidden, true);
    assert.equal(cadBtn.disabled, true);
    assert.equal(shotBtn.disabled, true);

    surface.dispatch('mousedown', { button: 0, clientX: 600, clientY: 400 });
    surface.dispatch('mouseup', { button: 0, clientX: 600, clientY: 400 });
    surface.dispatch('wheel', { deltaX: 0, deltaY: -120, clientX: 600, clientY: 400 });
    cadBtn.click();
    dispatchDoc('keydown', { code: 'Space', key: ' ' });
    dispatchDoc('keyup', { code: 'Space', key: ' ' });
    dispatchDoc('keydown', { code: 'Pause', key: 'Pause' });
    const rejectedCandidates = enhancedWs.sent.filter((m) => ['pointer', 'click', 'key', 'keys', 'pause'].includes(m.type));
    assert.deepEqual(rejectedCandidates, []);

    // Once the first Enhanced video frame (1280x720) arrives, the canvas and inputs become active.
    enhancedWs.emitFrame(1280, 720, 1);
    assert.equal(emptyState.hidden, true);
    assert.equal(liveCanvas.hidden, false);
    assert.equal(cadBtn.disabled, false);
    assert.equal(shotBtn.disabled, false);

    surface.dispatch('mousedown', { button: 0, clientX: 1100, clientY: 500 });
    dispatchDoc('keydown', { code: 'Space', key: ' ' });
    cadBtn.click();
    const afterFrame = enhancedWs.sent.filter((m) => ['pointer', 'key', 'keys'].includes(m.type));
    assert.equal(afterFrame[0].type, 'pointer');
    assert.equal(afterFrame[1].type, 'key');
    assert.equal(afterFrame[2].type, 'keys');
  } finally {
    controller?.close();
    globalThis.document = prevDocument;
    globalThis.window = prevWindow;
    globalThis.WebSocket = prevWebSocket;
    globalThis.requestAnimationFrame = prevRaf;
    globalThis.cancelAnimationFrame = prevCancelRaf;
  }
});

test('console controller defaults auto HiDPI, preserves H264 across idle deflate, and treats audio toggles as host switches', async () => {
  const { createConsoleController } = await viteServer.ssrLoadModule(path.join(exhypervWowRoot, 'scripts/ui-design-console.js'));
  const zlib = await import('node:zlib');

  const prevDocument = globalThis.document;
  const prevWindow = globalThis.window;
  const prevWebSocket = globalThis.WebSocket;
  const prevVideoDecoder = globalThis.VideoDecoder;
  const prevEncodedVideoChunk = globalThis.EncodedVideoChunk;
  const prevRaf = globalThis.requestAnimationFrame;
  const prevCancelRaf = globalThis.cancelAnimationFrame;

  const elements = new Map();
  const sockets = [];
  let rafSeq = 0;

  function makeClassList() {
    const set = new Set();
    return {
      toggle(name, force) { if (force === undefined) { if (set.has(name)) set.delete(name); else set.add(name); } else if (force) set.add(name); else set.delete(name); },
      add(name) { set.add(name); },
      remove(name) { set.delete(name); },
      contains(name) { return set.has(name); }
    };
  }

  function makeElement(id = '') {
    const listeners = new Map();
    const attrs = new Map();
    const el = {
      id,
      hidden: false,
      disabled: false,
      style: { setProperty() {} },
      dataset: {},
      textContent: '',
      innerHTML: '',
      value: '',
      title: '',
      classList: makeClassList(),
      parentElement: { hidden: false },
      addEventListener(type, fn) {
        if (!listeners.has(type)) listeners.set(type, []);
        listeners.get(type).push(fn);
      },
      dispatch(type, event = {}) {
        const ev = { target: el, preventDefault() {}, stopPropagation() {}, ...event };
        for (const fn of listeners.get(type) || []) fn(ev);
      },
      click() { this.dispatch('click'); },
      focus() {},
      hasAttribute(name) { return attrs.has(name); },
      setAttribute(name, val) { attrs.set(name, String(val)); },
      getAttribute(name) { return attrs.get(name) ?? null; },
      closest() { return null; },
      replaceChildren() {},
      getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
      querySelector() { return makeElement(`${id}:child`); },
      querySelectorAll() { return []; }
    };
    if (id === 'consoleLiveCanvas') {
      el.width = 0;
      el.height = 0;
      el.getContext = () => ({
        createImageData: (w, h) => ({ data: new Uint8ClampedArray(w * h * 4) }),
        putImageData() {},
        clearRect() {}
      });
    }
    return el;
  }

  function elById(id) {
    if (!elements.has(id)) elements.set(id, makeElement(id));
    return elements.get(id);
  }

  class MockWebSocket {
    static OPEN = 1;
    static CLOSED = 3;
    constructor(url) {
      this.url = url;
      this.readyState = MockWebSocket.OPEN;
      this.bufferedAmount = 0;
      this.sent = [];
      this._listeners = new Map();
      sockets.push(this);
    }
    addEventListener(type, fn) {
      if (!this._listeners.has(type)) this._listeners.set(type, []);
      this._listeners.get(type).push(fn);
    }
    removeEventListener(type, fn) {
      const list = this._listeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    }
    send(data) { this.sent.push(JSON.parse(String(data))); }
    close() {
      this.readyState = MockWebSocket.CLOSED;
      for (const fn of this._listeners.get('close') || []) fn({});
    }
    emitJson(obj) { this.onmessage?.({ data: JSON.stringify(obj) }); }
    emitDeflateFrame(width, height, seq) {
      const compressed = zlib.deflateRawSync(new Uint8Array(width * height * 4));
      const buf = new ArrayBuffer(34 + compressed.length);
      const view = new DataView(buf);
      const u8 = new Uint8Array(buf);
      u8[0] = 0x45; u8[1] = 0x58; u8[2] = 1; u8[3] = 1; u8[4] = 2; u8[5] = 0;
      view.setBigInt64(6, BigInt(seq), true);
      view.setBigInt64(14, 0n, true);
      view.setUint16(22, width, true);
      view.setUint16(24, height, true);
      view.setUint16(30, width, true);
      view.setUint16(32, height, true);
      u8.set(compressed, 34);
      this.onmessage?.({ data: buf });
    }
  }

  globalThis.document = { getElementById: elById, addEventListener() {} };
  globalThis.window = { devicePixelRatio: 1.5, innerWidth: 1920, innerHeight: 1080, addEventListener() {} };
  globalThis.WebSocket = MockWebSocket;
  globalThis.VideoDecoder = class {
    static async isConfigSupported() { return { supported: true }; }
    configure() {}
    decode() {}
    close() {}
  };
  globalThis.EncodedVideoChunk = class {};
  globalThis.requestAnimationFrame = () => ++rafSeq;
  globalThis.cancelAnimationFrame = () => {};

  let controller;
  try {
    controller = createConsoleController({
      getVm: () => ({ id: 'vm-1', name: 'Win11', running: true, generation: 2, mode: 'enhanced', serverMode: 'live', serverUrl: 'https://remote.example.test:5191' }),
      getAllVms: () => [],
      getAdvSettings: () => ({ consoleSupport: true, consoleAudioOutput: true, consoleAudioInput: true }),
      getServerConnection: async () => ({
        mode: 'live',
        serverUrl: 'https://remote.example.test:5191',
        backendId: 'RdpEnhanced',
        protocol: 1
      })
    });

    await new Promise((r) => setTimeout(r, 0));
    controller.open();
    await new Promise((r) => setTimeout(r, 0));
    assert.equal(sockets.length, 1);
    const ws = sockets[0];
    assert.match(ws.url, /width=1920/);
    assert.match(ws.url, /height=1080/);
    assert.match(ws.url, /desktopScale=150/);

    ws.emitJson({ type: 'state', state: 'Connected' });
    ws.emitJson({
      type: 'capabilities',
      supportedEncodings: ['h264', 'deflate', 'bgra', 'png'],
      activeEncoding: 'h264',
      audioOutputAvailable: false,
      audioInputAvailable: false
    });

    const audioBtn = elById('consoleAudioBtn');
    const micBtn = elById('consoleMicBtn');

    // Host audio output and microphone toggles remain usable even when guest audio channels are not currently open.
    assert.equal(audioBtn.disabled, false);
    assert.equal(audioBtn.classList.contains('is-checked'), false);
    assert.equal(micBtn.disabled, false);
    micBtn.click();
    assert.equal(micBtn.classList.contains('is-recording'), true);
    micBtn.click();
    assert.equal(micBtn.classList.contains('is-recording'), false);

    // 300ms idle lossless deflate compensation must not overwrite active H.264 indicator.
    ws.emitDeflateFrame(2, 2, 1);
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(controller.getActiveEncoding(), 'h264');
  } finally {
    controller?.close();
    globalThis.document = prevDocument;
    globalThis.window = prevWindow;
    globalThis.WebSocket = prevWebSocket;
    globalThis.VideoDecoder = prevVideoDecoder;
    globalThis.EncodedVideoChunk = prevEncodedVideoChunk;
    globalThis.requestAnimationFrame = prevRaf;
    globalThis.cancelAnimationFrame = prevCancelRaf;
  }
});

test('console mode menu honors Hyper-V EnhancedAvailable on Gen 1 and disables External without extension', async () => {
  const { createConsoleController } = await import('../../src/ExHyperV.WoW/scripts/ui-design-console.js');
  const prevDocument = globalThis.document;
  const prevWindow = globalThis.window;
  const elements = new Map();

  function makeEl(id) {
    const classes = new Set();
    const attrs = new Map();
    const listeners = new Map();
    const el = {
      id,
      hidden: false,
      disabled: false,
      title: '',
      textContent: '',
      innerHTML: '',
      style: { setProperty() {}, removeProperty() {} },
      dataset: {},
      classList: {
        add: (...names) => names.forEach((n) => classes.add(n)),
        remove: (...names) => names.forEach((n) => classes.delete(n)),
        toggle: (name, force) => {
          const on = force === undefined ? !classes.has(name) : Boolean(force);
          if (on) classes.add(name); else classes.delete(name);
          return on;
        },
        contains: (name) => classes.has(name)
      },
      addEventListener(type, fn) {
        if (!listeners.has(type)) listeners.set(type, []);
        listeners.get(type).push(fn);
      },
      setAttribute(name, val) { attrs.set(name, String(val)); },
      getAttribute(name) { return attrs.get(name) ?? null; },
      hasAttribute(name) { return attrs.has(name); },
      closest() { return null; },
      getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
      querySelector() { return null; },
      querySelectorAll() { return []; }
    };
    return el;
  }
  const elById = (id) => {
    if (!elements.has(id)) elements.set(id, makeEl(id));
    return elements.get(id);
  };

  const basicBtn = makeEl('mode-basic');
  basicBtn.setAttribute('data-console-session', 'basic');
  const enhancedBtn = makeEl('mode-enhanced');
  enhancedBtn.setAttribute('data-console-session', 'enhanced');
  const externalBtn = makeEl('mode-external');
  externalBtn.setAttribute('data-console-session', 'external');
  const enhancedRow = makeEl('row-enhanced');
  const externalRow = makeEl('row-external');
  const enhancedInfo = makeEl('info-enhanced');
  const externalInfo = makeEl('info-external');

  const modeFlyout = elById('consoleModeFlyout');
  modeFlyout.querySelectorAll = (sel) => (sel === '[data-console-session]' ? [basicBtn, enhancedBtn, externalBtn] : []);
  modeFlyout.querySelector = (sel) => ({
    '[data-console-session-row="enhanced"]': enhancedRow,
    '[data-console-session-row="external"]': externalRow,
    '[data-console-session-info="enhanced"]': enhancedInfo,
    '[data-console-session-info="external"]': externalInfo
  }[sel] ?? null);

  globalThis.document = { getElementById: elById, addEventListener() {} };
  globalThis.window = { devicePixelRatio: 1, innerWidth: 1280, innerHeight: 720, addEventListener() {} };

  let currentVm = { id: 'vm-gen1', name: 'Gen1', running: true, generation: 1, mode: 'basic', enhancedAvailable: true };
  let hostEnhanced = null;
  let controller;
  try {
    controller = createConsoleController({
      getVm: () => currentVm,
      getAllVms: () => [currentVm],
      getAdvSettings: () => ({ consoleSupport: true, enhancedAvailable: currentVm.enhancedAvailable }),
      getHostEnhancedSessionEnabled: () => hostEnhanced,
      isExternalExtensionAvailable: () => false
    });

    controller.open();
    assert.equal(enhancedBtn.disabled, false, 'Gen 1 VM must not be artificially blocked when EnhancedAvailable is true');
    assert.equal(enhancedInfo.hidden, true);
    assert.equal(externalBtn.disabled, true, 'External mode must be disabled when extension is absent');
    assert.equal(externalInfo.hidden, false);
    assert.equal(externalInfo.title, '需要先安装扩展');
    assert.equal(externalRow.classList.contains('has-info'), true);

    currentVm = { ...currentVm, enhancedAvailable: false };
    hostEnhanced = null;
    controller.open();
    assert.equal(enhancedBtn.disabled, true);
    assert.equal(enhancedInfo.hidden, false);
    assert.equal(enhancedInfo.title, '当前不可用');
    assert.equal(enhancedRow.classList.contains('has-info'), true);

    hostEnhanced = false;
    controller.open();
    assert.equal(enhancedInfo.title, '宿主机未开启增强会话模式');

    hostEnhanced = true;
    controller.open();
    assert.equal(enhancedInfo.title, '虚拟机未就绪或不支持');

    currentVm = { ...currentVm, running: false };
    controller.open();
    assert.equal(elById('consoleScaleBtn').disabled, true, 'Zoom must be disabled when VM is stopped');
    assert.equal(elById('consoleFpsBtn').disabled, true, 'FPS must be disabled when VM is stopped');
    assert.equal(elById('consoleFullscreenBtn').disabled, true, 'Fullscreen must be disabled when VM is stopped');
  } finally {
    controller?.close();
    globalThis.document = prevDocument;
    globalThis.window = prevWindow;
  }
});

test('console standby screen uses native Mica styling, concise verbs without filler hint, and re-evaluates VM state after enabling console', async () => {
  const { createConsoleController } = await import('../../src/ExHyperV.WoW/scripts/ui-design-console.js');
  const prevDocument = globalThis.document;
  const prevWindow = globalThis.window;
  const elements = new Map();

  function makeEl(id) {
    const classes = new Set();
    const attrs = new Map();
    const listeners = new Map();
    const el = {
      id,
      hidden: false,
      disabled: false,
      title: '',
      textContent: '',
      innerHTML: '',
      style: { setProperty() {}, removeProperty() {} },
      dataset: {},
      classList: {
        add: (...names) => names.forEach((n) => classes.add(n)),
        remove: (...names) => names.forEach((n) => classes.delete(n)),
        toggle: (name, force) => {
          const on = force === undefined ? !classes.has(name) : Boolean(force);
          if (on) classes.add(name); else classes.delete(name);
          return on;
        },
        contains: (name) => classes.has(name)
      },
      addEventListener(type, fn) {
        if (!listeners.has(type)) listeners.set(type, []);
        listeners.get(type).push(fn);
      },
      dispatch(type, ev = {}) {
        for (const fn of listeners.get(type) || []) fn({ target: el, preventDefault() {}, stopPropagation() {}, ...ev });
      },
      click() { this.dispatch('click'); },
      setAttribute(name, val) { attrs.set(name, String(val)); },
      getAttribute(name) { return attrs.get(name) ?? null; },
      hasAttribute(name) { return attrs.has(name); },
      closest() { return null; },
      getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
      querySelector() { return null; },
      querySelectorAll() { return []; }
    };
    return el;
  }
  const elById = (id) => {
    if (!elements.has(id)) elements.set(id, makeEl(id));
    return elements.get(id);
  };

  globalThis.document = { getElementById: elById, addEventListener() {} };
  globalThis.window = { devicePixelRatio: 1, innerWidth: 1280, innerHeight: 720, addEventListener() {} };

  let currentVm = { id: 'vm-disabled', name: 'Gen2-Off', running: false, state: 'PoweredOff', generation: 2, mode: 'basic' };
  let currentAdv = { consoleSupport: false, shielding: false };
  let enableCalls = 0;
  let enableResult = null;
  let controller;
  try {
    controller = createConsoleController({
      getVm: () => currentVm,
      getAllVms: () => [currentVm],
      getAdvSettings: () => currentAdv,
      enableConsoleSupport: async () => {
        enableCalls += 1;
        return enableResult;
      }
    });

    controller.open();
    const winEl = elById('vmConsoleWindow');
    const emptyTitle = elById('consoleEmptyTitle');
    const emptyDesc = elById('consoleEmptyDesc');
    const primaryBtn = elById('consolePrimaryActionBtn');
    const primaryText = elById('consolePrimaryActionText');

    assert.equal(winEl.classList.contains('is-standby'), true);
    assert.equal(emptyTitle.textContent, '控制台已被禁用');
    assert.equal(emptyDesc.hidden, true);
    assert.equal(primaryBtn.hidden, false);
    assert.equal(primaryBtn.disabled, false);
    assert.equal(primaryText.textContent, '启用');

    enableResult = {
      vm: { ...currentVm, running: false, state: 'Saved' },
      adv: { ...currentAdv, consoleSupport: true }
    };
    currentVm = enableResult.vm;
    currentAdv = enableResult.adv;
    primaryBtn.click();
    await new Promise((r) => setTimeout(r, 0));
    assert.equal(enableCalls, 1);
    assert.equal(emptyTitle.textContent, '虚拟机已保存');
    assert.equal(emptyDesc.hidden, true);
    assert.equal(primaryText.textContent, '恢复');
    assert.equal(primaryBtn.disabled, false);

    currentVm = { ...currentVm, running: false, state: 'PoweredOff' };
    controller.open();
    assert.equal(emptyTitle.textContent, '虚拟机已关机');
    assert.equal(emptyDesc.hidden, true);
    assert.equal(primaryText.textContent, '启动');

    currentAdv = { consoleSupport: false, shielding: true };
    controller.open();
    assert.equal(emptyTitle.textContent, '控制台已被禁用');
    assert.equal(primaryText.textContent, '启用');
    assert.equal(primaryBtn.disabled, true);
    assert.ok(primaryBtn.title.length > 0);
  } finally {
    controller?.close();
    globalThis.document = prevDocument;
    globalThis.window = prevWindow;
  }
});
