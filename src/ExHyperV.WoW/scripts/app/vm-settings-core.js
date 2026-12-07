/* VM settings shell, shared control bindings, USB extensions, and lazy device tabs. */
import { isEnglish, t, tf } from '../i18n.js';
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
  renderNpuIconSvg
} from '../ui-design-data.js';
import { openHostFsPicker } from '../host-fs-picker.js';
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
          ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;">${renderNpuIconSvg(16)}</span>`
          : item.glyph
            ? `<span class="fi ${item.fluent ? 'fi-fluent' : ''} subnav-icon">${item.glyph}</span>`
            : '';
        return `${dividerHtml}<button class="subnav-btn ${selected ? 'selected' : ''}" data-subnav-id="${id}"${item.extension ? ' disabled' : ''}>${iconHtml}<span>${appCtx.getLocalizedLabel(item)}</span></button>`;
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
            appCtx.showNotice?.(tf('不支持的设置项：{0}', settingKey), 'error');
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
                .then(() => appCtx.showNotice?.(t('已保存至宿主机，将在下次连接或重连增强会话时生效')))
                .catch((err) => {
                  rollbackAdvSetting(targetVmId, settingKey, prevVal, { syncConsole: true, sw });
                  appCtx.showNotice?.(err, 'error', { fallback: t('保存设置失败') });
                })
                .finally(() => {
                  delete sw.dataset.writePending;
                  endWrite();
                });
            } else {
              appCtx.showNotice?.(t('已应用，将在下次连接或重连增强会话时生效'));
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
              appCtx.showNotice?.(tf('不支持的设置项：{0}', settingKey), 'error');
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

  function renderExtensionDevice(host, tool, renderToken, initialList = null) {
    const vm = appCtx.getVm();
    const vmId = vm.id;
    const demo = appCtx.serverAdapter.state.mode === 'demo';
    const origin = appCtx.serverAdapter.client.baseUrl;
    const current = () => appCtx.settingsRenderToken === renderToken && appCtx.getVm()?.id === vmId && appCtx.state.showExtensionEntries
      && appCtx.state.navTarget === 'vm' && (demo ? appCtx.serverAdapter.state.mode === 'demo' : appCtx.serverAdapter.isLive && appCtx.serverAdapter.client.baseUrl === origin)
      && (tool === 'display'
        ? appCtx.state.activeTabKey === 'advanced' && appCtx.state.advancedSubKey === 'console' && appCtx.state.consoleSubTab === 'external'
        : appCtx.state.activeTabKey === 'devices' && appCtx.state.deviceSubKey === tool);
    const tr = (zh, en) => (isEnglish() ? (en ?? t(zh)) : zh);
    const grid = document.createElement('div');
    grid.className = tool === 'display' ? 'dev-stack span-2' : 'dev-stack';
    grid.style.gap = '10px';
    host.replaceChildren(grid);

    function addRow(label, value, opts = {}) {
      const card = document.createElement('div');
      card.className = `isa-card uniform-1row${opts.disabled ? ' is-disabled' : ''}`;
      if (opts.unavailableReason) card.title = opts.unavailableReason;
      const row = document.createElement('div');
      row.className = 'isa-card-row';
      let labelEl;
      if (opts.unavailableReason) {
        const holder = document.createElement('div');
        holder.innerHTML = renderSettingLabelHtml(label, '', opts.unavailableReason, 'action');
        labelEl = holder.firstElementChild || holder;
      } else {
        const name = document.createElement('span');
        name.className = 'setting-label-title';
        name.textContent = label;
        labelEl = name;
      }
      if (typeof value === 'string') {
        const text = document.createElement('span');
        text.className = 'app-settings-about-kv-val';
        text.textContent = value;
        value = text;
      }
      row.append(labelEl, value);
      card.append(row);
      grid.append(card);
    }
    const status = value => addRow(t('状态'), value);
    function appendInlineBanner(severity, text) {
      const banner = document.createElement('div');
      banner.className = `winui-floating-banner is-inline is-${severity} span-2`;
      banner.setAttribute('role', 'status');
      const glyph = severity === 'warning' ? '&#xF13C;' : severity === 'error' ? '&#xE711;' : '&#xE946;';
      banner.innerHTML = `<span class="winui-floating-banner-badge is-${severity}"><span class="fi">${glyph}</span></span><span>${appCtx.escapeHtmlText(text)}</span>`;
      grid.append(banner);
    }
    function resolveExtremeError(error, isDisplayModes) {
      const code = Number(error?.status ?? error?.statusCode ?? 0);
      if (code === 401 || code === 403) {
        return { message: t('当前账户或此虚拟机未获极致会话授权'), severity: 'warning' };
      }
      if (!isVmRunningState(vm)) {
        return {
          message: isDisplayModes
            ? t('虚拟机运行并建立显示输出后可调整刷新率')
            : t('虚拟机运行时可调整极致会话显示与传输设置'),
          severity: 'info'
        };
      }
      return {
        message: isDisplayModes
          ? t('当前暂时无法读取可用刷新率')
          : t('当前暂时无法读取极致会话显示设置'),
        severity: 'info'
      };
    }
    function renderDisplay(list, transportList = null, warnings = [], errors = {}) {
      let modes = [];
      let active = null;
      let displayErr = errors.display || null;
      if (list?.items) {
        try {
          modes = list.items.map(item => {
            const match = /^(\d+)x(\d+)@(\d+)$/.exec(item.label);
            if (!match) throw new Error(t('无效显示模式'));
            return { ...item, size: match[1] + ' × ' + match[2], hz: Number(match[3]) };
          });
          active = modes.find(m => m.active) || null;
          if (!active && !displayErr) displayErr = resolveExtremeError(null, true);
        } catch (err) {
          modes = [];
          active = null;
          displayErr = displayErr || resolveExtremeError(err, true);
        }
      }
      const transportItems = Array.isArray(transportList?.items) ? transportList.items : [];
      const activeTransport = transportItems.find(m => m.active) || null;
      const transportErr = activeTransport ? null : (errors.transport || resolveExtremeError(null, false));
      if (!active && !activeTransport) {
        const summary = transportErr || displayErr || { message: t('当前暂时无法读取极致会话显示设置'), severity: 'info' };
        appendInlineBanner(summary.severity || 'info', summary.message);
        return;
      }
      for (const msg of warnings) {
        if (msg) appendInlineBanner('warning', msg);
      }
      function selector(label, values, selected, disabled, choose, rowOpts = {}) {
        const element = document.createElement('select');
        element.className = 'isa-select';
        element.setAttribute('aria-label', label);
        for (const [val, text] of values) element.add(new Option(text, val));
        if (selected != null) element.value = selected;
        element.disabled = disabled;
        if (!disabled && choose) element.onchange = () => choose(element.value);
        addRow(label, element, rowOpts);
      }
      if (active) {
        const available = modes.filter(m => m.size === active.size);
        selector(
          t('刷新率'),
          available.map(m => [m.id, `${m.hz} Hz`]),
          active.id,
          !list.canChange,
          (id) => load('apply', { id })
        );
      } else {
        selector(
          t('刷新率'),
          [['', '--']],
          '',
          true,
          null,
          { disabled: true, unavailableReason: displayErr?.message || t('当前暂时无法读取可用刷新率') }
        );
      }
      if (activeTransport) {
        const formatTransport = (label) => {
          const lower = String(label || '').toLowerCase();
          if (lower === 'auto') return t('自动');
          if (lower === 'cpu') return 'CPU';
          if (lower === 'gpu') return 'GPU';
          return label;
        };
        selector(
          t('传输模式'),
          transportItems.map(m => [m.id, formatTransport(m.label)]),
          activeTransport.id,
          !transportList.canChange,
          (id) => load('applyTransport', { id })
        );
      } else {
        selector(
          t('传输模式'),
          [['', '--']],
          '',
          true,
          null,
          { disabled: true, unavailableReason: transportErr?.message || t('当前暂时无法读取极致会话显示设置') }
        );
      }
      bindSettingsHostControls(host);
    }
    const camera = tool === 'camera';
    function getDemoUsbItems() {
      appCtx.state.demoUsbByVm ??= new Map();
      if (!appCtx.state.demoUsbByVm.has(vmId)) {
        appCtx.state.demoUsbByVm.set(vmId, [
          {
            id: 'usb-yubikey',
            label: 'Yubico YubiKey OTP+FIDO+CCID',
            active: true,
            availability: 'AttachedHere',
            usb: { model: 'Yubico YubiKey OTP+FIDO+CCID', deviceClass: 11, capacity: 0, letters: '', hub: 1, port: 6, hardware: '1050:0407' }
          },
          {
            id: 'usb-sandisk',
            label: 'SanDisk Extreme PRO USB 3.2',
            active: false,
            availability: 'RecoverHere',
            usb: { model: 'SanDisk Extreme PRO USB 3.2', deviceClass: 8, capacity: 256 * 1073741824, letters: 'EF', hub: 2, port: 4, hardware: '0781:5588' }
          },
          {
            id: 'usb-logi',
            label: 'Logitech G Pro Wireless Receiver',
            active: false,
            availability: 'Available',
            usb: { model: 'Logitech G Pro Wireless Receiver', deviceClass: 3, capacity: 0, letters: '', hub: 1, port: 2, hardware: '046D:C547' }
          },
          {
            id: 'usb-sony',
            label: 'Sony WH-1000XM5 USB Audio',
            active: false,
            availability: 'OtherVm',
            usb: { model: 'Sony WH-1000XM5 USB Audio', deviceClass: 1, capacity: 0, letters: '', hub: 2, port: 1, hardware: '054C:0E49' }
          },
          {
            id: 'usb-t7',
            label: 'Samsung Portable SSD T7',
            active: false,
            availability: 'SystemDisk',
            usb: { model: 'Samsung Portable SSD T7', deviceClass: 8, capacity: 1024 * 1073741824, letters: 'C', hub: 3, port: 2, hardware: '04E8:61F5' }
          }
        ]);
      }
      return appCtx.state.demoUsbByVm.get(vmId);
    }
    function demoList() {
      const canChange = isVmRunningState(vm) && vm.deviceGrants?.includes(tool) === true;
      if (camera) {
        appCtx.state.demoCameraActiveByVm ??= new Map();
        const activeId = appCtx.state.demoCameraActiveByVm.get(vmId) || null;
        const items = activeId === 'file'
          ? [
              { id: 'file', label: t('示例视频.mp4'), active: true },
              { id: 'cam-brio', label: 'Logitech Brio 4K Stream Edition', active: false }
            ]
          : [
              { id: 'cam-brio', label: 'Logitech Brio 4K Stream Edition', active: activeId === 'cam-brio' }
            ];
        return { canChange, canSelectFile: true, items };
      }
      return { canChange, items: getDemoUsbItems().map(item => ({ ...item, usb: item.usb ? { ...item.usb } : null })) };
    }
    function usbGlyph(item) {
      const info = item?.usb;
      if (!info) return '&#xECF0;';
      if ((info.capacity || 0) > 0 || info.deviceClass === 8) return '&#xEDA2;';
      switch (info.deviceClass) {
        case 1: return '&#xE995;';
        case 2:
        case 10:
        case 0xE0: return '&#xE839;';
        case 3: return '&#xE962;';
        case 6:
        case 14: return '&#xE722;';
        case 7: return '&#xE749;';
        case 11: return '&#xE8D7;';
        default: return '&#xECF0;';
      }
    }
    function usbName(item) {
      return (item?.usb?.model && item.usb.model.length > 0) ? item.usb.model : (item?.label || '');
    }
    function usbAvailabilityKey(item) {
      if (item?.availability) return String(item.availability);
      return item?.active ? 'AttachedHere' : 'Available';
    }
    function usbPickerStatus(avail) {
      switch (avail) {
        case 'Available': return { badge: t('可分配'), reason: null };
        case 'OtherVm': return { badge: t('其他虚拟机使用中'), reason: null };
        case 'AttachedHere': return { badge: t('使用中'), reason: null };
        case 'RecoverHere': return { badge: t('待归还宿主机'), reason: null };
        default: {
          const reasons = {
            SystemDisk: t('宿主机系统盘'),
            RunningVmDisk: t('运行中的虚拟机正在使用此盘'),
            Busy: t('宿主机正在使用'),
            Hub: t('集线器不能整组直通'),
            NoInterface: t('未提供独立直通接口'),
            Restricted: t('当前账户没有此设备的分配权限'),
            ReadOnlyUnavailable: t('此设备不支持只读直通'),
            Unsupported: t('当前驱动不支持此设备'),
            Missing: t('设备已断开'),
            Recovery: t('上次直通给其他虚拟机，尚未归还宿主机'),
            ServiceDenied: t('USB 服务拒绝访问'),
            Unknown: t('未能确认设备状态')
          };
          return { badge: t('不可直通'), reason: reasons[avail] || reasons.Unknown };
        }
      }
    }
    function usbClassLabel(info) {
      if (!info) return null;
      if ((info.capacity || 0) > 0 || info.deviceClass === 8) return t('大容量存储');
      switch (info.deviceClass) {
        case 1: return t('音频设备');
        case 2:
        case 10:
        case 0xE0: return t('通信设备');
        case 3: return t('人体学输入设备');
        case 6: return t('图像设备');
        case 7: return t('打印机');
        case 11: return t('智能卡读卡器');
        case 14: return t('视频设备');
        case 0:
        case 0xEF: return t('复合设备');
        default: return null;
      }
    }
    function buildUsbDetailsEl(item) {
      const info = item?.usb;
      if (!info) return null;
      const typeLabel = usbClassLabel(info);
      let capacityLabel = null;
      if ((info.capacity || 0) > 0) {
        const cap = Number(info.capacity);
        const trim = (n) => n.toFixed(2).replace(/\.?0+$/, '');
        const size = cap >= 1024 ** 4
          ? `${trim(cap / 1024 ** 4)} TiB`
          : cap >= 1024 ** 3
            ? `${trim(cap / 1024 ** 3)} GiB`
            : cap >= 1024 ** 2
              ? `${trim(cap / 1024 ** 2)} MiB`
              : cap >= 1024
                ? `${trim(cap / 1024)} KiB`
                : `${Math.max(1, Math.round(cap))} B`;
        const letters = info.letters ? info.letters.split('').map(c => `${c}:`).join(' / ') : '';
        capacityLabel = letters ? tf('{0}（{1}）', size, letters) : size;
      } else if (info.letters) {
        capacityLabel = info.letters.split('').map(c => `${c}:`).join(' / ');
      }
      const fields = [];
      const hasStorage = !!capacityLabel;
      if (typeLabel) fields.push({ title: t('类别'), stateText: typeLabel, wide: !hasStorage });
      if (capacityLabel) fields.push({ title: (info.capacity || 0) > 0 ? t('容量') : t('盘符'), stateText: capacityLabel, wide: !typeLabel });
      const hasPort = (info.hub || 0) > 0 && (info.port || 0) > 0;
      const hasHw = !!info.hardware;
      if (hasPort) fields.push({ title: t('USB 端口'), stateText: tr(tf('集线器 {0} / 端口 {1}', info.hub, info.port), `Hub ${info.hub} / Port ${info.port}`), wide: !hasHw });
      if (hasHw) fields.push({ title: 'VID / PID', stateText: String(info.hardware).replace(':', ' / '), wide: !hasPort });
      if (!fields.length) return null;
      const wrap = document.createElement('div');
      wrap.className = 'dev-b-body';
      wrap.innerHTML = `<div class="dt-kv-grid is-title-first is-2col">${fields.map(appCtx.renderTitleFirstKvItemHtml).join('')}</div>`;
      return wrap;
    }
    let pickingUsb = false;
    function renderUsb(list) {
      const switchPage = picking => { pickingUsb = picking; load(); };
      if (!pickingUsb) {
        setPageTabsTrailingAction('', null);
        const activeItems = list.items.filter(item => item.active);
        const pendingReturnItems = list.items.filter(item => !item.active && usbAvailabilityKey(item) === 'RecoverHere');
        const add = document.createElement('button');
        add.type = 'button';
        add.className = 'dev-add-card-row';
        add.classList.toggle('is-empty', activeItems.length === 0 && pendingReturnItems.length === 0);
        add.innerHTML = '<div class="dev-add-card-left"><div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div><div><div class="dev-add-card-title"></div></div></div>';
        add.querySelector('.dev-add-card-title').textContent = t('添加 USB 设备');
        add.disabled = !list.canChange;
        add.onclick = () => switchPage(true);
        grid.append(add);

        const appendMainCard = (item, isPendingReturn) => {
          const card = document.createElement('div');
          card.className = 'dev-b-card';
          const head = document.createElement('div');
          head.className = 'dev-b-head';
          const detailsEl = buildUsbDetailsEl(item);
          if (!detailsEl) head.classList.add('is-static');
          const iconBox = document.createElement('div');
          iconBox.className = 'tc-head-icon-box';
          iconBox.style.cssText = 'width:38px;height:38px;font-size:17px;';
          iconBox.innerHTML = `<span class="fi">${usbGlyph(item)}</span>`;
          const ident = document.createElement('div');
          ident.className = 'dev-b-identity';
          const title = document.createElement('div');
          title.className = 'dev-b-title';
          title.style.fontWeight = '400';
          title.textContent = usbName(item);
          ident.append(title);
          const actions = document.createElement('div');
          actions.className = 'dev-b-actions';
          if (isPendingReturn) {
            const tag = document.createElement('span');
            tag.className = 'dev-picker-tag';
            tag.textContent = t('待归还宿主机');
            const recoverBtn = document.createElement('button');
            recoverBtn.type = 'button';
            recoverBtn.className = 'winui-btn';
            recoverBtn.textContent = t('归还宿主机');
            recoverBtn.title = t('结束此设备上次的直通连接，并归还宿主机');
            recoverBtn.disabled = !list.canChange;
            recoverBtn.onclick = (e) => { e.stopPropagation(); load('recover', item); };
            actions.append(tag, recoverBtn);
          } else {
            const release = document.createElement('button');
            release.type = 'button';
            release.className = 'round-icon-btn';
            release.title = tf('归还 {0}', usbName(item));
            release.setAttribute('aria-label', tf('归还 {0}', usbName(item)));
            release.disabled = !list.canChange;
            release.innerHTML = '<span class="fi fi-fluent" style="font-size:15px;">&#xF60A;</span>';
            release.onclick = (e) => { e.stopPropagation(); load('return', item); };
            actions.append(release);
          }
          let expanded = false;
          if (detailsEl) {
            const chevron = document.createElement('button');
            chevron.type = 'button';
            chevron.className = 'dev-b-chevron-btn';
            chevron.style.cssText = 'width:26px;height:26px;';
            chevron.title = t('展开');
            chevron.setAttribute('aria-label', t('展开'));
            chevron.innerHTML = '<span class="fi" style="font-size:12px;">&#xE70D;</span>';
            const toggleExpand = () => {
              expanded = !expanded;
              card.classList.toggle('is-expanded', expanded);
              if (expanded) {
                card.append(detailsEl);
                requestAnimationFrame(appCtx.layoutDynamicGrids);
              } else {
                detailsEl.remove();
              }
              chevron.title = expanded ? t('折叠') : t('展开');
              chevron.setAttribute('aria-label', expanded ? t('折叠') : t('展开'));
              chevron.innerHTML = `<span class="fi" style="font-size:12px;">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>`;
            };
            chevron.onclick = (e) => { e.stopPropagation(); toggleExpand(); };
            if (!isPendingReturn) {
              head.onclick = () => toggleExpand();
            } else {
              head.classList.add('is-static');
            }
            actions.append(chevron);
          }
          head.append(iconBox, ident, actions);
          card.append(head);
          grid.append(card);
        };

        for (const item of activeItems) appendMainCard(item, false);
        for (const item of pendingReturnItems) appendMainCard(item, true);
        bindSettingsHostControls(host);
        return;
      }

      const selected = new Set();
      setPageTabsTrailingAction(
        `<button class="winui-btn" id="usbAddBackBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="usbAddConfirmBtn" type="button" disabled>${t('添加')}</button>`,
        null
      );
      const backBtn = document.getElementById('usbAddBackBtn');
      const confirmBtn = document.getElementById('usbAddConfirmBtn');
      if (backBtn) backBtn.onclick = () => switchPage(false);
      if (confirmBtn) confirmBtn.onclick = () => {
        if (!selected.size) return;
        pickingUsb = false;
        load('assign', [...selected]);
      };

      const orderOf = (avail) => ({ Available: 0, OtherVm: 1, RecoverHere: 2, AttachedHere: 3 }[avail] ?? 4);
      const sorted = [...list.items].sort((a, b) => {
        const d = orderOf(usbAvailabilityKey(a)) - orderOf(usbAvailabilityKey(b));
        return d !== 0 ? d : usbName(a).localeCompare(usbName(b));
      });
      if (!sorted.length) {
        const emptyEl = document.createElement('div');
        emptyEl.style.cssText = 'font-size:13px;color:var(--TextFillColorSecondaryBrush);padding:6px 2px;';
        emptyEl.textContent = t('没有可添加的 USB 设备');
        grid.append(emptyEl);
        return;
      }

      for (const item of sorted) {
        const avail = usbAvailabilityKey(item);
        const selectable = !!list.canChange && (avail === 'Available' || avail === 'OtherVm');
        const recoverable = !!list.canChange && avail === 'RecoverHere';
        const statusInfo = usbPickerStatus(avail);
        const card = document.createElement('div');
        card.className = `dev-b-card ${selectable || recoverable ? '' : 'is-disabled'}`;
        const head = document.createElement('div');
        head.className = `dev-b-head${selectable ? '' : ' is-static'}`;

        const leftWrap = document.createElement('div');
        leftWrap.style.cssText = 'display:flex;align-items:center;gap:12px;flex-shrink:0;';
        const checkbox = document.createElement('span');
        checkbox.className = 'dev-checkbox';
        if (!selectable) checkbox.style.opacity = '0.35';
        const iconBox = document.createElement('div');
        iconBox.className = 'tc-head-icon-box';
        iconBox.style.cssText = 'width:38px;height:38px;font-size:17px;';
        iconBox.innerHTML = `<span class="fi">${usbGlyph(item)}</span>`;
        leftWrap.append(checkbox, iconBox);

        const ident = document.createElement('div');
        ident.className = 'dev-b-identity';
        const title = document.createElement('div');
        title.className = 'dev-b-title';
        title.style.fontWeight = '400';
        title.textContent = usbName(item);
        ident.append(title);

        const actions = document.createElement('div');
        actions.className = 'dev-b-actions';
        if (statusInfo.reason) {
          const tag = document.createElement('span');
          tag.className = 'dev-picker-tag';
          tag.textContent = statusInfo.badge;
          const infoBtn = document.createElement('button');
          infoBtn.type = 'button';
          infoBtn.className = 'setting-info-btn';
          infoBtn.style.cssText = 'width:22px;height:22px;padding:0;';
          infoBtn.dataset.infoDesc = statusInfo.reason;
          infoBtn.title = statusInfo.reason;
          infoBtn.setAttribute('aria-label', statusInfo.reason);
          infoBtn.innerHTML = '<span class="fi" style="font-size:14px;">&#xE946;</span>';
          infoBtn.onclick = (e) => e.stopPropagation();
          actions.append(tag, infoBtn);
        } else {
          const tag = document.createElement('span');
          tag.className = 'dev-picker-tag';
          tag.textContent = statusInfo.badge;
          actions.append(tag);
        }
        if (recoverable) {
          const recoverBtn = document.createElement('button');
          recoverBtn.type = 'button';
          recoverBtn.className = 'winui-btn';
          recoverBtn.textContent = t('归还宿主机');
          recoverBtn.title = t('结束此设备上次的直通连接，并归还宿主机');
          recoverBtn.onclick = (e) => { e.stopPropagation(); load('recover', item); };
          actions.append(recoverBtn);
        }
        const detailsEl = buildUsbDetailsEl(item);
        let expanded = false;
        if (detailsEl) {
          const chevron = document.createElement('button');
          chevron.type = 'button';
          chevron.className = 'dev-b-chevron-btn';
          chevron.style.cssText = 'width:26px;height:26px;';
          chevron.title = t('展开');
          chevron.setAttribute('aria-label', t('展开'));
          chevron.innerHTML = '<span class="fi" style="font-size:12px;">&#xE70D;</span>';
          chevron.onclick = (e) => {
            e.stopPropagation();
            expanded = !expanded;
            card.classList.toggle('is-expanded', expanded);
            if (expanded) {
              card.append(detailsEl);
              requestAnimationFrame(appCtx.layoutDynamicGrids);
            } else {
              detailsEl.remove();
            }
            chevron.title = expanded ? t('折叠') : t('展开');
            chevron.setAttribute('aria-label', expanded ? t('折叠') : t('展开'));
            chevron.innerHTML = `<span class="fi" style="font-size:12px;">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>`;
          };
          actions.append(chevron);
        }

        head.append(leftWrap, ident, actions);
        card.append(head);

        if (selectable) {
          head.onclick = () => {
            const isSel = !selected.has(item);
            if (isSel) selected.add(item); else selected.delete(item);
            card.classList.toggle('is-selected', isSel);
            leftWrap.classList.toggle('is-selected', isSel);
            checkbox.innerHTML = isSel ? '<span class="fi">&#xE73E;</span>' : '';
            if (confirmBtn) confirmBtn.disabled = selected.size === 0;
          };
        }
        grid.append(card);
      }
      bindSettingsHostControls(host);
    }
    function renderDevices(list) {
      if (!camera) { renderUsb(list); return; }
      if (list.canSelectFile && !list.items.some(item => item.active)) {
        const controls = document.createElement('div');
        controls.style.cssText = 'display:inline-flex;align-items:center;gap:8px;flex-wrap:wrap;';
        if (demo) {
          const choose = document.createElement('button');
          choose.type = 'button';
          choose.className = 'winui-btn';
          choose.textContent = t('选择文件并播放…');
          choose.disabled = !list.canChange;
          choose.onclick = () => load('startFile', { id: 'file' });
          controls.append(choose);
        } else {
          const fileInput = document.createElement('input');
          fileInput.type = 'file';
          fileInput.accept = '.mp4,.mkv,.mov,.avi,.webm,.m4v';
          fileInput.hidden = true;
          fileInput.onchange = () => {
            const file = fileInput.files?.[0];
            fileInput.value = '';
            if (file) void load('startFile', { file });
          };
          const chooseWrap = document.createElement('div');
          chooseWrap.className = 'winui-combo';
          chooseWrap.style.position = 'relative';
          const chooseBtn = document.createElement('button');
          chooseBtn.type = 'button';
          chooseBtn.className = 'winui-btn';
          chooseBtn.textContent = t('选择文件并播放…');
          chooseBtn.disabled = !list.canChange;
          chooseBtn.setAttribute('aria-haspopup', 'menu');
          chooseBtn.setAttribute('aria-expanded', 'false');
          const menu = document.createElement('div');
          menu.className = 'winui-combo-flyout';
          menu.setAttribute('role', 'menu');
          menu.hidden = true;
          menu.style.cssText = 'min-width:168px;right:0;left:auto;';
          const hostItem = document.createElement('button');
          hostItem.type = 'button';
          hostItem.className = 'winui-combo-item';
          hostItem.setAttribute('role', 'menuitem');
          hostItem.innerHTML = `<span class="fi" style="font-size:14px;">&#xE8B7;</span><span>${appCtx.escapeHtmlText(t('宿主机文件…'))}</span>`;
          const uploadItem = document.createElement('button');
          uploadItem.type = 'button';
          uploadItem.className = 'winui-combo-item';
          uploadItem.setAttribute('role', 'menuitem');
          uploadItem.innerHTML = `<span class="fi" style="font-size:14px;">&#xE898;</span><span>${appCtx.escapeHtmlText(t('上传本地视频…'))}</span>`;
          const closeMenu = () => {
            menu.hidden = true;
            chooseWrap.classList.remove('is-open');
            chooseBtn.setAttribute('aria-expanded', 'false');
            document.removeEventListener('click', onDocClick);
            document.removeEventListener('keydown', onDocKey);
          };
          const onDocClick = (ev) => {
            if (!chooseWrap.contains(ev.target)) closeMenu();
          };
          const onDocKey = (ev) => {
            if (ev.key === 'Escape') closeMenu();
          };
          chooseBtn.onclick = (ev) => {
            ev.stopPropagation();
            if (menu.hidden) {
              menu.hidden = false;
              chooseWrap.classList.add('is-open');
              chooseBtn.setAttribute('aria-expanded', 'true');
              document.addEventListener('click', onDocClick);
              document.addEventListener('keydown', onDocKey);
            } else {
              closeMenu();
            }
          };
          hostItem.onclick = async (ev) => {
            ev.stopPropagation();
            closeMenu();
            const picked = await openHostFsPicker({
              client: appCtx.serverAdapter.client,
              title: t('选择宿主机视频文件'),
              mode: 'file',
              ext: '.mp4,.mkv,.mov,.avi,.webm,.m4v'
            });
            if (picked) void load('startFile', { hostPath: picked });
          };
          uploadItem.onclick = (ev) => {
            ev.stopPropagation();
            closeMenu();
            fileInput.click();
          };
          menu.append(hostItem, uploadItem);
          chooseWrap.append(chooseBtn, menu);
          controls.append(fileInput, chooseWrap);
        }
        addRow(t('视频文件'), controls);
      }
      if (!list.items.length && !list.canSelectFile) status(t('此虚拟机没有可用视频源'));
      for (const item of list.items) {
        const action = item.active ? 'stop' : 'start';
        const controls = document.createElement('div');
        controls.style.cssText = 'display:inline-flex;align-items:center;gap:12px;flex-shrink:0;';
        if (item.active) {
          const looping = document.createElement('span');
          looping.style.cssText = 'font-size:13px;color:var(--TextFillColorPrimaryBrush);';
          looping.textContent = t('循环视频源已启动');
          controls.append(looping);
        }
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'winui-btn';
        btn.textContent = item.active ? t('停止') : t('开始');
        btn.setAttribute('aria-label', `${btn.textContent} ${item.label}`);
        btn.disabled = !list.canChange;
        btn.onclick = () => load(action, item);
        controls.append(btn);
        addRow(item.label, controls);
      }
    }
    let busy = false;
    let lastKnownList = initialList || null;
    async function load(action, item) {
      if (busy || !current()) return;
      busy = true;
      grid.classList.add('is-busy');
      try {
        if (tool === 'display') {
          if (!isVmRunningState(vm)) {
            grid.replaceChildren();
            appendInlineBanner('info', t('虚拟机运行时可调整极致会话显示与传输设置'));
            return;
          }
          let list = null;
          let transportList = null;
          let displayError = null;
          let transportError = null;
          const warnings = [];
          try {
            list = action === 'apply'
              ? await appCtx.serverAdapter.client.changeConsoleDevice(vmId, tool, 'apply', item.id)
              : await appCtx.serverAdapter.client.consoleDevices(vmId, tool);
          } catch (error) {
            if (action === 'apply' && current()) {
              warnings.push(t('虚拟机未应用所选显示模式'));
              try {
                list = await appCtx.serverAdapter.client.consoleDevices(vmId, tool);
              } catch (readErr) {
                displayError = resolveExtremeError(readErr, true);
              }
            } else {
              displayError = resolveExtremeError(error, true);
            }
          }
          try {
            transportList = action === 'applyTransport'
              ? await appCtx.serverAdapter.client.changeConsoleDevice(vmId, 'transport', 'apply', item.id)
              : await appCtx.serverAdapter.client.consoleDevices(vmId, 'transport');
          } catch (error) {
            if (action === 'applyTransport' && current()) {
              warnings.push(t('传输模式未能保存'));
              try {
                transportList = await appCtx.serverAdapter.client.consoleDevices(vmId, 'transport');
              } catch (readErr) {
                transportError = resolveExtremeError(readErr, false);
              }
            } else {
              transportError = resolveExtremeError(error, false);
            }
          }
          if (!current()) return;
          grid.replaceChildren();
          renderDisplay(list, transportList, warnings, { display: displayError, transport: transportError });
        } else {
          let list;
          let deviceError;
          let failedDevice = null;
          if (tool === 'usb' && action) {
            for (const device of (action === 'assign' ? item : [item])) {
              if (!current()) return;
              try {
                if (demo) {
                  const demoItems = getDemoUsbItems();
                  const target = demoItems.find(d => d.id === device.id);
                  if (target) {
                    if (action === 'assign') {
                      target.active = true;
                      target.availability = 'AttachedHere';
                    } else if (action === 'return' || action === 'recover') {
                      target.active = false;
                      target.availability = 'Available';
                    }
                  }
                } else await appCtx.serverAdapter.client.changeConsoleDevice(vmId, tool, action, device.id);
              } catch (error) {
                deviceError = error;
                failedDevice = device;
                break;
              }
            }
            if (!current()) return;
            list = demo
              ? demoList()
              : await appCtx.serverAdapter.client.consoleDevices(vmId, tool).catch(() => lastKnownList);
            if (!list && !deviceError) {
              throw new Error(t('暂时无法确认设备状态'));
            }
          } else if (demo) {
            if (camera && action) {
              appCtx.state.demoCameraActiveByVm ??= new Map();
              if (action === 'startFile') appCtx.state.demoCameraActiveByVm.set(vmId, 'file');
              else if (action === 'start') appCtx.state.demoCameraActiveByVm.set(vmId, item.id);
              else if (action === 'stop') appCtx.state.demoCameraActiveByVm.set(vmId, null);
            }
            list = demoList();
          } else if (camera && action === 'startFile') {
            list = item?.file
              ? await appCtx.serverAdapter.uploadCameraFile(vmId, item.file)
              : await appCtx.serverAdapter.startCameraHostPath(vmId, item?.hostPath || item?.id || '');
          } else {
            list = action ? await appCtx.serverAdapter.client.changeConsoleDevice(vmId, tool, action, item.id)
              : await appCtx.serverAdapter.client.consoleDevices(vmId, tool);
          }
          if (!current()) return;
          if (list) {
            lastKnownList = list;
            grid.replaceChildren();
            renderDevices(list);
          }
          if (deviceError) {
            const devName = failedDevice ? usbName(failedDevice) : (Array.isArray(item) ? usbName(item[0]) : usbName(item));
            const code = Number(deviceError?.status ?? deviceError?.statusCode ?? 0);
            const detail = code === 401 || code === 403
              ? t('未获授权')
              : action === 'recover'
                ? t('尚未确认设备已归还宿主机，请查看列表中的最新状态')
                : t('操作失败，已重新查询设备状态');
            appCtx.showNotice(devName ? tf('{0}：{1}', devName, detail) : detail, 'error');
          }
        }
      } catch (error) {
        if (!current()) return;
        if (tool === 'display') {
          grid.replaceChildren();
          const summary = resolveExtremeError(error, false);
          appendInlineBanner(summary.severity, summary.message);
        } else if (action) {
          const refreshed = !demo ? await appCtx.serverAdapter.client.consoleDevices(vmId, tool).catch(() => null) : null;
          if (!current()) return;
          if (refreshed) {
            lastKnownList = refreshed;
            grid.replaceChildren();
            renderDevices(refreshed);
          } else if (lastKnownList) {
            grid.replaceChildren();
            renderDevices(lastKnownList);
          }
          const code = Number(error?.status ?? error?.statusCode ?? 0);
          const msg = code === 401 || code === 403
            ? t('此虚拟机的设备操作未获授权')
            : t('操作失败，已重新查询设备状态');
          appCtx.showNotice(msg, 'error');
        } else {
          grid.replaceChildren();
          const code = Number(error?.status ?? error?.statusCode ?? 0);
          const msg = code === 401 || code === 403
            ? t('此虚拟机的设备操作未获授权')
            : t('暂时无法确认设备状态');
          status(msg);
        }
      } finally {
        busy = false;
        grid.classList.remove('is-busy');
      }
    }
    if (initialList) renderDevices(initialList);
    else load();
  }

  function checkDeviceNavigation(subnav, host, vm, renderToken, item) {
    const button = subnav.querySelector(`[data-subnav-id="${item.key}"]`);
    const demo = appCtx.serverAdapter.state.mode === 'demo';
    const origin = appCtx.serverAdapter.client.baseUrl;
    const current = () => renderToken === appCtx.settingsRenderToken && button.isConnected && appCtx.state.navTarget === 'vm'
      && appCtx.state.activeTabKey === 'devices' && appCtx.state.showExtensionEntries && appCtx.getVm()?.id === vm.id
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
      const showDevices = appCtx.state.showExtensionEntries && (appCtx.serverAdapter.state.mode === 'demo' || appCtx.serverAdapter.isLive);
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
        renderDashboardSummary: appCtx.renderDashboardSummary,
        renderVmList: appCtx.renderVmList,
        showNotice: appCtx.showNotice,
        onLayoutNeeded: appCtx.layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        notifyParentGpuState: appCtx.notifyParentGpuState
      });
    });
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
          onCheckpointError: (msg, errOpts) => appCtx.showNotice(msg, 'error', errOpts)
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
