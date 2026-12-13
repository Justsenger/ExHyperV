import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fitAttachedDevices } from '../scripts/devices/shared.js';

test('measure all details together and preserve manual choices across resizes', (context) => {
  let resize;
  const rows = [100, 130].map(height => ({
    height,
    card: { classList: { add() {}, toggle() {} } },
    head: { addEventListener(_, listener) { this.click = () => listener({ target: this }); } },
    chevron: { contains: () => true, setAttribute() {}, firstElementChild: {} },
    details: { hidden: true },
    remember() {}
  }));
  const host = {
    isConnected: true,
    contains: () => true,
    clientHeight: 310,
    get scrollHeight() {
      return 80 + rows.reduce((sum, row) => sum + (row.details.hidden ? 0 : row.height), 0);
    }
  };
  const previous = globalThis.ResizeObserver;
  context.after(() => {
    if (previous) globalThis.ResizeObserver = previous;
    else Reflect.deleteProperty(globalThis, 'ResizeObserver');
  });
  globalThis.ResizeObserver = class {
    constructor(callback) {
      resize = height => {
        host.clientHeight = height;
        callback([{ target: host }]);
      };
    }
    observe() {}
    unobserve() {}
    disconnect() {}
  };

  fitAttachedDevices(host, rows);
  const expanded = () => rows.map(row => !row.details.hidden);
  assert.deepEqual(expanded(), [true, true]);
  resize(309);
  assert.deepEqual(expanded(), [false, false]);
  resize(310);
  assert.deepEqual(expanded(), [true, true]);
  rows[0].head.click();
  resize(400);
  assert.deepEqual(expanded(), [false, true]);
  rows[0].head.click();
  resize(200);
  assert.deepEqual(expanded(), [true, false]);
});
