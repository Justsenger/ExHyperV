import { closeNoticeDetailsModal } from '../notice-modal.js';
import { isConsoleTransitionalVmState, isSessionLiveMode } from './session-helpers.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createSessionTabs(context) {
  const { consoleState, sessions } = context;
  const {
    getAccentHex, getVm, getAdvSettings, onActiveVmChanged, isHostedInWinOnWeb, onRequestClose
  } = context.options;
  const { win, fsCustomizeMenu } = context.elements;
  const { runtime } = context;

  function resolveSessionConsoleFeatures(session) {
    const adv = session?.adv || {};
    const external = session?.mode === 'external';
    const allowed = direction => session.liveMode ? session.rights?.includes(direction) === true : !session.watchOnly;
    return {
      clipboard: adv.consoleClipboard !== false,
      audioOutput: external ? allowed('AudioOutput') : adv.consoleAudioOutput !== false,
      audioInput: external ? allowed('AudioInput') : adv.consoleAudioInput !== false
    };
  }

  function isConsoleDisabled(vm, adv) {
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    return Boolean(adv?.shielding) || (!isGen1 && adv?.consoleSupport === false);
  }

  function normalizeSessionMode(mode) {
    return mode === 'enhanced' || mode === 'external' ? mode : 'basic';
  }

  function isSessionLive(session) {
    return isSessionLiveMode(session);
  }

  function activeSession() {
    return consoleState.activeVmId ? sessions.get(consoleState.activeVmId) || null : null;
  }

  function buildSessionPayload(session) {
    return {
      id: session.vm.id,
      name: session.vm.name,
      running: Boolean(session.vm.running),
      osIcon: session.vm.osIcon || 'Windows.svg',
      generation: session.vm.generation ?? session.vm.gen ?? 2,
      consoleSupport: session.adv.consoleSupport !== false,
      shielding: Boolean(session.adv.shielding),
      consoleClipboard: typeof session.adv.consoleClipboard === 'boolean' ? session.adv.consoleClipboard : undefined,
      consoleAudioOutput: typeof session.adv.consoleAudioOutput === 'boolean' ? session.adv.consoleAudioOutput : undefined,
      consoleAudioInput: typeof session.adv.consoleAudioInput === 'boolean' ? session.adv.consoleAudioInput : undefined,
      mode: session.mode,
      scaleMode: session.scaleMode,
      desktopScale: session.desktopScale,
      resolution: session.resolution,
      serverMode: session.liveMode ? 'live' : (session.vm.serverMode || 'demo'),
      serverUrl: session.vm.serverUrl || '',
      accentHex: getAccentHex ? getAccentHex() : '#4CC2FF'
    };
  }

  function openTab(vmPayload, advPayload) {
    context.viewRender.syncTheme();
    consoleState.isOpen = true;
    consoleState.isMinimized = false;
    win.hidden = false;

    const vmData = vmPayload || getVm?.() || { id: 'vm-1', name: 'Windows 11', running: true, osIcon: 'Windows.svg', generation: 2 };
    const advData = advPayload || getAdvSettings?.() || { consoleSupport: true, shielding: false };
    const id = vmData.id || `vm-${Date.now()}`;
    const wasDifferentTab = consoleState.activeVmId !== null && consoleState.activeVmId !== id;
    sessions.forEach((s) => {
      if (s.id !== id) {
        const hadPending = Boolean(s.ws || s.connectTimer || s.liveStreamActive || s.connState === 'connecting');
        context.socketStream.closeSessionSocket(s);
        if (hadPending) {
          s.control = null;
          if (s.connState === 'connecting' || (s.liveMode && s.connState === 'connected')) {
            s.connState = s.vm.running ? 'disconnected' : 'stopped';
          }
        }
      }
    });
    if (wasDifferentTab) {
      context.viewRender.stopFpsTracking();
      runtime.renderer?.reset();
    }

    let session = sessions.get(id);
    if (session) {
      const wasRunning = Boolean(session.vm.running);
      const wasLive = Boolean(session.liveMode);
      session.vm = { ...session.vm, ...vmData };
      session.adv = { ...session.adv, ...advData };
      if (vmData.scaleMode !== undefined) {
        session.scaleMode = context.displayScale.normalizeScaleMode(vmData.scaleMode);
      }
      if (vmData.serverMode === 'demo' && wasLive) {
        session.liveMode = false;
        context.socketStream.closeSessionSocket(session);
      } else if (vmData.serverMode === 'live') {
        session.liveMode = true;
      }
      consoleState.activeVmId = id;
      onActiveVmChanged?.(id, session.vm);
      const consoleOffTab = isConsoleDisabled(session.vm, session.adv);
      if (wasDifferentTab && session.id === id) {
        if (session.vm.running && !consoleOffTab && !session.ws && (session.liveMode || session.connState !== 'connected')) {
          context.socketStream.startSessionConnecting(session, session.mode);
          return;
        }
        if (session.liveStreamActive && session.frameWidth > 0 && session.frameHeight > 0) {
          context.socketStream.sendSocketJson(session, { type: 'captureFrame' });
        }
      }
      if (!consoleOffTab && !wasRunning && session.vm.running && (session.connState === 'stopped' || session.connState === 'disabled') && !session.ws) {
        context.socketStream.startSessionConnecting(session, session.mode);
        return;
      }
      context.viewRender.render();
      return;
    }

    session = {
      id,
      vm: { ...vmData },
      adv: { ...advData },
      mode: normalizeSessionMode(vmData.mode),
      connState: 'stopped',
      scaleMode: context.displayScale.normalizeScaleMode(vmData.scaleMode),
      desktopScale: Number(vmData.desktopScale) >= 100 ? Math.min(500, Math.trunc(Number(vmData.desktopScale))) : 0,
      resolution: vmData.resolution || 'auto',
      activeDisplayModeId: '',
      muted: Boolean(vmData.muted),
      inputCaptured: false,
      busyPower: false,
      activePowerAction: null,
      activePowerFromState: null,
      powerGeneration: 0,
      connectTimer: null,
      connectToken: 0,
      ws: null,
      liveMode: vmData.serverMode === 'live',
      liveStreamActive: false,
      liveError: '',
      capabilities: null,
      encodingPref: vmData.encodingPref || 'auto',
      activeEncoding: '',
      serverUrl: vmData.serverUrl || '',
      h264RuntimeFailed: false,
      h264Hardware: false,
      frameWidth: 0,
      frameHeight: 0,
      currentFps: null,
      cursorStyle: 'default',
      cursorReceived: false,
      cursorToken: 0,
      _cursorAppliedKey: '',
      _lastSentDesktopScale: 0,
      _autoResizeTimer: null,
      _takeoverTimer: null,
      _takeoverInFlight: false,
      _pendingTakeoverActions: [],
      _pendingTakeoverButton: null,
      _pendingTakeoverKeys: null,
      micEnabled: false,
      micStarting: false,
      lastGuestClipboardText: '',
      _lastSyncedHostClipboardText: ''
    };
    sessions.set(id, session);
    consoleState.activeVmId = id;
    onActiveVmChanged?.(id, session.vm);

    const consoleOff = isConsoleDisabled(session.vm, session.adv);
    if (consoleOff) {
      session.connState = 'disabled';
      context.viewRender.render();
    } else if (isConsoleTransitionalVmState(session.vm)) {
      session.connState = 'connecting';
      context.viewRender.render();
    } else if (!session.vm.running) {
      session.connState = 'stopped';
      context.viewRender.render();
    } else {
      context.socketStream.startSessionConnecting(session, session.mode);
    }
  }

  function open() {
    const targetVm = getVm?.();
    openTab(targetVm, getAdvSettings?.(targetVm));
  }

  function close() {
    context.powerActions.closeTurnOffConfirm(false);
    context.flyoutMenus.closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    context.flyoutMenus.clearFsHideTimer();
    context.viewRender.stopFpsTracking();
    if (context.elements.toastEl) context.elements.toastEl.hidden = true;
    if (win?.querySelector?.('#vmNoticeDetailsModal:not([hidden])')) closeNoticeDetailsModal();
    if (runtime.toastTimer) {
      clearTimeout(runtime.toastTimer);
      runtime.toastTimer = null;
    }
    context.inputClipboard.clearPendingPointerMove();
    sessions.forEach((s) => {
      context.socketStream.closeSessionSocket(s);
    });
    sessions.clear();
    if (runtime.micWorkletBlobUrl && typeof URL?.revokeObjectURL === 'function') {
      try { URL.revokeObjectURL(runtime.micWorkletBlobUrl); } catch {}
      runtime.micWorkletBlobUrl = null;
    }
    if (runtime.renderer) {
      runtime.renderer.destroy();
      runtime.renderer = null;
    }
    consoleState.activeVmId = null;
    consoleState.isOpen = false;
    consoleState.isMinimized = false;
    consoleState.isFullscreen = false;
    consoleState.fsBarRevealed = false;
    win.classList.remove('is-maximized', 'is-fullscreen');
    if (isHostedInWinOnWeb && typeof onRequestClose === 'function') {
      onRequestClose();
      return;
    }
    win.hidden = true;
  }

  function applySessionMode(nextMode) {
    const session = activeSession();
    if (!session || session.mode === nextMode) return;
    context.flyoutMenus.closeAllFlyouts();
    if (session.vm.running) {
      context.socketStream.startSessionConnecting(session, nextMode);
    } else {
      session.mode = nextMode;
      context.viewRender.render();
    }
  }

  return {
    activeSession, resolveSessionConsoleFeatures, isSessionLive, isConsoleDisabled, openTab,
    buildSessionPayload, close, applySessionMode, open
  };
}
