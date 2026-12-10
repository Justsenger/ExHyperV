import { t, tf } from '../i18n.js';
import { isVmPoweredOff } from '../vm-state.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { renderSchemaToggleCardsHtml, resolveSchemaFieldCondition } from '../ui-schema-renderer.js';
import {
  ST_PARENT_BADGE_GLYPHS,
  escapeDeviceHtml,
  formatStorageFileName,
  getActiveThemeAttr,
  renderPivotTrackHtml,
  renderStorageInlineBannerHtml,
  withFreshVmContext
} from './shared.js';

/* ============================================================================
 * vTPM Workbench (Restrained View 1 Card + Full Hidden WMI View 2 Settings)
 * ============================================================================ */

function ensureVtpmForVm(state, vm, initialByVm) {
  if (!state.vtpmByVm) state.vtpmByVm = {};
  if (!state.vtpmByVm[vm.id]) {
    const seed = initialByVm?.[vm.id];
    state.vtpmByVm[vm.id] = seed
      ? structuredClone(seed)
      : {
          kpConfigured: false,
          hasPreviousKey: false,
          boundHost: '',
          authorizedHosts: [],
          signingThumbprint: '',
          guestStateFile: `C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\${vm?.name || 'VM'}\\Virtual Machines\\${String(vm.id || 'vm').toUpperCase()}.vmgs`
        };
  }
  const vtpm = state.vtpmByVm[vm.id];
  if (!Array.isArray(vtpm.authorizedHosts)) {
    vtpm.authorizedHosts = vtpm.kpConfigured
      ? [
          {
            id: 'local',
            name: 'Saniye',
            thumbprint: vtpm.signingThumbprint || '839EAFC9E638F592D603684F60CC3514A2288CF5',
            isLocal: true
          }
        ]
      : [];
  }
  if (vtpm.hasPreviousKey == null) vtpm.hasPreviousKey = Boolean(vtpm.kpConfigured);
  return vtpm;
}

function snapshotVtpmKey(vtpm) {
  vtpm._prevKeySnapshot = {
    kpConfigured: Boolean(vtpm.kpConfigured),
    boundHost: String(vtpm.boundHost || ''),
    authorizedHosts: structuredClone(vtpm.authorizedHosts || []),
    signingThumbprint: String(vtpm.signingThumbprint || '')
  };
  vtpm.hasPreviousKey = true;
}

function bindVtpmToCurrentHost(vtpm, vm) {
  if (vtpm.kpConfigured) snapshotVtpmKey(vtpm);
  const vmIdRaw = String(vm?.id || 'vm').replace(/[^a-f0-9]/gi, '').toUpperCase().padEnd(12, 'A');
  const rev = (vtpm._revCount = (vtpm._revCount || 0) + 1);
  const hexTag = `${(0xA0 + (rev % 80)).toString(16).toUpperCase()}${vmIdRaw.slice(0, 6)}`;
  const thumb = `${hexTag}E9638F592D603684F60CC3514A2288CF5`.slice(0, 40);
  vtpm.kpConfigured = true;
  vtpm.hasPreviousKey = true;
  vtpm.boundHost = t('当前宿主机 (Saniye)');
  vtpm.signingThumbprint = thumb;
  vtpm.authorizedHosts = [
    {
      id: 'local',
      name: 'Saniye',
      thumbprint: thumb,
      isLocal: true
    }
  ];
  if (!vtpm.guestStateFile) {
    vtpm.guestStateFile = `C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\${vm?.name || 'VM'}\\Virtual Machines\\${String(vm.id || 'vm').toUpperCase()}.vmgs`;
  }
}

export function ensureVtpmHostKeyForVm(state, vm, initialByVm) {
  const vtpm = ensureVtpmForVm(state, vm, initialByVm);
  if (!vtpm.kpConfigured) {
    bindVtpmToCurrentHost(vtpm, vm);
  }
  return vtpm;
}

function restoreVtpmPreviousKey(vtpm) {
  if (!vtpm.hasPreviousKey) return false;
  const current = {
    kpConfigured: Boolean(vtpm.kpConfigured),
    boundHost: String(vtpm.boundHost || ''),
    authorizedHosts: structuredClone(vtpm.authorizedHosts || []),
    signingThumbprint: String(vtpm.signingThumbprint || '')
  };
  if (vtpm._prevKeySnapshot) {
    Object.assign(vtpm, structuredClone(vtpm._prevKeySnapshot));
    vtpm._prevKeySnapshot = current;
  } else {
    vtpm._prevKeySnapshot = current;
    const prevThumb = `74C8F1A0${String(vtpm.signingThumbprint || '92D603684F60CC3514A2288CF5').slice(8)}`.slice(0, 40);
    vtpm.signingThumbprint = prevThumb;
    if (Array.isArray(vtpm.authorizedHosts) && vtpm.authorizedHosts[0]) {
      vtpm.authorizedHosts[0].thumbprint = prevThumb;
    }
  }
  vtpm.hasPreviousKey = true;
  return true;
}

function parseGuardianHostName(certPath) {
  const base = String(certPath || '')
    .trim()
    .split(/[\\/]/)
    .pop()
    ?.replace(/\.(xml|cer|crt|pfx|pem|der|hgs)$/i, '')
    .replace(/-?Guardian$/i, '')
    .trim();
  return base || '';
}

function buildThumbprintForSeed(seedText) {
  let acc = 0x5A3C91F2;
  for (let i = 0; i < seedText.length; i += 1) {
    acc = ((acc * 131) ^ seedText.charCodeAt(i)) >>> 0;
  }
  return `${acc.toString(16).toUpperCase().padStart(8, '0')}B7C50129A88F3C10E4B792D18C650412`.slice(0, 40);
}

function buildVtpmGuardianCertXml(vtpm) {
  const hostName = 'Saniye';
  const thumb = String(vtpm?.signingThumbprint || buildThumbprintForSeed(hostName));
  return [
    '<?xml version="1.0" encoding="utf-8"?>',
    `<Guardian Name="${escapeDeviceHtml(hostName)}" SigningThumbprint="${escapeDeviceHtml(thumb)}" ExportedAt="${new Date().toISOString()}" />`,
    ''
  ].join('\n');
}

