/* VM creation and unattended OS installation runners and timers. */
import { isEnglish, t, tf, tk } from '../i18n.js';
import { createVmCreationCancellation } from './vm-creation-cancellation.js';
import { showMissingVmLocation } from './vm-add-events.js';

export function createVmAddRunner(appCtx) {
  let vmAddCreateStepTimer = null;

  let vmAddCreateTickTimer = null;
  const cancellation = createVmCreationCancellation(appCtx, cancelVmAddCreation);
  const { requestVmCreationCancel, closeCancelledCreation } = cancellation;

  function clearVmAddCreationTimers() {
    if (vmAddCreateStepTimer !== null) {
      clearTimeout(vmAddCreateStepTimer);
      vmAddCreateStepTimer = null;
    }
    if (vmAddCreateTickTimer !== null) {
      clearInterval(vmAddCreateTickTimer);
      vmAddCreateTickTimer = null;
    }
  }

  function cancelVmAddCreation(resetStepTo) {
    clearVmAddCreationTimers();
    appCtx.state.vmAddCreate.runToken += 1;
    appCtx.state.vmAddCreate.status = 'idle';
    appCtx.state.vmAddCreate.loopPreview = false;
    if (typeof cancelVmAddInstall === 'function' && (typeof resetStepTo !== 'number' || resetStepTo < 4)) {
      cancelVmAddInstall();
    }
    if (typeof resetStepTo === 'number') {
      appCtx.state.vmAddStep = resetStepTo;
      if (resetStepTo <= 1) {
        appCtx.state.vmAddLiveProbe = null;
        appCtx.state.vmAddCreate.partialCreation = false;
        appCtx.state.vmAddCreate.configurationIssues = [];
      }
    }
  }

  let vmAddInstallTimers = [];

  let vmAddInstallTick = null;

  function releaseLiveCreationReceipt() {
    const handle = appCtx.state.vmAddCreate?.liveCreationReceipt?.$handle;
    if (handle && appCtx.serverAdapter?.releaseHandle) {
      void appCtx.serverAdapter.releaseHandle(handle);
    }
    if (appCtx.state.vmAddCreate) appCtx.state.vmAddCreate.liveCreationReceipt = null;
  }

  function resolveSecureBootTemplateGuid(templateVal, templates = []) {
    const clean = String(templateVal || '').trim();
    if (!clean) return null;
    if (/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(clean)) {
      return clean;
    }
    const presetMap = {
      MicrosoftWindows: '1734c6e8-3154-4dda-ba5f-a874cc483422',
      MicrosoftUEFICertificateAuthority: '272e7447-90a4-4563-a4b9-8e4ab00526ce',
      OpenSourceShieldedVM: '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3'
    };
    const hit = (Array.isArray(templates) ? templates : []).find((t) => {
      const name = String(t?.Name ?? t?.name ?? '').toLowerCase();
      if (clean === 'MicrosoftWindows') return name.includes('microsoft windows');
      if (clean === 'MicrosoftUEFICertificateAuthority') return name.includes('uefi');
      if (clean === 'OpenSourceShieldedVM') return name.includes('shielded') || name.includes('open source') || name.includes('开源');
      return false;
    });
    const resolvedId = hit?.Id ?? hit?.id;
    return resolvedId ? String(resolvedId) : (presetMap[clean] || null);
  }

  function getLiveSwitchList() {
    const mapSwitches = appCtx.state.vmAddLiveOptions?.switches;
    if (mapSwitches && typeof mapSwitches === 'object' && !Array.isArray(mapSwitches)) {
      const list = Object.entries(mapSwitches)
        .filter(([id]) => Boolean(id))
        .map(([id, name]) => ({ id: String(id), name: String(name || id) }));
      if (list.length > 0) return list;
    }
    const snapSwitches = appCtx.serverAdapter.state?.liveHostSnapshot?.switches;
    if (Array.isArray(snapSwitches)) {
      return snapSwitches
        .filter((s) => Boolean(s?.id))
        .map((s) => ({ id: String(s.id), name: String(s.name || s.id) }));
    }
    return [];
  }

  let optionsRequest = 0;
  function ensureLiveVmCreationOptions(refresh = false) {
    if (!appCtx.serverAdapter.isLive) return;
    const archText = String(
      appCtx.serverAdapter.state?.liveHostSnapshot?.sys?.arch ||
      appCtx.serverAdapter.client?.serverInfo?.osArchitecture ||
      ''
    );
    appCtx.state.vmAddHostArch = /arm64|aarch64/i.test(archText) ? 'arm64' : 'x64';

    const curUrl = appCtx.serverAdapter.client?.baseUrl || '';
    if (!refresh && appCtx.state.vmAddLiveOptionsUrl === curUrl) return;
    const request = ++optionsRequest;
    appCtx.state.vmAddLiveOptionsUrl = curUrl;
    appCtx.state.vmAddLiveOptions = null;
    appCtx.state.vmAddLiveOptionsPending = true;
    void (async () => {
      try {
        const raw = await appCtx.serverAdapter.getVmCreationOptions();
        if (request !== optionsRequest || !appCtx.serverAdapter.isLive || appCtx.serverAdapter.client?.baseUrl !== curUrl) return;
        const versionsRaw = raw?.Versions ?? raw?.versions ?? [];
        const isoTypesRaw = raw?.IsolationTypes ?? raw?.isolationTypes ?? ['Disabled'];
        const switchesRaw = raw?.Switches ?? raw?.switches ?? {};
        appCtx.state.vmAddLiveOptions = {
          defaultVmPath: String(raw?.DefaultVmPath ?? raw?.defaultVmPath ?? ''),
          defaultVhdPath: String(raw?.DefaultVhdPath ?? raw?.defaultVhdPath ?? ''),
          versions: Array.isArray(versionsRaw) ? versionsRaw.map(String) : [],
          isolationSupported: Boolean(raw?.IsolationSupported ?? raw?.isolationSupported),
          isolationTypes: Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'],
          switches: switchesRaw
        };
        if (Array.isArray(raw?.secureBootTemplates) && !appCtx.serverAdapter.state.secureBootTemplates) {
          appCtx.serverAdapter.state.secureBootTemplates = raw.secureBootTemplates;
        }
        if (!appCtx.serverAdapter.state.secureBootTemplates) {
          appCtx.serverAdapter.client
            .call('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, {})
            .then((tpls) => {
              if (Array.isArray(tpls)) {
                appCtx.serverAdapter.state.secureBootTemplates = tpls;
                if (appCtx.state.vmAddOpen) appCtx.renderVmAddView();
              }
            })
            .catch(() => {});
        }
      } catch {
        // Fallback smoothly to snapshot defaults.
      } finally {
        if (request === optionsRequest) {
          appCtx.state.vmAddLiveOptionsPending = false;
          if (appCtx.state.vmAddOpen) appCtx.renderVmAddView();
        }
      }
    })();
  }

  function triggerLiveInstallMediaProbe(isoPath, generation = 2) {
    if (!appCtx.serverAdapter.isLive || !isoPath || !String(isoPath).toLowerCase().endsWith('.iso')) return;
    const targetGen = Number(generation) === 1 ? 1 : 2;
    const prev = appCtx.state.vmAddLiveProbe;
    if (prev && prev.isoPath === isoPath && prev.generation === targetGen && (prev.probe || prev.pending)) return;
    appCtx.state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: true, probe: null, error: '' };
    void appCtx.serverAdapter
      .probeInstallMedia(isoPath, targetGen)
      .then((probe) => {
        if (appCtx.state.vmAddLiveProbe?.isoPath === isoPath && appCtx.state.vmAddLiveProbe?.generation === targetGen) {
          appCtx.state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: false, probe, error: '' };
          if (appCtx.state.vmAddOpen && (appCtx.state.vmAddStep === 2 || appCtx.state.vmAddStep === 4)) {
            appCtx.renderVmAddView();
          }
        }
      })
      .catch((err) => {
        if (appCtx.state.vmAddLiveProbe?.isoPath === isoPath && appCtx.state.vmAddLiveProbe?.generation === targetGen) {
          appCtx.state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: false, probe: null, error: err?.message || t('无法解析 ISO 安装介质') };
        }
      });
  }

  function canUnattendInstall(d) {
    const step = appCtx.state.vmAddStep || 1;
    if (step <= 1) return false;
    if (step === 4) return true;
    const mediaPath = String(d?.isoPath || d?.sourceFile || '').trim();
    const isIso = Boolean(d && d.sourceKind === 'iso' && /\.iso$/i.test(mediaPath));
    const diskModeInt = d?.diskMode === 'existing' ? 1 : d?.diskMode === 'empty' ? 2 : 0;
    if (!isIso || diskModeInt !== 0) return false;
    const p = appCtx.state.vmAddLiveProbe;
    const probeSupported = Boolean(
      p &&
      p.isoPath === mediaPath &&
      p.probe &&
      (p.probe.IsSupported ?? p.probe.isSupported) === true
    );
    if (!probeSupported) return false;
    if (step === 3) {
      const c = appCtx.state.vmAddCreate;
      if (c?.status === 'creating') return true;
      if (c?.status === 'success') {
        const hasReceipt = appCtx.serverAdapter?.isLive ? Boolean(c.liveCreationReceipt) : true;
        const noIssues = !Array.isArray(c.configurationIssues) || c.configurationIssues.length === 0;
        return hasReceipt && noIssues;
      }
      return false;
    }
    return true;
  }

  function getIsoUnattendOptions(d, multiLangDemo = false) {
    if (appCtx.serverAdapter?.isLive && appCtx.state.vmAddLiveProbe?.isoPath === d?.isoPath && appCtx.state.vmAddLiveProbe?.probe) {
      const rawEds = appCtx.state.vmAddLiveProbe.probe.Editions ?? appCtx.state.vmAddLiveProbe.probe.editions ?? [];
      const formatLangTag = (tag) => {
        const clean = String(tag || '').trim();
        if (!clean) return clean;
        try {
          const locale = isEnglish() ? 'en' : 'zh-CN';
          const dn = new Intl.DisplayNames([locale], { type: 'language' });
          return dn.of(clean) || clean;
        } catch {
          return clean;
        }
      };
      const usable = (Array.isArray(rawEds) ? rawEds : [])
        .filter((e) => (e.IsCompatible ?? e.isCompatible) !== false)
        .map((e) => {
          const rawLangArr = e.Languages ?? e.languages ?? [];
          const hasLangs = Array.isArray(rawLangArr) && rawLangArr.length > 0;
          const reqKey = Boolean(e.RequiresKeyWarning ?? e.requiresKeyWarning);
          const langs = (hasLangs ? rawLangArr : ['zh-CN']).map((l) => ({
            value: String(l),
            label: formatLangTag(l)
          }));
          return {
            value: String(e.Index ?? e.index ?? 1),
            label: String(e.DisplayName ?? e.displayName ?? tf('映像 {0}', e.Index ?? 1)),
            disabled: reqKey || !hasLangs,
            languages: langs,
            isSingleLanguage: Boolean(e.IsLanguageLocked ?? e.isLanguageLocked ?? (langs.length <= 1)),
            requiresPassword: Boolean(e.RequiresPassword ?? e.requiresPassword),
            isServerCore: Boolean(e.IsServerCore ?? e.isServerCore)
          };
        });
      if (usable.length > 0) {
        const firstEnabled = usable.find((e) => !e.disabled) || usable[0];
        const selectedEd = usable.find((e) => !e.disabled && e.value === String(appCtx.state.vmAddInstall?.edition || '')) || firstEnabled;
        return {
          editions: usable,
          languages: selectedEd.languages,
          isSingleLanguage: selectedEd.isSingleLanguage,
          selectedMeta: selectedEd
        };
      }
    }
    const hint = `${d?.sourceFile || ''} ${d?.name || ''}`.toLowerCase();
    const isServer = d?.osKey === 'ws' || /server|\bws20\d\d\b/i.test(hint);
    const isWin10 = !isServer && (d?.osKey === 'win10' || /win(dows)?[\s._-]*10|\b(10586|14\d\d\d|16299|17134|17763|18362|18363|1904\d)\b/i.test(hint));
    const editions = isServer
      ? [
          { value: tk('Windows Server 2025 Standard (桌面体验)'), label: t('Windows Server 2025 Standard (桌面体验)') },
          { value: tk('Windows Server 2025 Datacenter (桌面体验)'), label: t('Windows Server 2025 Datacenter (桌面体验)') },
          { value: 'Windows Server 2025 Standard', label: t('Windows Server 2025 Standard (核心模式)') }
        ]
      : isWin10
        ? [
            { value: tk('Windows 10 专业版'), label: t('Windows 10 专业版') },
            { value: tk('Windows 10 家庭版'), label: t('Windows 10 家庭版') },
            { value: tk('Windows 10 教育版'), label: t('Windows 10 教育版') },
            { value: tk('Windows 10 企业版'), label: t('Windows 10 企业版') }
          ]
        : [
            { value: tk('Windows 11 专业版'), label: t('Windows 11 专业版') },
            { value: tk('Windows 11 家庭版'), label: t('Windows 11 家庭版') },
            { value: tk('Windows 11 教育版'), label: t('Windows 11 教育版') },
            { value: tk('Windows 11 企业版'), label: t('Windows 11 企业版') }
          ];
    const defaultLang = /en[-_]?us|english/i.test(hint)
      ? { value: 'en-US', label: t('英语 (美国)') }
      : { value: 'zh-CN', label: t('简体中文 (中国)') };
    const multiLanguages = [
      defaultLang,
      defaultLang.value === 'zh-CN' ? { value: 'en-US', label: t('英语 (美国)') } : { value: 'zh-CN', label: t('简体中文 (中国)') },
      { value: 'ja-JP', label: t('日语 (日本)') }
    ];
    return {
      editions,
      languages: multiLangDemo ? multiLanguages : [defaultLang],
      isSingleLanguage: !multiLangDemo
    };
  }

  function validateVmAddUnattend(ins, computerName, selectedMeta = null) {
    const user = String(ins?.username || '').trim();
    if (!user) return t('请输入本地管理员用户名');
    if (/[\\/"[\]:|<>+=;,?*]/.test(user) || /\.$/.test(user)) {
      return t('用户名包含 Windows 不支持的特殊字符，请修改后继续');
    }
    const vmCompName = String(computerName || '').trim();
    if (vmCompName && user.toLowerCase() === vmCompName.toLowerCase()) {
      return t('用户名不能与虚拟机名称相同，请更换用户名以免首次引导失败');
    }
    if (user.length > 20) return t('Windows 本地用户名最多支持 20 个字符');
    const isServerEdition = selectedMeta
      ? Boolean(selectedMeta.requiresPassword)
      : /server/i.test(String(ins?.edition || ''));
    if (isServerEdition && !String(ins?.password || '').trim()) {
      return t('Windows Server 无人值守安装必须设置管理员密码');
    }
    return '';
  }

  function ensureVmAddInstallDefaults() {
    const d = appCtx.state.vmAddDraft;
    const ins = appCtx.state.vmAddInstall;
    const probeKey = appCtx.state.vmAddLiveProbe?.isoPath === d?.isoPath && appCtx.state.vmAddLiveProbe?.probe ? 'live' : 'demo';
    const srcKey = `${d.sourceKind || ''}|${d.sourceFile || ''}|${d.osKey || ''}|${ins.multiLangDemo ? 'multi' : 'single'}|${probeKey}`;
    const opts = getIsoUnattendOptions(d, ins.multiLangDemo);
    const sourceChanged = ins.sourceKey !== srcKey;
    if (sourceChanged) {
      ins.sourceKey = srcKey;
    }
    if (!opts.editions.some((e) => e.value === String(ins.edition || ''))) {
      ins.edition = opts.editions[0].value;
    }
    const refreshed = getIsoUnattendOptions(d, ins.multiLangDemo);
    if (refreshed.isSingleLanguage || !refreshed.languages.some((l) => l.value === ins.language)) {
      ins.language = refreshed.languages[0].value;
    }
    const targetName = String(appCtx.state.vmAddCreate.actualName || d.name || 'NewVM').trim();
    if (!String(ins.username || '').trim() || (sourceChanged && ins.username === 'Admin' && targetName.toLowerCase() === 'admin')) {
      ins.username = targetName.toLowerCase() === 'admin' ? 'LocalUser' : 'Admin';
    }
    return refreshed;
  }

  let vmAddInstallShotTimer = null;

  let vmAddInstallShotUrl = '';

  function clearVmAddInstallTimers() {
    vmAddInstallTimers.forEach((id) => clearTimeout(id));
    vmAddInstallTimers = [];
    if (vmAddInstallTick) {
      clearInterval(vmAddInstallTick);
      vmAddInstallTick = null;
    }
    if (vmAddInstallShotTimer) {
      clearInterval(vmAddInstallShotTimer);
      vmAddInstallShotTimer = null;
    }
    if (vmAddInstallShotUrl) {
      try { URL.revokeObjectURL(vmAddInstallShotUrl); } catch {}
      vmAddInstallShotUrl = '';
    }
  }

  function cancelVmAddInstall() {
    clearVmAddInstallTimers();
    appCtx.state.vmAddInstall.runToken += 1;
    appCtx.state.vmAddInstall.phase = 'config';
    appCtx.state.vmAddInstall.loopPreview = false;
    appCtx.state.vmAddInstall.progress = 0;
    appCtx.state.vmAddInstall.stageText = '';
    appCtx.state.vmAddInstall.errorMessage = '';
  }

  function getVmAddInstallLiveScene(progress, editionLabel) {
    const pct = Number(progress) || 0;
    if (pct < 28) {
      return {
        key: 'uefi',
        className: 'scene-uefi',
        html: '<div class="vm-install-live-uefi-line">Press any key to boot from CD or DVD.....</div>'
      };
    }
    if (pct < 44) {
      return {
        key: 'boot',
        className: 'scene-boot',
        html: '<div class="vm-install-live-boot-logo"><span></span><span></span><span></span><span></span></div><div class="vm-install-live-spinner"></div>'
      };
    }
    if (pct < 84) {
      const setupPct = Math.max(1, Math.min(99, Math.round(((pct - 44) / 40) * 100)));
      const label = editionLabel || 'Windows 11';
      return {
        key: 'setup',
        className: 'scene-setup',
        setupPct,
        html: `<div class="vm-install-live-spinner"></div><div class="vm-install-live-title">${tf('正在安装 {0}', appCtx.escapeHtmlText(label))}</div><div class="vm-install-live-pct" data-install-setup-pct>${tf('{0}% 已完成', setupPct)}</div><div class="vm-install-live-sub">${t('你的电脑将重启几次，请稍候')}</div>`
      };
    }
    return {
      key: 'oobe',
      className: 'scene-oobe',
      html: `<div class="vm-install-live-spinner"></div><div class="vm-install-live-title">${t('正在为你做好准备')}</div><div class="vm-install-live-sub">${t('请不要关闭你的电脑')}</div>`
    };
  }

  function isVmAddInstallLiveExpanded(ins) {
    return Boolean(ins && ins.phase === 'installing' && ins.livePreview && (Number(ins.progress) || 0) >= 14);
  }

  function syncVmAddStep4LiveDom() {
    const root = document.getElementById('vmAddView');
    if (!root || !appCtx.state.vmAddOpen || appCtx.state.vmAddStep !== 4) return;
    const ins = appCtx.state.vmAddInstall;
    const ratio = ins.phase === 'done' || ins.phase === 'exited' || ins.phase === 'error'
      ? 1
      : Math.max(0.03, Math.min(0.97, (ins.progress || 3) / 100));
    const targetName = appCtx.state.vmAddCreate.actualName || appCtx.state.vmAddDraft.name || 'NewVM';
    const subEl = root.querySelector('[data-install-sub]');
    if (subEl) subEl.textContent = ins.phase === 'done'
      ? tf('已完成 {0} 系统安装', targetName)
      : ins.phase === 'exited'
        ? t('已退出系统安装')
        : ins.phase === 'error'
          ? t('自动安装未完成')
          : (ins.stageText || t('正在准备安装…'));
    const alpha = ins.phase === 'done' || ins.phase === 'exited' || ins.phase === 'error' ? '1' : (0.52 + ratio * 0.48).toFixed(3);
    root.querySelectorAll('[data-install-alpha]').forEach((el) => {
      (/** @type {HTMLElement} */ (el)).style.setProperty('--create-alpha', alpha);
    });
    root.querySelectorAll('[data-install-energy]').forEach((el) => {
      (/** @type {HTMLElement} */ (el)).style.setProperty('--energy-ratio', ratio.toFixed(4));
      el.classList.toggle('is-dragging', ins.phase === 'installing');
    });
    const expanded = isVmAddInstallLiveExpanded(ins);
    const stageEl = root.querySelector('[data-install-stage]');
    if (stageEl) stageEl.classList.toggle('is-live-expanded-stage', expanded);
    const monitorEl = document.getElementById('vmAddInstallMonitorPreview');
    if (monitorEl) {
      monitorEl.classList.toggle('is-live-expanded', expanded);
      monitorEl.title = expanded ? t('打开完整控制台') : (ins.phase === 'installing' ? t('展开实时画面') : '');
    }
    const feedEl = root.querySelector('[data-install-live-feed]');
    if (feedEl && ins.phase === 'installing') {
      if (appCtx.serverAdapter.isLive) {
        if (vmAddInstallShotUrl) {
          feedEl.setAttribute('data-scene-key', 'live-shot');
          feedEl.className = 'vm-install-live-feed scene-live-shot';
          let img = feedEl.querySelector('img');
          if (!img) {
            feedEl.innerHTML = '';
            img = document.createElement('img');
            img.alt = targetName;
            img.style.cssText = 'width:100%;height:100%;object-fit:contain;display:block;background:#000;';
            feedEl.appendChild(img);
          }
          if (img.src !== vmAddInstallShotUrl) img.src = vmAddInstallShotUrl;
        } else {
          feedEl.setAttribute('data-scene-key', 'live-empty');
          feedEl.className = 'vm-install-live-feed';
          feedEl.innerHTML = '';
        }
      } else {
        const scene = getVmAddInstallLiveScene(ins.progress, ins.edition || targetName);
        if (feedEl.getAttribute('data-scene-key') !== scene.key) {
          feedEl.setAttribute('data-scene-key', scene.key);
          feedEl.className = `vm-install-live-feed ${scene.className}`;
          feedEl.innerHTML = scene.html;
        } else if (scene.key === 'setup') {
          const pctEl = feedEl.querySelector('[data-install-setup-pct]');
          if (pctEl) pctEl.textContent = tf('{0}% 已完成', scene.setupPct);
        }
      }
    }
  }

  function startVmAddInstallRun(opts = {}) {
    clearVmAddInstallTimers();
    const runToken = ++appCtx.state.vmAddInstall.runToken;
    const ins = appCtx.state.vmAddInstall;
    const optsData = ensureVmAddInstallDefaults();
    const editionLabel = optsData.editions.find((e) => e.value === ins.edition)?.label || optsData.editions[0].label;

    if (appCtx.serverAdapter.isLive) {
      const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
      const targetName = appCtx.state.vmAddCreate.actualName || appCtx.state.vmAddDraft.name || 'NewVM';
      const receipt = appCtx.state.vmAddCreate.liveCreationReceipt;
      ins.errorMessage = '';
      ins.phase = 'installing';
      ins.progress = 8;
      ins.stageText = t('正在生成无人值守应答映像并冷启动虚拟机…');
      appCtx.state.vmAddStep = 4;
      appCtx.renderVmAddView();

      void (async () => {
        try {
          if (!receipt?.$handle) {
            throw new Error(t('缺少本次新建虚拟机的原始回执句柄，请直接开启控制台手动安装系统'));
          }
          await appCtx.serverAdapter.startUnattendedInstall({
            creation: receipt,
            isoPath: appCtx.state.vmAddDraft.isoPath,
            generation: Number(appCtx.state.vmAddDraft.generation) === 1 ? 1 : 2,
            imageIndex: Math.max(1, Number(ins.edition) || 1),
            language: ins.language || 'zh-CN',
            computerName: targetName,
            administrator: ins.username || 'Admin',
            password: ins.password || null,
            autoLogon: Boolean(ins.autoLogon),
            labConfig: Boolean(ins.bypassChecks),
            bypassNro: Boolean(ins.bypassChecks)
          });
          releaseLiveCreationReceipt();
          if (appCtx.state.vmAddInstall.runToken !== runToken) return;
          ins.progress = 28;
          ins.stageText = tf('已启动虚拟机并进入 {0} 安装流程…', editionLabel);
          syncVmAddStep4LiveDom();

          const poll = async () => {
            if (appCtx.state.vmAddInstall.runToken !== runToken || !appCtx.serverAdapter.isLive || !targetId) return;
            try {
              const st = await appCtx.serverAdapter.getUnattendedInstallStatus(targetId);
              if (appCtx.state.vmAddInstall.runToken !== runToken) return;
              const phase = String(st?.Phase ?? st?.phase ?? 'WaitingForGuest');
              const errMsg = String(st?.Error ?? st?.error ?? '');
              ins.rawPhase = phase;
              ins.powerOnConfirmed = Boolean(st?.PowerOnConfirmed ?? st?.powerOnConfirmed ?? (phase === 'WaitingForGuest' || phase === 'WaitingForFirstManualLogon'));
              if (phase === 'Completed') {
                clearVmAddInstallTimers();
                ins.phase = 'done';
                ins.progress = 100;
                ins.stageText = t('系统已准备就绪');
                if (appCtx.state.vmAddOpen && appCtx.state.vmAddStep === 4) appCtx.renderVmAddView();
                return;
              }
              if (phase === 'Exited') {
                clearVmAddInstallTimers();
                ins.phase = 'exited';
                ins.progress = 100;
                ins.stageText = t('已退出系统安装');
                if (appCtx.state.vmAddOpen && appCtx.state.vmAddStep === 4) appCtx.renderVmAddView();
                return;
              }
              if (phase === 'OutcomeUnknown' || phase === 'CleanupPending' || phase === 'Failed') {
                clearVmAddInstallTimers();
                ins.phase = 'error';
                ins.progress = 100;
                ins.stageText = t('自动安装未完成');
                ins.errorMessage = errMsg || (phase === 'CleanupPending' ? t('正在清理安装介质与引导设置') : t('自动安装状态确认超时，可打开控制台继续查看'));
                if (appCtx.state.vmAddOpen && appCtx.state.vmAddStep === 4) appCtx.renderVmAddView();
                return;
              }
              if (phase === 'Preparing') {
                ins.progress = 18;
                ins.stageText = t('正在准备安装介质与引导设置…');
              } else if (phase === 'Starting') {
                ins.progress = 34;
                ins.stageText = t('正在启动虚拟机…');
              } else if (phase === 'WaitingForFirstManualLogon') {
                ins.progress = 78;
                ins.stageText = t('系统安装已接近完成，请打开控制台使用设置的账户首次登录');
              } else {
                ins.progress = 52;
                ins.stageText = tf('正在安装 {0}，等待来宾系统首次完成配置…', editionLabel);
              }
              syncVmAddStep4LiveDom();
              const nextT = setTimeout(() => void poll(), 2000);
              vmAddInstallTimers.push(nextT);
            } catch {
              const nextT = setTimeout(() => void poll(), 3000);
              vmAddInstallTimers.push(nextT);
            }
          };
          const pollShot = async () => {
            if (appCtx.state.vmAddInstall.runToken !== runToken || !appCtx.serverAdapter.isLive || !targetId) return;
            if (!appCtx.state.vmAddOpen || appCtx.state.vmAddStep !== 4 || ins.phase !== 'installing') return;
            try {
              const shot = await appCtx.serverAdapter.captureVmScreenshot(targetId, 640, 480);
              if (appCtx.state.vmAddInstall.runToken !== runToken) return;
              if (shot?.blob) {
                const nextUrl = URL.createObjectURL(shot.blob);
                if (vmAddInstallShotUrl) {
                  try { URL.revokeObjectURL(vmAddInstallShotUrl); } catch {}
                }
                vmAddInstallShotUrl = nextUrl;
                syncVmAddStep4LiveDom();
              }
            } catch {}
          };
          vmAddInstallShotTimer = setInterval(() => void pollShot(), 1200);
          void pollShot();
          const firstT = setTimeout(() => void poll(), 1500);
          vmAddInstallTimers.push(firstT);
        } catch (err) {
          if (appCtx.state.vmAddInstall.runToken !== runToken) return;
          clearVmAddInstallTimers();
          ins.phase = 'error';
          ins.progress = 100;
          ins.stageText = t('自动安装未完成');
          ins.errorMessage = err?.message || t('启动无人值守安装失败，请打开控制台手动安装');
          appCtx.renderVmAddView();
        }
      })();
      return;
    }

    if (appCtx.state.vmAddCreate.status === 'success' && !appCtx.state.vmAddCreate.createdVmId && appCtx.state.vmAddCreate.pendingSnap) {
      const committedId = commitCreatedDemoVm(appCtx.state.vmAddCreate.pendingSnap);
      appCtx.state.vmAddCreate.createdVmId = committedId;
      appCtx.state.vmAddCreate.pendingSnap = null;
      appCtx.state.selectedVmId = committedId;
    }
    const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
    const vm = appCtx.activeVms.find((item) => item.id === targetId) || null;
    const targetName = appCtx.state.vmAddCreate.actualName || vm?.name || appCtx.state.vmAddDraft.name || 'NewVM';
    const loopMode = typeof opts.loop === 'boolean' ? opts.loop : Boolean(ins.loopPreview);
    const instantMode = Boolean(opts.instant);
    const simError = Boolean(opts.error);

    ins.loopPreview = loopMode;
    ins.errorMessage = '';
    appCtx.state.vmAddStep = 4;

    if (vm) {
      vm.running = true;
      vm.stateText = tk('正在运行');
      const storageList = Array.isArray(vm.storageItems) ? vm.storageItems : (vm.storageItems = []);
      const hasUnattend = storageList.some((item) => String(item.path || '').toLowerCase().includes('unattend.iso'));
      if (!hasUnattend) {
        const ctrlType = Number(vm.generation) === 1 ? 'IDE' : 'SCSI';
        storageList.push({
          id: `st-${vm.id}-unattend`,
          driveType: 'DvdDrive',
          diskType: 'Virtual',
          displayName: 'unattend.iso',
          sizeText: '1.2 MB',
          controllerType: ctrlType,
          controllerNumber: Number(vm.generation) === 1 ? 1 : 0,
          controllerLocation: Number(vm.generation) === 1 ? 1 : storageList.length,
          path: `${appCtx.state.vmAddCreate.homeDir || `C:\\Hyper-V\\${targetName}`}\\unattend.iso`,
          hasIsoMedia: true,
          isPassthroughStale: false,
          expanded: false
        });
      }
      appCtx.renderVmList();
      appCtx.renderDashboardSummary();
    }

    if (instantMode) {
      ins.phase = 'done';
      ins.progress = 100;
      ins.stageText = t('系统已准备就绪');
      appCtx.renderVmAddView();
      return;
    }

    if (simError) {
      ins.phase = 'error';
      ins.progress = 45;
      ins.stageText = t('自动安装未完成');
      ins.errorMessage = t('虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置');
      appCtx.renderVmAddView();
      return;
    }

    const stages = [
      { target: 15, duration: 1000, text: t('正在生成无人值守应答映像…') },
      { target: 30, duration: 1300, text: t('正在挂载辅助光驱并启动虚拟机…') },
      { target: 45, duration: 1400, text: t('正在引导 Windows 安装程序…') },
      { target: 84, duration: 3400, text: tf('正在安装 {0}…', editionLabel) },
      { target: 100, duration: 1800, text: t('正在应用系统配置并完成首次登录…') }
    ];

    ins.phase = 'installing';
    ins.progress = 3;
    ins.stageText = stages[0].text;
    appCtx.renderVmAddView();

    let stageIdx = 0;
    let stageStartPct = 3;
    let stageStartAt = performance.now();

    const advanceStage = () => {
      if (appCtx.state.vmAddInstall.runToken !== runToken) return;
      const st = stages[stageIdx];
      ins.stageText = st.text;
      stageStartPct = ins.progress;
      stageStartAt = performance.now();

      const timer = setTimeout(() => {
        if (appCtx.state.vmAddInstall.runToken !== runToken) return;
        if (simError && stageIdx === 2) {
          clearVmAddInstallTimers();
          ins.phase = 'error';
          ins.errorMessage = t('虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置');
          appCtx.renderVmAddView();
          return;
        }
        ins.progress = st.target;
        stageIdx += 1;
        if (stageIdx < stages.length) {
          advanceStage();
          syncVmAddStep4LiveDom();
          return;
        }
        clearVmAddInstallTimers();
        if (loopMode) {
          ins.progress = 100;
          syncVmAddStep4LiveDom();
          const restartTimer = setTimeout(() => {
            if (appCtx.state.vmAddInstall.runToken !== runToken || !appCtx.state.vmAddOpen || appCtx.state.vmAddStep !== 4) return;
            startVmAddInstallRun({ loop: true });
          }, 900);
          vmAddInstallTimers.push(restartTimer);
          return;
        }
        ins.phase = 'done';
        ins.progress = 100;
        ins.stageText = t('系统已准备就绪');
        if (appCtx.state.vmAddOpen && appCtx.state.vmAddStep === 4) {
          appCtx.renderVmAddView();
        }
      }, st.duration);
      vmAddInstallTimers.push(timer);
    };

    vmAddInstallTick = setInterval(() => {
      if (appCtx.state.vmAddInstall.runToken !== runToken || appCtx.state.vmAddInstall.phase !== 'installing') return;
      const st = stages[Math.min(stageIdx, stages.length - 1)];
      if (!st) return;
      const frac = Math.min(1, (performance.now() - stageStartAt) / Math.max(120, st.duration));
      ins.progress = Math.max(ins.progress, stageStartPct + (st.target - stageStartPct) * frac);
      syncVmAddStep4LiveDom();
    }, 55);

    advanceStage();
  }

  function buildVmAddCreationStages(d, actualName, homeDir, diskPath, switchLabel) {
    const vmGen = Number(d.generation) === 1 ? 1 : 2;
    const isOpenHcl = vmGen === 2 && d.isolation === 'OpenHCL';
    const diskTypeLabel = d.diskType === 'Fixed' ? t('固定') : t('动态');
    const switchShort = d.switchName || t('未连接');

    let storageDesc = t('无磁盘');
    let storageRunning = t('配置空存储槽位…');
    let storageDuration = 400;

    if (d.sourceKind === 'disk' && d.existingDiskPath) {
      if (d.createDiffDisk) {
        storageDesc = t('差异磁盘');
        storageRunning = t('正在创建差异磁盘…');
        storageDuration = 950;
      } else {
        storageDesc = t('原地挂载');
        storageRunning = t('正在挂载现有磁盘…');
        storageDuration = 700;
      }
    } else if (d.sourceKind === 'empty' && d.diskMode === 'empty') {
      storageDesc = t('暂不添加磁盘');
      storageRunning = t('正在完成存储配置…');
      storageDuration = 360;
    } else if (d.sourceKind === 'iso') {
      storageDesc = `${d.diskSizeGb || 128} GB ${diskTypeLabel} / ISO`;
      storageRunning = d.diskType === 'Fixed' ? tf('正在预分配 {0} GB 固定磁盘…', d.diskSizeGb || 128) : t('正在创建磁盘并挂载 ISO…');
      storageDuration = d.diskType === 'Fixed' ? 2150 : 1200;
    } else {
      storageDesc = `${d.diskSizeGb || 128} GB ${diskTypeLabel}`;
      storageRunning = d.diskType === 'Fixed' ? tf('正在预分配 {0} GB 固定磁盘…', d.diskSizeGb || 128) : tf('正在创建 {0} GB 磁盘…', d.diskSizeGb || 128);
      storageDuration = d.diskType === 'Fixed' ? 1950 : 950;
    }

    const stages = [
      {
        key: 'reserve',
        title: t('分配目录'),
        runningText: t('正在预留目录…'),
        desc: actualName,
        durationMs: 450,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'define',
        title: t('注册配置'),
        runningText: t('正在写入虚拟机配置…'),
        desc: tf('第 {0} 代 / {1}{2}', vmGen, d.version || '12.3', isOpenHcl ? ' / OpenHCL' : ''),
        durationMs: isOpenHcl ? 660 : 520,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'compute',
        title: t('硬件网络'),
        runningText: t('正在应用 CPU、内存与网卡…'),
        desc: tf('{0} 核 / {1} GB / {2}', d.cpuCount || 4, d.memoryGb || 4, switchShort),
        durationMs: 600,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'storage',
        title: t('存储介质'),
        runningText: storageRunning,
        desc: storageDesc,
        durationMs: storageDuration,
        state: 'pending',
        elapsedMs: 0
      }
    ];

    const hasIsoMedia = d.sourceKind === 'iso' && Boolean(String(d.isoPath || d.sourceFile || '').trim());
    if (hasIsoMedia) {
      stages.push({
        key: 'media',
        title: t('挂载镜像'),
        runningText: t('正在挂载安装光盘镜像…'),
        desc: 'ISO',
        durationMs: 420,
        state: 'pending',
        elapsedMs: 0
      });
    }

    const hasSecurityStage =
      vmGen === 2 &&
      (Boolean(d.secureBoot) || Boolean(d.tpm) || (d.isolation && d.isolation !== 'Disabled'));

    if (hasSecurityStage) {
      const secParts = [];
      if (d.secureBoot) secParts.push(t('安全启动'));
      if (d.tpm) secParts.push('TPM');
      if (d.isolation && d.isolation !== 'Disabled') secParts.push(d.isolation);
      stages.push({
        key: 'security',
        title: t('安全保护'),
        runningText: d.tpm ? t('正在生成 TPM 密钥保护…') : t('正在配置安全启动…'),
        desc: secParts.join(' / '),
        durationMs: d.tpm ? 1260 : 580,
        state: 'pending',
        elapsedMs: 0
      });
    }

    stages.push({
      key: 'finalize',
      title: t('完成配置'),
      runningText: t('正在完成创建配置…'),
      desc: actualName,
      durationMs: 360,
      state: 'pending',
      elapsedMs: 0
    });

    return stages;
  }

  function syncVmAddStep3LiveDom() {
    const c = appCtx.state.vmAddCreate;
    if (appCtx.state.vmAddStep !== 3) return;
    const ratio = c.status === 'success' || c.status === 'error'
      ? 1
      : Math.max(0.03, Math.min(1, (c.progress || 3) / 100));

    document.querySelectorAll('[data-create-energy]').forEach((el) => {
      (/** @type {HTMLElement} */ (el)).style.setProperty('--energy-ratio', ratio.toFixed(4));
    });
    const alphaVal = c.status === 'success' || c.status === 'error' ? '1' : (0.52 + ratio * 0.48).toFixed(3);
    document.querySelectorAll('[data-create-alpha]').forEach((el) => {
      (/** @type {HTMLElement} */ (el)).style.setProperty('--create-alpha', alphaVal);
    });

    const activeStage = (c.stages || []).find((s) => s.state === 'running');
    if (activeStage) {
      document.querySelectorAll('[data-create-sub]').forEach((el) => {
        el.textContent = activeStage.runningText;
      });
    }
  }

  function patchVmAddStageRowsDom() {
    const c = appCtx.state.vmAddCreate;
    c.stages.forEach((stage) => {
      document.querySelectorAll(`[data-create-stage="${stage.key}"]`).forEach((node) => {
        const baseCls = node.getAttribute('data-stage-base-class') || 'vm-add-create-step';
        node.className = `${baseCls} is-${stage.state}`;
        const iconHost = node.querySelector('.vm-add-create-step-icon');
        if (iconHost) {
          iconHost.innerHTML = stage.state === 'done'
            ? '<span class="fi" style="color:#3ccb5f;">&#xEC61;</span>'
            : stage.state === 'running'
              ? '<span class="vm-add-stage-ring"></span>'
              : stage.state === 'error'
                ? '<span class="fi" style="color:#f87171;">&#xEA39;</span>'
                : '<span class="fi" style="opacity:0.45;">&#xEA3A;</span>';
        }
      });
    });
  }

  function commitCreatedDemoVm(snap) {
    const d = snap.draft;
    const vmId = `demo-${Date.now().toString(16)}`;
    const vmName = snap.actualName;
    const vmGen = snap.vmGen;
    const cores = snap.cores;
    const memoryGb = snap.memoryGb;
    const osType = snap.osType;
    const ctrlType = vmGen === 1 ? 'IDE' : 'SCSI';
    const newStorageItems = [];

    if (d.diskMode === 'existing' && d.existingDiskPath) {
      const extName = d.existingDiskPath.split(/[\\/]/).pop() || `${vmName}.vhdx`;
      const diffExt = /\.vhd$/i.test(d.existingDiskPath) ? '.vhd' : '.vhdx';
      const diffFileName = `${vmName}${diffExt}`;
      newStorageItems.push({
        id: `st-${vmId}-0`,
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: d.createDiffDisk ? 'Differencing' : 'Dynamic',
        vhdFormat: d.createDiffDisk ? t('差异') : t('动态扩展'),
        diffDepth: d.createDiffDisk ? 1 : 0,
        parentPath: d.createDiffDisk ? d.existingDiskPath : '',
        displayName: d.createDiffDisk ? diffFileName : extName,
        sizeText: d.createDiffDisk ? '4 MB' : '24.0 GB',
        capacityText: `${d.diskSizeGb || 128} GB`,
        controllerType: ctrlType,
        controllerNumber: 0,
        controllerLocation: 0,
        path: d.createDiffDisk ? `${snap.homeDir}\\Virtual Hard Disks\\${diffFileName}` : d.existingDiskPath,
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      });
    } else if (d.diskMode !== 'empty') {
      const diskPath = snap.diskPath || `${snap.homeDir}\\Virtual Hard Disks\\${vmName}.vhdx`;
      newStorageItems.push({
        id: `st-${vmId}-0`,
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: d.diskType === 'Fixed' ? 'Fixed' : 'Dynamic',
        vhdFormat: d.diskType === 'Fixed' ? t('固定大小') : t('动态扩展'),
        displayName: `${vmName}.vhdx`,
        sizeText: d.diskType === 'Fixed' ? `${d.diskSizeGb || 128} GB` : '4.0 MB',
        capacityText: `${d.diskSizeGb || 128} GB`,
        controllerType: ctrlType,
        controllerNumber: 0,
        controllerLocation: 0,
        path: diskPath,
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      });
    }

    if (d.isoPath || d.diskMode === 'iso') {
      const isoPath = d.isoPath || '';
      newStorageItems.push({
        id: `st-${vmId}-dvd`,
        driveType: 'DvdDrive',
        diskType: isoPath ? 'Virtual' : 'Empty',
        displayName: isoPath ? (isoPath.split(/[\\/]/).pop() || t('安装介质.iso')) : t('光驱'),
        sizeText: isoPath ? '5.4 GB' : '',
        controllerType: ctrlType,
        controllerNumber: vmGen === 1 ? 1 : 0,
        controllerLocation: vmGen === 1 ? 0 : newStorageItems.length,
        path: isoPath,
        hasIsoMedia: Boolean(isoPath),
        isPassthroughStale: false,
        expanded: false
      });
    }

    const newVm = {
      id: vmId,
      name: vmName,
      osImage: `/ui-design/os/${osType}.svg`,
      running: false,
      state: 'PoweredOff',
      stateRaw: 'PoweredOff',
      stateText: tk('已关机'),
      uptime: '00:00:00',
      liveUptime: '00:00:08',
      cores,
      memoryGb,
      usedMemoryGb: 0,
      generation: vmGen,
      gen: vmGen,
      versionText: tf('版本 {0}', d.version || '12.3'),
      generationText: vmGen === 1 ? t('第 1 代') : '',
      osText: osType,
      gpuText: '',
      ipWhenRunning: '172.24.118.140',
      ipv6WhenRunning: 'fe80::215:5dff:fe01:9001',
      gpus: [],
      storageItems: newStorageItems,
      disks: [],
      adapters: [
        {
          key: `net-${vmId}-0`,
          title: t('网络适配器'),
          subtitle: d.switchName || t('未连接'),
          mac: '00155D019001'
        }
      ]
    };

    appCtx.state.gpuAssignmentsByVm[vmId] = [];
    appCtx.state.pcieDevicesByVm[vmId] = [];
    const demoSbTemplate = d.secureBootTemplate === 'MicrosoftUEFICertificateAuthority'
      ? tk('Microsoft UEFI 证书颁发机构')
      : d.secureBootTemplate === 'OpenSourceShieldedVM'
        ? tk('受防护的开源 VM')
        : 'Microsoft Windows';
    appCtx.state.advSettingsByVm[vmId] = {
      ...structuredClone(appCtx.demoSnapshots.advSettings),
      secureBoot: vmGen === 2 && Boolean(d.secureBoot),
      secureBootTemplate: demoSbTemplate,
      tpmEnabled: vmGen === 2 && Boolean(d.tpm)
    };
    appCtx.state.vtpmByVm[vmId] = {
      kpConfigured: vmGen === 2 && Boolean(d.tpm),
      hasPreviousKey: false,
      boundHost: vmGen === 2 && d.tpm ? t('当前宿主 (Saniye)') : '',
      authorizedHosts: [],
      signingThumbprint: '',
      guestStateFile: `${snap.homeDir}\\Virtual Machines\\${vmId}.vmgs`
    };
    const memMap = appCtx.ensureMemoryStateForVm(newVm);
    if (memMap) {
      const startupMiB = Math.max(32, Math.round(memoryGb * 1024));
      const isDynMem = Boolean(d.dynamicMemory);
      const minTargetMiB = osType === 'Windows' ? Math.min(startupMiB, 2048) : Math.min(startupMiB, 512);
      const minMiB = isDynMem ? minTargetMiB : startupMiB;
      const maxMiB = isDynMem ? 1048576 : startupMiB;
      memMap.DynamicMemoryEnabled = { value: isDynMem, savedValue: isDynMem };
      memMap.Startup = { value: String(startupMiB), savedValue: String(startupMiB) };
      memMap.Minimum = { value: String(minMiB), savedValue: String(minMiB) };
      memMap.Maximum = { value: String(maxMiB), savedValue: String(maxMiB) };
      memMap.Buffer = { value: '20', savedValue: '20' };
      memMap.Weight = { value: '5000', savedValue: '5000' };
    }
    appCtx.state.checkpointEnabledByVm[vmId] = d.snapshotsEnabled !== false;
    const initIsa = {
      nested: Boolean(d.nestedVirtualization),
      legacyOs: false,
      migrationEnabled: false,
      migrationMode: 'MinimumFeatureSet',
      cpuBrand: ''
    };
    appCtx.state.isaByVm[vmId] = { saved: { ...initIsa }, draft: { ...initIsa } };
    appCtx.activeVms.unshift(newVm);
    return vmId;
  }

  function startVmAddCreationRun(requestedOutcome, opts = {}) {
    if (appCtx.state.vmAddCreate.status === 'creating') return;
    const baseRoot = appCtx.state.vmAddDraft.path.trim();
    if (!baseRoot) {
      showMissingVmLocation(appCtx);
      return;
    }
    clearVmAddCreationTimers();
    releaseLiveCreationReceipt();
    const runToken = ++appCtx.state.vmAddCreate.runToken;
    cancellation.begin(appCtx.state.vmAddCreate);
    const d = structuredClone(appCtx.state.vmAddDraft);
    const requestedName = (d.name || '').trim() || 'NewVM';
    const vmGen = Number(d.generation) === 1 ? 1 : 2;
    const cores = Math.max(1, Number(d.cpuCount) || 4);
    const memoryGb = Math.max(0.5, Number(d.memoryGb) || 4);
    const osType = d.osType || (d.osKey === 'linux' ? 'Linux' : d.osKey === 'other' ? 'Other' : 'Windows');
    const switchLabel = d.switchName || t('未连接网络适配器');

    if (appCtx.serverAdapter.isLive) {
      const cleanRoot = baseRoot.replace(/[\\/]+$/, '');
      const homeDir = `${cleanRoot}\\${requestedName}`;
      const diskModeInt = d.diskMode === 'existing' ? 1 : d.diskMode === 'empty' ? 2 : 0;
      const diskPath = diskModeInt === 1
        ? (d.createDiffDisk ? `${homeDir}\\Virtual Hard Disks\\${requestedName}.vhdx` : (d.existingDiskPath || ''))
        : diskModeInt === 0
          ? `${homeDir}\\Virtual Hard Disks\\${requestedName}.vhdx`
          : '';
      const memoryMiB = Math.max(32, Math.round(memoryGb * 1024));
      const sbGuid = d.secureBoot && vmGen === 2 && d.secureBootTemplate
        ? resolveSecureBootTemplateGuid(d.secureBootTemplate, appCtx.serverAdapter.state.secureBootTemplates)
        : null;
      const params = {
        Name: requestedName,
        Path: baseRoot,
        StoreNewDisksWithVm: true,
        Version: String(d.version || '12.3'),
        Generation: vmGen,
        ProcessorCount: cores,
        MemoryMiB: memoryMiB,
        MinimumMemoryMiB: d.dynamicMemory ? Math.min(memoryMiB, osType === 'Windows' ? 2048 : 512) : null,
        EnableDynamicMemory: Boolean(d.dynamicMemory),
        EnableSecureBoot: vmGen === 2 && Boolean(d.secureBoot),
        SecureBootTemplateId: sbGuid,
        EnableTpm: vmGen === 2 && Boolean(d.tpm),
        IsolationType: vmGen === 2 ? String(d.isolation || 'Disabled') : 'Disabled',
        OpenHclIgvmPath: vmGen === 2 && d.isolation === 'OpenHCL' ? String(d.igvmPath || '').trim() : '',
        DiskMode: diskModeInt,
        DiskSizeGiB: Math.max(1, Math.round(Number(d.diskSizeGb) || 128)),
        UseFixedDisk: d.diskType === 'Fixed',
        VhdPath: diskModeInt === 1 ? String(d.existingDiskPath || '').trim() : '',
        CreateDifferencingDisk: diskModeInt === 1 && Boolean(d.createDiffDisk),
        DifferencingDiskRoot: '',
        IsoPath: d.sourceKind === 'iso' ? String(d.isoPath || '').trim() : '',
        SwitchId: d.switchId || null
      };

      const stages = buildVmAddCreationStages(d, requestedName, homeDir, diskPath, switchLabel);
      const c = appCtx.state.vmAddCreate;
      const stageOrderMap = {
        ReservingDirectory: 'reserve',
        WritingConfiguration: 'define',
        ApplyingHardware: 'compute',
        CreatingDisk: 'storage',
        AttachingMedia: 'media',
        ConfiguringSecurity: 'security',
        Finalize: 'finalize'
      };
      const setActiveStageByKey = (mappedKey) => {
        let targetIdx = stages.findIndex((s) => s.key === mappedKey);
        if (targetIdx < 0 && mappedKey === 'security') {
          targetIdx = stages.findIndex((s) => s.key === 'finalize');
        }
        if (targetIdx >= 0) {
          stages.forEach((s, idx) => {
            if (idx < targetIdx) s.state = 'done';
            else if (idx === targetIdx) s.state = 'running';
            else s.state = 'pending';
          });
          patchVmAddStageRowsDom();
        }
      };
      const applyLiveCreationProgress = (evs) => {
        if (appCtx.state.vmAddCreate.runToken !== runToken || c.status !== 'creating') return;
        const lastEv = evs?.[evs.length - 1];
        const arg = lastEv?.arguments?.[0];
        if (!arg) return;
        const rawStage = String(arg.Stage ?? arg.stage ?? '');
        const pctVal = Number(arg.Percentage ?? arg.percentage);
        const mappedKey = stageOrderMap[rawStage];
        if (mappedKey) setActiveStageByKey(mappedKey);
        if (Number.isFinite(pctVal)) {
          c.progress = Math.max(c.progress, Math.min(98, pctVal));
        }
        c.elapsedMs = performance.now() - c.startedAt;
        syncVmAddStep3LiveDom();
      };

      appCtx.state.vmAddError = '';

      void (async () => {
        const preErr = await appCtx.serverAdapter.validateVmCreation(params).catch(() => null);
        if (appCtx.state.vmAddCreate.runToken !== runToken) return;
        if (typeof preErr === 'string' && preErr.trim()) {
          appCtx.state.vmAddError = preErr.trim();
          appCtx.state.vmAddStep = 2;
          c.status = 'idle';
          appCtx.renderVmAddView();
          return;
        }

        if (stages[0]) stages[0].state = 'running';
        c.status = 'creating';
        c.partialCreation = false;
        c.configurationIssues = [];
        c.startedAt = performance.now();
        c.elapsedMs = 0;
        c.progress = 4;
        c.createdVmId = '';
        c.actualName = requestedName;
        c.nameAdjusted = false;
        c.homeDir = homeDir;
        c.diskPath = diskPath;
        c.switchLabel = switchLabel;
        c.stages = stages;
        c.failedStageTitle = '';
        c.errorMessage = '';
        c.errorHint = '';
        c.rollbackSummary = '';
        c.retainedPaths = [];
        c.pendingSnap = null;
        appCtx.state.vmAddStep = 3;
        appCtx.renderVmAddView();

        try {
          const res = await appCtx.serverAdapter.createVm(params, applyLiveCreationProgress,
            (id) => cancellation.started(runToken, id), (receipt) => {
            if (c.runToken !== runToken) return;
            c.committed = c.partialCreation = true;
            c.liveCreationReceipt = receipt;
            appCtx.renderVmAddView();
          });
          if (appCtx.state.vmAddCreate.runToken !== runToken) {
            if (res?.$handle) void appCtx.serverAdapter.releaseHandle(res.$handle);
            return;
          }

          const createdId = String(res?.VmId ?? res?.vmId ?? '');
          const outcomeUnknown = Boolean(res?.OutcomeUnknown ?? res?.outcomeUnknown);
          const cfgIssues = res?.ConfigurationIssues ?? res?.configurationIssues;
          c.partialCreation = Boolean(c.partialCreation || createdId || outcomeUnknown);
          c.configurationIssues = Array.isArray(cfgIssues) ? cfgIssues : [];
          const actualName = String(res?.ActualName ?? res?.actualName ?? requestedName);
          const actualDir = String(res?.ConfigurationDirectory ?? res?.configurationDirectory ?? homeDir);
          const actualDisk = String(res?.DiskPath ?? res?.diskPath ?? diskPath);

          setActiveStageByKey('finalize');
          c.progress = Math.max(c.progress, 94);
          syncVmAddStep3LiveDom();

          if (createdId) {
            if (osType) {
              await appCtx.serverAdapter.setVmOsType(createdId, osType);
            }
            if (d.nestedVirtualization) {
              await appCtx.serverAdapter.saveProcessorSettings(createdId, { ExposeVirtualizationExtensions: true });
            }
            if (d.snapshotsEnabled === false) {
              await appCtx.serverAdapter.executeCheckpointAction(createdId, 'setEnabled', { enabled: false });
            }
            await appCtx.serverAdapter.loadVmDetails(createdId, true).catch(() => {});
            appCtx.state.selectedVmId = createdId;
          }

          stages.forEach((s) => {
            s.state = 'done';
          });
          c.status = 'success';
          c.progress = 100;
          c.elapsedMs = performance.now() - c.startedAt;
          c.createdVmId = createdId;
          c.actualName = actualName;
          c.nameAdjusted = Boolean(res?.NameAdjusted ?? res?.nameAdjusted);
          c.homeDir = actualDir;
          c.diskPath = actualDisk;
          c.liveCreationReceipt = res;
          appCtx.renderVmList();
          appCtx.renderDashboardSummary();
          appCtx.renderVmAddView();
        } catch (err) {
          if (appCtx.state.vmAddCreate.runToken !== runToken) return;
          const result = err?.result ?? err?.payload?.result ?? err?.payload?.Result;
          const kind = err?.errorKind || result?.ErrorKind || result?.errorKind;
          const cleanup = result?.CleanupError || result?.cleanupError;
          if (result?.$handle) void appCtx.serverAdapter.releaseHandle(result.$handle);
          const retained = result?.RetainedPaths || result?.retainedPaths || [];
          const unknown = result?.OutcomeUnknown || result?.outcomeUnknown || err?.outcomeUnknown;
          if (!c.committed && kind === 'Cancelled' && !cleanup && !unknown && !retained.length) {
            closeCancelledCreation();
            return;
          }
          if (err?.partialCreation || err?.vmId || err?.outcomeUnknown || result?.VmId || result?.vmId ||
              cleanup || unknown || retained.length || (cancellation.submitted && !result && !kind) || kind === 'OutcomeUnknown' || kind === 'CleanupRequired') {
            c.partialCreation = true;
          }
          const failStage = stages.find((s) => s.state === 'running') || stages[0];
          if (failStage) failStage.state = 'error';
          c.status = 'error';
          c.progress = 100;
          c.elapsedMs = performance.now() - c.startedAt;
          c.failedStageTitle = failStage?.title || t('创建虚拟机');
          c.errorMessage = cleanup || err?.message || t('创建虚拟机失败');
          c.errorHint = c.partialCreation
            ? t('请先核对虚拟机列表与保留的文件')
            : t('请返回修改配置后重试');
          appCtx.renderVmAddView();
        }
      })();
      return;
    }

    const outcome = requestedOutcome || appCtx.state.vmAddCreate.simOutcome || 'success';
    const loopMode = typeof opts.loop === 'boolean' ? opts.loop : Boolean(appCtx.state.vmAddCreate.loopPreview);
    const instantMode = Boolean(opts.instant);
    appCtx.state.vmAddCreate.simOutcome = outcome;
    appCtx.state.vmAddCreate.loopPreview = loopMode;

    const existingNames = new Set(appCtx.activeVms.map((v) => String(v.name || '').toLowerCase()));
    let actualName = requestedName;
    let nameAdjusted = false;
    if (outcome === 'name-conflict' || existingNames.has(actualName.toLowerCase())) {
      let idx = 2;
      while (existingNames.has(`${requestedName} (${idx})`.toLowerCase())) {
        idx += 1;
      }
      actualName = `${requestedName} (${idx})`;
      nameAdjusted = true;
    }

    const cleanRoot = baseRoot.replace(/[\\/]+$/, '');
    const homeDir = `${cleanRoot}\\${actualName}`;
    let diskPath = '';
    if (d.diskMode === 'existing' && d.existingDiskPath) {
      if (d.createDiffDisk) {
        const diffExt = /\.vhd$/i.test(d.existingDiskPath) ? '.vhd' : '.vhdx';
        diskPath = `${homeDir}\\Virtual Hard Disks\\${actualName}${diffExt}`;
      } else {
        diskPath = d.existingDiskPath;
      }
    } else if (d.diskMode !== 'empty') {
      diskPath = `${homeDir}\\Virtual Hard Disks\\${actualName}.vhdx`;
    }

    const stages = buildVmAddCreationStages(d, actualName, homeDir, diskPath, switchLabel);
    if (outcome === 'tpm-error' && !stages.some((s) => s.key === 'security')) {
      stages.push({
        key: 'security',
        title: t('安全保护'),
        runningText: t('校验安全策略…'),
        desc: t('安全策略检验'),
        durationMs: 740,
        state: 'pending',
        elapsedMs: 0
      });
    }

    const preflightBadOpenHcl = vmGen === 2 && d.isolation === 'OpenHCL' && !String(d.igvmPath || '').trim();
    if (nameAdjusted && stages[0]) {
      stages[0].desc = tf('避让为 {0}', actualName);
    }

    const c = appCtx.state.vmAddCreate;
    c.status = 'creating';
    c.partialCreation = false;
    c.configurationIssues = [];
    c.startedAt = performance.now();
    c.elapsedMs = 0;
    c.progress = 3;
    c.createdVmId = '';
    c.actualName = actualName;
    c.nameAdjusted = nameAdjusted;
    c.homeDir = homeDir;
    c.diskPath = diskPath;
    c.switchLabel = switchLabel;
    c.stages = stages;
    c.failedStageTitle = '';
    c.errorMessage = '';
    c.errorHint = '';
    c.rollbackSummary = '';
    c.retainedPaths = [];

    const applyStageFailure = (stage) => {
      c.status = 'error';
      c.progress = 100;
      c.elapsedMs = performance.now() - c.startedAt;
      c.failedStageTitle = stage.title;
      stage.state = 'error';
      c.errorHint = t('请返回修改配置后重试');
      c.rollbackSummary = '';
      c.retainedPaths = [];
      if (preflightBadOpenHcl) {
        c.errorMessage = t('OpenHCL 模式需选择 .igvm、.bin 或 .img 固件文件');
      } else if (outcome === 'disk-error') {
        c.errorMessage = d.diskMode === 'existing'
          ? t('磁盘准备失败（0x80070020）：原盘被占用或空间不足')
          : tf('磁盘创建失败（0x80070070）：可用空间不足（{0} GB）', d.diskSizeGb || 128);
      } else {
        c.errorMessage = t('TPM 密钥保护初始化失败（0x80070005）：权限不足或服务超时');
        c.retainedPaths = [homeDir];
      }
    };

    const snap = { draft: d, actualName, homeDir, diskPath, vmGen, cores, memoryGb, osType };
    c.pendingSnap = snap;

    if (instantMode) {
      if (outcome === 'disk-error' || outcome === 'tpm-error' || preflightBadOpenHcl) {
        const failKey = preflightBadOpenHcl ? 'reserve' : outcome === 'disk-error' ? 'storage' : 'security';
        const failIdx = Math.max(0, stages.findIndex((s) => s.key === failKey));
        stages.forEach((s, idx) => {
          if (idx < failIdx) {
            s.state = 'done';
            s.elapsedMs = s.durationMs;
          } else if (idx === failIdx) {
            s.elapsedMs = 400;
            applyStageFailure(s);
          } else {
            s.state = 'pending';
          }
        });
        c.progress = 100;
      } else {
        stages.forEach((s) => {
          s.state = 'done';
          s.elapsedMs = s.durationMs;
        });
        c.status = 'success';
        c.progress = 100;
      }
      appCtx.state.vmAddStep = 3;
      appCtx.renderVmAddView();
      return;
    }

    appCtx.state.vmAddStep = 3;
    appCtx.renderVmAddView();

    const totalBudgetMs = stages.reduce((sum, s) => sum + s.durationMs, 0) || 1;
    let activeIdx = 0;
    let activeStageStartAt = performance.now();

    const startStageAt = (idx) => {
      if (appCtx.state.vmAddCreate.runToken !== runToken || !appCtx.state.vmAddOpen) return;
      activeIdx = idx;
      activeStageStartAt = performance.now();
      const stage = stages[idx];
      stage.state = 'running';
      patchVmAddStageRowsDom();
      syncVmAddStep3LiveDom();

      let stepDelay = stage.durationMs;
      let shouldFailHere = false;
      if (preflightBadOpenHcl && stage.key === 'reserve') {
        shouldFailHere = true;
        stepDelay = 360;
      } else if (outcome === 'disk-error' && stage.key === 'storage') {
        shouldFailHere = true;
        stepDelay = Math.min(1150, Math.max(760, stage.durationMs));
      } else if (outcome === 'tpm-error' && stage.key === 'security') {
        shouldFailHere = true;
        stepDelay = Math.min(980, Math.max(680, stage.durationMs));
      }

      vmAddCreateStepTimer = setTimeout(() => {
        if (appCtx.state.vmAddCreate.runToken !== runToken || !appCtx.state.vmAddOpen) return;
        const stageElapsed = Math.max(120, performance.now() - activeStageStartAt);
        stage.elapsedMs = stageElapsed;

        if (shouldFailHere) {
          clearVmAddCreationTimers();
          applyStageFailure(stage);
          appCtx.renderVmAddView();
          return;
        }

        stage.state = 'done';
        patchVmAddStageRowsDom();

        if (idx + 1 < stages.length) {
          startStageAt(idx + 1);
          return;
        }

        clearVmAddCreationTimers();
        c.status = 'success';
        c.progress = 100;
        c.elapsedMs = performance.now() - c.startedAt;
        if (loopMode) {
          appCtx.renderVmAddView();
          vmAddCreateStepTimer = setTimeout(() => {
            if (appCtx.state.vmAddCreate.runToken !== runToken || !appCtx.state.vmAddOpen || !c.loopPreview) return;
            startVmAddCreationRun(outcome, { loop: true });
          }, 950);
          return;
        }
        const newVmId = commitCreatedDemoVm(snap);
        c.createdVmId = newVmId;
        appCtx.state.selectedVmId = newVmId;
        appCtx.renderVmList();
        appCtx.renderDashboardSummary();
        appCtx.renderVmAddView();
      }, stepDelay);
    };

    vmAddCreateTickTimer = setInterval(() => {
      if (appCtx.state.vmAddCreate.runToken !== runToken || c.status !== 'creating') {
        clearVmAddCreationTimers();
        return;
      }
      const now = performance.now();
      c.elapsedMs = now - c.startedAt;
      const doneBudget = stages.slice(0, activeIdx).reduce((sum, s) => sum + s.durationMs, 0);
      const curStage = stages[activeIdx];
      const curBudget = curStage ? curStage.durationMs : 1;
      const curRatio = Math.min(0.92, Math.max(0, (now - activeStageStartAt) / curBudget));
      const smoothFrac = (doneBudget + curBudget * curRatio) / totalBudgetMs;
      c.progress = Math.max(c.progress, Math.min(97, 3 + smoothFrac * 94));
      syncVmAddStep3LiveDom();
    }, 65);

    startStageAt(0);
  }

  Object.assign(appCtx, {
    canUnattendInstall,
    cancelVmAddCreation,
    requestVmCreationCancel,
    cancelVmAddInstall,
    clearVmAddCreationTimers,
    clearVmAddInstallTimers,
    commitCreatedDemoVm,
    ensureLiveVmCreationOptions,
    ensureVmAddInstallDefaults,
    getLiveSwitchList,
    getVmAddInstallLiveScene,
    isVmAddInstallLiveExpanded,
    releaseLiveCreationReceipt,
    startVmAddCreationRun,
    startVmAddInstallRun,
    syncVmAddStep4LiveDom,
    triggerLiveInstallMediaProbe,
    validateVmAddUnattend
  });

  Object.defineProperties(appCtx, {
    vmAddInstallShotUrl: { get: () => vmAddInstallShotUrl, set: (v) => { vmAddInstallShotUrl = v; }, enumerable: true }
  });
}
