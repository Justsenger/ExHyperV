import assert from 'node:assert/strict';
import test from 'node:test';
import { noticeSeverity, scheduleNoticeDismiss } from '../scripts/notice-modal.js';
import { hostState, saveScheduler } from '../scripts/host/state.js';
import { renderGpuSelection } from '../scripts/devices/gpu-selection.js';

test('structured outcomes override presentation defaults without parsing localized text', () => {
  for (const kind of ['Conflict', 'InvalidArgument', 'InvalidState', 'CleanupRequired', 'OutcomeUnknown', 'AmbiguousTarget']) {
    assert.equal(noticeSeverity({ payload: { ErrorKind: kind } }, 'error'), 'warning');
  }
  assert.equal(noticeSeverity({ errorKind: 'AccessDenied', message: 'Saved' }, 'success'), 'error');
  assert.equal(noticeSeverity({ ErrorKind: 'None', RequiresRestart: true }, 'success'), 'info');
  assert.equal(noticeSeverity('Failed', 'info'), 'info');
});

test('notice lifetime depends on outcome, including overflow and host re-render', (t) => {
  const scheduled = [];
  t.mock.method(globalThis, 'setTimeout', (fn, ms) => { scheduled.push(ms); return 1; });
  t.mock.method(Date, 'now', () => 1000);
  const label = { textContent: 'OK', clientWidth: 60, scrollWidth: 20 };
  const details = { hidden: false };
  const banner = { querySelector: sel => sel.endsWith('-text') ? label : details };
  const show = (severity, detail = false, expiry) =>
    scheduleNoticeDismiss(banner, severity, detail, () => {}, expiry);
  show('info');
  show('success');
  assert.equal(details.hidden, true);
  label.textContent = '已将“LabRun-3c29-22631”的“Cellular-MediaType243”连接到“Default Switch”';
  label.clientWidth = 640;
  label.scrollWidth = 520;
  show('success');
  assert.equal(details.hidden, true);
  assert.equal(show('warning'), null);
  assert.equal(show('error', true), null);
  show('success', true);
  assert.equal(details.hidden, false);
  label.clientWidth = 60;
  label.scrollWidth = 120;
  show('info');
  assert.equal(details.hidden, false);
  show('success', false, 1350);
  assert.deepEqual(scheduled, [3000, 1500, 1500, 1500, 3000, 350]);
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

test('scheduler changes show green only for a new setting different from the running mode', () => {
  hostState.runningScheduler = 'Root';
  hostState.saved.scheduler = 'Root';
  saveScheduler('Core');
  assert.equal(hostState.notice.severity, 'success');
  assert.match(hostState.notice.text, /重启/);
  hostState.notice = null;
  saveScheduler('Core');
  assert.equal(hostState.notice, null);
  saveScheduler('Classic');
  assert.equal(hostState.notice.severity, 'success');
  saveScheduler('Root');
  assert.equal(hostState.saved.scheduler, 'Root');
  assert.equal(hostState.notice, null);
  hostState.runningScheduler = 'Unknown';
  saveScheduler('Core');
  assert.equal(hostState.notice.severity, 'success');
  assert.doesNotMatch(hostState.notice.text, /重启/);
});