function parseGuardianCertPayload(input) {
  if (input && typeof input === 'object') {
    const fileName = String(input.fileName || input.name || '');
    const content = String(input.content || '');
    const attrNameMatch = content.match(/\b(?:HostName|Name)\s*=\s*["']([^"']+)["']/i);
    const elemNameMatch = content.match(/<(?:HostName|Name)\b[^>]*>([^<]+)<\/(?:HostName|Name)>/i);
    const thumbMatch = content.match(/\b(?:SigningThumbprint|Thumbprint)\s*=\s*["']([A-Fa-f0-9]{16,64})["']/i);
    const hostName = (attrNameMatch?.[1] || elemNameMatch?.[1] || '').trim() || parseGuardianHostName(fileName);
    return { hostName, thumbprint: thumbMatch?.[1]?.toUpperCase() || '' };
  }
  return { hostName: parseGuardianHostName(input), thumbprint: '' };
}

function getSameOriginPickerWindow() {
  if (typeof window === 'undefined') return null;
  try {
    if (window.top && window.top.location?.origin === window.location?.origin) {
      return window.top;
    }
  } catch {
    // Ignore cross-origin frame access errors and use current window
  }
  return window;
}

async function saveVtpmGuardianCertFile(suggestedName, content) {
  const pickerWin = getSameOriginPickerWindow();
  if (pickerWin && typeof pickerWin.showSaveFilePicker === 'function') {
    try {
      const handle = await pickerWin.showSaveFilePicker({
        suggestedName,
        types: [
          {
            description: t('宿主机证书文件'),
            accept: {
              'text/xml': ['.xml'],
              'application/x-x509-ca-cert': ['.cer', '.crt']
            }
          }
        ]
      });
      const writable = await handle.createWritable();
      await writable.write(content);
      await writable.close();
      return { ok: true, fileName: handle.name || suggestedName };
    } catch (err) {
      if (err?.name === 'AbortError') return { ok: false, cancelled: true };
    }
  }
  if (typeof document !== 'undefined' && typeof URL !== 'undefined' && typeof URL.createObjectURL === 'function' && typeof Blob !== 'undefined') {
    const blob = new Blob([content], { type: 'application/xml;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = suggestedName;
    link.style.display = 'none';
    document.body?.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    return { ok: true, fileName: suggestedName };
  }
  return { ok: true, fileName: suggestedName };
}

function arrayBufferToBase64(buf) {
  const bytes = new Uint8Array(buf || 0);
  let binary = '';
  const chunkSize = 0x8000;
  for (let i = 0; i < bytes.length; i += chunkSize) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunkSize));
  }
  return typeof btoa === 'function' ? btoa(binary) : '';
}

async function readPickedCertFile(file, fallbackName = '') {
  const fileName = String(file?.name || fallbackName || '');
  const isXml = /\.xml$/i.test(fileName);
  const isPfx = /\.pfx$/i.test(fileName);
  const isStandaloneCert = /\.(?:cer|crt)$/i.test(fileName);
  if (!isXml && typeof file?.arrayBuffer === 'function') {
    const buffer = await file.arrayBuffer().catch(() => null);
    return {
      fileName,
      isBinary: true,
      isPfx,
      isStandaloneCert,
      content: '',
      binaryBase64: buffer ? arrayBufferToBase64(buffer) : '',
      byteLength: buffer ? buffer.byteLength : 0
    };
  }
  const content = typeof file?.text === 'function' ? await file.text().catch(() => '') : '';
  return { fileName, isBinary: !isXml, isPfx, isStandaloneCert, content };
}

function pickCertViaInputElement(accept = '.xml,.cer,.crt,.pfx') {
  if (typeof document === 'undefined' || typeof document.createElement !== 'function') {
    return Promise.resolve(null);
  }
  return new Promise((resolve) => {
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = accept;
    input.style.display = 'none';
    let settled = false;
    const finish = (val) => {
      if (settled) return;
      settled = true;
      input.remove();
      resolve(val);
    };
    input.addEventListener('change', async () => {
      const file = input.files?.[0];
      if (!file) {
        finish(null);
        return;
      }
      finish(await readPickedCertFile(file));
    });
    input.addEventListener('cancel', () => finish(null));
    document.body?.appendChild(input);
    input.click();
  });
}

async function openVtpmGuardianCertFile({ xmlOnly = false } = {}) {
  const pickerWin = getSameOriginPickerWindow();
  if (pickerWin && typeof pickerWin.showOpenFilePicker === 'function') {
    try {
      const acceptMap = xmlOnly
        ? { 'text/xml': ['.xml'] }
        : {
            'text/xml': ['.xml'],
            'application/x-x509-ca-cert': ['.cer', '.crt'],
            'application/x-pkcs12': ['.pfx']
          };
      const [handle] = await pickerWin.showOpenFilePicker({
        multiple: false,
        types: [
          {
            description: xmlOnly ? t('宿主机 XML 证书文件') : t('宿主机证书文件'),
            accept: acceptMap
          }
        ]
      });
      if (!handle) return null;
      const file = await handle.getFile();
      return readPickedCertFile(file, handle.name);
    } catch (err) {
      if (err?.name === 'AbortError') return null;
    }
  }
  return pickCertViaInputElement(xmlOnly ? '.xml' : '.xml,.cer,.crt,.pfx');
}

/**
 * @param {HTMLElement} host
 * @param {{id?: string, title?: string, bodyHtml?: string, primaryLabel?: string, cancelLabel?: string, focusSelector?: string, readResult?: (root: HTMLElement) => boolean | string}} [options]
 */
function openVtpmWinUiDialog(host, {
  id = 'vtpmCertModalBackdrop',
  title = '',
  bodyHtml = '',
  primaryLabel = t('继续'),
  cancelLabel = t('取消'),
  focusSelector = '',
  readResult = () => true
} = {}) {
  if (typeof document === 'undefined' || !document.body) {
    return Promise.resolve({ confirmed: false, value: null });
  }
  document.getElementById(id)?.remove();
  return new Promise((resolve) => {
    const backdrop = document.createElement('div');
    backdrop.id = id;
    backdrop.className = 'vm-delete-backdrop vtpm-cert-backdrop';
    backdrop.setAttribute('data-theme', getActiveThemeAttr(host));
    backdrop.setAttribute('role', 'dialog');
    backdrop.setAttribute('aria-modal', 'true');
    backdrop.innerHTML = `
      <div class="vm-delete-dialog vtpm-cert-dialog">
        <div class="vm-delete-body">
          <div class="vm-delete-title">${escapeDeviceHtml(title)}</div>
          ${bodyHtml}
        </div>
        <div class="vm-delete-footer">
          <button class="winui-btn" type="button" data-vtpm-modal-cancel>${escapeDeviceHtml(cancelLabel)}</button>
          <button class="winui-btn accent" type="button" data-vtpm-modal-confirm>${escapeDeviceHtml(primaryLabel)}</button>
        </div>
      </div>
    `;
    let settled = false;
    const close = (confirmed) => {
      if (settled) return;
      settled = true;
      const value = confirmed ? readResult(backdrop) : null;
      document.removeEventListener('keydown', onKeyDown, true);
      backdrop.remove();
      resolve({ confirmed, value });
    };
    const onKeyDown = (e) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        close(false);
      } else if (e.key === 'Enter' && e.target?.tagName === 'INPUT') {
        e.preventDefault();
        close(true);
      }
    };
    backdrop.querySelector('[data-vtpm-modal-cancel]')?.addEventListener('click', () => close(false));
    backdrop.querySelector('[data-vtpm-modal-confirm]')?.addEventListener('click', () => close(true));
    document.addEventListener('keydown', onKeyDown, true);
    document.body.appendChild(backdrop);
    if (focusSelector) {
      /** @type {HTMLElement | null} */
      const el = backdrop.querySelector(focusSelector);
      el?.focus?.();
    }
  });
}

