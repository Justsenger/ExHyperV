import assert from 'node:assert/strict';
import test from 'node:test';
import { createVmSettingsTabs } from '../scripts/app/vm-settings-tabs.js';

function createBootHost() {
  let cards = [];
  let rows = [];
  const host = {
    _html: '',
    get innerHTML() { return this._html; },
    set innerHTML(html) {
      this._html = html;
      cards = [];
      rows = [];
      const regex = /class="([^"]*boot-order-item[^"]*)"\s+data-boot-id="([^"]+)"\s+data-boot-idx="(\d+)"/g;
      let match;
      while ((match = regex.exec(html)) !== null) {
        const classes = new Set(match[1].split(/\s+/).filter(Boolean));
        const bootId = match[2];
        const idx = Number(match[3]);
        const listeners = new Map();
        const card = {
          dataset: { bootId },
          style: {},
          classList: {
            add: (c) => classes.add(c),
            remove: (c) => classes.delete(c),
            contains: (c) => classes.has(c),
            toggle: (c, force) => (force === undefined ? !classes.has(c) : Boolean(force))
              ? (classes.add(c), true)
              : (classes.delete(c), false)
          },
          getAttribute: (name) => name === 'data-boot-id' ? bootId : name === 'data-boot-idx' ? String(idx) : null,
          addEventListener: (type, fn) => {
            if (!listeners.has(type)) listeners.set(type, []);
            listeners.get(type).push(fn);
          },
          dispatch: (type, ev) => (listeners.get(type) || []).forEach((fn) => fn(ev)),
          setPointerCapture: () => {},
          getBoundingClientRect: () => ({ left: 0, top: idx * 62, height: 52 })
        };
        const row = {
          getBoundingClientRect: () => ({ left: 0, top: idx * 62, height: 52 }),
          querySelector: (sel) => sel === '[data-boot-id]' ? card : null
        };
        cards.push(card);
        rows.push(row);
      }
    },
    querySelectorAll(sel) {
      if (sel === '[data-boot-id]' || sel === '[data-boot-idx]') return cards;
      if (sel === '[data-boot-row]') return rows;
      return [];
    },
    getCards: () => cards
  };
  return host;
}

test('boot order marks the first entry on entry, transfers on click without reordering, and follows drag', () => {
  const winListeners = new Map();
  const prevWindow = globalThis.window;
  globalThis.window = /** @type {any} */ ({
    addEventListener(type, fn) {
      if (!winListeners.has(type)) winListeners.set(type, new Set());
      winListeners.get(type).add(fn);
    },
    removeEventListener(type, fn) {
      winListeners.get(type)?.delete(fn);
    },
    dispatch(type, ev) {
      for (const fn of [...(winListeners.get(type) || [])]) fn(ev);
    }
  });

  try {
    const notices = [];
    let currentVm = { id: 'vm-1', generation: 2, state: 'Off' };
    const state = {
      navTarget: 'vm',
      activeTabKey: 'advanced',
      advancedSubKey: 'boot',
      selectedBootId: null,
      _selectedBootVmId: '',
      bootEntriesByVm: {},
      bootEntries: [
        { id: 'efi-scsi', name: 'EFI SCSI Device', description: 'disk.vhdx', glyph: '\uEDA2' },
        { id: 'win-boot', name: 'Windows Boot Manager', description: 'Windows Boot Manager', glyph: '\uE74C' },
        { id: 'efi-net', name: 'EFI Network', description: 'PXE Network Boot', glyph: '\uE774' }
      ]
    };
    const appCtx = {
      state,
      serverAdapter: { isLive: false },
      getVm: () => currentVm,
      getVmDetail: () => null,
      isVmPoweredOff: () => true,
      isVmPoweredOffOrRunning: () => true,
      escapeHtmlText: (s) => String(s ?? ''),
      showNotice: (msg) => notices.push(msg)
    };

    createVmSettingsTabs(appCtx);
    const { renderBootTab } = /** @type {any} */ (appCtx);
    const host = createBootHost();
    renderBootTab(host);

    // 1. Entering defaults marker to the first item.
    assert.deepEqual(
      host.getCards().map((c) => [c.dataset.bootId, c.classList.contains('is-selected')]),
      [['efi-scsi', true], ['win-boot', false], ['efi-net', false]]
    );

    // 2. Clicking the second item moves the marker to it without reordering or persisting.
    host.getCards()[1].dispatch('pointerdown', { button: 0, pointerId: 1, clientY: 80 });
    /** @type {any} */ (globalThis.window).dispatch('pointerup', { pointerId: 1, clientY: 80 });
    assert.deepEqual(state.bootEntries.map((e) => e.id), ['efi-scsi', 'win-boot', 'efi-net']);
    assert.equal(notices.length, 0);
    assert.deepEqual(
      host.getCards().map((c) => [c.dataset.bootId, c.classList.contains('is-selected')]),
      [['efi-scsi', false], ['win-boot', true], ['efi-net', false]]
    );

    // 3. Dragging the third item up to index 1 reorders and keeps the marker on the dragged item.
    host.getCards()[2].dispatch('pointerdown', { button: 0, pointerId: 2, clientY: 140 });
    assert.equal(host.getCards()[2].classList.contains('is-selected'), true);
    /** @type {any} */ (globalThis.window).dispatch('pointermove', { pointerId: 2, clientY: 78 });
    /** @type {any} */ (globalThis.window).dispatch('pointerup', { pointerId: 2, clientY: 78 });
    assert.deepEqual(state.bootEntries.map((e) => e.id), ['efi-scsi', 'efi-net', 'win-boot']);
    assert.equal(notices.length, 1);
    assert.deepEqual(
      host.getCards().map((c) => [c.dataset.bootId, c.classList.contains('is-selected')]),
      [['efi-scsi', false], ['efi-net', true], ['win-boot', false]]
    );

    // 4. Switching to another VM resets the marker back to the first item.
    currentVm = { id: 'vm-2', generation: 2, state: 'Off' };
    state.bootEntries = [
      { id: 'vm2-a', name: 'Disk A', description: 'a.vhdx', glyph: '\uEDA2' },
      { id: 'vm2-b', name: 'Disk B', description: 'b.vhdx', glyph: '\uEDA2' }
    ];
    renderBootTab(host);
    assert.deepEqual(
      host.getCards().map((c) => [c.dataset.bootId, c.classList.contains('is-selected')]),
      [['vm2-a', true], ['vm2-b', false]]
    );
  } finally {
    globalThis.window = prevWindow;
  }
});
