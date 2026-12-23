import { CTRL_ALT_DEL_SEQUENCE, encodeClipboardMessage } from '../console-wire.js';
import { canReceiveGuestClipboard, isSessionDisplayReady } from './session-helpers.js';
import { t } from '../i18n.js';

export function mapPointerButton(buttonIdx) {
  if (buttonIdx === 0) return 'Left';
  if (buttonIdx === 2) return 'Right';
  if (buttonIdx === 1) return 'Middle';
  if (buttonIdx === 3) return 'XButton1';
  if (buttonIdx === 4) return 'XButton2';
  return 'None';
}

/** @param {number} deltaX @param {number} deltaY @param {number} mode */
export function* wheelSteps(deltaX, deltaY, mode) {
  const scale = mode === 1 ? 40 : mode === 2 ? 120 : 1;
  for (const horizontal of [false, true]) {
    const delta = horizontal ? deltaX : -deltaY;
    if (!Number.isFinite(delta) || !delta) continue;
    let remaining = Math.sign(delta) * Math.min(12000, Math.max(1, Math.round(Math.abs(delta) * scale)));
    while (remaining) {
      const step = Math.max(-120, Math.min(120, remaining));
      yield horizontal ? { horizontalWheel: step } : { wheel: step };
      remaining -= step;
    }
  }
}

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createInputClipboard(context) {
  const { runtime } = context;
  const { screenSurface, liveCanvas } = context.elements;

  function clearPendingPointerMove() {
    runtime.pendingPointerMove = null;
    if (runtime.pointerMoveRafId) {
      if (typeof cancelAnimationFrame === 'function') cancelAnimationFrame(/** @type {number} */ (runtime.pointerMoveRafId));
      else clearTimeout(runtime.pointerMoveRafId);
      runtime.pointerMoveRafId = 0;
    }
  }

  function flushPendingPointerMove() {
    runtime.pointerMoveRafId = 0;
    const move = runtime.pendingPointerMove;
    runtime.pendingPointerMove = null;
    if (!move) return;
    const { session, clientX, clientY } = move;
    if (!session || session !== context.sessionTabs.activeSession() || !isSessionDisplayReady(session) || !session.inputCaptured) return;
    const coords = mapPointerCoords(session, clientX, clientY);
    if (coords) {
      context.socketStream.sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button: 'None',
        down: false,
        wheel: 0
      });
    }
  }

  function canTakeControl(session) {
    return Boolean(session?.control && session.control.hasControl === false && session.control.canTake === true);
  }

  function canOperateControl(session) {
    return Boolean(session && (session.control?.hasControl !== false || session.control?.canTake === true));
  }

  function clearTakeoverQueue(session, notifyReject = false) {
    if (!session) return;
    if (session._takeoverTimer) {
      clearTimeout(session._takeoverTimer);
      session._takeoverTimer = null;
    }
    const queue = Array.isArray(session._pendingTakeoverActions) ? session._pendingTakeoverActions.splice(0) : [];
    session._takeoverInFlight = false;
    session._pendingTakeoverButton = null;
    session._pendingTakeoverKeys = null;
    if (notifyReject) {
      for (const entry of queue) {
        try { entry.onReject?.(); } catch {}
      }
    }
  }

  /**
   * @param {import("../../types/console.js").ConsoleSession} session
   * @param {() => void} replayFn
   * @param {{onReject?: () => void, captureInput?: boolean}} [options]
   */
  function requestImplicitTakeover(session, replayFn, { onReject, captureInput = false } = {}) {
    if (!session || !canTakeControl(session)) return false;
    if (!Array.isArray(session._pendingTakeoverActions)) session._pendingTakeoverActions = [];
    if (typeof replayFn === 'function' && session._pendingTakeoverActions.length < 24) {
      session._pendingTakeoverActions.push({ replay: replayFn, onReject, captureInput });
    }
    if (!session._takeoverInFlight) {
      session._takeoverInFlight = true;
      const sent = context.socketStream.sendSocketJson(session, { type: 'takeControl' });
      if (!sent) {
        clearTakeoverQueue(session, true);
        return false;
      }
      session._takeoverTimer = setTimeout(() => {
        if (session._takeoverInFlight && !session.control?.hasControl) {
          clearTakeoverQueue(session, true);
        }
      }, 5000);
    }
    return true;
  }

  function flushTakeoverQueue(session) {
    if (!session) return;
    if (session._takeoverTimer) {
      clearTimeout(session._takeoverTimer);
      session._takeoverTimer = null;
    }
    session._takeoverInFlight = false;
    session._pendingTakeoverButton = null;
    session._pendingTakeoverKeys = null;
    const queue = Array.isArray(session._pendingTakeoverActions) ? session._pendingTakeoverActions.splice(0) : [];
    let shouldCapture = false;
    for (const entry of queue) {
      if (entry.captureInput) shouldCapture = true;
      try { entry.replay?.(); } catch {}
    }
    if (shouldCapture && session === context.sessionTabs.activeSession() && session.connState === 'connected') {
      session.inputCaptured = true;
      screenSurface?.focus?.({ preventScroll: true });
    }
  }

  function canSendHostClipboard(session) {
    if (!session || !canReceiveGuestClipboard(session)) return false;
    if (session.connState !== 'connected' || !session.liveStreamActive) return false;
    return session.control?.hasControl !== false;
  }

  function sendHostClipboardTextSilent(session, text, html = '', png = null) {
    if (!canSendHostClipboard(session) || session !== context.sessionTabs.activeSession()) return;
    if (!html && !png && (!text || text === session._lastSyncedHostClipboardText || text === session.lastGuestClipboardText)) return;
    const payload = encodeClipboardMessage(text, html, png);
    if (payload.formats.length && context.socketStream.sendSocketJson(session, payload)) {
      session._lastSyncedHostClipboardText = text || '';
    }
  }

  async function syncHostClipboard(session, transfer) {
    const clipboard = navigator.clipboard;
    let text = '', html = '', image;
    if (transfer) {
      text = transfer.getData('text/plain');
      html = transfer.getData('text/html');
      image = Array.from(transfer.files || []).find(file => file.type === 'image/png');
    } else {
      try {
        const [item] = await clipboard.read();
        if (!item) return;
        if (item.types.includes('text/plain')) text = await (await item.getType('text/plain')).text();
        if (item.types.includes('text/html')) html = await (await item.getType('text/html')).text();
        if (item.types.includes('image/png')) image = await item.getType('image/png');
      } catch {
        text = await clipboard.readText();
      }
    }
    const png = image && image.size <= 16 * 1024 * 1024 ? new Uint8Array(await image.arrayBuffer()) : null;
    if (document.hasFocus?.() !== false) sendHostClipboardTextSilent(session, text, html, png);
  }

  function sendCad() {
    context.flyoutMenus.closeAllFlyouts();
    const session = context.sessionTabs.activeSession();
    if (!session || !session.liveStreamActive) return;
    if (!isSessionDisplayReady(session)) {
      context.viewRender.showToast(t('尚未收到虚拟机画面'));
      return;
    }
    if (canTakeControl(session)) {
      requestImplicitTakeover(session, () => {
        if (!context.socketStream.sendSocketJson(session, { type: 'keys', events: CTRL_ALT_DEL_SEQUENCE })) {
          context.viewRender.showToast(t('虚拟机未接受输入'), 'error');
        }
      }, {
        onReject: () => context.viewRender.showToast(t('虚拟机未接受输入'), 'error')
      });
      return;
    }
    context.socketStream.sendSocketJson(session, { type: 'keys', events: CTRL_ALT_DEL_SEQUENCE });
  }

  function mapPointerCoords(session, clientX, clientY) {
    const el = liveCanvas && !liveCanvas.hidden ? liveCanvas : screenSurface;
    if (!el) return null;
    if (context.sessionTabs.isSessionLive(session) && (!session.frameWidth || !session.frameHeight)) return null;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    const guestW = session.frameWidth || liveCanvas?.width || 1280;
    const guestH = session.frameHeight || liveCanvas?.height || 720;
    if (guestW <= 0 || guestH <= 0) return null;
    const scale = Math.min(rect.width / guestW, rect.height / guestH);
    const drawnW = guestW * scale;
    const drawnH = guestH * scale;
    const offsetX = rect.left + (rect.width - drawnW) / 2;
    const offsetY = rect.top + (rect.height - drawnH) / 2;
    const normX = Math.max(0, Math.min(1, (clientX - offsetX) / drawnW));
    const normY = Math.max(0, Math.min(1, (clientY - offsetY) / drawnH));
    return {
      x: Math.max(0, Math.min(guestW - 1, Math.round(normX * Math.max(1, guestW - 1)))),
      y: Math.max(0, Math.min(guestH - 1, Math.round(normY * Math.max(1, guestH - 1))))
    };
  }

  function isEditableKeyboardTarget(target) {
    return Boolean(
      target &&
      (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)
    );
  }

  return {
    clearPendingPointerMove, flushTakeoverQueue, clearTakeoverQueue, canOperateControl,
    canTakeControl, requestImplicitTakeover, sendCad, canSendHostClipboard,
    syncHostClipboard, sendHostClipboardTextSilent, isEditableKeyboardTarget, mapPointerButton, mapPointerCoords,
    flushPendingPointerMove
  };
}
