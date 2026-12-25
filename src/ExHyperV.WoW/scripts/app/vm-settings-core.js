import { createVmSettingsExtensions } from './vm-settings-extensions.js';
import { openHostFsPicker } from '../host-fs-picker.js';
import { t, tf } from '../i18n.js';
import {
  CHECKPOINT_NODES,
  HOST_GPUS,
  HOST_OPTICAL_DRIVES,
  HOST_PCIE_DEVICES,
  HOST_PHYSICAL_DISKS,
  INITIAL_GPU_ASSIGNMENTS,
  INITIAL_GPU_PARTITIONS,
  INITIAL_SERIAL_PORTS,
  INITIAL_STORAGE_ITEMS,
  INITIAL_VTPM_BY_VM,
  MEMORY_SECTIONS,
  MERGED_SUBNAV_GROUPS,
  PROCESSOR_SECTIONS,
  renderNpuNavigationIconSvg
} from '../ui-design-data.js';
import { isVmPoweredOff, isVmPoweredOffOrRunning, isVmRunningState } from '../vm-state.js';

export { isVmPoweredOff, isVmPoweredOffOrRunning };

export function createVmSettingsCore(appCtx) {
  // Helper: SettingLabel (VmSettingsView.cs lines 262-275: title on left, \uE946 32x32 info button on right)
  function renderSettingLabelHtml(title, desc, disabledReason = '', reasonTone = 'action') {
    const safeDesc = desc ? appCtx.escapeHtmlText(desc) : '';
    const safeReason = disabledReason ? appCtx.escapeHtmlText(disabledReason) : '';
    const reasonAttrs = safeReason ? ` data-info-reason="${safeReason}" data-info-tone="${appCtx.escapeHtmlText(reasonTone || 'action')}"` : '';
    const titleAttr = [safeDesc, safeReason].filter(Boolean).join('\n\n');
    const infoBtn = (safeDesc || safeReason)
      ? `<button class="setting-info-btn" type="button" data-info-desc="${safeDesc}"${reasonAttrs} title="${titleAttr}"><span class="fi" style="font-size:15px;">&#xE946;</span></button>`
      : '';
    return `
      <div class="setting-label-grid">
        <span class="setting-label-title">${appCtx.escapeHtmlText(title)}</span>
        ${infoBtn}
      </div>
    `;
  }

  function openSettingInfoFlyout(btn, desc) {
    const flyout = document.getElementById('settingInfoFlyout');
    if (!flyout || !btn) return;
    const winRect = appCtx.winEl.getBoundingClientRect();
    const btnRect = btn.getBoundingClientRect();
    const reason = (btn.getAttribute('data-info-reason') || '').trim();
    const tone = btn.getAttribute('data-info-tone') || 'action';
    flyout.innerHTML = '';
    if (desc) {
      const descEl = document.createElement('div');
      descEl.className = 'setting-info-flyout-desc';
      descEl.textContent = desc;
      flyout.appendChild(descEl);
    }
    if (reason && reason !== desc) {
      if (desc) {
        const divEl = document.createElement('div');
        divEl.className = 'setting-info-flyout-divider';
        flyout.appendChild(divEl);
      }
      const reasonEl = document.createElement('div');
      reasonEl.className = `setting-info-flyout-reason is-${tone}`;
      reasonEl.textContent = reason;
      flyout.appendChild(reasonEl);
    }
    flyout.hidden = false;
    const flyW = Math.min(340, Math.max(200, flyout.offsetWidth || 300));
    const flyH = flyout.offsetHeight || 72;
    const left = Math.max(12, Math.min(winRect.width - flyW - 12, btnRect.left - winRect.left - 8));
    const spaceBelow = winRect.bottom - btnRect.bottom;
    const spaceAbove = btnRect.top - winRect.top;
    const top = spaceBelow < flyH + 14 && spaceAbove > spaceBelow
      ? Math.max(12, btnRect.top - winRect.top - flyH - 6)
      : btnRect.bottom - winRect.top + 6;
    flyout.style.left = `${Math.round(left)}px`;
    flyout.style.top = `${Math.round(top)}px`;
  }

  // 5. Render Settings Area (处理器 / 内存 / 设备[显卡、存储、网卡、PCIe] / 快照 / 高级[引导、安全、控制台、电源])
  const inFlightWritesByVm = new Map();
  const pendingAdvKeysByVm = new Map();

  function beginVmWrite(vmId, advKey = null) {
    if (!vmId) return () => {};
    inFlightWritesByVm.set(vmId, (inFlightWritesByVm.get(vmId) || 0) + 1);
    if (advKey) {
      let keyMap = pendingAdvKeysByVm.get(vmId);
      if (!keyMap) {
        keyMap = new Map();
        pendingAdvKeysByVm.set(vmId, keyMap);
      }
      keyMap.set(advKey, (keyMap.get(advKey) || 0) + 1);
    }
    let released = false;
    return () => {
      if (released) return;
      released = true;
      const nextCount = (inFlightWritesByVm.get(vmId) || 0) - 1;
      if (nextCount > 0) inFlightWritesByVm.set(vmId, nextCount);
      else inFlightWritesByVm.delete(vmId);
      if (advKey) {
        const keyMap = pendingAdvKeysByVm.get(vmId);
        if (keyMap) {
          const nextKeyCount = (keyMap.get(advKey) || 0) - 1;
          if (nextKeyCount > 0) keyMap.set(advKey, nextKeyCount);
          else keyMap.delete(advKey);
          if (keyMap.size === 0) pendingAdvKeysByVm.delete(vmId);
        }
      }
    };
  }

  function hasVmWriteInFlight(vmId) {
    if (!vmId) return inFlightWritesByVm.size > 0;
    return (inFlightWritesByVm.get(vmId) || 0) > 0;
  }

  function getVmPendingAdvKeys(vmId) {
    const keyMap = vmId ? pendingAdvKeysByVm.get(vmId) : null;
    return keyMap ? new Set(keyMap.keys()) : new Set();
  }

  function isControlDisabled(el) {
    if (!el) return true;
    if (el.disabled === true) return true;
    if (
      el.classList?.contains('disabled') ||
      el.classList?.contains('is-locked') ||
      el.classList?.contains('is-disabled')
    ) {
      return true;
    }
    if (typeof el.getAttribute === 'function') {
      if (el.getAttribute('aria-disabled') === 'true') return true;
      if (el.getAttribute('disabled') !== null) return true;
    }
    if (typeof el.closest === 'function') {
      if (el.closest('.isa-card.is-disabled, .isa-card.is-arch-disabled')) return true;
    }
    return false;
  }

  function resolveHostArchLower() {
    const raw = appCtx.serverAdapter.isLive
      ? (appCtx.serverAdapter.state.liveHostSnapshot?.sys?.arch || appCtx.state.vmAddHostArch || '')
      : (appCtx.state.vmAddHostArch || 'arm64');
    return String(raw || '').trim().toLowerCase();
  }

  function resolveObservationDisabled(stateMap, fieldId) {
    if (!appCtx.serverAdapter.isLive || !stateMap || !fieldId) return null;
    const entry = stateMap[fieldId] ?? stateMap[fieldId.charAt(0).toLowerCase() + fieldId.slice(1)];
    if (!entry) return null;
    const rawKind = entry.State ?? entry.state ?? entry.Kind ?? entry.kind ?? entry.Status ?? entry.status;
    const kindStr = String(rawKind ?? '').toLowerCase();
    const isUnsupported = rawKind === 2 || kindStr === 'unsupported' || kindStr === 'notsupported';
    const isUnavailable = rawKind === 1 || kindStr === 'unavailable' || kindStr === 'missing' || kindStr === 'unreadable' || kindStr === 'error';
    if (!isUnsupported && !isUnavailable) return null;
    const reason = String(entry.Reason ?? entry.reason ?? entry.Message ?? entry.message ?? '').trim()
      || (isUnsupported ? t('当前宿主机或虚拟机版本不支持此项') : t('当前无法读取此设置'));
    return { disabled: true, reason, tone: isUnsupported ? 'hard' : 'action' };
  }

  function setShellImmersiveMode(active, source = '') {
    if (!appCtx.winEl) return;
    const isActive = Boolean(active);
    if (source === 'cp') {
      appCtx.state.checkpointFullscreen = isActive;
      appCtx.winEl.classList.toggle('is-cp-fullscreen', isActive);
    } else if (source === 'host-topo') {
      appCtx.winEl.classList.toggle('is-host-topo-fullscreen', isActive);
    } else if (!isActive) {
      appCtx.state.checkpointFullscreen = false;
      appCtx.winEl.classList.remove('is-cp-fullscreen', 'is-host-topo-fullscreen');
    }
    const anyImmersive = appCtx.winEl.classList.contains('is-cp-fullscreen') || appCtx.winEl.classList.contains('is-host-topo-fullscreen');
    appCtx.winEl.classList.toggle('is-shell-immersive', anyImmersive);
    window.__WOW_APP_CLIENT__?.emitAppEvent?.('exhyperv:shell-immersive', { immersive: anyImmersive });
  }

  function renderSubnavItems(subnav, items, activeId, onSelect) {
    subnav.innerHTML = items
      .map((item, idx) => {
        const id = item.key ?? String(idx);
        const selected = id === String(activeId);
        const dividerHtml = item.dividerBefore ? '<div class="subnav-divider" role="separator"></div>' : '';
        const iconHtml = item.customIcon === 'npu'
          ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;">${renderNpuNavigationIconSvg()}</span>`
          : item.glyph
            ? `<span class="fi ${item.fluent ? 'fi-fluent' : ''} subnav-icon">${item.glyph}</span>`
            : '';
        return `${dividerHtml}<button class="subnav-btn ${selected ? 'selected' : ''}" data-subnav-id="${appCtx.escapeHtmlText(id)}"${item.extension ? ' disabled' : ''}>${iconHtml}<span>${appCtx.escapeHtmlText(appCtx.getLocalizedLabel(item))}</span></button>`;
      })
      .join('');
    subnav.querySelectorAll('[data-subnav-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (!btn.disabled) onSelect(btn.getAttribute('data-subnav-id'));
      });
    });
  }

  function syncSwitchVisualState(sw, isOn) {
    sw.classList.toggle('on', Boolean(isOn));
    if (typeof sw.hasAttribute === 'function' ? sw.hasAttribute('aria-checked') : sw.getAttribute?.('aria-checked') !== null) {
      sw.setAttribute('aria-checked', String(Boolean(isOn)));
    }
    const lbl = sw.querySelector?.('.switch-state-label');
    if (lbl) {
      const onTxt = sw.getAttribute('data-on-text') || t('启用');
      const offTxt = sw.getAttribute('data-off-text') || t('关闭');
      lbl.textContent = isOn ? onTxt : offTxt;
    }
  }

  function rollbackAdvSetting(targetVmId, settingKey, prevValue, { syncConsole = false, sw = null } = {}) {
    if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
      appCtx.state.advSettingsByVm[targetVmId][settingKey] = prevValue;
    }
    const isStillActive = targetVmId ? appCtx.getVm()?.id === targetVmId : true;
    if (isStillActive && appCtx.state.advSettings && settingKey in appCtx.state.advSettings) {
      appCtx.state.advSettings[settingKey] = prevValue;
    }
    if (syncConsole && targetVmId) {
      const targetAdv = appCtx.state.advSettingsByVm?.[targetVmId] || (isStillActive ? appCtx.state.advSettings : null);
      if (targetAdv) appCtx.emitConsoleSync?.(targetVmId, structuredClone(targetAdv));
    }
    if (isStillActive) {
      if (sw) syncSwitchVisualState(sw, prevValue);
      appCtx.renderActiveWorkspace?.();
    }
  }

  function bindSettingsHostControls(host) {
    host.querySelectorAll('.winui-switch').forEach((sw) => {
      if (sw.dataset.boundSwitch || sw.dataset.customSwitch === 'true') return;
      sw.dataset.boundSwitch = 'true';
      sw.addEventListener('click', () => {
        if (isControlDisabled(sw) || sw.dataset.writePending === 'true') return;
        const prevOn = sw.classList.contains('on');
        const isOn = !prevOn;
        syncSwitchVisualState(sw, isOn);
        const settingKey = sw.getAttribute('data-setting-key');
        if (settingKey) {
          if (!(settingKey in (appCtx.state.advSettings || {}))) {
            syncSwitchVisualState(sw, prevOn);
            appCtx.showNotice?.(tf('当前不支持“{0}”', settingKey), 'info');
            return;
          }
          const curVm = appCtx.getVm();
          const targetVmId = curVm && !curVm._empty ? curVm.id : '';
          const prevVal =
            targetVmId && appCtx.state.advSettingsByVm?.[targetVmId] && settingKey in appCtx.state.advSettingsByVm[targetVmId]
              ? appCtx.state.advSettingsByVm[targetVmId][settingKey]
              : appCtx.state.advSettings[settingKey];
          appCtx.state.advSettings[settingKey] = isOn;
          if (targetVmId) {
            if (!appCtx.state.advSettingsByVm[targetVmId]) {
              appCtx.state.advSettingsByVm[targetVmId] = structuredClone(appCtx.state.advSettings);
            } else {
              appCtx.state.advSettingsByVm[targetVmId][settingKey] = isOn;
            }
          }
          if (
            settingKey === 'consoleClipboard' ||
            settingKey === 'consoleAudioOutput' ||
            settingKey === 'consoleAudioInput'
          ) {
            const syncedAdv = structuredClone(targetVmId ? appCtx.state.advSettingsByVm[targetVmId] : appCtx.state.advSettings);
            if (targetVmId) {
              appCtx.emitConsoleSync?.(targetVmId, syncedAdv);
            }
            if (appCtx.serverAdapter?.isLive && targetVmId) {
              sw.dataset.writePending = 'true';
              const endWrite = beginVmWrite(targetVmId, settingKey);
              Promise.resolve()
                .then(() =>
                  appCtx.serverAdapter.saveConsoleSetting(targetVmId, 'enhancedFeatures', {
                    clipboard: syncedAdv.consoleClipboard !== false,
                    audioOutput: syncedAdv.consoleAudioOutput !== false,
                    audioInput: syncedAdv.consoleAudioInput !== false
                  })
                )
                .then(() => appCtx.showNotice?.(t('设置已保存到宿主机，重新连接增强会话后生效'), 'info'))
                .catch((err) => {
                  rollbackAdvSetting(targetVmId, settingKey, prevVal, { syncConsole: true, sw });
                  appCtx.showNotice?.(err, 'error', { fallback: t('保存设置失败') });
                })
                .finally(() => {
                  delete sw.dataset.writePending;
                  endWrite();
                });
            } else {
              appCtx.showNotice?.(t('下次连接增强会话时，新设置将生效'), 'info');
            }
          } else if (appCtx.serverAdapter?.isLive && targetVmId) {
            let invokeSave = null;
            if (settingKey === 'hibernation' || settingKey === 'turnOffOnRestart' || settingKey === 'batteryPassthrough') {
              invokeSave = () => appCtx.serverAdapter.savePowerSetting(targetVmId, settingKey, isOn);
            } else if (settingKey === 'consoleSupport' || settingKey === 'lockOnDisconnect') {
              invokeSave = () => appCtx.serverAdapter.saveConsoleSetting(targetVmId, settingKey, isOn);
            } else if (settingKey === 'numLock') {
              invokeSave = () => appCtx.serverAdapter.saveCompatSetting(targetVmId, settingKey, isOn);
            }
            if (invokeSave) {
              sw.dataset.writePending = 'true';
              const endWrite = beginVmWrite(targetVmId, settingKey);
              Promise.resolve()
                .then(invokeSave)
                .then(() => appCtx.showNotice?.(t('已应用')))
                .catch((err) => {
                  rollbackAdvSetting(targetVmId, settingKey, prevVal, { sw });
                  appCtx.showNotice?.(err, 'error', { fallback: t('保存设置失败') });
                })
                .finally(() => {
                  delete sw.dataset.writePending;
                  endWrite();
                });
            } else {
              rollbackAdvSetting(targetVmId, settingKey, prevVal, { sw });
              appCtx.showNotice?.(tf('当前不支持“{0}”', settingKey), 'info');
            }
          } else {
            appCtx.showNotice?.(t('已应用'));
          }
        }
        const procFieldId = sw.getAttribute('data-proc-field-id');
        if (procFieldId) {
          const procField = appCtx.getProcessorField?.(procFieldId);
          if (procField) procField.value = isOn;
        }
      });
    });

    appCtx.bindInlinePathActions(host);

    host.querySelectorAll('[data-info-desc]').forEach((btn) => {
      if (btn.dataset.infoBound) return;
      btn.dataset.infoBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        openSettingInfoFlyout(btn, btn.getAttribute('data-info-desc') || '');
      });
    });
  }

  function runLazyHostRender(host, token, cachedMod, loader, renderFn, bindAfter = false) {
    if (cachedMod) {
      renderFn(cachedMod);
      if (bindAfter) bindSettingsHostControls(host);
      return;
    }
    host.innerHTML = '';
    Promise.resolve()
      .then(() => loader())
      .then((mod) => {
        if (token !== appCtx.settingsRenderToken) return;
        renderFn(mod);
        if (bindAfter) bindSettingsHostControls(host);
      })
      .catch((err) => {
        if (token !== appCtx.settingsRenderToken) return;
        const fallbackMsg = t('加载设置模块失败，请稍后重试');
        const msg = String(err?.summary || err?.message || fallbackMsg).trim() || fallbackMsg;
        host.innerHTML = `<div class="winui-floating-banner is-inline is-error" role="alert"><span class="winui-floating-banner-badge is-error"><span class="fi">&#xE711;</span></span><div class="winui-floating-banner-text">${appCtx.escapeHtmlText(msg)}</div></div>`;
        appCtx.showNotice?.(err, 'error', { fallback: fallbackMsg });
      });
  }

  const { renderExtensionDevice } = createVmSettingsExtensions({
    appCtx,
    renderSettingLabelHtml,
    bindSettingsHostControls,
    setPageTabsTrailingAction
  });

  function checkDeviceNavigation(subnav, host, vm, renderToken, item) {
    const button = subnav.querySelector(`[data-subnav-id="${item.key}"]`);
    if (!appCtx.extensions.available('device.' + item.key)) {
      button.disabled = true;
      button.title = appCtx.extensions.reason();
      button.setAttribute('aria-description', button.title);
      return;
    }
    const demo = appCtx.serverAdapter.state.mode === 'demo';
    const origin = appCtx.serverAdapter.client.baseUrl;
    const current = () => renderToken === appCtx.settingsRenderToken && button.isConnected && appCtx.state.navTarget === 'vm'
      && appCtx.state.activeTabKey === 'devices' && appCtx.extensions.visible() && appCtx.getVm()?.id === vm.id
      && (demo ? appCtx.serverAdapter.state.mode === 'demo' : appCtx.serverAdapter.isLive && appCtx.serverAdapter.client.baseUrl === origin);
    let opened = false;
    async function check() {
      if (!current()) return;
      let list;
      try {
        list = demo
          ? { canChange: vm.deviceGrants?.includes(item.key) === true }
          : await appCtx.serverAdapter.client.consoleDevices(vm.id, item.key, AbortSignal.timeout(5000));
      } catch { /* An unconfirmed grant leaves the entry disabled. */ }
      if (!current()) return;
      button.disabled = list?.canChange !== true;
      if (appCtx.state.deviceSubKey === item.key) {
        if (button.disabled) {
          appCtx.state.deviceSubKey = 'pcie';
          renderSettingsArea();
          return;
        }
        if (!opened) {
          opened = true;
          renderExtensionDevice(host, item.key, renderToken, demo ? null : list);
        }
      }
      if (!demo && isVmRunningState(vm)) window.setTimeout(check, 10000);
    }
    check();
  }

  function renderSettingsArea() {
    const settingsArea = document.getElementById('vmSettingsArea');
    const subnav = document.getElementById('vmSettingsSubnav');
    const host = document.getElementById('vmSettingsHost');
    if (!settingsArea || !subnav || !host) return;
    const renderToken = ++appCtx.settingsRenderToken;
    setPageTabsTrailingAction('', null);

    const key = appCtx.state.activeTabKey;
    const hasSubnav = key === 'processor' || key === 'memory' || key === 'devices' || key === 'advanced';
    settingsArea.classList.toggle('no-subnav', !hasSubnav);
    settingsArea.classList.toggle('is-checkpoints-mode', key === 'checkpoints');
    subnav.hidden = !hasSubnav;

    const viewRenderers = {
      gpu: (h, t) => renderGpuTab(h, t, 'gpu'),
      storage: renderStorageTab,
      network: renderNetworkTab,
      serial: renderSerialTab,
      vtpm: renderVtpmTab,
      pcie: renderPcieTab,
      npu: (h, t) => renderGpuTab(h, t, 'npu'),
      power: appCtx.renderPowerTab,
      security: appCtx.renderSecurityTab,
      boot: appCtx.renderBootTab,
      console: appCtx.renderConsoleTab,
      compat: appCtx.renderCompatTab
    };

    if (key === 'processor') {
      renderSubnavItems(subnav, PROCESSOR_SECTIONS, appCtx.state.processorSectionIdx, (id) => {
        appCtx.state.processorSectionIdx = Number(id);
        host.scrollTop = 0;
        renderSettingsArea();
      });
      subnav.querySelectorAll('.subnav-dirty-dot').forEach((d) => d.remove());
      appCtx.renderProcessorSection(host, PROCESSOR_SECTIONS[appCtx.state.processorSectionIdx], renderToken);
    } else if (key === 'memory') {
      renderSubnavItems(subnav, MEMORY_SECTIONS, appCtx.state.memorySectionIdx, (id) => {
        appCtx.state.memorySectionIdx = Number(id);
        host.scrollTop = 0;
        renderSettingsArea();
      });
      appCtx.renderMemorySection(host, MEMORY_SECTIONS[appCtx.state.memorySectionIdx]);
    } else if (key === 'checkpoints') {
      renderCheckpointsTab(host, renderToken);
    } else if (key === 'devices' || key === 'advanced') {
      const enteredDevicesTab = key === 'devices' && appCtx.state._lastSettingsTabKey !== 'devices';
      const showDevices = appCtx.extensions.visible() && (appCtx.serverAdapter.state.mode === 'demo' || appCtx.serverAdapter.isLive);
      const items = MERGED_SUBNAV_GROUPS[key].filter(item => !item.extension || showDevices);
      const subProp = key === 'devices' ? 'deviceSubKey' : 'advancedSubKey';
      if (enteredDevicesTab && (appCtx.state.deviceSubKey === 'usb' || appCtx.state.deviceSubKey === 'camera')) {
        appCtx.state.deviceSubKey = 'pcie';
      }
      const activeSubKey = items.some((it) => it.key === appCtx.state[subProp]) ? appCtx.state[subProp] : items[0]?.key;
      appCtx.state[subProp] = activeSubKey;
      renderSubnavItems(subnav, items, activeSubKey, (id) => {
        appCtx.state[subProp] = id;
        host.scrollTop = 0;
        appCtx.renderActiveWorkspace();
      });
      const renderFn = viewRenderers[activeSubKey];
      if (renderFn) renderFn(host, renderToken);
      else host.replaceChildren();
      const vm = appCtx.getVm();
      if (vm && !vm._empty) {
        for (const item of items.filter(item => item.extension))
          checkDeviceNavigation(subnav, host, vm, renderToken, item);
      }
    }

    appCtx.state._lastSettingsTabKey = key;
    bindSettingsHostControls(host);
  }

  // Tab 3: 存储 (Mirrors GPU-PV Workbench Style & VmStorageSettingsView Capabilities)
  function renderStorageTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    const liveHost = isLive ? appCtx.serverAdapter.state.liveHostSnapshot : null;
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderStorageWorkbench(host, {
        state: appCtx.state,
        vm: appCtx.getVm(),
        getVm: appCtx.getVm,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        openHostFsPicker: isLive ? (opts) => openHostFsPicker({ client: appCtx.serverAdapter.client, ...opts }) : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        defaultVhdPath: isLive ? liveHost?.saved?.defaultVhdPath || liveHost?.saved?.defaultVmPath || '' : '',
        HOST_PHYSICAL_DISKS: isLive ? liveHost?.disks || [] : HOST_PHYSICAL_DISKS,
        HOST_OPTICAL_DRIVES: isLive ? liveHost?.opticalDrives || [] : HOST_OPTICAL_DRIVES,
        INITIAL_STORAGE_ITEMS: isLive ? [] : INITIAL_STORAGE_ITEMS,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        renderDashboardSummary: appCtx.renderDashboardSummary,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        onVmGenerationChange: (gen) => {
          const curVm = appCtx.getVm();
          if (!curVm) return;
          curVm.generation = gen === 1 ? 1 : 2;
          curVm.gen = curVm.generation;
          appCtx.renderVmList();
          appCtx.renderDashboardSummary();
          appCtx.notifyParentHostState();
        }
      });
    });
  }

  // Tab 4: 显卡 (GPU-PV Layout Candidates)
  function ensurePageTabsTrailingHost(bar) {
    let host = document.getElementById('vmPageTabsTrailingHost');
    if (host) return host;
    if (!bar || !bar.parentElement) return null;
    const row = document.createElement('div');
    row.className = 'vm-pagetabs-row';
    bar.parentElement.insertBefore(row, bar);
    row.appendChild(bar);
    host = document.createElement('div');
    host.id = 'vmPageTabsTrailingHost';
    host.className = 'vm-pagetabs-trailing-host';
    row.appendChild(host);
    return host;
  }

  function setPageTabsTrailingAction(html, onClick) {
    document.getElementById('vmPageTabsTrailing')?.remove();
    const bar = document.getElementById('vmPageTabsBar');
    const host = ensurePageTabsTrailingHost(bar);
    if (!html) {
      if (host) host.hidden = true;
      return;
    }
    const target = host || bar;
    if (!target) return;
    if (host) host.hidden = false;
    const slot = document.createElement('div');
    slot.id = 'vmPageTabsTrailing';
    slot.className = 'vm-pagetabs-trailing';
    slot.style.gap = '8px';
    slot.innerHTML = html;
    target.appendChild(slot);

    if (onClick) {
      const btn = slot.querySelector('button');
      btn?.addEventListener('click', (e) => {
        e.stopPropagation();
        onClick();
      });
    }
  }

  function renderGpuTab(host, renderToken = appCtx.settingsRenderToken, deviceKind = 'gpu') {
    const isLive = appCtx.serverAdapter.isLive;
    const liveHost = isLive ? appCtx.serverAdapter.state.liveHostSnapshot : null;
    if (appCtx.state._lastGpuWorkbenchKind && appCtx.state._lastGpuWorkbenchKind !== deviceKind) {
      appCtx.state.gpuMode = 'list';
    }
    appCtx.state._lastGpuWorkbenchKind = deviceKind;
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderGpuWorkbench(host, {
        state: appCtx.state,
        vm: appCtx.getVm(),
        getVm: appCtx.getVm,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        openHostFsPicker: isLive ? (opts) => openHostFsPicker({ client: appCtx.serverAdapter.client, ...opts }) : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        deviceKind,
        HOST_GPUS: isLive ? liveHost?.gpus || [] : HOST_GPUS,
        INITIAL_GPU_PARTITIONS: isLive ? [] : INITIAL_GPU_PARTITIONS,
        INITIAL_GPU_ASSIGNMENTS: isLive ? [] : INITIAL_GPU_ASSIGNMENTS,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        extensions: appCtx.extensions,
        renderDashboardSummary: appCtx.renderDashboardSummary,
        renderVmList: appCtx.renderVmList,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        notifyParentGpuState: appCtx.notifyParentGpuState
      });
    }, true);
  }

  // Tab 5: 网络 (VmNetworkSettingsView.cs — 3 Redesign Candidates + Legacy Reference)
  function renderNetworkTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    const liveHost = isLive ? appCtx.serverAdapter.state.liveHostSnapshot : null;
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderNetworkWorkbench(host, {
        state: appCtx.state,
        vm: appCtx.getVm(),
        getVm: appCtx.getVm,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        AVAILABLE_VSWITCHES: isLive ? liveHost?.switches || [] : undefined,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        renderDashboardSummary: appCtx.renderDashboardSummary,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        notifyParentNicState: () => {
          appCtx.notifyParentHostState();
        }
      });
    });
  }

  // 设备 -> vTPM (虚拟可信平台模块 + 密钥保护器)
  function renderVtpmTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderVtpmWorkbench(host, {
        state: appCtx.state,
        vm: appCtx.getVm(),
        getVm: appCtx.getVm,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        INITIAL_VTPM_BY_VM: isLive ? (appCtx.state.vtpmByVm || {}) : INITIAL_VTPM_BY_VM,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  // 串口 (VmSerialPortSettingsView.cs — 对齐设备工作台风格)
  function renderSerialTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    const curVm = appCtx.getVm();
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderSerialWorkbench(host, {
        state: appCtx.state,
        vm: curVm,
        getVm: appCtx.getVm,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        INITIAL_SERIAL_PORTS: isLive ? (appCtx.state.serialPortsByVm?.[curVm?.id] || []) : INITIAL_SERIAL_PORTS,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  // Tab 9: PCIe (对齐存储物理磁盘直通交互：单机列表 + 全局设备池)
  function renderPcieTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    const liveHost = isLive ? appCtx.serverAdapter.state.liveHostSnapshot : null;
    const curVm = appCtx.getVm();
    runLazyHostRender(host, renderToken, appCtx.devicesMod, appCtx.loadDevicesMod, (mod) => {
      mod.renderPcieWorkbench(host, {
        state: appCtx.state,
        vm: curVm,
        getVm: appCtx.getVm,
        vmItems: appCtx.activeVms,
        isLive,
        serverAdapter: isLive ? appCtx.serverAdapter : null,
        refreshVm: isLive ? (id) => appCtx.serverAdapter.loadVmDetails(id, true) : null,
        HOST_PCIE_DEVICES: isLive ? liveHost?.pcieDevices || [] : HOST_PCIE_DEVICES,
        livePcieDevices: isLive ? (appCtx.state.pcieDevicesByVm?.[curVm?.id] || []) : undefined,
        renderTitleFirstKvItemHtml: appCtx.renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  function renderCheckpointsTab(host, renderToken = appCtx.settingsRenderToken) {
    const isLive = appCtx.serverAdapter.isLive;
    runLazyHostRender(
      host,
      renderToken,
      appCtx.checkpointMod,
      appCtx.loadCheckpointMod,
      (mod) => {
        const curVm = appCtx.getVm();
        if (isLive && appCtx.serverAdapter.state?.checkpointPendingWritesByVm) {
          appCtx.state.checkpointPendingWritesByVm = appCtx.serverAdapter.state.checkpointPendingWritesByVm;
        }
        return mod.renderCheckpointWorkbench(host, {
          state: appCtx.state,
          vm: curVm,
          isLive,
          initialNodes: isLive ? appCtx.state.checkpointNodes : CHECKPOINT_NODES,
          onCheckpointAction: isLive ? (action, payload) => appCtx.serverAdapter.executeCheckpointAction(curVm?.id, action, payload) : null,
          onCheckpointReload: isLive && curVm?.id
            ? async () => {
                const detail = await appCtx.serverAdapter.loadVmDetails(curVm.id, true);
                if (detail) appCtx.applyVmDetailToState(curVm.id, detail);
                return appCtx.state.checkpointNodes || [];
              }
            : null,
          onCheckpointError: (msg, errOpts) => appCtx.showNotice(msg, errOpts?.severity ?? 'error', errOpts)
        });
      },
      true
    );
  }

  Object.assign(appCtx, {
    beginVmWrite,
    bindSettingsHostControls,
    ensurePageTabsTrailingHost,
    getVmPendingAdvKeys,
    hasVmWriteInFlight,
    isControlDisabled,
    isVmPoweredOff,
    isVmPoweredOffOrRunning,
    openSettingInfoFlyout,
    renderExtensionDevice,
    renderSettingLabelHtml,
    renderSettingsArea,
    resolveHostArchLower,
    resolveObservationDisabled,
    runLazyHostRender,
    setPageTabsTrailingAction,
    setShellImmersiveMode
  });

  function mount() {
    if (appCtx.winEl && typeof MutationObserver !== 'undefined') {
      const immersiveObserver = new MutationObserver(() => {
        const anyImmersive = appCtx.winEl.classList.contains('is-cp-fullscreen') || appCtx.winEl.classList.contains('is-host-topo-fullscreen');
        if (appCtx.winEl.classList.contains('is-shell-immersive') !== anyImmersive) {
          appCtx.winEl.classList.toggle('is-shell-immersive', anyImmersive);
          window.__WOW_APP_CLIENT__?.emitAppEvent?.('exhyperv:shell-immersive', { immersive: anyImmersive });
        }
      });
      immersiveObserver.observe(appCtx.winEl, { attributes: true, attributeFilter: ['class'] });
    }

    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && appCtx.winEl.classList.contains('is-shell-immersive')) {
        if (appCtx.winEl.classList.contains('is-host-topo-fullscreen')) {
          appCtx.winEl.classList.remove('is-host-topo-fullscreen');
          appCtx.hostMod?.exitTopologyFullscreen?.();
        }
        if (appCtx.winEl.classList.contains('is-cp-fullscreen')) {
          setShellImmersiveMode(false, 'cp');
        }
      }
    });
  }

  return { mount };
}
