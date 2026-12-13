import { computeAutoViewportResolution, resolveEnhancedDesktopScale, resolveRemoteCursorStyle } from '../console-wire.js';
import { t } from '../i18n.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createDisplayScale(context) {
  const { viewport, screenSurface, resFlyout } = context.elements;
  const { consoleState } = context;

  const PRESET_RESOLUTIONS = ['3840x2160', '2560x1440', '1920x1080', '1600x900', '1280x720', '1024x768', '800x600'];

  function normalizeScaleMode(scale) {
    if (!scale || scale === 'auto' || scale === 'physical') return 'fit';
    if (scale === 'actual') return '100%';
    return String(scale);
  }

  function getDeduplicatedDisplayModes(session) {
    const raw = Array.isArray(session?.capabilities?.modes) ? session.capabilities.modes : [];
    const seen = new Set();
    const out = [];
    for (const mode of raw) {
      const w = Number(mode?.width) || 0;
      const h = Number(mode?.height) || 0;
      const id = mode?.id != null ? String(mode.id) : '';
      if (w <= 0 || h <= 0 || !id) continue;
      const key = `${w}x${h}`;
      if (seen.has(key)) continue;
      seen.add(key);
      out.push({ id, width: w, height: h, key });
    }
    return out;
  }

  function supportsDynamicExternalDisplay(session) {
    if (!session || session.mode !== 'external') return false;
    if (!context.sessionTabs.isSessionLive(session)) return true;
    return session.capabilities?.canDynamicDisplay === true || session.capabilities?.supportsResize === true;
  }

  function usesGuestDesktopScale(session) {
    if (!session) return false;
    return session.mode === 'enhanced' || supportsDynamicExternalDisplay(session);
  }

  function getCurrentDpr() {
    const raw = typeof window !== 'undefined' ? Number(window.devicePixelRatio) : 1;
    return Number.isFinite(raw) && raw > 0 ? raw : 1;
  }

  function effectiveSessionScale(session, width) {
    if (!usesGuestDesktopScale(session)) return 100;
    return resolveEnhancedDesktopScale(
      session.desktopScale,
      width,
      getCurrentDpr()
    );
  }

  function parseResolutionTuple(resKey) {
    const [wStr, hStr] = String(resKey || '1280x720').split('x');
    return {
      width: Math.max(320, Number.parseInt(wStr, 10) || 1280),
      height: Math.max(240, Number.parseInt(hStr, 10) || 720)
    };
  }

  function resolveTargetResolution(session) {
    if (!session || session.mode === 'basic') {
      return { width: 1024, height: 768 };
    }
    if (session.resolution && session.resolution !== 'auto') {
      return parseResolutionTuple(session.resolution);
    }
    const rect = viewport?.getBoundingClientRect?.();
    const cssW = Number(rect?.width) || Number(viewport?.clientWidth) || 1280;
    const cssH = Number(rect?.height) || Number(viewport?.clientHeight) || 720;
    const aspect = session.frameWidth > 0 && session.frameHeight > 0
      ? { width: session.frameWidth, height: session.frameHeight }
      : { width: 1280, height: 720 };
    return computeAutoViewportResolution(cssW, cssH, getCurrentDpr(), aspect);
  }

  function usesLocalScale(session) {
    return session.mode === 'enhanced' && session.capabilities?.requiresLocalDesktopScale === true;
  }

  function guestDisplayTarget(session) {
    const { width, height } = resolveTargetResolution(session);
    const desktopScale = effectiveSessionScale(session, width);
    if (!usesLocalScale(session) || desktopScale <= 100) return { width, height, desktopScale };
    // Match ConsoleDisplayPolicy.GuestDisplayTarget. Always use the requested
    // viewport, never the already reduced frame from a previous scale change.
    const ratio = Math.max(100 / desktopScale, 320 / width, 200 / height);
    const size = computeAutoViewportResolution(Math.round(width * ratio), Math.round(height * ratio), 1);
    return { ...size, desktopScale: 100 };
  }

  function sendGuestResize(session, target = guestDisplayTarget(session)) {
    if (!context.socketStream.sendSocketJson(session, { type: 'resize', ...target })) return false;
    session._lastSentDesktopScale = target.desktopScale;
    session._localScaleApplied = usesLocalScale(session);
    return true;
  }

  function syncScaleMode(session, afterLogin = false) {
    if (session.mode !== 'enhanced' || session.connState !== 'connected' || !session.liveStreamActive ||
        !session.capabilities?.supportsResize || session.control?.hasControl === false ||
        (session.protocol === 2 && !session.control?.hasControl)) return;
    const local = usesLocalScale(session);
    if (local === !!session._localScaleApplied && !(afterLogin && local)) return;
    const target = guestDisplayTarget(session);
    if (target.width === session.frameWidth && target.height === session.frameHeight &&
        target.desktopScale === session._lastSentDesktopScale) {
      session._localScaleApplied = local;
      return;
    }
    clearAutoGuestResizeTimer(session);
    sendGuestResize(session, target);
  }

  function cursorGuestScale(session) {
    return usesGuestDesktopScale(session) && !usesLocalScale(session)
      ? effectiveSessionScale(session, session.frameWidth || resolveTargetResolution(session).width)
      : 100;
  }

  function refreshSessionCursorStyle(session, msg) {
    if (!session) return;
    const ws = session.ws;
    const token = session.connectToken;
    const cursorToken = (session.cursorToken = (session.cursorToken || 0) + 1);
    if (!msg?.visible) {
      session.cursorStyle = session.cursorReceived ? 'none' : 'default';
      session._cursorAppliedKey = '';
      if (session.id === consoleState.activeVmId && screenSurface) {
        screenSurface.style.cursor = session.liveStreamActive ? session.cursorStyle : '';
      }
      return;
    }
    session.cursorReceived = true;
    const dpr = getCurrentDpr();
    const guestScale = cursorGuestScale(session);
    session._cursorAppliedKey = `${dpr}:${guestScale}`;
    const resolved = resolveRemoteCursorStyle(msg, { devicePixelRatio: dpr, guestScale });
    if (typeof resolved === 'string') {
      session.cursorStyle = resolved;
      if (session.id === consoleState.activeVmId && screenSurface) {
        screenSurface.style.cursor = session.liveStreamActive ? resolved : '';
      }
    } else if (resolved && typeof resolved.then === 'function') {
      void resolved.then((cssValue) => {
        if (token !== session.connectToken || session.ws !== ws || cursorToken !== session.cursorToken) return;
        session.cursorStyle = cssValue || 'default';
        if (session.id === consoleState.activeVmId && screenSurface) {
          screenSurface.style.cursor = session.liveStreamActive ? session.cursorStyle : '';
        }
      });
    }
  }

  function clearAutoGuestResizeTimer(session) {
    if (session?._autoResizeTimer) {
      clearTimeout(session._autoResizeTimer);
      session._autoResizeTimer = null;
    }
  }

  function scheduleAutoGuestResize(session) {
    if (!session || session !== context.sessionTabs.activeSession() || !consoleState.isOpen) return;
    if (
      !usesGuestDesktopScale(session) ||
      session.resolution !== 'auto' ||
      !session.liveStreamActive ||
      session.connState !== 'connected' ||
      session.capabilities?.supportsResize === false ||
      session.control?.hasControl === false
    ) {
      return;
    }
    clearAutoGuestResizeTimer(session);
    session._autoResizeTimer = setTimeout(() => {
      session._autoResizeTimer = null;
      if (!consoleState.isOpen || session !== context.sessionTabs.activeSession() || session.resolution !== 'auto') return;
      if (!session.liveStreamActive || session.connState !== 'connected') return;
      if (session.capabilities?.supportsResize === false || session.control?.hasControl === false) return;
      const target = guestDisplayTarget(session);
      if (
        target.width === session.frameWidth &&
        target.height === session.frameHeight &&
        target.desktopScale === session._lastSentDesktopScale
      ) {
        return;
      }
      sendGuestResize(session, target);
    }, 180);
  }

  function formatResText(resKey) {
    if (!resKey || resKey === 'auto') return t('自动');
    return String(resKey).replace('x', ' × ');
  }

  function formatHeaderResText(resKey) {
    if (!resKey || resKey === 'auto') return t('自动');
    return String(resKey).replace(/\s*x\s*/i, '×');
  }

  function handleViewportMetricsChange() {
    const session = context.sessionTabs.activeSession();
    if (!consoleState.isOpen || !session) return;
    scheduleAutoGuestResize(session);
    if (session.liveStreamActive && session.remoteShape && !session.remotePosition) {
      const dpr = getCurrentDpr();
      const guestScale = cursorGuestScale(session);
      if (session._cursorAppliedKey !== `${dpr}:${guestScale}`) {
        refreshSessionCursorStyle(session, session.remoteShape);
      }
    }
    context.flyoutMenus.closeAllFlyouts();
    context.viewRender.render();
  }

  function applyResolutionSelection(session, nextRes, modeId = '') {
    if (!session) return;
    const isDiscreteMode = Boolean(modeId) && session.mode === 'external' && !supportsDynamicExternalDisplay(session);
    const sendChange = () => {
      if (isDiscreteMode) {
        session.activeDisplayModeId = modeId;
        session.resolution = nextRes;
        if (!context.socketStream.sendSocketJson(session, { type: 'setMode', id: modeId })) {
          context.viewRender.showToast(t('虚拟机未接受分辨率调整'), 'warning');
        }
        context.viewRender.render();
        return;
      }
      session.resolution = nextRes;
      clearAutoGuestResizeTimer(session);
      if (session.liveStreamActive) {
        if (modeId && session.mode === 'external' && session.capabilities?.supportsResize !== true) {
          session.activeDisplayModeId = modeId;
          if (!context.socketStream.sendSocketJson(session, { type: 'setMode', id: modeId })) {
            context.viewRender.showToast(t('虚拟机未接受分辨率调整'), 'warning');
          }
        } else if (!sendGuestResize(session)) {
          context.viewRender.showToast(t('虚拟机未接受分辨率调整'), 'warning');
        }
      }
      context.viewRender.render();
    };
    if (session.liveStreamActive && context.inputClipboard.canTakeControl(session)) {
      context.inputClipboard.requestImplicitTakeover(session, sendChange, {
        onReject: () => context.viewRender.showToast(t('虚拟机未接受分辨率调整'), 'warning')
      });
      return;
    }
    sendChange();
  }

  function bindResFlyoutItems() {
    resFlyout?.querySelectorAll('[data-console-res]').forEach((item) => {
      item.addEventListener('click', () => {
        const nextRes = item.getAttribute('data-console-res');
        const modeId = item.getAttribute('data-console-mode-id') || '';
        context.flyoutMenus.closeAllFlyouts();
        const session = context.sessionTabs.activeSession();
        if (!session || !nextRes) return;
        applyResolutionSelection(session, nextRes, modeId);
      });
    });
  }

  function populateResFlyout(session) {
    if (!resFlyout || !session) return;
    const modes = getDeduplicatedDisplayModes(session);
    const isDynamic = session.mode !== 'external' || supportsDynamicExternalDisplay(session);
    const currentFrameKey = session.frameWidth > 0 && session.frameHeight > 0
      ? `${session.frameWidth}x${session.frameHeight}`
      : session.resolution;
    const entries = modes.length > 0
      ? modes.map((m) => ({ res: m.key, label: `${m.width} × ${m.height}`, modeId: m.id }))
      : PRESET_RESOLUTIONS.map((res) => ({ res, label: formatResText(res), modeId: '' }));
    const signature = `${isDynamic ? 'dyn' : 'static'}|${entries.map((e) => `${e.modeId}:${e.res}`).join(',')}`;
    if (resFlyout.dataset && resFlyout.dataset.modeSignature !== signature) {
      resFlyout.dataset.modeSignature = signature;
      const parts = [];
      if (isDynamic) {
        parts.push(`<button type="button" class="console-flyout-item" data-console-res="auto"><span>${context.viewRender.escapeHtml(t('自动'))}</span></button>`);
        parts.push('<div class="console-flyout-sep"></div>');
      }
      for (const entry of entries) {
        const modeAttr = entry.modeId ? ` data-console-mode-id="${context.viewRender.escapeHtml(entry.modeId)}"` : '';
        parts.push(`<button type="button" class="console-flyout-item" data-console-res="${context.viewRender.escapeHtml(entry.res)}"${modeAttr}><span>${context.viewRender.escapeHtml(entry.label)}</span></button>`);
      }
      resFlyout.innerHTML = parts.join('');
      bindResFlyoutItems();
    }
    resFlyout.querySelectorAll('[data-console-res]').forEach((item) => {
      const r = item.getAttribute('data-console-res');
      const mid = item.getAttribute('data-console-mode-id') || '';
      const selected = isDynamic
        ? r === session.resolution
        : (r === currentFrameKey || (mid && mid === session.activeDisplayModeId));
      item.classList.toggle('is-selected', Boolean(selected));
    });
  }

  function openResFlyout(anchorEl, e) {
    const session = context.sessionTabs.activeSession();
    if (!session) return;
    populateResFlyout(session);
    context.flyoutMenus.toggleFlyoutMenu(resFlyout, e, anchorEl);
  }

  return {
    resolveTargetResolution, effectiveSessionScale, getCurrentDpr, usesGuestDesktopScale,
    sendGuestResize, syncScaleMode, usesLocalScale, cursorGuestScale,
    refreshSessionCursorStyle, supportsDynamicExternalDisplay, scheduleAutoGuestResize,
    getDeduplicatedDisplayModes, normalizeScaleMode, formatHeaderResText, populateResFlyout,
    formatResText, parseResolutionTuple, handleViewportMetricsChange, bindResFlyoutItems,
    openResFlyout
  };
}
