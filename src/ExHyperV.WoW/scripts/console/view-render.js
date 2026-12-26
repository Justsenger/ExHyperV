import { formatNoticePayload, noticeSeverity, openNoticeDetailsModal, scheduleNoticeDismiss } from '../notice-modal.js';
import {
  computeExactSurfaceCssDimensions,
  computeNormalizedCursorMetrics,
  computeScaledSurfaceCssDimensions,
  createConsoleRenderer
} from '../console-wire.js';
import { hasSessionFrame, isSessionDisplayReady } from './session-helpers.js';
import { t, tf } from '../i18n.js';
import { evaluateLocalFieldCondition } from '../vm-conditions.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createViewRender(context) {
  const {
    getShowExtensionEntries, getExtensionReason, getHostEnhancedSessionEnabled, isExternalExtensionAvailable, getConsoleGuestTools, getTheme, getAccentHex, onDragSpacerRect, onFullscreenChange
  } = context.options;
  const { runtime } = context;
  const {
    liveCanvas, fpsBadge, toastEl, toastTextEl, win, dragSpacer, switcherOsIcon, switcherName,
    switcherBtn, emptyOs, fsVmName, fsSwitcherBtn, guestHostname, remotePointer, powerSplit,
    powerMainBtn, powerMainIcon, fsPowerBtn, fsPowerIcon, powerDropBtn, powerFlyout, resAnchor,
    resBtn, resLabel, fsResBtn, fsResLabel, resFlyout, scaleBtn, scaleLabel, fsZoomBtn, fsZoomLabel,
    scaleFlyout, modeBtn, modeLabel, modeFlyout, guestToolsSep, guestToolsBtn, guestToolsLabel, fsModeBtn, fsModeLabel, cadBtn, fsCadBtn, fpsBtn,
    fsFpsBtn, shotBtn, fsShotBtn, fsAudioBtn, fsAudioIcon, audioBtn, audioIcon, micBtn, micIcon,
    fsMicBtn, fsMicIcon, fsSep, fullscreenIcon, fullscreenBtn, guestResLabel, guestSessionTag,
    viewport, guestDesktop, screenSurface, emptyState, emptySpinner, emptyTitle, emptyDesc,
    primaryActionBtn, primaryActionIcon, primaryActionText, emptyCard, emptyActions, fsBar, fsPinBtn, fsCustomizeMenu
  } = context.elements;
  const { consoleState } = context;

  const modeNames = { get basic() { return t('基本会话'); }, get enhanced() { return t('增强会话'); }, get external() { return t('极致会话'); } };
  let fpsIntervalId = null;
  let fpsFrameCount = 0;
  let fpsPrevCount = 0;
  let fpsPrevDt = 0;
  let fpsSampleTs = 0;
  const showExtensionEntriesEnabled = () => {
    if (typeof getShowExtensionEntries === 'function') return Boolean(getShowExtensionEntries());
    return true;
  };

  function ensureRenderer() {
    if (!runtime.renderer && liveCanvas) {
      runtime.renderer = createConsoleRenderer(liveCanvas, {
        onDisplayed(sequence) {
          if (fpsIntervalId !== null && consoleState.showFps) {
            fpsFrameCount += 1;
          }
          const session = context.sessionTabs.activeSession();
          if (session?.protocol === 2 && Number.isSafeInteger(sequence)) context.socketStream.sendSocketJson(session, { type: 'displayed', sequence });
        },
        onCodecError: (_codec, _err) => {
          const session = context.sessionTabs.activeSession();
          if (!session || !session.ws || session.ws.readyState !== WebSocket.OPEN) return;
          if (session.activeEncoding === 'h264') {
            session.h264RuntimeFailed = true;
            const fallback = typeof DecompressionStream !== 'undefined' ? 'deflate' : 'png';
            session.activeEncoding = fallback;
            if (session.encodingPref === 'h264') session.encodingPref = 'auto';
            context.socketStream.sendSocketJson(session, { type: 'setEncoding', encoding: fallback });
            render();
            showToast(t('无法使用硬件解码，已切换到压缩流'));
          }
        },
        onNeedKeyFrame: () => {
          const session = context.sessionTabs.activeSession();
          if (session?.liveStreamActive) {
            context.socketStream.sendSocketJson(session, { type: 'captureFrame' });
          }
        }
      });
    }
    return runtime.renderer;
  }

  function stopFpsTracking(session = null) {
    if (fpsIntervalId !== null) {
      clearInterval(fpsIntervalId);
      fpsIntervalId = null;
    }
    fpsFrameCount = 0;
    fpsPrevCount = 0;
    fpsPrevDt = 0;
    fpsSampleTs = 0;
    if (session) session.currentFps = null;
  }

  function updateFpsBadgeText(session, showLiveCanvas) {
    if (!fpsBadge) return;
    const connected = session?.connState === 'connected';
    const waitingFirstFrame = Boolean(connected && context.sessionTabs.isSessionLive(session) && !hasSessionFrame(session));
    fpsBadge.hidden = !consoleState.showFps || !connected || waitingFirstFrame;
    if (fpsBadge.hidden) return;
    if (!context.sessionTabs.isSessionLive(session)) {
      fpsBadge.textContent = '60 FPS';
      return;
    }
    if (showLiveCanvas && session.currentFps !== null && Number.isFinite(Number(session.currentFps))) {
      fpsBadge.textContent = `${Math.max(0, Math.round(Number(session.currentFps)))} FPS`;
    } else {
      fpsBadge.textContent = '-- FPS';
    }
  }

  function syncFpsTracking(session, showLiveCanvas) {
    const shouldTrack = Boolean(consoleState.isOpen && consoleState.showFps && showLiveCanvas && context.sessionTabs.isSessionLive(session));
    if (shouldTrack) {
      if (fpsIntervalId === null) {
        fpsFrameCount = 0;
        fpsPrevCount = 0;
        fpsPrevDt = 0;
        fpsSampleTs = typeof performance !== 'undefined' ? performance.now() : Date.now();
        session.currentFps = null;
        fpsIntervalId = setInterval(() => {
          const cur = context.sessionTabs.activeSession();
          const curLive = Boolean(cur && cur.connState === 'connected' && cur.liveStreamActive && hasSessionFrame(cur) && context.sessionTabs.isSessionLive(cur));
          if (!consoleState.isOpen || !consoleState.showFps || !curLive) {
            stopFpsTracking(cur);
            updateFpsBadgeText(cur, false);
            return;
          }
          const now = typeof performance !== 'undefined' ? performance.now() : Date.now();
          const count = fpsFrameCount;
          fpsFrameCount = 0;
          const dt = (now - fpsSampleTs) / 1000;
          fpsSampleTs = now;
          if (dt > 0.05) {
            const totalDt = fpsPrevDt + dt;
            const totalFrames = fpsPrevCount + count;
            cur.currentFps = totalDt > 0 ? Math.max(0, Math.round(totalFrames / totalDt)) : 0;
            fpsPrevCount = count;
            fpsPrevDt = dt;
          }
          updateFpsBadgeText(cur, true);
        }, 500);
      }
    } else {
      stopFpsTracking(session);
    }
    updateFpsBadgeText(session, showLiveCanvas);
  }

  function showToast(text, severity = 'info') {
    if (!toastEl || !toastTextEl || !text) return;
    clearTimeout(runtime.toastTimer);
    severity = noticeSeverity(text, severity);
    const icons = { info: '\uE946', success: '\uE73E', warning: '\uF13C', error: '\uE711' };
    toastEl.classList.remove('is-info', 'is-success', 'is-warning', 'is-error');
    toastEl.classList.add('is-' + severity);
    toastEl.querySelector('.winui-floating-banner-badge .fi').textContent = icons[severity];
    const formatted = formatNoticePayload(text);
    toastTextEl.textContent = formatted.summary;
    toastEl.hidden = false;
    const close = () => {
      clearTimeout(runtime.toastTimer);
      runtime.toastTimer = null;
      toastEl.hidden = true;
    };
    (/** @type {HTMLButtonElement} */ (toastEl.querySelector('.winui-floating-banner-close'))).onclick = close;
    (/** @type {HTMLButtonElement} */ (toastEl.querySelector('.winui-floating-banner-details'))).onclick = () => openNoticeDetailsModal(formatted.detail, '', win);
    runtime.toastTimer = scheduleNoticeDismiss(toastEl, severity, formatted.hasDetails, close);
  }

  function escapeHtml(text) {
    return String(text ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function syncTheme() {
    const theme = getTheme ? getTheme() : 'dark';
    const accent = getAccentHex ? getAccentHex() : '#4CC2FF';
    win.setAttribute('data-theme', theme === 'light' ? 'light' : 'dark');
    win.style.setProperty('--VmHeaderCheckedBrush', accent);
  }

  function notifyDragSpacerRect() {
    if (!dragSpacer || typeof onDragSpacerRect !== 'function') return;
    requestAnimationFrame(() => {
      const r = dragSpacer.getBoundingClientRect();
      onDragSpacerRect({ left: Math.round(r.left), width: Math.max(0, Math.round(r.width)) });
    });
  }

  async function refreshSessionMenu() {
    render();
    const session = context.sessionTabs.activeSession();
    const extAuthorized = typeof isExternalExtensionAvailable === 'function' ? Boolean(isExternalExtensionAvailable()) : false;
    if (!session || !showExtensionEntriesEnabled() || !extAuthorized || typeof getConsoleGuestTools !== 'function') {
      if (session) {
        session.guestTools = { available: false, mounted: false, canChange: false };
        render();
      }
      return;
    }
    const vmId = session.vm?.id;
    if (!vmId) return;
    try {
      const status = await getConsoleGuestTools(vmId);
      if (context.sessionTabs.activeSession()?.vm?.id !== vmId) return;
      session.guestTools = status && status.available ? status : { available: false, mounted: false, canChange: false };
      render();
    } catch {
      if (context.sessionTabs.activeSession()?.vm?.id === vmId) {
        session.guestTools = { available: false, mounted: false, canChange: false };
        render();
      }
    }
  }

  function render() {
    const session = context.sessionTabs.activeSession();
    if (!session) return;

    const vm = session.vm;
    const adv = session.adv;
    const isGen1 = vm.generation === 1 || vm.gen === 1;
    const consoleOff = context.sessionTabs.isConsoleDisabled(vm, adv);
    const isRunning = Boolean(vm.running);

    if (consoleOff && session.connState !== 'connecting') {
      if (session.ws || session.liveStreamActive) runtime.renderer?.reset();
      context.socketStream.closeSessionSocket(session);
      session.connState = 'disabled';
      session.inputCaptured = false;
    } else if (!isRunning && session.connState !== 'connecting') {
      if (session.ws || session.liveStreamActive) runtime.renderer?.reset();
      context.socketStream.closeSessionSocket(session);
      session.connState = 'stopped';
      session.inputCaptured = false;
    }

    const vmName = vm.name || t('虚拟机');
    const osPath = vm.osIcon ? `/ui-design/os/${vm.osIcon}` : '/ui-design/os/Windows.svg';

    if (switcherOsIcon) switcherOsIcon.src = osPath;
    if (switcherName) switcherName.textContent = vmName;
    if (switcherBtn) switcherBtn.title = vmName;

    if (emptyOs) emptyOs.src = osPath;
    if (fsVmName) fsVmName.textContent = vmName;
    if (fsSwitcherBtn) fsSwitcherBtn.title = vmName;
    if (guestHostname) guestHostname.textContent = vmName.toUpperCase().replace(/[^A-Z0-9-]/g, '-');

    const external = session.mode === 'external';
    const isEnhanced = session.mode !== 'basic';
    const guestDesktopScale = context.displayScale.usesGuestDesktopScale(session);
    const canOperate = context.inputClipboard.canOperateControl(session);
    const displayModesList = context.displayScale.getDeduplicatedDisplayModes(session);
    if (remotePointer) {
      const pos = session.remotePosition, shape = session.remoteShape;
      remotePointer.hidden = !(session.liveStreamActive && pos?.visible && !pos.composited && pos.coordinateSpace === 'DesktopPixels' && shape?.png && session.frameWidth);
      if (!remotePointer.hidden) {
        const guestScale = context.displayScale.cursorGuestScale(session);
        const metrics = computeNormalizedCursorMetrics(
          shape.width,
          shape.height,
          shape.hotX,
          shape.hotY,
          context.displayScale.getCurrentDpr(),
          guestScale
        );
        (/** @type {HTMLImageElement} */ (remotePointer)).src = 'data:image/png;base64,' + shape.png;
        remotePointer.style.left = `calc(${(pos.x * 100) / session.frameWidth}% - ${metrics.dipHotX}px)`;
        remotePointer.style.top = `calc(${(pos.y * 100) / session.frameHeight}% - ${metrics.dipHotY}px)`;
        remotePointer.style.width = `${metrics.dipWidth}px`;
        remotePointer.style.height = `${metrics.dipHeight}px`;
      }
    }
    const connected = session.connState === 'connected';
    const hasLiveFrame = hasSessionFrame(session);
    const waitingFirstFrame = Boolean(connected && context.sessionTabs.isSessionLive(session) && !hasLiveFrame);
    const showLiveCanvas = Boolean(connected && session.liveStreamActive && hasLiveFrame);
    const hasDisplayModes = displayModesList.length > 0;
    const canChangeRes = context.sessionTabs.isSessionLive(session)
      ? Boolean(
          isRunning &&
          connected &&
          canOperate &&
          (external
            ? (hasDisplayModes || session.capabilities?.supportsResize === true)
            : (isEnhanced && !isGen1 && (hasDisplayModes || !session.capabilities || session.capabilities.supportsResize !== false)))
        )
      : Boolean(isRunning && isEnhanced && !isGen1);
    const enhancedScaleVal = session.desktopScale >= 100 ? `${session.desktopScale}%` : 'fit';
    const normalizedScaleMode = context.displayScale.normalizeScaleMode(session.scaleMode);
    if (session.scaleMode !== normalizedScaleMode) session.scaleMode = normalizedScaleMode;
    const zoomVal = guestDesktopScale ? enhancedScaleVal : normalizedScaleMode;
    const isMuted = Boolean(session.muted);

    const primaryPowerAction = context.powerActions.readDefaultPowerAction(session);
    const isSavePrimary = primaryPowerAction.toLowerCase() === 'save';
    const busyPower = Boolean(session.busyPower);
    const turnOffPending = Boolean(busyPower && session.activePowerAction === 'turnoff');

    if (powerSplit) powerSplit.hidden = false;
    if (powerMainBtn) {
      (/** @type {HTMLButtonElement} */ (powerMainBtn)).disabled = busyPower;
      powerMainBtn.title = !isRunning ? t('启动') : (isSavePrimary ? t('保存') : t('关机'));
      const iconEl = powerMainIcon || powerMainBtn.querySelector('.fi');
      if (iconEl) {
        if (!isRunning) {
          iconEl.className = 'fi fi-fluent-filled';
          iconEl.innerHTML = '&#xF610;';
        } else {
          iconEl.className = 'fi fi-fluent';
          iconEl.innerHTML = isSavePrimary ? '&#xF680;' : '&#xF60F;';
        }
      }
    }
    if (fsPowerBtn) {
      (/** @type {HTMLButtonElement} */ (fsPowerBtn)).disabled = isRunning ? turnOffPending : busyPower;
      fsPowerBtn.title = !isRunning ? t('启动') : t('电源');
      if (fsPowerIcon) {
        fsPowerIcon.className = !isRunning ? 'fi fi-fluent-filled' : 'fi fi-fluent';
        fsPowerIcon.innerHTML = !isRunning ? '&#xF610;' : (isSavePrimary ? '&#xF680;' : '&#xF60F;');
      }
    }
    if (powerDropBtn) {
      (/** @type {HTMLButtonElement} */ (powerDropBtn)).disabled = !isRunning || turnOffPending;
      powerDropBtn.title = t('更多电源操作');
    }
    if (!isRunning && powerFlyout) powerFlyout.hidden = true;
    powerFlyout?.querySelectorAll('[data-console-power]').forEach((item) => {
      const act = item.getAttribute('data-console-power');
      if (act) (/** @type {HTMLInputElement} */ (item)).disabled = !context.powerActions.canRunPower(session, act);
    });

    if (resAnchor) resAnchor.hidden = false;
    let displayedRes = '';
    if (showLiveCanvas && session.frameWidth > 0 && session.frameHeight > 0 && !context.displayScale.usesLocalScale(session)) {
      displayedRes = `${session.frameWidth}x${session.frameHeight}`;
    } else if (isEnhanced) {
      if (session.resolution && session.resolution !== 'auto') {
        displayedRes = session.resolution;
      } else {
        const target = context.displayScale.resolveTargetResolution(session);
        displayedRes = `${target.width}x${target.height}`;
      }
    } else if (connected && !context.sessionTabs.isSessionLive(session)) {
      displayedRes = '1024x768';
    }
    const hasHeaderRes = Boolean(displayedRes);
    const headerResText = hasHeaderRes ? context.displayScale.formatHeaderResText(displayedRes) : '';
    const resTip = session.mode !== 'basic' || !hasHeaderRes
      ? t('调整增强会话分辨率')
      : t('当前画面分辨率（基本会话不支持调整分辨率）');
    const readoutColor = !canChangeRes && hasHeaderRes ? 'rgba(255, 255, 255, 0.72)' : '';
    if (resBtn) {
      (/** @type {HTMLButtonElement} */ (resBtn)).disabled = !canChangeRes;
      resBtn.title = resTip;
    }
    if (resLabel) {
      resLabel.textContent = headerResText;
      resLabel.hidden = !hasHeaderRes;
      resLabel.style.color = readoutColor;
    }
    if (fsResBtn) {
      (/** @type {HTMLButtonElement} */ (fsResBtn)).disabled = !canChangeRes;
      fsResBtn.title = resTip;
    }
    if (fsResLabel) {
      fsResLabel.textContent = headerResText;
      fsResLabel.hidden = !hasHeaderRes;
      fsResLabel.style.color = readoutColor;
    }
    if (resFlyout && !resFlyout.hidden) {
      context.displayScale.populateResFlyout(session);
    }

    if (scaleBtn) {
      (/** @type {HTMLButtonElement} */ (scaleBtn)).disabled = !connected || consoleOff;
      scaleBtn.title = guestDesktopScale ? t('调整增强会话桌面缩放') : t('画面缩放');
    }
    const zoomText = (zoomVal === 'fit' || zoomVal === 'auto') ? t('自动') : zoomVal;
    if (scaleLabel) scaleLabel.textContent = zoomText;
    if (fsZoomBtn) {
      (/** @type {HTMLButtonElement} */ (fsZoomBtn)).disabled = !connected || consoleOff;
      fsZoomBtn.title = scaleBtn?.title || t('画面缩放');
    }
    if (fsZoomLabel) fsZoomLabel.textContent = zoomText;
    scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
      const z = item.getAttribute('data-console-zoom');
      const scope = item.getAttribute('data-console-zoom-scope');
      if (scope === 'enhanced') (/** @type {HTMLElement} */ (item)).hidden = !guestDesktopScale;
      else if (scope === 'basic') (/** @type {HTMLElement} */ (item)).hidden = guestDesktopScale;
      item.classList.toggle('is-selected', z === zoomVal || (z === 'fit' && zoomVal === 'auto'));
    });

    if (modeBtn) {
      (/** @type {HTMLButtonElement} */ (modeBtn)).disabled = !isRunning || consoleOff;
      modeBtn.title = tf('切换会话模式 / {0}', modeNames[session.mode]);
    }
    if (modeLabel) modeLabel.textContent = modeNames[session.mode];
    const showExtEntry = showExtensionEntriesEnabled();
    const enhancedExplicitOff =
      session.adv?.enhancedAvailable === false ||
      session.vm?.enhancedAvailable === false ||
      session.capabilities?.enhancedAvailable === false;
    const canEnhanced = isRunning && !consoleOff && !enhancedExplicitOff;
    const canExternal = external || (typeof isExternalExtensionAvailable === 'function' ? Boolean(isExternalExtensionAvailable()) : true);
    modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
      const m = item.getAttribute('data-console-session');
      const row = m ? modeFlyout.querySelector(`[data-console-session-row="${m}"]`) : null;
      const badge = m ? modeFlyout.querySelector(`[data-console-session-info="${m}"]`) : null;
      item.classList.toggle('is-selected', m === session.mode);
      if (m === 'enhanced') {
        (/** @type {HTMLInputElement} */ (item)).disabled = !canEnhanced;
        const hostEnhanced = typeof getHostEnhancedSessionEnabled === 'function' ? getHostEnhancedSessionEnabled() : null;
        const reason = canEnhanced
          ? ''
          : hostEnhanced === false
            ? t('宿主未开启增强会话模式')
            : hostEnhanced === true
              ? t('虚拟机未就绪或不支持')
              : t('当前不可用');
        (/** @type {HTMLElement} */ (item)).title = '';
        if (badge) {
          (/** @type {HTMLElement} */ (badge)).hidden = !reason;
          (/** @type {HTMLElement} */ (badge)).title = reason;
        }
        row?.classList.toggle('has-info', Boolean(reason));
      }
      if (m === 'external') {
        const hideExternal = !showExtEntry && !external;
        if (row) (/** @type {HTMLElement} */ (row)).hidden = hideExternal;
        else (/** @type {HTMLElement} */ (item)).hidden = hideExternal;
        (/** @type {HTMLInputElement} */ (item)).disabled = !canExternal;
        const reason = canExternal ? '' : getExtensionReason?.() || t('需要先安装扩展');
        (/** @type {HTMLElement} */ (item)).title = '';
        if (badge) {
          (/** @type {HTMLElement} */ (badge)).hidden = !reason;
          (/** @type {HTMLElement} */ (badge)).title = reason;
        }
        row?.classList.toggle('has-info', Boolean(reason));
      }
    });
    const extAuthorized = typeof isExternalExtensionAvailable === 'function' ? Boolean(isExternalExtensionAvailable()) : false;
    const showGuestTools = Boolean(showExtEntry && extAuthorized && session.guestTools?.available);
    if (guestToolsSep) guestToolsSep.hidden = !showGuestTools;
    if (guestToolsBtn) {
      guestToolsBtn.hidden = !showGuestTools;
      const mounted = Boolean(session.guestTools?.mounted);
      guestToolsBtn.classList.toggle('is-selected', mounted);
      (/** @type {HTMLButtonElement} */ (guestToolsBtn)).disabled = Boolean(session.guestToolsBusy || !session.guestTools?.canChange);
      if (guestToolsLabel) guestToolsLabel.textContent = t(mounted ? '弹出驱动光盘' : '挂载驱动光盘');
    }
    if (fsModeBtn) {
      fsModeBtn.classList.toggle('is-active', isEnhanced);
      (/** @type {HTMLButtonElement} */ (fsModeBtn)).disabled = !isRunning || consoleOff;
      fsModeBtn.title = tf('切换会话模式 / {0}', modeNames[session.mode]);
    }
    if (fsModeLabel) fsModeLabel.textContent = modeNames[session.mode];

    if (cadBtn) {
      cadBtn.hidden = false;
      (/** @type {HTMLButtonElement} */ (cadBtn)).disabled = !connected || !hasLiveFrame || !canOperate;
    }
    if (fsCadBtn) {
      (/** @type {HTMLButtonElement} */ (fsCadBtn)).disabled = !connected || !hasLiveFrame || !canOperate;
    }
    if (fpsBtn) {
      (/** @type {HTMLButtonElement} */ (fpsBtn)).disabled = !connected || consoleOff;
      fpsBtn.classList.toggle('is-active', consoleState.showFps && connected && !consoleOff);
    }
    if (fsFpsBtn) {
      (/** @type {HTMLButtonElement} */ (fsFpsBtn)).disabled = !connected || consoleOff;
      fsFpsBtn.classList.toggle('is-active', consoleState.showFps && connected && !consoleOff);
    }
    syncFpsTracking(session, showLiveCanvas);
    if (shotBtn) (/** @type {HTMLButtonElement} */ (shotBtn)).disabled = !connected || !hasLiveFrame;
    if (fsShotBtn) (/** @type {HTMLButtonElement} */ (fsShotBtn)).disabled = !connected || !hasLiveFrame;

    const features = context.sessionTabs.resolveSessionConsoleFeatures(session);
    const audioOutBlocked = !connected || !isEnhanced || !features.audioOutput;
    const audioTip = !connected || !isEnhanced || (external && !features.audioOutput)
      ? t('当前会话无法播放虚拟机声音')
      : !features.audioOutput
        ? t('已在“高级 / 控制台”中关闭该虚拟机的声音输出')
        : isMuted
          ? t('开启虚拟机音频')
          : t('静音虚拟机音频');
    if (fsAudioBtn) {
      (/** @type {HTMLButtonElement} */ (fsAudioBtn)).disabled = audioOutBlocked;
      fsAudioBtn.classList.toggle('is-active', false);
      fsAudioBtn.title = audioTip;
    }
    if (fsAudioIcon) fsAudioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';
    if (audioBtn) {
      (/** @type {HTMLButtonElement} */ (audioBtn)).disabled = audioOutBlocked;
      audioBtn.classList.toggle('is-checked', false);
      audioBtn.title = audioTip;
    }
    if (audioIcon) audioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';

    const micReady = connected && context.audioMic.canControlMicrophone(session) && isEnhanced && features.audioInput;
    const micActive = Boolean(session.micEnabled);
    const micLive = micReady && micActive;
    const micTip = !connected || !isEnhanced || (external && !features.audioInput)
      ? t('当前会话无法使用宿主机麦克风')
      : !features.audioInput
        ? t('已在“高级 / 控制台”中关闭该虚拟机的麦克风输入')
        : micLive
          ? t('关闭麦克风输入')
          : t('开启麦克风输入');
    if (micBtn) {
      micBtn.hidden = false;
      (/** @type {HTMLButtonElement} */ (micBtn)).disabled = !micReady;
      micBtn.classList.toggle('is-recording', micLive);
      micBtn.title = micTip;
    }
    if (micIcon) micIcon.innerHTML = micLive ? '&#xE720;' : '&#xF781;';
    if (fsMicBtn) {
      (/** @type {HTMLButtonElement} */ (fsMicBtn)).disabled = !micReady;
      fsMicBtn.classList.toggle('is-active', micLive);
      fsMicBtn.title = micTip;
    }
    if (fsMicIcon) fsMicIcon.innerHTML = micLive ? '&#xE720;' : '&#xF781;';

    const fsItems = consoleState.fsItems;
    if (fsSwitcherBtn) fsSwitcherBtn.hidden = !fsItems.vmName;
    if (fsSep) fsSep.hidden = !fsItems.vmName;
    if (fsPowerBtn) fsPowerBtn.hidden = !fsItems.power;
    if (fsResBtn) fsResBtn.hidden = !fsItems.resolution;
    if (fsZoomBtn) fsZoomBtn.hidden = !fsItems.zoom;
    if (fsModeBtn) fsModeBtn.hidden = !fsItems.mode;
    if (fsAudioBtn) fsAudioBtn.hidden = !fsItems.audio;
    if (fsMicBtn) fsMicBtn.hidden = !fsItems.mic;
    if (fsCadBtn) fsCadBtn.hidden = !fsItems.sas;
    if (fsFpsBtn) fsFpsBtn.hidden = !fsItems.fps;
    if (fsShotBtn) fsShotBtn.hidden = !fsItems.screenshot;

    if (fullscreenIcon) fullscreenIcon.innerHTML = consoleState.isFullscreen ? '&#xE688;' : '&#xE685;';
    if (fullscreenBtn) {
      (/** @type {HTMLButtonElement} */ (fullscreenBtn)).disabled = !consoleState.isFullscreen && (!connected || consoleOff);
      fullscreenBtn.title = consoleState.isFullscreen ? t('退出全屏') : t('全屏显示');
    }

    const displayRes = hasHeaderRes ? context.displayScale.formatResText(displayedRes) : '1024 × 768';
    if (guestResLabel) guestResLabel.textContent = displayRes;
    if (guestSessionTag) guestSessionTag.textContent = modeNames[session.mode];

    const useViewportZoom = !guestDesktopScale && zoomVal !== 'fit';
    if (viewport) viewport.classList.toggle('is-actual-scale', useViewportZoom);
    if (liveCanvas) liveCanvas.hidden = !showLiveCanvas;
    if (guestDesktop) guestDesktop.hidden = showLiveCanvas;
    let crispCanvas = false;
    if (screenSurface) {
      screenSurface.classList.toggle('is-captured', connected && session.inputCaptured);
      screenSurface.style.cursor = showLiveCanvas ? (session.remotePosition ? 'none' : session.cursorStyle || 'default') : '';
      const dpr = context.displayScale.getCurrentDpr();
      if (useViewportZoom) {
        const rw = showLiveCanvas && session.frameWidth ? session.frameWidth : (context.displayScale.parseResolutionTuple(isEnhanced ? session.resolution : '1024x768').width);
        const rh = showLiveCanvas && session.frameHeight ? session.frameHeight : (context.displayScale.parseResolutionTuple(isEnhanced ? session.resolution : '1024x768').height);
        const scaled = computeScaledSurfaceCssDimensions(rw, rh, zoomVal, dpr);
        screenSurface.style.width = `${scaled.width}px`;
        screenSurface.style.height = `${scaled.height}px`;
        crispCanvas = scaled.crisp;
      } else if (showLiveCanvas && liveCanvas?.width > 0 && liveCanvas?.height > 0 && viewport) {
        const vpRect = viewport.getBoundingClientRect?.();
        const exact = computeExactSurfaceCssDimensions(
          liveCanvas.width,
          liveCanvas.height,
          Number(vpRect?.width) || Number(viewport.clientWidth) || 0,
          Number(vpRect?.height) || Number(viewport.clientHeight) || 0,
          dpr
        );
        if (exact) {
          screenSurface.style.width = `${exact.width}px`;
          screenSurface.style.height = `${exact.height}px`;
          crispCanvas = Boolean(exact.crisp);
        } else {
          screenSurface.style.width = '';
          screenSurface.style.height = '';
        }
      } else {
        screenSurface.style.width = '';
        screenSurface.style.height = '';
      }
    }
    if (liveCanvas) liveCanvas.classList.toggle('is-crisp', crispCanvas);

    if (emptyState && emptySpinner && emptyOs && emptyTitle && emptyDesc && primaryActionBtn) {
      if (connected && !waitingFirstFrame) {
        emptyState.hidden = true;
        win.classList.remove('is-standby');
      } else {
        emptyState.hidden = false;
        const isConnecting = session.connState === 'connecting' || waitingFirstFrame;
        win.classList.toggle('is-standby', !isConnecting);
        emptyCard?.classList.toggle('is-minimal', isConnecting);
        emptyOs.classList.toggle('is-disabled-os', !isConnecting && session.connState === 'disabled');
        if (isConnecting) {
          emptySpinner.hidden = false;
          emptyOs.hidden = true;
          emptyTitle.textContent = t('正在连接…');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = true;
        } else if (session.connState === 'disabled') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = t('控制台已被禁用');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          const enableCond = evaluateLocalFieldCondition('Console.BasicEnabled', session.vm, {
            shielded: Boolean(session.adv?.shielding)
          });
          primaryActionBtn.hidden = false;
          if (primaryActionIcon) {
            primaryActionIcon.className = 'fi';
            primaryActionIcon.innerHTML = '&#xE73E;';
          }
          if (primaryActionText) primaryActionText.textContent = t('启用');
          else primaryActionBtn.textContent = t('启用');
          (/** @type {HTMLButtonElement} */ (primaryActionBtn)).disabled = busyPower || Boolean(session.busyEnableConsole) || !enableCond.canModify;
          primaryActionBtn.title = enableCond.canModify ? t('启用') : (enableCond.reason || t('启用'));
        } else if (session.connState === 'disconnected') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = t('连接已断开');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = false;
          if (primaryActionIcon) {
            primaryActionIcon.className = 'fi fi-fluent';
            primaryActionIcon.innerHTML = '&#xF13E;';
          }
          if (primaryActionText) primaryActionText.textContent = t('重新连接');
          else primaryActionBtn.textContent = t('重新连接');
          primaryActionBtn.title = session.liveError || t('重新连接');
        } else {
          const rawState = String(session.vm?.state || '').toLowerCase();
          const isSaved = rawState === 'saved';
          const isPaused = rawState === 'suspended' || rawState === 'paused';
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = isSaved
            ? t('虚拟机已保存')
            : isPaused
              ? t('虚拟机已暂停')
              : t('虚拟机已关机');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = false;
          if (primaryActionIcon) {
            primaryActionIcon.className = 'fi fi-fluent-filled';
            primaryActionIcon.innerHTML = '&#xF610;';
          }
          const actionLabel = (isSaved || isPaused) ? t('恢复') : t('启动');
          if (primaryActionText) primaryActionText.textContent = actionLabel;
          else primaryActionBtn.textContent = actionLabel;
          (/** @type {HTMLButtonElement} */ (primaryActionBtn)).disabled = busyPower;
          primaryActionBtn.title = actionLabel;
        }
        if (session.connState === 'disconnected') (/** @type {HTMLButtonElement} */ (primaryActionBtn)).disabled = false;
        if (emptyActions) emptyActions.hidden = primaryActionBtn.hidden;
      }
    }

    win.classList.toggle('is-fullscreen', consoleState.isFullscreen);
    if (fsBar) fsBar.hidden = !consoleState.isFullscreen || (!consoleState.fsPinned && !consoleState.fsBarRevealed);
    if (fsPinBtn) fsPinBtn.classList.toggle('is-pinned', consoleState.fsPinned);

    notifyDragSpacerRect();
  }

  const toggleFpsOverlay = () => {
    context.flyoutMenus.closeAllFlyouts();
    consoleState.showFps = !consoleState.showFps;
    render();
  };

  function downloadScreenshotBlob(session, blob) {
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    const stamp = new Date().toISOString().replace(/[:.]/g, '-');
    link.href = url;
    link.download = `${session.vm.name || session.vm.id}-${stamp}.png`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    showToast(t('已保存控制台截图'), 'success');
  }

  function takeScreenshot() {
    const session = context.sessionTabs.activeSession();
    if (!session || session.connState !== 'connected') return;
    context.flyoutMenus.closeAllFlyouts();
    if (context.sessionTabs.isSessionLive(session)) {
      if (!isSessionDisplayReady(session) || !liveCanvas || liveCanvas.width <= 0 || liveCanvas.height <= 0) {
        showToast(t('尚未收到虚拟机画面'));
        return;
      }
      liveCanvas.toBlob((blob) => {
        if (!blob) {
          showToast(t('尚未收到虚拟机画面'));
          return;
        }
        if (typeof ClipboardItem !== 'undefined' && typeof navigator?.clipboard?.write === 'function') {
          void navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })])
            .then(() => showToast(t('已复制到剪贴板'), 'success'))
            .catch(() => downloadScreenshotBlob(session, blob));
          return;
        }
        downloadScreenshotBlob(session, blob);
      }, 'image/png');
      return;
    }
    showToast(t('已复制到剪贴板'), 'success');
  }

  function setFullscreen(flag, { notifyHost = true } = {}) {
    const next = Boolean(flag);
    const changed = next !== consoleState.isFullscreen;
    consoleState.isFullscreen = next;
    consoleState.fsBarRevealed = next;
    context.flyoutMenus.closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    context.flyoutMenus.clearFsHideTimer();
    render();
    if (next && !consoleState.fsPinned) {
      context.flyoutMenus.scheduleFsHideTimer();
    }
    if (changed && notifyHost && typeof onFullscreenChange === 'function') {
      onFullscreenChange(next);
    }
  }

  return {
    showToast, render, refreshSessionMenu, ensureRenderer, syncTheme, stopFpsTracking, escapeHtml, notifyDragSpacerRect,
    toggleFpsOverlay, takeScreenshot, setFullscreen
  };
}
