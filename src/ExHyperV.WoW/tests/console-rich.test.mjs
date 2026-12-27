import test from 'node:test';
import assert from 'node:assert/strict';
import { encodeClipboardMessage, decodeClipboardMessage } from '../scripts/console-wire.js';
import { mapPointerButton, wheelSteps } from '../scripts/console/input-clipboard.js';
import {
  isConsoleTransitionalVmState,
  resolveConsoleStoppedState,
  resolveConsoleTransitionText
} from '../scripts/console/session-helpers.js';

test('five pointer buttons map without reordering the browser side buttons', () => {
  assert.deepEqual([0, 1, 2, 3, 4, 5].map(mapPointerButton),
    ['Left', 'Middle', 'Right', 'XButton1', 'XButton2', 'None']);
});

test('clipboard preserves PNG bytes and counts UTF-8 bytes in CF_HTML', () => {
  const png = Uint8Array.from(Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64'));
  const html = '<p>你好 🐳</p>';
  const text = 'first\nsecond';
  const message = encodeClipboardMessage(text, html, png);
  assert.deepEqual(decodeClipboardMessage(message), { text, html, png });
  const body = Buffer.from(message.formats[1].data, 'base64');
  assert.equal(body.at(-1), 0);
  assert.equal(Number(/EndHTML:(\d+)/.exec(body.toString())[1]), body.length - 1);
  message.formats[1].data = '!';
  assert.deepEqual(decodeClipboardMessage(message), { text, html: '', png });
  assert.deepEqual(decodeClipboardMessage(encodeClipboardMessage('', '', png)), { text: null, html: '', png });
});

test('diagonal, high-resolution and line scrolling use distinct bounded events', () => {
  assert.deepEqual([...wheelSteps(245, 15, 0)], [
    { wheel: -15 }, { horizontalWheel: 120 }, { horizontalWheel: 120 }, { horizontalWheel: 5 }
  ]);
  assert.deepEqual([...wheelSteps(-1, -3, 1)], [{ wheel: 120 }, { horizontalWheel: -40 }]);
  assert.deepEqual([...wheelSteps(0.3, NaN, 0)], [{ horizontalWheel: 1 }]);
});

test('console transition and stopped helpers map all seven transition states and stationary states', () => {
  assert.equal(isConsoleTransitionalVmState({ state: 'Starting' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'Resuming' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'ForceRestarting' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'ShuttingDown' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'Saving' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'Suspending' }), true);
  assert.equal(isConsoleTransitionalVmState({ state: 'MergingDisks' }), false);
  assert.equal(isConsoleTransitionalVmState({ state: 'Running' }), false);

  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Starting' } }), '正在启动…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'WaitingToStart' } }), '正在启动…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Resuming' } }), '正在恢复…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'ForceRestarting' } }), '正在重启…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'ShuttingDown' } }), '正在关机…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Saving' } }), '正在保存…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Suspending' } }), '正在暂停…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Running' } }), '正在连接…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'PoweredOff' }, busyPower: true, activePowerAction: 'start', activePowerFromState: 'poweredoff' }), '正在启动…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Saved' }, busyPower: true, activePowerAction: 'start', activePowerFromState: 'saved' }), '正在恢复…');
  assert.equal(resolveConsoleTransitionText({ vm: { state: 'Running' }, busyPower: true, activePowerAction: 'restart' }), '正在重启…');

  assert.deepEqual(resolveConsoleStoppedState({ state: 'FastSaved' }), { title: '虚拟机已保存', isResume: true });
  assert.deepEqual(resolveConsoleStoppedState({ state: 'Hibernated' }), { title: '虚拟机已休眠', isResume: true });
  assert.deepEqual(resolveConsoleStoppedState({ state: 'Suspended' }), { title: '虚拟机已暂停', isResume: true });
  assert.deepEqual(resolveConsoleStoppedState({ state: 'PoweredOff' }), { title: '虚拟机已关机', isResume: false });
  assert.deepEqual(resolveConsoleStoppedState({ state: 'MergingDisks' }), { title: '虚拟机未运行', isResume: false });
});