function promptVtpmPfxPasswordDialog(host) {
  return openVtpmWinUiDialog(host, {
    id: 'vtpmPfxPasswordBackdrop',
    title: t('读取宿主机证书'),
    bodyHtml: `
      <label class="vm-delete-desc" for="vtpmPfxPasswordInput" style="color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(t('证书密码（无密码时留空）'))}</label>
      <input type="password" class="winui-textbox" id="vtpmPfxPasswordInput" autocomplete="off" />
    `,
    primaryLabel: t('继续'),
    cancelLabel: t('取消'),
    focusSelector: '#vtpmPfxPasswordInput',
    readResult: (el) => String((/** @type {HTMLInputElement | null} */ (el.querySelector('#vtpmPfxPasswordInput')))?.value ?? '')
  });
}

function promptVtpmVerifyMetadataDialog(host, message) {
  return openVtpmWinUiDialog(host, {
    id: 'vtpmVerifyMetadataBackdrop',
    title: t('核对宿主机证书'),
    bodyHtml: `<div class="vm-delete-desc" style="white-space:pre-wrap;">${escapeDeviceHtml(message || t('授权此宿主机需要补充 Guardian XML 以核对证书对'))}</div>`,
    primaryLabel: t('选择宿主机 XML'),
    cancelLabel: t('取消')
  });
}

function isGuardianMetadataRequiredError(err) {
  const code = String(err?.diagnosticCode ?? err?.DiagnosticCode ?? err?.code ?? err?.errorCode ?? '');
  if (code === 'GuardianMetadataRequired') return true;
  const msg = String(err?.message ?? err?.error ?? '');
  return /GuardianMetadataRequired|Guardian\s*XML|补充.*XML|metadata.*xml/i.test(msg);
}

function grantHostCertificateToVtpm(vtpm, certInput) {
  if (!vtpm.kpConfigured) return { ok: false, reason: t('请先启用 vTPM 或签发当前宿主机密钥') };
  const { hostName, thumbprint } = parseGuardianCertPayload(certInput);
  if (!hostName) return { ok: false, reason: t('请选择有效的证书文件') };
  const exists = (vtpm.authorizedHosts || []).some(
    (item) => item.name.toLowerCase() === hostName.toLowerCase() || (item.isLocal && hostName.toLowerCase() === 'saniye')
  );
  if (exists) return { ok: false, reason: tf('“{0}”宿主机的证书已在授权列表中', hostName) };
  snapshotVtpmKey(vtpm);
  vtpm.authorizedHosts.push({
    id: `host-${hostName.toLowerCase().replace(/[^a-z0-9\u4e00-\u9fa5_-]/g, '-')}-${vtpm.authorizedHosts.length + 1}`,
    name: hostName,
    thumbprint: thumbprint || buildThumbprintForSeed(hostName),
    isLocal: false
  });
  return { ok: true, hostName };
}

function revokeHostFromVtpm(vtpm, hostId) {
  const idx = (vtpm.authorizedHosts || []).findIndex((item) => item.id === hostId && !item.isLocal && !item.isOwner);
  if (idx < 0) return null;
  snapshotVtpmKey(vtpm);
  const [removed] = vtpm.authorizedHosts.splice(idx, 1);
  return removed;
}

function buildVtpmInfobarHtml({
  isGen1,
  isRunning,
  isShielded,
  kpMissing,
  isSettingsView = false,
  settingsTab = 'keys'
}) {
  if (isGen1) {
    if (isSettingsView && settingsTab === 'policy') {
      return renderStorageInlineBannerHtml({
        severity: 'info',
        text: t('仅第 2 代虚拟机支持 vTPM 策略')
      });
    }
    return '';
  }
  if (kpMissing && !isSettingsView) {
    return renderStorageInlineBannerHtml({
      severity: 'warning',
      text: t('虚拟机可能从其他宿主机拷贝而来，需重新绑定后才可启动'),
      actionHtml: `<button class="winui-btn st-pinspect-fix-btn" id="vtpmRebindHostBtn" type="button" ${isRunning ? `disabled title="${escapeDeviceHtml(t('需要先关闭虚拟机'))}"` : ''}>${t('重新绑定当前宿主机')}</button>`
    });
  }
  if (isShielded && (!isSettingsView || settingsTab === 'policy')) {
    return renderStorageInlineBannerHtml({
      severity: 'warning',
      text: isSettingsView
        ? t('如需修改请先前往“高级 → 安全”关闭受防护模式，密钥修复不受影响')
        : t('如需关闭请先前往“高级 → 安全”关闭受防护模式')
    });
  }
  return '';
}

