/* Shared canonical VM state normalization and strict fail-closed power gating helpers. */

export const CANONICAL_VM_STATES = Object.freeze([
  'Unknown',
  'Other',
  'Running',
  'PoweredOff',
  'ShuttingDown',
  'NotApplicable',
  'Saved',
  'InTest',
  'Deferred',
  'Suspended',
  'Starting',
  'WaitingToStart',
  'MergingDisks',
  'Saving',
  'Stopping',
  'Processing',
  'Suspending',
  'Resuming',
  'FastSaved',
  'FastSaving',
  'ForceShuttingDown',
  'ForceRestarting',
  'Hibernated'
]);

const CANONICAL_STATE_BY_KEY = Object.freeze({
  unknown: 'Unknown',
  other: 'Other',
  running: 'Running',
  poweredoff: 'PoweredOff',
  off: 'PoweredOff',
  shuttingdown: 'ShuttingDown',
  notapplicable: 'NotApplicable',
  saved: 'Saved',
  intest: 'InTest',
  deferred: 'Deferred',
  suspended: 'Suspended',
  paused: 'Suspended',
  starting: 'Starting',
  waitingtostart: 'WaitingToStart',
  mergingdisks: 'MergingDisks',
  saving: 'Saving',
  stopping: 'Stopping',
  processing: 'Processing',
  suspending: 'Suspending',
  resuming: 'Resuming',
  fastsaved: 'FastSaved',
  fastsaving: 'FastSaving',
  forceshuttingdown: 'ForceShuttingDown',
  forcerestarting: 'ForceRestarting',
  hibernated: 'Hibernated'
});

export const RUNNING_STATES = new Set([
  'Running',
  'Starting',
  'WaitingToStart',
  'Resuming',
  'Saving',
  'FastSaving',
  'Stopping',
  'ShuttingDown',
  'Suspending',
  'MergingDisks',
  'Processing',
  'ForceShuttingDown',
  'ForceRestarting'
]);

const RUNNING_STATE_KEYS = new Set(
  Array.from(RUNNING_STATES, (name) => name.toLowerCase())
);

export const TRANSITIONAL_STATE_KEYS = new Set([
  'starting',
  'waitingtostart',
  'stopping',
  'shuttingdown',
  'saving',
  'fastsaving',
  'suspending',
  'resuming',
  'pausing',
  'resetting',
  'mergingdisks',
  'processing',
  'forceshuttingdown',
  'forcerestarting',
  'other',
  'intest',
  'deferred',
  'notapplicable',
  'unknown'
]);

/** @typedef {{state?: string | number, stateRaw?: string | number, running?: boolean, saved?: boolean, paused?: boolean, _empty?: boolean}} VmStateInput */

/** @param {VmStateInput | string | number | null | undefined} vmOrState */
export function normalizeVmStateKey(vmOrState) {
  let raw = vmOrState;
  if (vmOrState && typeof vmOrState === 'object') {
    const hasState =
      vmOrState.state !== undefined &&
      vmOrState.state !== null &&
      String(vmOrState.state).trim() !== '';
    raw = hasState ? vmOrState.state : vmOrState.stateRaw;
  }
  if (raw === null || raw === undefined) return '';
  return String(raw).trim().toLowerCase().replace(/[\s_-]+/g, '');
}

export function normalizeVmState(rawState) {
  if (rawState === null || rawState === undefined) return 'Unknown';
  const trimmed = String(rawState).trim();
  if (!trimmed) return 'Unknown';
  const key = trimmed.toLowerCase().replace(/[\s_-]+/g, '');
  if (!key) return 'Unknown';
  if (Object.prototype.hasOwnProperty.call(CANONICAL_STATE_BY_KEY, key)) {
    return CANONICAL_STATE_BY_KEY[key];
  }
  return trimmed;
}

/** @param {VmStateInput | string | number | null | undefined} vmOrState */
export function isVmRunningState(vmOrState) {
  const key = normalizeVmStateKey(vmOrState);
  if (key) return RUNNING_STATE_KEYS.has(key);
  return Boolean(vmOrState && typeof vmOrState === 'object' && !vmOrState._empty && vmOrState.running === true);
}

/**
 * Strict fail-closed whitelist: returns true ONLY when the VM state is
 * explicitly PoweredOff or Off (and no conflicting running/saved/paused flag is set).
 * @param {VmStateInput | null | undefined} vm
 */
export function isVmPoweredOff(vm) {
  if (!vm || typeof vm !== 'object' || vm._empty) return false;
  if (vm.running === true || vm.saved === true || vm.paused === true) return false;
  const key = normalizeVmStateKey(vm);
  return key === 'poweredoff' || key === 'off';
}

/**
 * Strict fail-closed whitelist: returns true ONLY when the VM state is
 * explicitly PoweredOff, Off, or Running. Blocks Saved, FastSaved, Hibernated,
 * Suspended, Paused, transitional, critical, empty, and Unknown states.
 * @param {VmStateInput | null | undefined} vm
 */
export function isVmPoweredOffOrRunning(vm) {
  if (!vm || typeof vm !== 'object' || vm._empty) return false;
  if (vm.saved === true || vm.paused === true) return false;
  const key = normalizeVmStateKey(vm);
  if (key === 'running') return true;
  if (key === 'poweredoff' || key === 'off') return vm.running !== true;
  return false;
}

export function parseVmVersionPair(vmOrVersion) {
  const raw =
    vmOrVersion && typeof vmOrVersion === 'object'
      ? (vmOrVersion.version ?? vmOrVersion.versionText ?? '')
      : (vmOrVersion ?? '');
  const match = String(raw || '').match(/(\d+)\.(\d+)/);
  if (!match) return null;
  const major = Number(match[1]);
  const minor = Number(match[2]);
  if (!Number.isFinite(major) || !Number.isFinite(minor) || major <= 0) return null;
  return [major, minor];
}

export function isVmVersionBelow(vmOrVersion, minVersionStr) {
  const cur = parseVmVersionPair(vmOrVersion);
  const min = parseVmVersionPair(minVersionStr);
  if (!cur || !min) return false;
  return cur[0] < min[0] || (cur[0] === min[0] && cur[1] < min[1]);
}
