import { isH264WebCodecsSupported, mapKeyEventToScanCode } from '../console-wire.js';
import { isSessionDisplayReady } from './session-helpers.js';
import { applyStaticI18n, onLanguageChange, t } from '../i18n.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function bindConsoleEvents(context) {
  const { runtime } = context;
  const {
    screenSurface, dragSpacer, viewport, switcherBtn, closeBtn, minBtn, fsCustomizeMenu, win, maxBtn,
    maxIcon, resBtn, scaleBtn, scaleFlyout, modeBtn, modeFlyout, guestToolsBtn, fsModeBtn, powerMainBtn,
    powerDropBtn, powerFlyout, turnOffOkBtn, turnOffCancelBtn, fpsBtn, fsFpsBtn, fsSwitcherBtn,
    fsPowerBtn, fsResBtn, fsZoomBtn, fsMicBtn, micBtn, fsAudioBtn, audioBtn, fsShotBtn, fsBar,
    primaryActionBtn, cadBtn, fsCadBtn, shotBtn, fullscreenBtn, fsExitBtn, fsPinBtn, turnOffModal,
    titleBar
  } = context.elements;
  const { isHostedInWinOnWeb, toggleConsoleGuestTools } = context.options;
  const { consoleState, FS_BAR_ITEMS } = context;

  void isH264WebCodecsSupported().then((supported) => {
    runtime.webCodecsH264Supported = supported;
  });

  if (screenSurface && !screenSurface.hasAttribute('tabindex')) {
    screenSurface.setAttribute('tabindex', '-1');
  }

  if (dragSpacer && typeof ResizeObserver !== 'undefined') {
    const ro = new ResizeObserver(() => context.viewRender.notifyDragSpacerRect());
    ro.observe(dragSpacer);
  }

  if (viewport && typeof ResizeObserver !== 'undefined') {
    const viewportRo = new ResizeObserver(() => context.displayScale.handleViewportMetricsChange());
    viewportRo.observe(viewport);
  }
  window?.addEventListener?.('resize', () => context.displayScale.handleViewportMetricsChange());
  switcherBtn?.addEventListener('click', (e) => context.flyoutMenus.openSwitcherFlyout(switcherBtn, e));

  closeBtn?.addEventListener('click', context.sessionTabs.close);
  minBtn?.addEventListener('click', () => {
    if (isHostedInWinOnWeb) return;
    context.flyoutMenus.closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    context.inputClipboard.clearPendingPointerMove();
    const session = context.sessionTabs.activeSession();
    if (session?.inputCaptured) {
      if (session.liveStreamActive && session.connState === 'connected') {
        context.socketStream.sendSocketJson(session, { type: 'releaseAllInputs' });
      }
      session.inputCaptured = false;
    }
    consoleState.isOpen = false;
    consoleState.isMinimized = true;
    context.viewRender.stopFpsTracking();
    win.hidden = true;
  });
  maxBtn?.addEventListener('click', () => {
    if (consoleState.isFullscreen || isHostedInWinOnWeb) return;
    const isMax = win.classList.toggle('is-maximized');
    if (maxIcon) maxIcon.innerHTML = isMax ? '&#xE923;' : '&#xE922;';
  });
  context.displayScale.bindResFlyoutItems();
  resBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (resBtn)).disabled) return;
    context.displayScale.openResFlyout(resBtn, e);
  });

  scaleBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (scaleBtn)).disabled) return;
    context.flyoutMenus.toggleFlyoutMenu(scaleFlyout, e, scaleBtn);
  });
  scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
    item.addEventListener('click', () => {
      const nextZoom = item.getAttribute('data-console-zoom');
      context.flyoutMenus.closeAllFlyouts();
      const session = context.sessionTabs.activeSession();
      if (!session || !nextZoom) return;
      if (context.displayScale.usesGuestDesktopScale(session)) {
        const applyScale = () => {
          session.desktopScale = nextZoom === 'fit' ? 0 : (Number.parseInt(nextZoom, 10) || 100);
          if (session.liveStreamActive) {
            if (!context.displayScale.sendGuestResize(session)) {
              context.viewRender.showToast(t('虚拟机未应用新的分辨率'), 'error');
            }
          }
          context.viewRender.render();
        };
        if (session.liveStreamActive && context.inputClipboard.canTakeControl(session)) {
          context.inputClipboard.requestImplicitTakeover(session, applyScale, {
            onReject: () => context.viewRender.showToast(t('虚拟机未应用新的分辨率'), 'error')
          });
          return;
        }
        applyScale();
        return;
      }
      session.scaleMode = context.displayScale.normalizeScaleMode(nextZoom);
      context.viewRender.render();
    });
  });

  modeBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (modeBtn)).disabled) return;
    context.flyoutMenus.toggleFlyoutMenu(modeFlyout, e, modeBtn);
    void context.viewRender.refreshSessionMenu();
  });
  modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
    item.addEventListener('click', () => {
      if ((/** @type {HTMLInputElement} */ (item)).disabled) return;
      const targetMode = item.getAttribute('data-console-session');
      context.flyoutMenus.closeAllFlyouts();
      if (targetMode) {
        const session = context.sessionTabs.activeSession();
        if (session) session.ceiling = null;
        context.sessionTabs.applySessionMode(targetMode);
      }
    });
  });
  guestToolsBtn?.addEventListener('click', async () => {
    if ((/** @type {HTMLButtonElement} */ (guestToolsBtn)).disabled) return;
    const session = context.sessionTabs.activeSession();
    if (!session || session.guestToolsBusy || typeof toggleConsoleGuestTools !== 'function') return;
    context.flyoutMenus.closeAllFlyouts();
    const vmId = session.vm?.id;
    if (!vmId) return;
    const wasMounted = Boolean(session.guestTools?.mounted);
    session.guestToolsBusy = true;
    context.viewRender.render();
    try {
      const next = await toggleConsoleGuestTools(vmId, wasMounted);
      if (context.sessionTabs.activeSession()?.vm?.id === vmId && next) {
        session.guestTools = next;
      }
      context.viewRender.showToast(t(wasMounted ? '已弹出驱动光盘' : '已挂载驱动光盘，请在虚拟机中运行光驱内的安装程序'));
    } catch (err) {
      context.viewRender.showToast(err instanceof Error && err.message ? err.message : t('扩展不可用'), 'error');
    } finally {
      session.guestToolsBusy = false;
      context.viewRender.render();
    }
  });
  fsModeBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (fsModeBtn)).disabled) return;
    context.flyoutMenus.toggleFlyoutMenu(modeFlyout, e, fsModeBtn);
    void context.viewRender.refreshSessionMenu();
  });

  powerMainBtn?.addEventListener('click', () => {
    const session = context.sessionTabs.activeSession();
    if (!session || (/** @type {HTMLButtonElement} */ (powerMainBtn)).disabled) return;
    context.flyoutMenus.closeAllFlyouts();
    if (!session.vm.running) {
      context.powerActions.startActiveVm();
      return;
    }
    const isSavePrimary = context.powerActions.readDefaultPowerAction(session).toLowerCase() === 'save';
    void context.powerActions.handlePowerAction(session, isSavePrimary ? 'save' : 'shutdown');
  });

  powerDropBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (powerDropBtn)).disabled) return;
    context.powerActions.openPowerFlyout(powerDropBtn, false, e);
  });

  powerFlyout?.querySelectorAll('[data-console-power]').forEach((item) => {
    item.addEventListener('click', () => {
      if ((/** @type {HTMLInputElement} */ (item)).disabled) return;
      const act = item.getAttribute('data-console-power');
      context.flyoutMenus.closeAllFlyouts();
      const session = context.sessionTabs.activeSession();
      if (!session || !act) return;
      void context.powerActions.handlePowerAction(session, act);
    });
  });

  turnOffOkBtn?.addEventListener('click', () => context.powerActions.closeTurnOffConfirm(true));
  turnOffCancelBtn?.addEventListener('click', () => context.powerActions.closeTurnOffConfirm(false));
  fpsBtn?.addEventListener('click', () => {
    if (!(/** @type {HTMLButtonElement} */ (fpsBtn)).disabled) context.viewRender.toggleFpsOverlay();
  });
  fsFpsBtn?.addEventListener('click', () => {
    if (!(/** @type {HTMLButtonElement} */ (fsFpsBtn)).disabled) context.viewRender.toggleFpsOverlay();
  });
  fsSwitcherBtn?.addEventListener('click', (e) => context.flyoutMenus.openSwitcherFlyout(fsSwitcherBtn, e));
  fsPowerBtn?.addEventListener('click', (e) => {
    const session = context.sessionTabs.activeSession();
    if (!session || (/** @type {HTMLButtonElement} */ (fsPowerBtn)).disabled) return;
    if (!session.vm.running) {
      context.powerActions.startActiveVm();
      return;
    }
    context.powerActions.openPowerFlyout(fsPowerBtn, true, e);
  });
  fsResBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (fsResBtn)).disabled) return;
    context.displayScale.openResFlyout(fsResBtn, e);
  });
  fsZoomBtn?.addEventListener('click', (e) => {
    if ((/** @type {HTMLButtonElement} */ (fsZoomBtn)).disabled) return;
    context.flyoutMenus.toggleFlyoutMenu(scaleFlyout, e, fsZoomBtn);
  });
  fsMicBtn?.addEventListener('click', () => micBtn?.click());
  fsAudioBtn?.addEventListener('click', () => audioBtn?.click());
  fsShotBtn?.addEventListener('click', context.viewRender.takeScreenshot);

  fsBar?.addEventListener('contextmenu', (e) => {
    if (!fsCustomizeMenu) return;
    e.preventDefault();
    e.stopPropagation();
    context.flyoutMenus.closeAllFlyouts();
    context.flyoutMenus.clearFsHideTimer();
    fsCustomizeMenu.innerHTML = FS_BAR_ITEMS.map((item) => {
      const on = Boolean(consoleState.fsItems[item.key]);
      return `<button type="button" class="console-flyout-item" data-fs-custom-key="${context.viewRender.escapeHtml(item.key)}"><span class="fi" style="width:14px;font-size:11px;">${on ? '&#xE73E;' : ''}</span><span>${context.viewRender.escapeHtml(item.label)}</span></button>`;
    }).join('');
    fsCustomizeMenu.querySelectorAll('[data-fs-custom-key]').forEach((btn) => {
      btn.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const key = btn.getAttribute('data-fs-custom-key');
        if (!key) return;
        consoleState.fsItems[key] = !consoleState.fsItems[key];
        try { localStorage.setItem('exhyperv.console.fsBarItems', JSON.stringify(consoleState.fsItems)); } catch {}
        context.flyoutMenus.closeFsCustomizeMenu();
        context.viewRender.render();
      });
    });
    fsCustomizeMenu.hidden = false;
    const winRect = win.getBoundingClientRect();
    const mw = fsCustomizeMenu.offsetWidth || 164;
    const mh = fsCustomizeMenu.offsetHeight || 310;
    const viewW = window?.innerWidth || winRect.width || 1040;
    const viewH = window?.innerHeight || winRect.height || 680;
    const left = Math.max(4, Math.min(e.clientX, viewW - mw - 4));
    const top = Math.max(4, Math.min(e.clientY + 4, viewH - mh - 4));
    fsCustomizeMenu.style.left = `${Math.round(left)}px`;
    fsCustomizeMenu.style.top = `${Math.round(top)}px`;
  });
  document.addEventListener('click', () => {
    context.flyoutMenus.closeFsCustomizeMenu();
  });

  primaryActionBtn?.addEventListener('click', context.powerActions.startActiveVm);
  cadBtn?.addEventListener('click', context.inputClipboard.sendCad);
  fsCadBtn?.addEventListener('click', context.inputClipboard.sendCad);
  shotBtn?.addEventListener('click', context.viewRender.takeScreenshot);

  audioBtn?.addEventListener('click', () => {
    const session = context.sessionTabs.activeSession();
    if (!session || (/** @type {HTMLButtonElement} */ (audioBtn)).disabled) return;
    context.flyoutMenus.closeAllFlyouts();
    session.muted = !session.muted;
    context.viewRender.render();
  });

  micBtn?.addEventListener('click', () => {
    const session = context.sessionTabs.activeSession();
    if (!session || (/** @type {HTMLButtonElement} */ (micBtn)).disabled) return;
    context.flyoutMenus.closeAllFlyouts();
    if (session.micEnabled || session.micStarting) {
      context.audioMic.stopSessionMicrophone(session);
      context.viewRender.render();
    } else {
      void context.audioMic.startSessionMicrophone(session);
    }
  });

  // Automatic background host -> guest clipboard text sync (matching WinUI 3 ConsoleClipboardBridge)
  window?.addEventListener?.('focus', () => {
    const session = context.sessionTabs.activeSession();
    if (!consoleState.isOpen || !context.inputClipboard.canSendHostClipboard(session) || typeof navigator?.clipboard?.readText !== 'function') return;
    void navigator.clipboard.readText()
      .then((text) => {
        if (session === context.sessionTabs.activeSession()) context.inputClipboard.sendHostClipboardTextSilent(session, text);
      })
      .catch(() => {});
  });
  document.addEventListener('paste', (e) => {
    if (!consoleState.isOpen || context.inputClipboard.isEditableKeyboardTarget(e.target)) return;
    const session = context.sessionTabs.activeSession();
    if (!context.inputClipboard.canSendHostClipboard(session)) return;
    const text = e.clipboardData?.getData?.('text/plain');
    if (text) context.inputClipboard.sendHostClipboardTextSilent(session, text);
  });
  fullscreenBtn?.addEventListener('click', () => {
    if ((/** @type {HTMLButtonElement} */ (fullscreenBtn)).disabled) return;
    context.viewRender.setFullscreen(true);
  });
  fsExitBtn?.addEventListener('click', () => context.viewRender.setFullscreen(false));
  fsPinBtn?.addEventListener('click', () => {
    consoleState.fsPinned = !consoleState.fsPinned;
    if (consoleState.fsPinned) {
      consoleState.fsBarRevealed = true;
      context.flyoutMenus.clearFsHideTimer();
    } else {
      context.flyoutMenus.scheduleFsHideTimer();
    }
    context.viewRender.render();
  });

  win.addEventListener('mousemove', (e) => {
    if (!consoleState.isFullscreen || consoleState.fsPinned || !fsBar) return;
    const rect = win.getBoundingClientRect();
    if (e.clientY - rect.top <= (fsBar.hidden ? 8 : 44)) {
      consoleState.fsBarRevealed = true;
      fsBar.hidden = false;
      context.flyoutMenus.clearFsHideTimer();
    } else if (!fsBar.hidden && !context.flyoutMenus.hasOpenFsOverlayMenu()) {
      context.flyoutMenus.scheduleFsHideTimer();
    }
  });

  screenSurface?.addEventListener('click', () => {
    const session = context.sessionTabs.activeSession();
    if (!session || session.connState !== 'connected') return;
    if (context.sessionTabs.isSessionLive(session) && !isSessionDisplayReady(session)) return;
    if (context.inputClipboard.canTakeControl(session)) {
      context.inputClipboard.requestImplicitTakeover(session, null, { captureInput: true });
      return;
    }
    if (session.control?.hasControl === false) return;
    session.inputCaptured = true;
    screenSurface.focus({ preventScroll: true });
    context.viewRender.render();
  });

  screenSurface?.addEventListener('mousedown', (e) => {
    const session = context.sessionTabs.activeSession();
    if (!session || session.connState !== 'connected') return;
    if (context.sessionTabs.isSessionLive(session) && !isSessionDisplayReady(session)) return;
    context.inputClipboard.clearPendingPointerMove();
    const button = context.inputClipboard.mapPointerButton(e.button);
    if (context.inputClipboard.canTakeControl(session)) {
      if (e.button === 2) e.preventDefault();
      screenSurface.focus({ preventScroll: true });
      const coords = isSessionDisplayReady(session) ? context.inputClipboard.mapPointerCoords(session, e.clientX, e.clientY) : null;
      const pendingBtn = button !== 'None' && coords
        ? { downX: coords.x, downY: coords.y, button, stillDown: true, upX: coords.x, upY: coords.y }
        : null;
      if (pendingBtn) session._pendingTakeoverButton = pendingBtn;
      context.inputClipboard.requestImplicitTakeover(session, () => {
        if (!pendingBtn) return;
        context.socketStream.sendSocketJson(session, { type: 'pointer', x: pendingBtn.downX, y: pendingBtn.downY, button: pendingBtn.button, down: true, wheel: 0 });
        if (!pendingBtn.stillDown) {
          context.socketStream.sendSocketJson(session, { type: 'pointer', x: pendingBtn.upX, y: pendingBtn.upY, button: pendingBtn.button, down: false, wheel: 0 });
        }
      }, { captureInput: true });
      return;
    }
    if (session.control?.hasControl === false) return;
    session.inputCaptured = true;
    screenSurface.focus({ preventScroll: true });
    if (button === 'None') return;
    if (isSessionDisplayReady(session)) {
      const coords = context.inputClipboard.mapPointerCoords(session, e.clientX, e.clientY);
      if (coords) {
        context.socketStream.sendSocketJson(session, {
          type: 'pointer',
          x: coords.x,
          y: coords.y,
          button,
          down: true,
          wheel: 0
        });
      }
      if (e.button === 2) e.preventDefault();
    }
  });

  screenSurface?.addEventListener('mouseup', (e) => {
    const session = context.sessionTabs.activeSession();
    if (!isSessionDisplayReady(session)) return;
    context.inputClipboard.clearPendingPointerMove();
    const button = context.inputClipboard.mapPointerButton(e.button);
    if (button === 'None') return;
    const coords = context.inputClipboard.mapPointerCoords(session, e.clientX, e.clientY);
    if (session._takeoverInFlight && session._pendingTakeoverButton && session._pendingTakeoverButton.button === button) {
      session._pendingTakeoverButton.stillDown = false;
      if (coords) {
        session._pendingTakeoverButton.upX = coords.x;
        session._pendingTakeoverButton.upY = coords.y;
      }
      return;
    }
    if (coords) {
      context.socketStream.sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button,
        down: false,
        wheel: 0
      });
    }
  });

  screenSurface?.addEventListener('mousemove', (e) => {
    const session = context.sessionTabs.activeSession();
    if (!isSessionDisplayReady(session) || !session.inputCaptured) return;
    runtime.pendingPointerMove = { session, clientX: e.clientX, clientY: e.clientY };
    if (!runtime.pointerMoveRafId) {
      runtime.pointerMoveRafId = typeof requestAnimationFrame === 'function'
        ? requestAnimationFrame(context.inputClipboard.flushPendingPointerMove)
        : setTimeout(context.inputClipboard.flushPendingPointerMove, 16);
    }
  });

  screenSurface?.addEventListener('contextmenu', (e) => {
    const session = context.sessionTabs.activeSession();
    if (session?.liveStreamActive && session.connState === 'connected') {
      e.preventDefault();
    }
  });

  screenSurface?.addEventListener(
    'wheel',
    (e) => {
      const session = context.sessionTabs.activeSession();
      if (!isSessionDisplayReady(session)) return;
      context.inputClipboard.clearPendingPointerMove();
      e.preventDefault();
      if (e.deltaY === 0 || Math.abs(e.deltaX) > Math.abs(e.deltaY)) return;
      const coords = context.inputClipboard.mapPointerCoords(session, e.clientX, e.clientY);
      if (!coords) return;
      const wheelDelta = Math.max(-120, Math.min(120, Math.round((e.deltaY < 0 ? 1 : -1) * 120)));
      if (context.inputClipboard.canTakeControl(session)) {
        context.inputClipboard.requestImplicitTakeover(session, () => {
          context.socketStream.sendSocketJson(session, {
            type: 'pointer',
            x: coords.x,
            y: coords.y,
            button: 'None',
            down: false,
            wheel: wheelDelta
          });
        }, { captureInput: true });
        return;
      }
      context.socketStream.sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button: 'None',
        down: false,
        wheel: wheelDelta
      });
    },
    { passive: false }
  );

  document.addEventListener('keydown', (e) => {
    if (!consoleState.isOpen) return;
    if (context.inputClipboard.isEditableKeyboardTarget(e.target)) {
      if (e.key === 'Escape') context.flyoutMenus.closeAllFlyouts();
      return;
    }
    const session = context.sessionTabs.activeSession();
    if (e.key === 'Escape') {
      if (turnOffModal && !turnOffModal.hidden) {
        context.powerActions.closeTurnOffConfirm(false);
        return;
      }
      if (context.flyoutMenus.hasOpenFsOverlayMenu()) {
        context.flyoutMenus.closeAllFlyouts();
        context.flyoutMenus.closeFsCustomizeMenu();
        return;
      }
      if (session && session.inputCaptured) {
        context.inputClipboard.clearPendingPointerMove();
        if (session.liveStreamActive && session.connState === 'connected') {
          context.socketStream.sendSocketJson(session, { type: 'releaseAllInputs' });
        }
        session.inputCaptured = false;
        context.viewRender.render();
        return;
      }
      if (consoleState.isFullscreen) {
        context.viewRender.setFullscreen(false);
        return;
      }
    }
    if (session && isSessionDisplayReady(session) && context.inputClipboard.canTakeControl(session) && (session.inputCaptured || session._takeoverInFlight || e.target === screenSurface || document.activeElement === screenSurface)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        if (!e.repeat) {
          context.inputClipboard.requestImplicitTakeover(session, () => context.socketStream.sendSocketJson(session, { type: 'pause' }), { captureInput: true });
        }
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        const keyEntry = { scanCode: scan.scanCode, extended: scan.extended, stillDown: true };
        if (!session._pendingTakeoverKeys) session._pendingTakeoverKeys = [];
        session._pendingTakeoverKeys.push(keyEntry);
        context.inputClipboard.requestImplicitTakeover(session, () => {
          context.socketStream.sendSocketJson(session, { type: 'key', scanCode: keyEntry.scanCode, extended: keyEntry.extended, down: true });
          if (!keyEntry.stillDown) {
            context.socketStream.sendSocketJson(session, { type: 'key', scanCode: keyEntry.scanCode, extended: keyEntry.extended, down: false });
          }
        }, { captureInput: true });
      }
      return;
    }
    if (session && session.inputCaptured && isSessionDisplayReady(session)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        if (!e.repeat) {
          context.socketStream.sendSocketJson(session, { type: 'pause' });
        }
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        context.socketStream.sendSocketJson(session, {
          type: 'key',
          scanCode: scan.scanCode,
          extended: scan.extended,
          down: true
        });
      }
    }
  });

  document.addEventListener('keyup', (e) => {
    if (!consoleState.isOpen || context.inputClipboard.isEditableKeyboardTarget(e.target)) return;
    const session = context.sessionTabs.activeSession();
    if (session && session._takeoverInFlight && Array.isArray(session._pendingTakeoverKeys) && session._pendingTakeoverKeys.length) {
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        for (const k of session._pendingTakeoverKeys) {
          if (k.scanCode === scan.scanCode && k.extended === scan.extended && k.stillDown) {
            k.stillDown = false;
          }
        }
      }
      return;
    }
    if (session && session.inputCaptured && isSessionDisplayReady(session)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        context.socketStream.sendSocketJson(session, {
          type: 'key',
          scanCode: scan.scanCode,
          extended: scan.extended,
          down: false
        });
      }
    }
  });

  window.addEventListener('blur', () => {
    const session = context.sessionTabs.activeSession();
    if (!consoleState.isOpen || !session || !session.inputCaptured) return;
    context.inputClipboard.clearPendingPointerMove();
    if (session.liveStreamActive && session.connState === 'connected') {
      context.socketStream.sendSocketJson(session, { type: 'releaseAllInputs' });
    }
    session.inputCaptured = false;
    context.viewRender.render();
  });

  win.addEventListener('click', (e) => {
    if (
      !(/** @type {Element} */ (e.target))?.closest?.('.console-anchor') &&
      !(/** @type {Element} */ (e.target))?.closest?.('.console-flyout') &&
      !(/** @type {Element} */ (e.target))?.closest?.('#consoleFsSwitcherBtn, #consoleFsPowerBtn, #consoleFsResBtn, #consoleFsZoomBtn, #consoleFsModeBtn')
    ) {
      context.flyoutMenus.closeAllFlyouts();
    }
  });

  // Fallback window dragging (when opened outside WinOnWeb desktop)
  if (!isHostedInWinOnWeb) {
    let dragging = false;
    let dragStartX = 0;
    let dragStartY = 0;
    let startLeft = 0;
    let startTop = 0;

    titleBar?.addEventListener('mousedown', (e) => {
      if (
        (/** @type {Element} */ (e.target)).closest('.caption-buttons') ||
        (/** @type {Element} */ (e.target)).closest('.console-anchor') ||
        (/** @type {Element} */ (e.target)).closest('.console-icon-btn') ||
        (/** @type {Element} */ (e.target)).closest('.console-hdr-btn') ||
        (/** @type {Element} */ (e.target)).closest('.console-split-group') ||
        win.classList.contains('is-maximized') ||
        consoleState.isFullscreen
      ) {
        return;
      }
      dragging = true;
      const rect = win.getBoundingClientRect();
      win.style.left = `${rect.left}px`;
      win.style.top = `${rect.top}px`;
      win.style.transform = 'none';
      dragStartX = e.clientX;
      dragStartY = e.clientY;
      startLeft = rect.left;
      startTop = rect.top;
    });

    window.addEventListener('mousemove', (e) => {
      if (!dragging) return;
      const nextLeft = Math.max(8, Math.min(window.innerWidth - 180, startLeft + (e.clientX - dragStartX)));
      const nextTop = Math.max(8, Math.min(window.innerHeight - 80, startTop + (e.clientY - dragStartY)));
      win.style.left = `${nextLeft}px`;
      win.style.top = `${nextTop}px`;
    });

    window.addEventListener('mouseup', () => {
      dragging = false;
    });
  }

  applyStaticI18n(win);
  onLanguageChange(() => {
    applyStaticI18n(win);
    if (consoleState.isOpen) context.viewRender.render();
  });
}
