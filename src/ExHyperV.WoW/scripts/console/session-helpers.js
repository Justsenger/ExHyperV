import { t } from '../i18n.js';
import { normalizeVmStateKey } from '../vm-state.js';

const CONSOLE_TRANSITIONAL_STATES = new Set([
  'starting',
  'waitingtostart',
  'resuming',
  'forcerestarting',
  'shuttingdown',
  'forceshuttingdown',
  'stopping',
  'saving',
  'fastsaving',
  'suspending'
]);

const CONSOLE_RESUME_STATES = new Set([
  'saved',
  'fastsaved',
  'suspended',
  'paused',
  'hibernated'
]);

/** @param {import('../../types/contracts.js').ConsoleVm | null | undefined} vm */
export function isConsoleTransitionalVmState(vm) {
  return CONSOLE_TRANSITIONAL_STATES.has(normalizeVmStateKey(vm));
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null | undefined} session */
export function resolveConsoleTransitionText(session) {
  const stateKey = normalizeVmStateKey(session?.vm);
  if (stateKey === 'starting' || stateKey === 'waitingtostart') return t('正在启动…');
  if (stateKey === 'resuming') return t('正在恢复…');
  if (stateKey === 'forcerestarting') return t('正在重启…');
  if (stateKey === 'shuttingdown' || stateKey === 'forceshuttingdown' || stateKey === 'stopping') return t('正在关机…');
  if (stateKey === 'saving' || stateKey === 'fastsaving') return t('正在保存…');
  if (stateKey === 'suspending') return t('正在暂停…');

  const pendingAction = session?.busyPower ? String(session.activePowerAction || '').toLowerCase() : '';
  const fromState = session?.activePowerFromState || stateKey;
  if (pendingAction === 'start' && stateKey !== 'running') {
    return CONSOLE_RESUME_STATES.has(fromState) ? t('正在恢复…') : t('正在启动…');
  }
  if (pendingAction === 'restart') return t('正在重启…');
  if (pendingAction === 'save' && stateKey !== 'saved' && stateKey !== 'fastsaved') return t('正在保存…');
  if (pendingAction === 'suspend' && stateKey !== 'suspended' && stateKey !== 'paused') return t('正在暂停…');
  if ((pendingAction === 'shutdown' || pendingAction === 'turnoff') && stateKey !== 'poweredoff' && stateKey !== 'off') {
    return t('正在关机…');
  }
  return t('正在连接…');
}

/** @param {import('../../types/contracts.js').ConsoleVm | null | undefined} vm */
export function resolveConsoleStoppedState(vm) {
  const stateKey = normalizeVmStateKey(vm);
  if (stateKey === 'saved' || stateKey === 'fastsaved') return { title: t('虚拟机已保存'), isResume: true };
  if (stateKey === 'hibernated') return { title: t('虚拟机已休眠'), isResume: true };
  if (stateKey === 'suspended' || stateKey === 'paused') return { title: t('虚拟机已暂停'), isResume: true };
  if (stateKey === 'poweredoff' || stateKey === 'off' || !stateKey) return { title: t('虚拟机已关机'), isResume: false };
  return { title: t('虚拟机未运行'), isResume: false };
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null} session */
export function isSessionLiveMode(session) {
  return Boolean(session && (session.liveMode || session.vm?.serverMode === 'live'));
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null} session */
export function canReceiveGuestClipboard(session) {
  if (session.watchOnly || session.mode === 'basic' || session.adv?.consoleClipboard === false ||
      session.vm?.clipboardEnabled === false || session.capabilities?.clipboardAvailable !== true) return false;
  return session.protocol !== 2 || (Array.isArray(session.rights) && session.rights.includes('Clipboard'));
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null} session */
export function hasSessionFrame(session) {
  return !isSessionLiveMode(session) || Boolean(session && session.frameWidth > 0 && session.frameHeight > 0);
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null} session */
export function isSessionDisplayReady(session) {
  return Boolean(
    session &&
    session.connState === 'connected' &&
    session.liveStreamActive &&
    hasSessionFrame(session)
  );
}

/** @param {Partial<import('../../types/console.js').ConsoleSession> | null} session */
export function resetSessionStreamState(session) {
  if (!session) return;
  if (session._autoResizeTimer) {
    clearTimeout(session._autoResizeTimer);
    session._autoResizeTimer = null;
  }
  if (session._takeoverTimer) {
    clearTimeout(session._takeoverTimer);
    session._takeoverTimer = null;
  }
  session._takeoverInFlight = false;
  session._pendingTakeoverActions = [];
  session._pendingTakeoverButton = null;
  session._pendingTakeoverKeys = null;
  session.liveStreamActive = false;
  session.frameWidth = 0;
  session.frameHeight = 0;
  session.currentFps = null;
  session.activeDisplayModeId = '';
  session.cursorStyle = 'default';
  session.cursorReceived = false;
  session._cursorAppliedKey = '';
  session.cursorToken = (session.cursorToken || 0) + 1;
}
