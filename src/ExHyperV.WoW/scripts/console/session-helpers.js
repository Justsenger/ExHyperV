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
