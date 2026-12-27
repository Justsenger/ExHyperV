import { t, tk } from '../i18n.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { isVmRunningState } from '../vm-state.js';

export function createVmSettingsConsole({ appCtx }) {
  // 控制台 (VmConsoleSupportService + VmDisplaySettingsService)
  function renderConsoleTab(host) {
    if (host._consoleHostClickHandler) {
      host.removeEventListener('click', host._consoleHostClickHandler);
      host._consoleHostClickHandler = null;
    }

    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const secUnavailable = isLive && !isGen1 && !vmDetail?.sec;
    const consoleSupportUnavailable = isLive && (vmDetail?.consoleSupportEnabled === null || vmDetail?.consoleSupportEnabled === undefined);
    const lockOnDisconnectUnavailable = isLive && (vmDetail?.lockOnDisconnect === null || vmDetail?.lockOnDisconnect === undefined);
    const consoleLockedByShield = !isGen1 && Boolean(appCtx.state.advSettings.shielding);
    const consoleOn = !consoleLockedByShield && !consoleSupportUnavailable && Boolean(appCtx.state.advSettings.consoleSupport);
    const enhancedBlockedReason = isGen1
      ? t('第 1 代虚拟机仅支持基本会话，无法配置增强会话资源')
      : consoleLockedByShield
        ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
        : !consoleOn
          ? t('已关闭“启用控制台”，开启控制台后才可使用增强会话')
          : '';
    const enhancedCond = getVmFieldCondition(vm, vmDetail, 'Console.EnhancedClipboard', () => ({
      canModify: !enhancedBlockedReason,
      isHardUnsupported: isGen1,
      reason: enhancedBlockedReason
    }));
    const enhancedLocked = !enhancedCond.canModify;
    const enhancedEffectiveReason = enhancedLocked ? ((enhancedCond.source === 'server' && enhancedCond.reason) ? enhancedCond.reason : (enhancedCond.reason || enhancedBlockedReason)) : '';
    const enhancedTone = enhancedCond.isHardUnsupported ? 'hard' : (isGen1 ? 'hard' : 'action');
    const showExternal = Boolean(appCtx.extensions?.visible?.()) && (appCtx.serverAdapter?.state?.mode === 'demo' || Boolean(appCtx.serverAdapter?.isLive));
    const usable = Boolean(appCtx.extensions?.available?.());
    const externalDisabledAttrs = usable ? '' : `disabled title="${appCtx.escapeHtmlText(appCtx.extensions?.reason?.() || '')}"`;
    if (!usable && appCtx.state.consoleSubTab === 'external') appCtx.state.consoleSubTab = 'general';
    const consoleSubTab = appCtx.state.consoleSubTab || 'general';
    const resPresets = [
      t('默认'),
      '3840 x 2160',
      '2560 x 1440',
      '1920 x 1200',
      '1920 x 1080',
      '1600 x 900',
      '1366 x 768',
      '1280 x 1024',
      '1280 x 720',
      '1024 x 768',
      '800 x 600'
    ];
    const resItems = resPresets
      .map(
        (r) =>
          `<button type="button" class="winui-combo-item ${t(appCtx.state.advSettings.resolution) === t(r) ? 'is-selected' : ''}" data-console-res-preset="${appCtx.escapeHtmlText(t(r))}" role="option" aria-selected="${t(appCtx.state.advSettings.resolution) === t(r)}"><span>${appCtx.escapeHtmlText(t(r))}</span></button>`
      )
      .join('');

    const vmNotOff = !appCtx.isVmPoweredOff(vm);
    const vmNotOffOrRunning = !appCtx.isVmPoweredOffOrRunning(vm);
    const adv = appCtx.state.advSettings;
    const basicCond = getVmFieldCondition(vm, vmDetail, 'Console.BasicEnabled', () => ({
      available: !consoleSupportUnavailable && !secUnavailable,
      canModify: !(isGen1 || consoleLockedByShield || consoleSupportUnavailable || secUnavailable || vmNotOff),
      isHardUnsupported: isGen1,
      reason: isGen1
        ? t('仅支持第 2 代虚拟机')
        : consoleSupportUnavailable || secUnavailable
          ? t('当前无法读取此设置')
          : consoleLockedByShield
            ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
            : vmNotOff
              ? t('需要先关闭虚拟机')
              : ''
    }));
    const consoleToggleLocked = !basicCond.canModify;
    const consoleToggleTone = basicCond.isHardUnsupported ? 'hard' : 'action';
    const lockOnDiscCond = getVmFieldCondition(vm, vmDetail, 'Console.LockOnDisconnect', () => ({
      available: !lockOnDisconnectUnavailable,
      canModify: !(lockOnDisconnectUnavailable || vmNotOffOrRunning),
      reason: lockOnDisconnectUnavailable
        ? t('当前无法读取此设置')
        : vmNotOffOrRunning
          ? t('虚拟机处于关机或运行状态时才能修改此项')
          : ''
    }));
    const lockOnDisconnectLocked = !lockOnDiscCond.canModify;
    const lockOnDisconnectTone = lockOnDiscCond.isHardUnsupported ? 'hard' : 'action';
    const lockOnDisconnectReason = lockOnDisconnectUnavailable
      ? t('当前无法读取此设置')
      : vmNotOffOrRunning
        ? t('虚拟机处于关机或运行状态时才能修改此项')
        : '';
    const resUnknown = adv.resolutionKnown === false || (isLive && !vmDetail?.displayResolution);
    const resSaving = Boolean(vm?.id && appCtx.state._resSavingByVm?.[vm.id]);
    const resCond = getVmFieldCondition(vm, vmDetail, 'Console.Resolution', () => ({
      available: !consoleSupportUnavailable && !resUnknown,
      canModify: !(consoleLockedByShield || consoleSupportUnavailable || !consoleOn || resUnknown || vmNotOff),
      reason: consoleSupportUnavailable
        ? t('当前无法读取此设置')
        : consoleLockedByShield
          ? t('已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台')
          : !consoleOn
            ? t('已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率')
            : resUnknown
              ? t('当前分辨率策略未知或无法读取，暂不支持修改')
              : vmNotOff
                ? t('需要先关闭虚拟机')
                : ''
    }));
    const resLocked = !resCond.canModify || resSaving;
    const resTone = resCond.isHardUnsupported ? 'hard' : 'action';
    const consoleToggleReason = isGen1
      ? t('仅支持第 2 代虚拟机')
      : consoleSupportUnavailable || secUnavailable
        ? t('当前无法读取此设置')
        : consoleLockedByShield
          ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
          : vmNotOff
            ? t('需要先关闭虚拟机')
            : '';
    const resLockedReason = consoleSupportUnavailable
      ? t('当前无法读取此设置')
      : consoleLockedByShield
        ? t('已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台')
        : !consoleOn
          ? t('已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率')
          : resUnknown
            ? t('当前分辨率策略未知或无法读取，暂不支持修改')
            : vmNotOff
              ? t('需要先关闭虚拟机')
              : '';
    const basicBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${consoleToggleLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('启用控制台'),
              t('关闭后会移除虚拟显示与键鼠，基本会话与增强会话将不可用，适合改用 RDP、SSH 或 GPU 直通串流'),
              consoleToggleLocked ? ((basicCond.source === 'server' && basicCond.reason) ? basicCond.reason : (basicCond.reason || consoleToggleReason)) : '',
              consoleToggleTone
            )}
            <div class="winui-switch ${consoleOn ? 'on' : ''}${consoleToggleLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleSupport"${consoleToggleLocked ? ' aria-disabled="true"' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${lockOnDisconnectLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('断开时锁屏'),
              t('关闭控制台连接窗口时，自动锁定虚拟机内的系统'),
              lockOnDisconnectLocked ? ((lockOnDiscCond.source === 'server' && lockOnDiscCond.reason) ? lockOnDiscCond.reason : (lockOnDiscCond.reason || lockOnDisconnectReason)) : '',
              lockOnDisconnectTone
            )}
            <div class="winui-switch ${adv.lockOnDisconnect ? 'on' : ''}${lockOnDisconnectLocked ? ' disabled is-locked' : ''}" data-setting-key="lockOnDisconnect"${lockOnDisconnectLocked ? ' aria-disabled="true"' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${resLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('默认分辨率'),
              t('控制台使用基本会话时的默认窗口分辨率'),
              !resCond.canModify ? ((resCond.source === 'server' && resCond.reason) ? resCond.reason : (resCond.reason || resLockedReason)) : '',
              resTone
            )}
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              <div class="winui-combo" id="consoleResCombo">
                <div class="console-res-field">
                  <input
                    type="text"
                    class="winui-textbox console-res-input"
                    id="consoleResInput"
                    value="${!consoleOn ? '' : appCtx.escapeHtmlText(t(appCtx.state.advSettings.resolution) || t('默认'))}"
                    placeholder="${!consoleOn ? t('未启用控制台') : t('默认 或 宽 x 高')}"
                    autocomplete="off"
                    ${resLocked ? 'disabled' : ''}
                  />
                  <button
                    type="button"
                    class="winui-btn console-res-preset-btn"
                    id="consoleResPresetBtn"
                    title="${t('选择常用分辨率')}"
                    aria-haspopup="listbox"
                    aria-expanded="false"
                    ${resLocked ? 'disabled' : ''}
                  >
                    <span class="fi winui-combo-chevron" style="font-size:12px;">&#xE70D;</span>
                  </button>
                </div>
                <div class="winui-combo-flyout" id="consoleResFlyout" role="listbox" hidden>${resItems}</div>
              </div>
              <button class="winui-btn accent" id="consoleResApplyBtn" type="button" ${resLocked ? 'disabled' : ''}>${t('应用')}</button>
            </div>
          </div>
        </div>
      </div>
    `;

    const enhancedNoticeHtml = enhancedEffectiveReason
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status" style="margin-bottom:10px;">
          <span class="winui-floating-banner-badge is-warning"><span class="fi">&#xF13C;</span></span>
          <div class="winui-floating-banner-text">${appCtx.escapeHtmlText(enhancedEffectiveReason)}</div>
        </div>
      `
      : '';

    const vmEnhancedQuality = appCtx.getVmEnhancedQuality?.(vm) || 'FrameRate';
    const assignedGpus = (vm?.id && Array.isArray(appCtx.state.gpuAssignmentsByVm?.[vm.id]))
      ? appCtx.state.gpuAssignmentsByVm[vm.id]
      : (Array.isArray(vmDetail?.gpus) ? vmDetail.gpus : (Array.isArray(vm?.gpus) ? vm.gpus : []));
    const hasDisplayGpu = assignedGpus.some((gpu) => String(gpu?.deviceKind || '').toLowerCase() !== 'npu');
    const qualityLocked = enhancedLocked || !hasDisplayGpu;
    const qualityReason = enhancedLocked
      ? enhancedEffectiveReason
      : (!hasDisplayGpu ? t('仅在分配 GPU-PV 后可用') : '');
    const qualityTone = enhancedLocked ? enhancedTone : 'action';
    const enhancedBodyHtml = `
      ${enhancedNoticeHtml}
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${qualityLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('画质偏好'),
              t('仅在分配 GPU-PV 后生效。流畅帧率更高，清晰文字更锐利，下次连接或重连时生效'),
              qualityReason,
              qualityTone
            )}
            <div class="isa-pill-track" id="consoleEnhancedQualitySeg" style="min-width:220px;width:fit-content;max-width:100%;grid-template-columns:repeat(2,minmax(max-content,auto));flex-shrink:0;" role="radiogroup" aria-label="${t('画质偏好')}">
              <button type="button" class="isa-pill-btn ${vmEnhancedQuality === 'FrameRate' ? 'active' : ''}" data-enhanced-quality="FrameRate" ${qualityLocked ? 'disabled' : ''}>${t('流畅')}</button>
              <button type="button" class="isa-pill-btn ${vmEnhancedQuality === 'Quality' ? 'active' : ''}" data-enhanced-quality="Quality" ${qualityLocked ? 'disabled' : ''}>${t('清晰')}</button>
            </div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${enhancedLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('增强会话剪贴板共享'),
              t('允许在增强会话中与虚拟机同步剪贴板内容，修改将在下次连接或重连增强会话时生效'),
              enhancedEffectiveReason,
              enhancedTone
            )}
            <div class="winui-switch ${appCtx.state.advSettings.consoleClipboard !== false ? 'on' : ''}${enhancedLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleClipboard"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
      </div>
    `;

    const vmAutoOpen = appCtx.getVmAutoOpenConsole(vm);
    const vmDefaultMode = appCtx.getVmDefaultConsoleMode(vm);
    const showExternalPref = Boolean(appCtx.extensions?.visible?.() || vmDefaultMode === 'External');
    const generalBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('默认控制台会话'),
              t('点击连接或自动打开控制台时默认使用的会话模式')
            )}
            <div class="isa-pill-track ${showExternalPref ? 'cols-3' : ''}" id="consoleDefaultSessionSeg" style="min-width:${showExternalPref ? 288 : 220}px;width:fit-content;max-width:100%;grid-template-columns:repeat(${showExternalPref ? 3 : 2},minmax(max-content,auto));flex-shrink:0;" role="radiogroup" aria-label="${t('默认控制台会话')}">
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpBasic' ? 'active' : ''}" data-console-val="RdpBasic">${t('基本会话')}</button>
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpEnhanced' ? 'active' : ''}" data-console-val="RdpEnhanced">${t('增强会话')}</button>
              ${showExternalPref ? `<button type="button" class="isa-pill-btn ${vmDefaultMode === 'External' ? 'active' : ''}" data-console-val="External" ${externalDisabledAttrs}>${t('极致会话')}</button>` : ''}
            </div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(t('启动虚拟机后自动打开控制台'), '')}
            <div class="winui-switch ${vmAutoOpen ? 'on' : ''}" id="consoleAutoOpenSwitch" data-custom-switch="true" role="switch" aria-label="${t('启动虚拟机后自动打开控制台')}" aria-checked="${vmAutoOpen}" tabindex="0">
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="st-pivot-track" role="tablist" style="margin-bottom:12px;">
          <button
            class="st-pivot-btn ${consoleSubTab === 'general' ? 'active' : ''}"
            data-console-subtab="general"
            id="consoleSubGeneralBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'general'}"
          >
            <span class="fi" style="font-size:15px;">&#xE713;</span>
            <span>${t('通用')}</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'basic' ? 'active' : ''}"
            data-console-subtab="basic"
            id="consoleSubBasicBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'basic'}"
          >
            <span class="fi" style="font-size:15px;">&#xE7F4;</span>
            <span>${t('基本会话')}</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'enhanced' ? 'active' : ''}"
            data-console-subtab="enhanced"
            id="consoleSubEnhancedBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'enhanced'}"
          >
            <span class="fi" style="font-size:15px;">&#xE839;</span>
            <span>${t('增强会话')}</span>
          </button>
          ${showExternal ? `
          <button class="st-pivot-btn ${consoleSubTab === 'external' ? 'active' : ''}" data-console-subtab="external" ${externalDisabledAttrs} type="button" role="tab"
            aria-selected="${consoleSubTab === 'external'}">
            <span class="fi" style="font-size:15px;">&#xEC4A;</span>
            <span>${t('极致会话')}</span>
          </button>` : ''}
        </div>
        ${consoleSubTab === 'general' ? generalBodyHtml : consoleSubTab === 'external' ? '<div class="isa-grid-2x2" data-external-display></div>' : consoleSubTab === 'enhanced' ? enhancedBodyHtml : basicBodyHtml}
      </div>
    `;

    host.querySelectorAll('[data-console-subtab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        const nextSub = btn.dataset.consoleSubtab;
        if (appCtx.state.consoleSubTab === nextSub) return;
        appCtx.state.consoleSubTab = nextSub;
        host.scrollTop = 0;
        appCtx.renderSettingsArea();
      });
    });

    if (usable && appCtx.serverAdapter.isLive && vm && !vm._empty) {
      const extBtn = host.querySelector('[data-console-subtab="external"]');
      if (extBtn) {
        const token = appCtx.settingsRenderToken;
        const client = appCtx.serverAdapter.client;
        const origin = client.baseUrl;
        const info = client.serverInfo;
        const extBackendId = 'External';
        const readStageCode = (stage) => stage?.rawCode ?? stage?.RawCode ?? stage?.code ?? stage?.Code;
        const isStageReady = (code) => code === 6 || String(code ?? '').toLowerCase() === 'ready';
        const isStageDenied = (code) => code === 3 || String(code ?? '').toLowerCase() === 'accessdenied';
        const isStageIncompatible = (code) => code === 5 || String(code ?? '').toLowerCase() === 'incompatible';
        const evaluateExtAccess = (ext, { requireAuthReady = true, registered = true } = {}) => {
          if (!ext || registered === false) {
            return { enabled: false, reason: t('未检测到可用的极致会话扩展服务') };
          }
          const hostCode = readStageCode(ext.host ?? ext.Host);
          const customReason = String(ext.reason ?? ext.Reason ?? '').trim();
          if (!isStageReady(hostCode)) {
            const reason = isStageDenied(hostCode)
              ? t('当前账户或此虚拟机未获极致会话授权')
              : isStageIncompatible(hostCode)
                ? t('极致会话扩展版本不兼容')
                : (customReason || t('未检测到可用的极致会话扩展服务'));
            return { enabled: false, reason };
          }
          const authCode = readStageCode(ext.authorization ?? ext.Authorization);
          if (isStageDenied(authCode) || (requireAuthReady && authCode !== undefined && authCode !== null && !isStageReady(authCode))) {
            return { enabled: false, reason: customReason || t('当前账户或此虚拟机未获极致会话授权') };
          }
          return { enabled: true, reason: '' };
        };
        const setExtState = (ok, reason = '') => {
          extBtn.disabled = !ok;
          extBtn.style.opacity = ok ? '' : '0.45';
          extBtn.title = ok ? '' : (reason || t('未检测到可用的极致会话扩展服务'));
        };
        setExtState(false, t('正在读取扩展…'));
        const canQueryBackends = typeof client.consoleBackends === 'function'
          && info?.consoleProtocolVersions?.includes(2)
          && info?.authenticationMode !== 'loopback';
        if (canQueryBackends) {
          client.consoleBackends(vm.id)
            .then((directory) => {
              if (token !== appCtx.settingsRenderToken || !extBtn.isConnected || !appCtx.serverAdapter.isLive || client.baseUrl !== origin) return;
              const entry = directory?.backends?.find((item) => item.backendId === extBackendId);
              if (!entry?.extension) return;
              const checked = evaluateExtAccess(entry.extension, { requireAuthReady: true });
              setExtState(checked.enabled, checked.reason);
            })
            .catch(() => {
              if (extBtn.isConnected) setExtState(false, t('扩展不可用'));
            });
        }
      }
    }

    if (consoleSubTab === 'general') {
      const autoSwitch = host.querySelector('#consoleAutoOpenSwitch');
      const toggleAutoOpen = () => {
        appCtx.setVmAutoOpenConsole(vm?.id, !appCtx.getVmAutoOpenConsole(vm));
        appCtx.renderSettingsArea();
      };
      autoSwitch?.addEventListener('click', toggleAutoOpen);
      autoSwitch?.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggleAutoOpen();
        }
      });
      host.querySelectorAll('#consoleDefaultSessionSeg [data-console-val]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const nextMode = btn.getAttribute('data-console-val') || 'RdpBasic';
          appCtx.setVmDefaultConsoleMode(vm?.id, nextMode);
          appCtx.renderSettingsArea();
          appCtx.consoleCtrl?.syncVmState?.();
        });
      });
      return;
    }

    if (consoleSubTab === 'external') {
      const grid = host.querySelector('[data-external-display]');
      if (appCtx.serverAdapter.isLive) {
        appCtx.renderExtensionDevice(grid, 'display', appCtx.settingsRenderToken);
        return;
      }
      if (!isVmRunningState(vm)) {
        const notice = document.createElement('div');
        notice.className = 'winui-floating-banner is-inline is-info span-2';
        notice.setAttribute('role', 'status');
        const msg = t('虚拟机运行时可调整极致会话显示与传输设置');
        notice.innerHTML = `<span class="winui-floating-banner-badge is-info"><span class="fi">&#xE946;</span></span><span>${appCtx.escapeHtmlText(msg)}</span>`;
        grid.append(notice);
        return;
      }
      appCtx.state.demoDisplayPreferences ??= new Map();
      const prefs = appCtx.state.demoDisplayPreferences.get(vm.id) ?? { refresh: '60 Hz', transport: 'Auto' };
      appCtx.state.demoDisplayPreferences.set(vm.id, prefs);
      function addChoice(label, key, choices) {
        const card = document.createElement('div');
        card.className = 'isa-card uniform-1row span-2';
        const row = document.createElement('label');
        row.className = 'isa-card-row';
        const title = document.createElement('span');
        title.className = 'setting-label-title';
        title.textContent = label;
        const select = document.createElement('select');
        select.className = 'isa-select';
        for (const [value, text] of choices) select.add(new Option(text, value));
        select.value = prefs[key];
        select.onchange = () => { prefs[key] = select.value; };
        row.append(title, select);
        card.append(row);
        grid.append(card);
      }
      addChoice(t('刷新率'), 'refresh', [['60 Hz', '60 Hz'], ['144 Hz', '144 Hz']]);
      addChoice(t('传输模式'), 'transport', [['Auto', t('自动')], ['CPU', 'CPU'], ['GPU', 'GPU']]);
      return;
    }
    if (consoleSubTab === 'enhanced') {
      host.querySelectorAll('#consoleEnhancedQualitySeg [data-enhanced-quality]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (btn.disabled) return;
          const nextQuality = btn.getAttribute('data-enhanced-quality') || 'FrameRate';
          const prevQuality = appCtx.getVmEnhancedQuality?.(vm) || 'FrameRate';
          if (nextQuality === prevQuality) return;
          appCtx.setVmEnhancedQuality?.(vm?.id, nextQuality);
          appCtx.renderSettingsArea();
          if (appCtx.hasActiveEnhancedConsole?.(vm?.id)) {
            appCtx.showNotice(t('已保存，将在下次连接或重连增强会话时生效'), 'info');
          } else {
            appCtx.showNotice(t('已应用'));
          }
        });
      });
      return;
    }
    if (consoleSubTab !== 'basic') return;

    const resCombo = host.querySelector('#consoleResCombo');
    const resInput = host.querySelector('#consoleResInput');
    const resPresetBtn = host.querySelector('#consoleResPresetBtn');
    const resFlyout = host.querySelector('#consoleResFlyout');

    const closeResFlyout = () => {
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      resFlyout.hidden = true;
      resCombo.classList.remove('is-open');
      resPresetBtn.setAttribute('aria-expanded', 'false');
    };

    const syncResPresetSelection = (val) => {
      resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
        const selected = item.getAttribute('data-console-res-preset') === val;
        item.classList.toggle('is-selected', selected);
        item.setAttribute('aria-selected', String(selected));
      });
    };

    const resApplyBtn = host.querySelector('#consoleResApplyBtn');
    const applyConsoleResolution = () => {
      if (resLocked || !resInput) return;
      const targetVmId = vm && !vm._empty ? vm.id : '';
      const savingMap = (appCtx.state._resSavingByVm ||= {});
      if (targetVmId && savingMap[targetVmId]) return;
      const raw = resInput.value.trim();
      if (!raw) {
        appCtx.showNotice(t('请输入有效的分辨率，例如 1280 × 720'), 'warning');
        return;
      }
      let nextStored = '';
      let nextDisplay = '';
      let payloadVal = '';
      if (raw === '默认' || raw === t('默认')) {
        nextStored = tk('默认');
        nextDisplay = t('默认');
        payloadVal = t('默认');
      } else {
        const parts = raw.split(/[xX×*,\s]+/).filter(Boolean);
        const width = parts.length === 2 && /^\d+$/.test(parts[0]) ? Number(parts[0]) : NaN;
        const height = parts.length === 2 && /^\d+$/.test(parts[1]) ? Number(parts[1]) : NaN;
        if (!Number.isInteger(width) || !Number.isInteger(height)) {
          appCtx.showNotice(t('请输入有效的分辨率，例如 1280 × 720'), 'warning');
          return;
        }
        if (width < 200 || width > 7680 || height < 200 || height > 4320) {
          appCtx.showNotice(t('宽度须为 200 至 7680，高度须为 200 至 4320'), 'warning');
          return;
        }
        nextStored = `${width & ~1} x ${height & ~1}`;
        nextDisplay = nextStored;
        payloadVal = nextStored;
      }
      if (appCtx.serverAdapter.isLive && targetVmId) {
        savingMap[targetVmId] = true;
        if (resApplyBtn) resApplyBtn.disabled = true;
        if (resPresetBtn) resPresetBtn.disabled = true;
        resInput.disabled = true;
        const endWrite = appCtx.beginVmWrite?.(targetVmId, 'resolution');
        const isStillOnBasicConsole = () =>
          appCtx.getVm()?.id === targetVmId &&
          appCtx.state.navTarget === 'vm' &&
          appCtx.state.activeTabKey === 'advanced' &&
          appCtx.state.advancedSubKey === 'console' &&
          (appCtx.state.consoleSubTab || 'general') === 'basic';
        Promise.resolve()
          .then(() => appCtx.serverAdapter.saveConsoleSetting(targetVmId, 'resolution', payloadVal))
          .then(() => {
            if (appCtx.state.advSettingsByVm?.[targetVmId]) {
              appCtx.state.advSettingsByVm[targetVmId].resolution = nextStored;
            }
            if (appCtx.getVm()?.id === targetVmId) {
              appCtx.state.advSettings.resolution = nextStored;
            }
            if (isStillOnBasicConsole()) {
              resInput.value = nextDisplay;
              syncResPresetSelection(nextDisplay);
              closeResFlyout();
            }
            appCtx.showNotice(t('已应用'));
          })
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存控制台分辨率失败') }))
          .finally(() => {
            delete savingMap[targetVmId];
            endWrite?.();
            if (isStillOnBasicConsole()) {
              if (resApplyBtn) resApplyBtn.disabled = false;
              if (resPresetBtn) resPresetBtn.disabled = false;
              resInput.disabled = false;
            }
          });
        return;
      }
      if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
        appCtx.state.advSettingsByVm[targetVmId].resolution = nextStored;
      }
      appCtx.state.advSettings.resolution = nextStored;
      resInput.value = nextDisplay;
      syncResPresetSelection(nextDisplay);
      closeResFlyout();
      appCtx.showNotice(t('已应用'));
    };

    resPresetBtn?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      const nextOpen = resFlyout.hidden;
      if (nextOpen) {
        syncResPresetSelection(resInput?.value.trim() || '');
        const btnRect = resPresetBtn.getBoundingClientRect();
        const hostRect = host.getBoundingClientRect();
        resFlyout.classList.toggle('is-up', hostRect.bottom - btnRect.bottom < 220);
        resFlyout.hidden = false;
        resCombo.classList.add('is-open');
        resPresetBtn.setAttribute('aria-expanded', 'true');
      } else {
        closeResFlyout();
      }
    });

    resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
      item.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = item.getAttribute('data-console-res-preset') || t('默认');
        if (resInput) {
          resInput.value = val;
          resInput.focus();
        }
        syncResPresetSelection(val);
        closeResFlyout();
      });
    });

    host._consoleHostClickHandler = (e) => {
      if (resFlyout && !resFlyout.hidden && !resCombo?.contains(e.target)) {
        closeResFlyout();
      }
    };
    host.addEventListener('click', host._consoleHostClickHandler);

    resInput?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        applyConsoleResolution();
      } else if (e.key === 'Escape') {
        closeResFlyout();
      }
    });

    host.querySelector('#consoleResApplyBtn')?.addEventListener('click', applyConsoleResolution);
  }

  return { renderConsoleTab };
}