export function renderVtpmWorkbench(host, ctx) {
  const {
    state,
    vm,
    INITIAL_VTPM_BY_VM = {},
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml = (title) => `<span>${escapeDeviceHtml(title)}</span>`,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    setPageTabsTrailingAction
  } = ctx;

  setPageTabsTrailingAction?.('', null);

  if (state.vtpmLastVmId !== vm.id) {
    state.vtpmLastVmId = vm.id;
    state.vtpmConfirmDisable = false;
    state.vtpmMode = 'main';
    state.vtpmSettingsTab = 'keys';
  }
  if (state.vtpmMode !== 'settings') state.vtpmMode = 'main';
  if (state.vtpmSettingsTab !== 'policy') state.vtpmSettingsTab = 'keys';

  const vtpm = ctx.isLive && INITIAL_VTPM_BY_VM?.[vm.id]
    ? ((state.vtpmByVm ||= {})[vm.id] = structuredClone(INITIAL_VTPM_BY_VM[vm.id]))
    : ensureVtpmForVm(state, vm, INITIAL_VTPM_BY_VM);
  const isLiveVtpm = Boolean(ctx.isLive && ctx.serverAdapter);
  const vmDetail = ctx.vmDetail ?? (vm?.id ? (ctx.getVmDetail?.(vm.id) ?? ctx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null);
  const rawLiveVtpm = ctx.isLive ? (vmDetail?.vtpm || null) : null;
  const rawLiveHosts = Array.isArray(rawLiveVtpm?.AuthorizedHosts ?? rawLiveVtpm?.authorizedHosts)
    ? (rawLiveVtpm.AuthorizedHosts ?? rawLiveVtpm.authorizedHosts)
    : null;
  const liveGuardianName = String(
    vtpm.localGuardianName || rawLiveVtpm?.LocalGuardianName || rawLiveVtpm?.localGuardianName || ''
  ).trim();
  const keyReadError = String(
    vtpm.keyReadError ?? rawLiveVtpm?.KeyReadError ?? rawLiveVtpm?.keyReadError ?? ''
  ).trim() || null;
  const hasLocalKey = typeof vtpm.hasLocalKey === 'boolean'
    ? vtpm.hasLocalKey
    : typeof (rawLiveVtpm?.HasLocalKey ?? rawLiveVtpm?.hasLocalKey) === 'boolean'
      ? Boolean(rawLiveVtpm?.HasLocalKey ?? rawLiveVtpm?.hasLocalKey)
      : Boolean(vtpm.kpConfigured);
  const localSigningThumbprint = String(
    vtpm.signingThumbprint || rawLiveVtpm?.LocalSigningThumbprint || rawLiveVtpm?.localSigningThumbprint || ''
  ).trim();
  const guestStateFileReal = String(
    rawLiveVtpm
      ? (rawLiveVtpm.GuestStateFile ?? rawLiveVtpm.guestStateFile ?? '')
      : (vtpm.guestStateFile || '')
  ).trim();
  const guestStateDesc = String(
    vtpm.guestStateDescription ?? rawLiveVtpm?.GuestStateDescription ?? rawLiveVtpm?.guestStateDescription ?? ''
  ).trim();
  const adv = state.advSettings;
  const isGen1 = vm?.generation === 1 || vm?.gen === 1;
  const isRunning = !isVmPoweredOff(vm);
  const isBusy = Boolean(state.vtpmBusy);
  const isShielded = !isGen1 && Boolean(adv.shielding);
  const isTpmEnabled = !isGen1 && Boolean(adv.tpmEnabled);
  const isEncryptEnabled = !isGen1 && Boolean(adv.encryptState);
  const tpmCond = getVmFieldCondition(vm, vmDetail, 'Security.Tpm', () => ({
    canModify: !isGen1 && !isRunning && !isShielded,
    isHardUnsupported: isGen1,
    reason: isGen1
      ? t('仅第 2 代虚拟机支持 vTPM')
      : isRunning
        ? t('关闭虚拟机后可修改')
        : isShielded
          ? t('已由受防护模式锁定开启')
          : ''
  }));
  const canToggleTpm = tpmCond.canModify && !isBusy;
  const kpMissingWhenEnabled = isTpmEnabled && !hasLocalKey;
  const authorizedHosts = isGen1
    ? []
    : (vtpm.authorizedHosts || []).map((entry, idx) => {
        const rawH = rawLiveHosts?.[idx] || null;
        const isOwner = Boolean(entry.isOwner ?? rawH?.IsOwner ?? rawH?.isOwner);
        const signingThumb = entry.signingThumbprint || rawH?.SigningThumbprint || rawH?.signingThumbprint || entry.thumbprint || '';
        const encThumb = entry.encryptionThumbprint || rawH?.EncryptionThumbprint || rawH?.encryptionThumbprint || entry.thumbprint || '';
        return {
          ...entry,
          isOwner,
          signingThumbprint: signingThumb,
          encryptionThumbprint: encThumb
        };
      });
  const busyBarHtml = isBusy
    ? '<div class="vtpm-busy-bar" role="progressbar" aria-busy="true" style="height:2px;width:100%;overflow:hidden;border-radius:1px;background:rgba(255,255,255,0.08);"><div class="vtpm-busy-bar-fill" style="height:100%;width:40%;background:var(--VmAccentBrush);"></div></div>'
    : '';
  const bindSwitchKeyboard = (el, handler) => {
    if (!el) return;
    el.addEventListener('keydown', (e) => {
      if (e.key === ' ' || e.key === 'Enter') {
        e.preventDefault();
        handler(e);
      }
    });
  };
  const readNullablePolicy = (advKey, pascalKey, camelKey) => {
    if (ctx.isLive && rawLiveVtpm) {
      const hasPascal = Object.prototype.hasOwnProperty.call(rawLiveVtpm, pascalKey);
      const hasCamel = Object.prototype.hasOwnProperty.call(rawLiveVtpm, camelKey);
      if (hasPascal || hasCamel) {
        const rawVal = hasPascal ? rawLiveVtpm[pascalKey] : rawLiveVtpm[camelKey];
        if (rawVal === null || rawVal === undefined) return null;
        return Boolean(rawVal);
      }
    }
    const v = adv?.[advKey];
    if (v === null) return null;
    return Boolean(v);
  };
  const rerender = () => {
    renderVtpmWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };
  const runVtpmBusy = async (task) => {
    if (state.vtpmBusy) return;
    state.vtpmBusy = true;
    rerender();
    try {
      await task();
    } finally {
      state.vtpmBusy = false;
      rerender();
    }
  };

  // =========================================================================
  // View 2: vTPM 设置子页（密钥操作 + WMI 隐藏安全与迁移策略，与高级页无重复）
  // =========================================================================
  if (state.vtpmMode === 'settings') {
    const canModifyCommon = !isGen1 && !isRunning && !isShielded && !isBusy;
    const canModifyTpmPolicies = canModifyCommon && isTpmEnabled;
    const manageKeysCond = getVmFieldCondition(vm, vmDetail, 'Vtpm.ManageKeys', () => ({
      canModify: !isGen1 && !isRunning,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持') : isRunning ? t('关闭虚拟机后可修改') : ''
    }));
    const canResetKey = manageKeysCond.canModify && !isBusy;
    const canRestoreKey = canResetKey && Boolean(vtpm.hasPreviousKey);
    const canExportCert = !isGen1 && !isBusy;
    const canImportCert = canResetKey && Boolean(hasLocalKey);
    const lockReason = isGen1
      ? t('仅第 2 代虚拟机支持')
      : isRunning
        ? t('关闭虚拟机后可修改')
        : isShielded
          ? t('已由受防护模式锁定')
          : '';
    const bindHostTpmVal = readNullablePolicy('bindHostTpm', 'BindToHostTpm', 'bindToHostTpm');
    const vbsOptOutVal = readNullablePolicy('vbsOptOut', 'VirtualizationBasedSecurityOptOut', 'virtualizationBasedSecurityOptOut');
    const migratableDisabledVal = readNullablePolicy('migratableDisabled', 'MigrationDisabled', 'migrationDisabled');
    const unknownPolicyTip = t('当前宿主机未提供可识别的策略值');
    const policyStateByKey = new Map();
    const policyCardsHtml = renderSchemaToggleCardsHtml('vm.vtpm.policies', {
      t,
      renderSettingLabelHtml,
      resolveItem(item, { title }) {
        let rawValue = null;
        let checked = false;
        let fallbackReason = '';
        let cond = null;

        if (item.id === 'bindToHostTpm') {
          rawValue = bindHostTpmVal;
          fallbackReason = lockReason || (bindHostTpmVal === null ? unknownPolicyTip : t('需先开启 vTPM 后才可修改'));
          cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: bindHostTpmVal !== null,
            canModify: canModifyTpmPolicies && bindHostTpmVal !== null,
            isHardUnsupported: isGen1 || bindHostTpmVal === null,
            reason: fallbackReason
          }));
          checked = isTpmEnabled && bindHostTpmVal === true;
        } else if (item.id === 'vbsOptOut') {
          rawValue = vbsOptOutVal;
          fallbackReason = lockReason || (vbsOptOutVal === null ? unknownPolicyTip : '');
          cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: vbsOptOutVal !== null,
            canModify: canModifyCommon && vbsOptOutVal !== null,
            isHardUnsupported: isGen1 || vbsOptOutVal === null,
            reason: fallbackReason
          }));
          checked = !isGen1 && vbsOptOutVal === true;
        } else if (item.id === 'migrationDisabled') {
          rawValue = migratableDisabledVal;
          fallbackReason = lockReason || (migratableDisabledVal === null ? unknownPolicyTip : '');
          cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: migratableDisabledVal !== null,
            canModify: canModifyCommon && migratableDisabledVal !== null,
            isHardUnsupported: isGen1 || migratableDisabledVal === null,
            reason: fallbackReason
          }));
          checked = !isGen1 && migratableDisabledVal === true;
        } else {
          return { visible: false };
        }

        const enabled = cond.canModify && !isBusy;
        const disabledTip = (cond.source === 'server' && cond.reason) ? cond.reason : fallbackReason;
        policyStateByKey.set(item.wowSettingKey, { rawValue, enabled });

        return {
          checked,
          cond,
          busy: isBusy,
          locked: !enabled,
          fallbackReason: disabledTip,
          showReasonWhenBusy: true,
          lockedSwitchClass: 'disabled',
          switchDisabledAttr: `aria-disabled="${!enabled}"`,
          customAttrHtml: [
            'data-custom-switch="true"',
            rawValue === null ? 'data-nullable-state="null"' : '',
            'role="switch"',
            `tabindex="${enabled ? '0' : '-1'}"`,
            `aria-checked="${rawValue === null ? 'mixed' : Boolean(checked)}"`,
            `title="${escapeDeviceHtml(enabled ? tf('切换{0}', title) : disabledTip)}"`
          ]
            .filter(Boolean)
            .join(' ')
        };
      }
    });

    const unboundLocalStripHtml =
      !isGen1 && !hasLocalKey && !keyReadError && localSigningThumbprint
        ? `
          <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;padding:7px 10px;border-radius:6px;background:var(--SubtleFillColorTertiaryBrush);">
            <div style="display:flex;align-items:center;gap:8px;min-width:0;">
              <span style="font-size:12.5px;color:var(--TextFillColorPrimaryBrush);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeDeviceHtml(liveGuardianName || t('当前宿主机'))}</span>
              <span class="nic-head-badge">${t('当前宿主机')}</span>
            </div>
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              <span style="font-family:Consolas,monospace;font-size:11.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(tf('尚未绑定  {0}', localSigningThumbprint.slice(0, 12)))}</span>
            </div>
          </div>
        `
        : '';
    const keyReadErrorHtml =
      !isGen1 && keyReadError
        ? `<div class="vtpm-key-read-error" style="font-size:12px;color:var(--SystemFillColorCautionBrush, #FCE100);line-height:1.45;">${escapeDeviceHtml(keyReadError)}</div>`
        : '';
    const hostStripItemsHtml = authorizedHosts
      .map((entry) => {
        const revokeDisabled = !canImportCert || Boolean(entry.isOwner);
        const hostDisplayName = entry.isLocal && liveGuardianName ? liveGuardianName : entry.name;
        return `
          <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;padding:7px 10px;border-radius:6px;background:var(--SubtleFillColorTertiaryBrush);">
            <div style="display:flex;align-items:center;gap:8px;min-width:0;">
              <span style="font-size:12.5px;color:var(--TextFillColorPrimaryBrush);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeDeviceHtml(hostDisplayName)}</span>
              <span class="nic-head-badge">${entry.isLocal ? t('当前宿主机') : t('已授权')}</span>
            </div>
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              <span style="font-family:Consolas,monospace;font-size:11.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(String(entry.signingThumbprint || entry.thumbprint || '').slice(0, 12))}</span>
              ${
                entry.isLocal
                  ? ''
                  : `<button class="winui-btn vtpm-host-remove-btn" data-vtpm-revoke-host="${escapeDeviceHtml(entry.id)}" type="button" ${revokeDisabled ? 'disabled' : ''}>${t('移除')}</button>`
              }
            </div>
          </div>
        `;
      })
      .join('');
    const authorizedListHtml =
      !isGen1 && (unboundLocalStripHtml || hostStripItemsHtml || keyReadErrorHtml)
        ? `
          <div style="display:flex;flex-direction:column;gap:6px;margin-top:2px;">
            ${unboundLocalStripHtml}
            ${hostStripItemsHtml}
            ${keyReadErrorHtml}
          </div>
        `
        : '';

    const settingsTab = state.vtpmSettingsTab === 'policy' ? 'policy' : 'keys';
    const lockBannerHtml = buildVtpmInfobarHtml({
      isGen1,
      isRunning,
      isShielded,
      kpMissing: false,
      isSettingsView: true,
      settingsTab
    });
    const settingsTabsHtml = renderPivotTrackHtml(
      `
        <button
          class="st-pivot-btn ${settingsTab === 'keys' ? 'active' : ''}"
          data-vtpm-settings-tab="keys"
          type="button"
          role="tab"
          aria-selected="${settingsTab === 'keys'}"
        >
          <span class="fi" style="font-size:15px;">&#xE72E;</span>
          <span>${t('密钥')}</span>
        </button>
        <button
          class="st-pivot-btn ${settingsTab === 'policy' ? 'active' : ''}"
          data-vtpm-settings-tab="policy"
          type="button"
          role="tab"
          aria-selected="${settingsTab === 'policy'}"
        >
          <span class="fi" style="font-size:15px;">&#xE713;</span>
          <span>${t('策略')}</span>
        </button>
      `,
      `<button class="winui-btn" id="vtpmSettingsBackBtn" type="button">${t('返回')}</button>`,
      { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction: ctx.setPageTabsTrailingAction }
    );

    const resetKeyReason = isGen1 ? t('仅第 2 代虚拟机支持') : isRunning ? t('关闭虚拟机后可修改') : '';
    const restoreKeyReason = resetKeyReason || (!vtpm.hasPreviousKey ? t('本次会话暂无可还原的历史密钥') : '');
    const authCardDimmed = isGen1 || isRunning;
    const authCardReason = isGen1 ? t('仅第 2 代虚拟机支持') : isRunning ? t('需要先关闭虚拟机') : '';

    const settingsBodyHtml =
      settingsTab === 'keys'
        ? `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-1row span-2 ${canResetKey ? '' : 'is-disabled'}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  t('重新签发'),
                  t('使用当前宿主机证书重新生成 vTPM 解锁密钥，适用于从其他宿主机迁移后无法开机时修复。若系统内启用了 BitLocker，下次开机需要输入恢复密钥。'),
                  canResetKey ? '' : resetKeyReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <button class="winui-btn" id="vtpmResetLocalKeyBtn" type="button" ${canResetKey ? '' : 'disabled'}>${t('签发')}</button>
              </div>
            </div>

            <div class="isa-card uniform-1row span-2 ${canRestoreKey ? '' : 'is-disabled'}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  t('撤销上次修改'),
                  t('恢复到上一次修改或重签之前还能正常启动的解锁密钥'),
                  canRestoreKey ? '' : restoreKeyReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <button class="winui-btn" id="vtpmRestoreKeyBtn" type="button" ${canRestoreKey ? '' : 'disabled'}>${t('还原')}</button>
              </div>
            </div>

            <div class="isa-card uniform-1row span-2 ${authCardDimmed ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  t('授权其他宿主机启动'),
                  t('导出当前宿主机证书供其他宿主机导入，或选择其他宿主机导出的证书文件以允许其直接启动此虚拟机'),
                  authCardReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                  <button class="winui-btn" id="vtpmExportCertBtn" type="button" ${canExportCert ? '' : 'disabled'}>${t('导出宿主机证书')}</button>
                  <button class="winui-btn" id="vtpmImportCertBtn" type="button" ${canImportCert ? '' : 'disabled'}>${t('添加授权')}</button>
                </div>
              </div>
              ${authorizedListHtml}
            </div>
          </div>
        `
        : `
          <div class="isa-grid-2x2">
            ${policyCardsHtml}
          </div>
        `;

    host.innerHTML = `
      <div class="dev-stack">
        ${busyBarHtml}
        ${settingsTabsHtml}
        ${settingsBodyHtml}
        ${lockBannerHtml}
      </div>
    `;

    host.querySelectorAll('[data-vtpm-settings-tab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextTab = btn.getAttribute('data-vtpm-settings-tab');
        if (!nextTab || nextTab === state.vtpmSettingsTab) return;
        state.vtpmSettingsTab = nextTab;
        rerender();
      });
    });

    host.querySelector('#vtpmResetLocalKeyBtn')?.addEventListener('click', async () => {
      if (!canResetKey || state.vtpmBusy) return;
      if (isLiveVtpm) {
        await runVtpmBusy(async () => {
          try {
            await ctx.serverAdapter.reissueVtpmKey(vm.id);
            await ctx.refreshVm?.(vm.id);
            showNotice?.(t('已应用'));
          } catch (err) {
            showNotice?.(err?.message || t('重新签发 vTPM 密钥失败'), 'error');
          }
        });
        return;
      }
      bindVtpmToCurrentHost(vtpm, vm);
      rerender();
      showNotice?.(t('已应用'));
    });

    host.querySelector('#vtpmRestoreKeyBtn')?.addEventListener('click', async () => {
      if (!canRestoreKey || state.vtpmBusy) return;
      if (isLiveVtpm) {
        await runVtpmBusy(async () => {
          try {
            await ctx.serverAdapter.restoreVtpmKey(vm.id);
            await ctx.refreshVm?.(vm.id);
            showNotice?.(t('已应用'));
          } catch (err) {
            showNotice?.(err?.message || t('恢复先前密钥失败'), 'error');
          }
        });
        return;
      }
      if (restoreVtpmPreviousKey(vtpm)) {
        rerender();
        showNotice?.(t('已应用'));
      }
    });

    host.querySelector('#vtpmExportCertBtn')?.addEventListener('click', async () => {
      if (!canExportCert) return;
      if (isLiveVtpm) {
        try {
          const exported = await ctx.serverAdapter.exportVtpmGuardianCert(vm.id);
          const suggestedName = exported?.fileName || 'Guardian.xml';
          const saver = typeof ctx.saveVtpmCertFile === 'function' ? ctx.saveVtpmCertFile : saveVtpmGuardianCertFile;
          const result = await saver(suggestedName, exported?.xmlContent || '');
          if (result && !result.cancelled && result.ok) {
            showNotice?.(t('已应用'));
          }
        } catch (err) {
          showNotice?.(err?.message || t('导出宿主机证书失败'), 'error');
        }
        return;
      }
      const suggestedName = 'Saniye-Guardian.xml';
      const xmlText = buildVtpmGuardianCertXml(vtpm);
      const saver = typeof ctx.saveVtpmCertFile === 'function' ? ctx.saveVtpmCertFile : saveVtpmGuardianCertFile;
      const result = await saver(suggestedName, xmlText);
      if (!result || result.cancelled || !result.ok) return;
      showNotice?.(t('已应用'));
    });

    host.querySelector('#vtpmImportCertBtn')?.addEventListener('click', async () => {
      if (!canImportCert || state.vtpmBusy) return;
      let picked = null;
      if (typeof ctx.pickVtpmCertFile === 'function') {
        picked = await ctx.pickVtpmCertFile();
      } else if (isLiveVtpm && typeof ctx.openHostFsPicker === 'function') {
        const hostPath = await ctx.openHostFsPicker({
          title: t('选择宿主机证书文件'),
          mode: 'file',
          ext: '.xml,.cer,.crt,.pfx'
        });
        if (hostPath) picked = { hostPath, fileName: formatStorageFileName(hostPath, hostPath) };
      } else {
        picked = await openVtpmGuardianCertFile();
      }
      if (!picked) return;
      const pickedName = String(picked.hostPath || picked.fileName || picked.name || '');
      const isPfx = /\.pfx$/i.test(pickedName);
      const isStandaloneCert = /\.(?:cer|crt)$/i.test(pickedName);

      let password = null;
      if (isPfx) {
        const pwdRes = await promptVtpmPfxPasswordDialog(host);
        if (!pwdRes.confirmed) return;
        password = pwdRes.value ?? '';
      }

      if (isLiveVtpm) {
        if (!picked.hostPath && (isPfx || isStandaloneCert || picked.isBinary)) {
          showNotice?.(t('二进制证书（.pfx / .cer / .crt）请通过宿主机文件浏览器选择宿主机路径后导入'), 'error');
          return;
        }
        const buildPayload = (metadataPath = null) => {
          const base = picked.hostPath
            ? { hostPath: picked.hostPath }
            : { xmlContent: String(picked.xmlContent ?? picked.content ?? '') };
          if (password !== null) base.password = password;
          if (metadataPath) base.metadataPath = metadataPath;
          return base;
        };
        await runVtpmBusy(async () => {
          try {
            await ctx.serverAdapter.grantVtpmHost(vm.id, buildPayload());
            await ctx.refreshVm?.(vm.id);
            showNotice?.(t('已应用'));
          } catch (err) {
            if (isGuardianMetadataRequiredError(err) && picked.hostPath) {
              const verifyRes = await promptVtpmVerifyMetadataDialog(host, err?.message || '');
              if (!verifyRes.confirmed) return;
              let metaPath = null;
              if (typeof ctx.openHostFsPicker === 'function') {
                metaPath = await ctx.openHostFsPicker({
                  title: t('选择宿主机 XML'),
                  mode: 'file',
                  ext: '.xml',
                  initialPath: picked.hostPath
                });
              }
              if (!metaPath) {
                if (typeof ctx.openHostFsPicker !== 'function') {
                  showNotice?.(t('当前环境无法浏览宿主机 XML 元数据路径'), 'error');
                }
                return;
              }
              try {
                await ctx.serverAdapter.grantVtpmHost(vm.id, buildPayload(metaPath));
                await ctx.refreshVm?.(vm.id);
                showNotice?.(t('已应用'));
              } catch (retryErr) {
                showNotice?.(retryErr?.message || t('授权宿主机证书失败'), 'error');
              }
              return;
            }
            showNotice?.(err?.message || t('授权宿主机证书失败'), 'error');
          }
        });
        return;
      }

      let demoCertPayload = picked;
      if (isStandaloneCert) {
        const verifyRes = await promptVtpmVerifyMetadataDialog(host, t('授权此宿主机需要补充 Guardian XML 以核对证书对'));
        if (!verifyRes.confirmed) return;
        const metaPicked = typeof ctx.pickVtpmCertFile === 'function'
          ? await ctx.pickVtpmCertFile({ xmlOnly: true })
          : await openVtpmGuardianCertFile({ xmlOnly: true });
        if (!metaPicked) return;
        demoCertPayload = metaPicked.content ? metaPicked : picked;
      }
      const res = grantHostCertificateToVtpm(vtpm, demoCertPayload);
      if (!res.ok) {
        showNotice?.(res.reason, 'warning');
        return;
      }
      rerender();
      showNotice?.(t('已应用'));
    });

    host.querySelectorAll('[data-vtpm-revoke-host]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (!canImportCert || state.vtpmBusy) return;
        const targetId = btn.getAttribute('data-vtpm-revoke-host');
        if (isLiveVtpm) {
          const entry = authorizedHosts.find((item) => item.id === targetId && !item.isLocal && !item.isOwner);
          if (!entry) return;
          await runVtpmBusy(async () => {
            try {
              await ctx.serverAdapter.revokeVtpmHost(
                vm.id,
                entry.signingThumbprint || entry.thumbprint || '',
                entry.encryptionThumbprint || entry.thumbprint || ''
              );
              await ctx.refreshVm?.(vm.id);
              showNotice?.(t('已应用'));
            } catch (err) {
              showNotice?.(err?.message || t('撤销宿主机授权失败'), 'error');
            }
          });
          return;
        }
        const removed = revokeHostFromVtpm(vtpm, targetId);
        if (removed) {
          rerender();
          showNotice?.(t('已应用'));
        }
      });
    });

    host.querySelectorAll('[data-vtpm-policy-key]').forEach((sw) => {
      const handlePolicyToggle = async () => {
        if (state.vtpmBusy) return;
        const key = sw.getAttribute('data-vtpm-policy-key');
        const spec = policyStateByKey.get(key);
        if (!spec || !spec.enabled || spec.rawValue === null) return;
        const nextVal = !(spec.rawValue === true);
        if (isLiveVtpm) {
          const policyMap = {
            bindHostTpm: 'BindToHostTpm',
            vbsOptOut: 'VirtualizationBasedSecurityOptOut',
            migratableDisabled: 'DisableMigration'
          };
          const policyEnum = policyMap[key];
          if (!policyEnum) return;
          await runVtpmBusy(async () => {
            try {
              await ctx.serverAdapter.setVtpmPolicy(vm.id, policyEnum, nextVal);
              adv[key] = nextVal;
              await ctx.refreshVm?.(vm.id);
              showNotice?.(t('已应用'));
            } catch (err) {
              showNotice?.(err?.message || t('应用 vTPM 策略失败'), 'error');
            }
          });
          return;
        }
        adv[key] = nextVal;
        rerender();
        showNotice?.(t('已应用'));
      };
      sw.addEventListener('click', handlePolicyToggle);
      bindSwitchKeyboard(sw, handlePolicyToggle);
    });

    (document.getElementById('vtpmSettingsBackBtn') || host.querySelector('#vtpmSettingsBackBtn'))?.addEventListener('click', () => {
      state.vtpmMode = 'main';
      rerender();
    });

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: vTPM 主视图（精简状态卡 + 齿轮进设置页）
  // =========================================================================
  const subParts = [];
  if (isGen1) {
    subParts.push(t('第 1 代虚拟机不支持'));
  } else if (isTpmEnabled && vtpm.kpConfigured) {
    if (authorizedHosts.length > 1) {
      subParts.push(tf('已授权 {0} 个宿主机', authorizedHosts.length));
    }
  } else if (kpMissingWhenEnabled) {
    subParts.push(t('缺少当前宿主机密钥'));
  } else {
    subParts.push(t('未启用'));
  }
  const subtitleHtml = subParts.length
    ? `<div class="dev-b-sub ${kpMissingWhenEnabled ? 'is-caution' : ''}">${subParts
        .map((part) => `<span class="dev-b-sub-part">${escapeDeviceHtml(part)}</span>`)
        .join('')}</div>`
    : '';

  const inlineDisableConfirmHtml =
    state.vtpmConfirmDisable && canToggleTpm && isTpmEnabled
      ? `
        <div class="dev-inline-danger-box" data-stop-prop>
          <div class="dev-inline-danger-info">
            <span class="winui-floating-banner-badge is-warning" style="margin-top:1px;flex-shrink:0;">${ST_PARENT_BADGE_GLYPHS.warning}</span>
            <div class="dev-inline-danger-text">
              <div class="dev-inline-danger-title">${t('确认关闭 vTPM？')}</div>
              <div class="dev-inline-danger-path" style="white-space:normal;">${isEncryptEnabled
                  ? t('关闭将同时关闭“状态与迁移加密”，且系统内 BitLocker 可能要求恢复密钥')
                  : t('关闭后系统内依赖 vTPM 的 BitLocker 或安全解锁功能将受影响')}</div>
            </div>
          </div>
          <div class="dev-inline-danger-actions">
            <button class="winui-btn" id="vtpmDisableCancelBtn" type="button">${t('取消')}</button>
            <button class="winui-btn danger" id="vtpmDisableConfirmBtn" type="button">${t('确认关闭')}</button>
          </div>
        </div>
      `
      : '';

  const boundEntry = authorizedHosts.find((h) => h.isLocal) || authorizedHosts.find((h) => h.isOwner) || null;
  const rawBoundHost = String(vtpm.boundHost || '').trim();
  const legacyGuardianMatch = rawBoundHost.match(/^当前宿主\s*\(([^)]+)\)$/);
  const effectiveGuardian = liveGuardianName || legacyGuardianMatch?.[1]?.trim() || (boundEntry?.isLocal ? String(boundEntry.name || '').trim() : '');
  const formattedLocalHost = effectiveGuardian ? tf('{0}（当前宿主机）', effectiveGuardian) : t('当前宿主机');
  const boundHostText = isGen1
    ? t('不支持')
    : keyReadError
      ? keyReadError
      : boundEntry
        ? boundEntry.isLocal
          ? formattedLocalHost
          : boundEntry.name || formattedLocalHost
        : hasLocalKey
          ? formattedLocalHost
          : t('未绑定');
  const vmgsPath = !isGen1 && guestStateFileReal ? guestStateFileReal : '';
  const vmgsText = isGen1 ? t('不适用') : vmgsPath || guestStateDesc || t('未生成');

  const switchTooltip = !tpmCond.canModify && tpmCond.source === 'server' && tpmCond.reason
    ? tpmCond.reason
    : isGen1
    ? t('仅第 2 代虚拟机支持 vTPM')
    : isRunning
      ? t('关闭虚拟机后可修改')
      : isShielded
        ? t('已由受防护模式锁定开启')
        : isTpmEnabled
          ? t('关闭 vTPM')
          : t('启用 vTPM');

  host.innerHTML = `
    <div class="dev-stack">
      ${busyBarHtml}
      <div class="dev-b-card is-expanded">
        <div class="dev-b-head is-static">
          <div class="tc-head-icon-box ${isTpmEnabled ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
            <span class="fi fi-fluent">&#xEAD1;</span>
          </div>
          <div class="dev-b-identity">
            <div class="dev-b-title">vTPM</div>
            ${subtitleHtml}
          </div>
          <div class="dev-b-actions">
            <button
              class="round-icon-btn"
              id="vtpmOpenSettingsBtn"
              title="${t('配置 vTPM 密钥与高级安全设置')}"
              type="button"
            >
              <span class="fi" style="font-size:15px;">&#xE713;</span>
            </button>
            <div
              class="winui-switch ${isTpmEnabled ? 'on' : ''} ${canToggleTpm ? '' : 'disabled'}"
              id="vtpmEnableSwitch"
              data-custom-switch="true"
              role="switch"
              tabindex="${canToggleTpm ? '0' : '-1'}"
              aria-checked="${isTpmEnabled}"
              aria-disabled="${!canToggleTpm}"
              title="${escapeDeviceHtml(switchTooltip)}"
            >
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
        ${inlineDisableConfirmHtml}
        <div class="dev-b-body">
          <div class="dt-kv-grid is-title-first is-2col">
            ${renderTitleFirstKvItemHtml({
              title: t('绑定宿主机'),
              stateText: escapeDeviceHtml(boundHostText),
              copyVal: !isGen1 && vtpm.kpConfigured ? escapeDeviceHtml(vtpm.signingThumbprint) : '',
              wide: true
            })}
            ${renderTitleFirstKvItemHtml({
              title: t('状态文件'),
              stateText: escapeDeviceHtml(vmgsText),
              copyVal: vmgsPath ? escapeDeviceHtml(vmgsPath) : '',
              revealVal: vmgsPath ? escapeDeviceHtml(vmgsPath) : '',
              wide: true
            })}
          </div>
        </div>
      </div>

      ${buildVtpmInfobarHtml({
        isGen1,
        isRunning,
        isShielded,
        kpMissing: kpMissingWhenEnabled
      })}
    </div>
  `;

  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });

  host.querySelector('#vtpmOpenSettingsBtn')?.addEventListener('click', () => {
    state.vtpmConfirmDisable = false;
    state.vtpmMode = 'settings';
    state.vtpmSettingsTab = 'keys';
    rerender();
  });

  const vtpmEnableSwitchEl = host.querySelector('#vtpmEnableSwitch');
  const handleVtpmEnableToggle = async () => {
    if (!canToggleTpm || state.vtpmBusy) return;
    if (isTpmEnabled) {
      state.vtpmConfirmDisable = !state.vtpmConfirmDisable;
      rerender();
      return;
    }
    if (isLiveVtpm) {
      await runVtpmBusy(async () => {
        try {
          await ctx.serverAdapter.saveSecuritySetting(vm.id, 'tpmEnabled', true);
          adv.tpmEnabled = true;
          state.vtpmConfirmDisable = false;
          await ctx.refreshVm?.(vm.id);
          showNotice?.(t('已应用'));
        } catch (err) {
          showNotice?.(err?.message || t('启用 vTPM 失败'), 'error');
        }
      });
      return;
    }
    adv.tpmEnabled = true;
    ensureVtpmHostKeyForVm(state, vm, INITIAL_VTPM_BY_VM);
    state.vtpmConfirmDisable = false;
    rerender();
    showNotice?.(t('已应用'));
  };
  vtpmEnableSwitchEl?.addEventListener('click', handleVtpmEnableToggle);
  bindSwitchKeyboard(vtpmEnableSwitchEl, handleVtpmEnableToggle);

  host.querySelector('#vtpmDisableCancelBtn')?.addEventListener('click', () => {
    state.vtpmConfirmDisable = false;
    rerender();
  });

  host.querySelector('#vtpmDisableConfirmBtn')?.addEventListener('click', async () => {
    if (!canToggleTpm || state.vtpmBusy) return;
    if (isLiveVtpm) {
      await runVtpmBusy(async () => {
        try {
          await ctx.serverAdapter.saveSecuritySetting(vm.id, 'tpmEnabled', false);
          adv.tpmEnabled = false;
          adv.encryptState = false;
          adv.bindHostTpm = false;
          state.vtpmConfirmDisable = false;
          await ctx.refreshVm?.(vm.id);
          showNotice?.(t('已应用'));
        } catch (err) {
          showNotice?.(err?.message || t('关闭 vTPM 失败'), 'error');
        }
      });
      return;
    }
    adv.tpmEnabled = false;
    adv.encryptState = false;
    adv.bindHostTpm = false;
    state.vtpmConfirmDisable = false;
    rerender();
    showNotice?.(t('已应用'));
  });

  host.querySelector('#vtpmRebindHostBtn')?.addEventListener('click', async () => {
    if (isGen1 || isRunning || state.vtpmBusy) return;
    if (isLiveVtpm) {
      await runVtpmBusy(async () => {
        try {
          await ctx.serverAdapter.reissueVtpmKey(vm.id);
          await ctx.refreshVm?.(vm.id);
          showNotice?.(t('已应用'));
        } catch (err) {
          showNotice?.(err?.message || t('重新绑定宿主机失败'), 'error');
        }
      });
      return;
    }
    bindVtpmToCurrentHost(vtpm, vm);
    rerender();
    showNotice?.(t('已应用'));
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
