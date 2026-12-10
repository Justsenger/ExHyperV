import { t } from '../i18n.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createFlyoutMenus(context) {
  const {
    fsCustomizeMenu, switcherFlyout, powerFlyout, resFlyout, scaleFlyout, modeFlyout, fsBar, win,
    switcherList
  } = context.elements;
  const { consoleState, sessions } = context;
  const {
    getAllVms, getOpenVmIds, onFocusExistingWindow, getAdvSettings, onOpenNewWindow, getAccentHex
  } = context.options;

  let activeFlyoutAnchor = null;
  let fsHideTimer = null;

  function hasOpenFsOverlayMenu() {
    return Boolean(
      (fsCustomizeMenu && !fsCustomizeMenu.hidden) ||
      (switcherFlyout && !switcherFlyout.hidden) ||
      (powerFlyout && !powerFlyout.hidden) ||
      (resFlyout && !resFlyout.hidden) ||
      (scaleFlyout && !scaleFlyout.hidden) ||
      (modeFlyout && !modeFlyout.hidden)
    );
  }

  function clearFsHideTimer() {
    if (fsHideTimer) {
      clearTimeout(fsHideTimer);
      fsHideTimer = null;
    }
  }

  function scheduleFsHideTimer() {
    clearFsHideTimer();
    if (!consoleState.isFullscreen || consoleState.fsPinned || hasOpenFsOverlayMenu()) return;
    fsHideTimer = setTimeout(() => {
      fsHideTimer = null;
      if (consoleState.isFullscreen && !consoleState.fsPinned && !hasOpenFsOverlayMenu() && fsBar) {
        consoleState.fsBarRevealed = false;
        fsBar.hidden = true;
      }
    }, 1200);
  }

  function closeAllFlyouts() {
    if (powerFlyout) powerFlyout.hidden = true;
    if (switcherFlyout) switcherFlyout.hidden = true;
    if (resFlyout) resFlyout.hidden = true;
    if (scaleFlyout) scaleFlyout.hidden = true;
    if (modeFlyout) modeFlyout.hidden = true;
    activeFlyoutAnchor = null;
    if (consoleState.isFullscreen && !consoleState.fsPinned) {
      scheduleFsHideTimer();
    }
  }

  function positionFlyoutAtAnchor(flyout, anchorEl) {
    if (!flyout) return;
    flyout.hidden = false;
    if (!anchorEl || typeof anchorEl.getBoundingClientRect !== 'function' || typeof win.getBoundingClientRect !== 'function') {
      return;
    }
    const winRect = win.getBoundingClientRect();
    const aRect = anchorEl.getBoundingClientRect();
    const anchorBottom = typeof aRect.bottom === 'number' ? aRect.bottom : (aRect.top + aRect.height);
    let left = aRect.left - winRect.left;
    let top = anchorBottom - winRect.top + 4;
    const fw = flyout.offsetWidth || 0;
    const fh = flyout.offsetHeight || 0;
    const maxW = winRect.width || window?.innerWidth || 1040;
    const maxH = winRect.height || window?.innerHeight || 680;
    if (fw > 0) {
      left = Math.max(4, Math.min(left, maxW - fw - 4));
    }
    if (fh > 0 && top + fh > maxH - 4) {
      top = Math.max(4, Math.min(top, maxH - fh - 4));
    }
    flyout.style.position = 'absolute';
    flyout.style.left = `${Math.round(left)}px`;
    flyout.style.top = `${Math.round(top)}px`;
    flyout.style.right = 'auto';
    flyout.style.bottom = 'auto';
  }

  // Left-top VM Switcher menu (shared by titlebar and fullscreen #consoleFsBar)
  /** @param {MouseEvent} [e] */
  function openSwitcherFlyout(anchorEl, e) {
    e?.stopPropagation();
    const shouldOpen = switcherFlyout ? (switcherFlyout.hidden || activeFlyoutAnchor !== anchorEl) : false;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    if (!switcherFlyout || !switcherList || !shouldOpen) return;
    const allVms = [...(getAllVms ? getAllVms() : [])].sort((a, b) =>
      String(a?.name || '').localeCompare(String(b?.name || ''), undefined, { sensitivity: 'base' })
    );
    const openVmIds = getOpenVmIds ? getOpenVmIds() : new Set();
    const reservePopColumn = allVms.some((item) => item.id !== consoleState.activeVmId && !openVmIds.has(item.id));
    switcherList.innerHTML = allVms.length
      ? allVms
          .map((item) => {
            const isActive = item.id === consoleState.activeVmId;
            const isOpenElsewhere = !isActive && openVmIds.has(item.id);
            const cached = sessions.get(item.id);
            const running = cached ? cached.vm.running : item.running;
            const stateLabel = cached?.vm?.stateLabel || item.stateLabel;
            const osPath = item.osIcon ? `/ui-design/os/${context.viewRender.escapeHtml(item.osIcon)}` : '/ui-design/os/Windows.svg';
            const statusText = isActive
              ? t('当前')
              : isOpenElsewhere
                ? t('已打开')
                : stateLabel
                  ? t(String(stateLabel))
                  : (running ? t('运行中') : t('已关机'));
            const popBtnHtml = !isActive && !isOpenElsewhere
              ? `<button type="button" class="console-switcher-pop" data-pop-vm-id="${context.viewRender.escapeHtml(item.id)}" title="${context.viewRender.escapeHtml(t('在新窗口打开'))}">
                   <span class="fi">&#xE8A7;</span>
                 </button>`
              : (reservePopColumn ? '<span class="console-switcher-pop-spacer" aria-hidden="true"></span>' : '');
            return `
              <div class="console-switcher-row">
                <button type="button" class="console-switcher-item ${isActive ? 'is-selected' : ''}" data-switch-vm-id="${context.viewRender.escapeHtml(item.id)}" data-open-elsewhere="${isOpenElsewhere ? 'true' : 'false'}" title="${context.viewRender.escapeHtml(item.name)}">
                  <img class="console-os-icon" src="${osPath}" alt="" draggable="false" />
                  <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${context.viewRender.escapeHtml(item.name)}</span>
                  <span style="font-size:11px;opacity:0.7;">${context.viewRender.escapeHtml(statusText)}</span>
                </button>
                ${popBtnHtml}
              </div>
            `;
          })
          .join('')
      : `<div style="padding:8px 10px;font-size:12px;opacity:0.65;">${context.viewRender.escapeHtml(t('暂无其他可用虚拟机'))}</div>`;

    switcherList.querySelectorAll('[data-switch-vm-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const vid = btn.getAttribute('data-switch-vm-id');
        const isElsewhere = btn.getAttribute('data-open-elsewhere') === 'true';
        const target = allVms.find((v) => v.id === vid);
        closeAllFlyouts();
        if (!target) return;
        if (isElsewhere) {
          onFocusExistingWindow?.(target.id);
          return;
        }
        context.sessionTabs.openTab(target, getAdvSettings?.(target));
      });
    });

    switcherList.querySelectorAll('[data-pop-vm-id]').forEach((btn) => {
      btn.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const vid = btn.getAttribute('data-pop-vm-id');
        const target = allVms.find((v) => v.id === vid);
        closeAllFlyouts();
        if (!target) return;
        if (typeof onOpenNewWindow === 'function') {
          const cached = sessions.get(target.id);
          onOpenNewWindow(cached ? context.sessionTabs.buildSessionPayload(cached) : { ...target, accentHex: getAccentHex?.() || '#4CC2FF' });
        } else {
          context.viewRender.showToast(t('请在 WinOnWeb 桌面模式中打开独立窗口'));
        }
      });
    });

    activeFlyoutAnchor = anchorEl;
    clearFsHideTimer();
    positionFlyoutAtAnchor(switcherFlyout, anchorEl);
  }

  function toggleFlyoutMenu(flyout, e, anchorEl = null) {
    e?.stopPropagation();
    const shouldOpen = flyout ? (flyout.hidden || (anchorEl && activeFlyoutAnchor !== anchorEl)) : false;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    if (flyout && shouldOpen) {
      activeFlyoutAnchor = anchorEl || e?.currentTarget || null;
      clearFsHideTimer();
      positionFlyoutAtAnchor(flyout, activeFlyoutAnchor);
    }
  }

  function closeFsCustomizeMenu() {
    if (!fsCustomizeMenu || fsCustomizeMenu.hidden) return;
    fsCustomizeMenu.hidden = true;
    scheduleFsHideTimer();
  }

  return {
    closeAllFlyouts, clearFsHideTimer, toggleFlyoutMenu, scheduleFsHideTimer, openSwitcherFlyout,
    closeFsCustomizeMenu, hasOpenFsOverlayMenu
  };
}
