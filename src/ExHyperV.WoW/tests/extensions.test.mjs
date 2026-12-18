import test from 'node:test';
import assert from 'node:assert/strict';
import { createExtensions, withVisibility } from '../scripts/app/extensions.js';
import fixture from '../data/extensions.js';

test('only hiding the session owner resets explicit defaults, permanently', () => {
  const original = {
    extensionEntries: { console: true, storage: true },
    defaultConsoleMode: 'External',
    vmConsolePrefs: {
      a: { defaultConsoleMode: 'External', autoOpenConsole: true },
      b: { defaultConsoleMode: 'RdpEnhanced' },
      c: { autoOpenConsole: true }
    }
  };
  assert.deepEqual(withVisibility(original, 'storage', false).vmConsolePrefs, original.vmConsolePrefs);
  const off = withVisibility(original, 'console', false);
  assert.equal(off.extensionEntries.storage, true);
  assert.equal(off.defaultConsoleMode, 'RdpBasic');
  assert.deepEqual(off.vmConsolePrefs.a, { defaultConsoleMode: 'RdpBasic', autoOpenConsole: true });
  assert.deepEqual(off.vmConsolePrefs.b, original.vmConsolePrefs.b);
  assert.deepEqual(off.vmConsolePrefs.c, original.vmConsolePrefs.c);
  assert.equal(withVisibility(off, 'console', true).vmConsolePrefs.a.defaultConsoleMode, 'RdpBasic');
  assert.equal(original.vmConsolePrefs.a.defaultConsoleMode, 'External');
});

test('missing, installed hidden, denied and partially available are distinct', () => {
  const state = { extensionModules: [], extensionEntries: {} };
  const ext = createExtensions({ state });
  assert.equal(ext.visible(), true);
  assert.equal(ext.available(), false);
  state.extensionModules = fixture.modules;
  assert.equal(ext.visible(), false);
  state.extensionEntries = { storage: true };
  assert.equal(ext.visible(), false);
  state.extensionEntries = { console: true };
  assert.equal(ext.available(), true);
  state.extensionModules = [{ ...fixture.modules[0], authorization: 'denied' }];
  assert.equal(ext.available(), false);
  state.extensionModules = [{ ...fixture.modules[0], authorization: 'partial', restricted: ['device.camera'] }];
  assert.equal(ext.available('device.camera'), false);
  assert.equal(ext.available('device.usb'), true);
  state.extensionModules = [{ ...fixture.modules[0], service: 'offline' }];
  assert.equal(ext.visible(), true);
  assert.equal(ext.available(), false);
});

test('slot identifiers stay inside switch attributes', () => {
  const state = { extensionEntries: {}, extensionModules: [
    { ...fixture.modules[0], slotId: 'sample" data-extra="value' }
  ] };
  const original = globalThis.window;
  Object.defineProperty(globalThis, 'window', { configurable: true, value: new EventTarget() });
  const ext = createExtensions({ state, escapeHtmlText: String });
  try {
    const html = ext.render(id => '<button id="' + id + '"></button>');
    assert.match(html, /id="ext-switch-[a-z0-9._-]+"/);
    assert.doesNotMatch(html, /ext-expand|ext-details/);
    assert.doesNotMatch(html, / data-extra=/);
  } finally {
    ext.leave();
    if (original === undefined) delete globalThis.window;
    else Object.defineProperty(globalThis, 'window', { configurable: true, value: original });
  }
});

test('normal view is empty until discovery and each confirmed slot has one card without headings', async () => {
  const events = new EventTarget();
  Object.defineProperty(globalThis, 'window', { configurable: true, value: events });
  Object.defineProperty(globalThis, 'location', { configurable: true, value: new URL('https://example.invalid/') });
  const state = { navTarget: 'vm', extensionModules: null, extensionError: false };
  const extensions = createExtensions({ state, serverAdapter: { state: { mode: 'demo' } }, escapeHtmlText: String });
  const render = () => extensions.render((id, on, disabled) => `<span role="switch" data-on="${on}" data-disabled="${disabled}"></span>`);
  try {
    extensions.start();
    assert.equal(render(), '');
    await Promise.resolve();
    assert.equal(render(), '');
    location.search = '?extensionFixture=single';
    extensions.start();
    assert.match(render(), /^<section class="isa-card ext-product"/);
    assert.equal(render().match(/class="isa-card/g)?.length, 1);
    assert.match(render(), /ext-get-console/);
    assert.doesNotMatch(render(), /<h[1-6]|role="switch"/);
    state.extensionModules = [fixture.modules[0]];
    assert.match(render(), /^<section class="isa-card ext-module"/);
    assert.equal(render().match(/class="isa-card/g)?.length, 1);
    assert.doesNotMatch(render(), /ext-get|<h[1-6]/);
    state.extensionModules = [{ ...fixture.modules[0], slotId: 'gpu-quota', onDemand: true,
      capabilities: ['gpu.compute-quota', 'gpu.memory-quota'] }];
    assert.doesNotMatch(render(), /ext-summary|ext-expand|ext-details/);
    assert.match(render(), /data-disabled="false"/);
    state.extensionEntries['gpu-quota'] = true;
    state.extensionModules[0].authorization = 'denied';
    assert.match(render(), /ext-summary">未授权/);
    assert.match(render(), /data-on="false" data-disabled="true"/);
    assert.equal(state.extensionEntries['gpu-quota'], true);
    assert.equal(extensions.available('gpu.compute-quota'), false);
    state.extensionModules = [{ ...fixture.modules[0], name: '', service: 'invalid' }];
    assert.equal(render(), '');
    state.extensionError = true;
    assert.equal(render(), '');
  } finally {
    extensions.leave();
    Reflect.deleteProperty(globalThis, 'window');
    Reflect.deleteProperty(globalThis, 'location');
  }
});
