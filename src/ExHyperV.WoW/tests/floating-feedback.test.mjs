import assert from 'node:assert/strict';
import test from 'node:test';
import { scheduleNoticeDismiss } from '../scripts/notice-modal.js';
import { renderGpuSelection } from '../scripts/devices/gpu-selection.js';

test('only short, passive success and info notices expire after three seconds', (t) => {
  const scheduled = [];
  t.mock.method(globalThis, 'setTimeout', (fn, ms) => { scheduled.push(ms); return 1; });
  const label = { textContent: 'OK', clientWidth: 60, scrollWidth: 20 };
  const details = { hidden: false };
  const banner = { querySelector: sel => sel.endsWith('-text') ? label : details };
  const show = (severity, detail = false, action = false) =>
    scheduleNoticeDismiss(banner, severity, detail, action, () => {});
  show('info');
  show('success');
  assert.equal(details.hidden, true);
  assert.deepEqual(scheduled, [3000, 3000]);
  show('warning');
  show('error');
  show('info', false, true);
  show('success', true);
  assert.equal(details.hidden, false);
  label.scrollWidth = 120;
  show('info');
  assert.equal(details.hidden, false);
  assert.equal(scheduled.length, 2);
});

test('empty GPU and NPU pickers keep the reason in the page and allow returning', () => {
  const previous = { document: globalThis.document, requestAnimationFrame: globalThis.requestAnimationFrame };
  try {
    Object.assign(globalThis, {
      document: { getElementById: () => null },
      requestAnimationFrame: fn => fn(0)
    });
    for (const isNpuTab of [false, true]) {
      let actions;
      const host = { querySelectorAll: () => [] };
      const state = { selectedHostGpuIds: ['stale'] };
      const picker = {
        ctx: { setPageTabsTrailingAction: html => { actions = html; } },
        state, host, isNpuTab, assigns: [], kindHostGpus: [], vm: { id: 'test' },
        isLiveMode: false, resolveVendor: null, renderGpuIconBadgeHtml: null, startLiveGpuSession: null,
        renderDashboardSummary: null, rerender: null, advanceDeploySimulation: null, onLayoutNeeded: null,
        showNotice: () => assert.fail('empty picker should not use a floating notice')
      };
      renderGpuSelection(picker);
      assert.match(host.innerHTML, /dev-gpu-empty/);
      assert.match(host.innerHTML, isNpuTab ? /NPU/ : /GPU/);
      assert.match(actions, /gpuBackListBtn/);
      assert.match(actions, /gpuStartDeployBtn[^>]*disabled/);
      assert.deepEqual(state.selectedHostGpuIds, []);
    }
  } finally {
    Object.assign(globalThis, previous);
  }
});
