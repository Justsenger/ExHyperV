import { formatVmSummaryConfigText, normalizeStorageVhdMeta, parseStorageSizeGb, storageItemsToVmDisks } from '../ui-design-data.js';
import { t, tf, tk } from '../i18n.js';
import {
  ST_PARENT_BADGE_GLYPHS,
  escapeDeviceHtml,
  formatStorageFileName,
  getSteppedStopPos,
  getStopIndex,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml,
  renderStorageInlineBannerHtml,
  sortPickerByAvailability
} from './shared.js';

/* ============================================================================
 * Storage Workbench (Aligned 1:1 with GPU-PV Restrained WinUI 3 Vocabulary)
 * ============================================================================ */

function getStorageControllerTypes(generation, running, driveType) {
  if (generation !== 1) return ['SCSI'];
  if (driveType === 'DvdDrive') return ['IDE'];
  return running ? ['SCSI'] : ['IDE', 'SCSI'];
}

function getStorageControllerNumbers(controllerType) {
  const count = controllerType === 'IDE' ? 2 : 4;
  return Array.from({ length: count }, (_, i) => i);
}

export function getAvailableStorageLocations(controllerType, controllerNumber, items) {
  const limit = controllerType === 'IDE' ? 2 : 64;
  const used = new Set(
    (items || [])
      .filter((x) => x.controllerType === controllerType && Number(x.controllerNumber) === Number(controllerNumber))
      .map((x) => Number(x.controllerLocation))
  );
  const avail = [];
  for (let i = 0; i < limit; i++) {
    if (!used.has(i)) avail.push(i);
  }
  return avail;
}

export function cleanStorageMessage(text) {
  const comma = t('，');
  return String(text ?? '')
    .replace(/[\u003b\uff1b]/g, comma)
    .replace(/\u00b7/g, ' ');
}

function normalizeStorageVmId(vmId) {
  return String(vmId ?? '').trim().toLowerCase();
}

export function getStorageItemSlotKey(item) {
  if (!item) return '';
  const ctrlType = String(item.controllerType || 'SCSI').trim().toUpperCase();
  const ctrlNum = Number(item.controllerNumber ?? 0);
  const ctrlLoc = Number(item.controllerLocation ?? 0);
  const driveType = String(item.driveType || 'HardDisk').trim();
  return `${ctrlType}:${Number.isFinite(ctrlNum) ? ctrlNum : 0}:${Number.isFinite(ctrlLoc) ? ctrlLoc : 0}:${driveType}`;
}

export function getStorageItemStableKey(item) {
  if (!item) return '';
  const hasSlot =
    item.controllerType != null ||
    item.controllerNumber != null ||
    item.controllerLocation != null;
  if (hasSlot) return getStorageItemSlotKey(item);
  if (item.deviceToken != null && String(item.deviceToken).trim() !== '') return String(item.deviceToken).trim();
  if (item.id != null && String(item.id).trim() !== '') return String(item.id).trim();
  return getStorageItemSlotKey(item);
}

function getStorageFallbackDiskPathKey(item) {
  if (!item || item.driveType === 'DvdDrive') return '';
  const p = String(item.path || '').trim().toLowerCase();
  return p ? `fallback-path:${p}` : '';
}

export function isStorageItemExpanded(expandedSet, item) {
  if (!(expandedSet instanceof Set) || !item) return false;
  const slotKey = getStorageItemSlotKey(item);
  const devToken = String(item.deviceToken ?? '').trim();
  const devKey = devToken ? `dev:${devToken}` : '';
  const idKey = String(item.id ?? '').trim();
  const isFallback = /^disk-stat-/i.test(idKey);
  const fallbackPathKey = getStorageFallbackDiskPathKey(item);
  if (
    (slotKey && expandedSet.has(slotKey)) ||
    (devKey && expandedSet.has(devKey)) ||
    (idKey && expandedSet.has(idKey))
  ) {
    if (slotKey && !expandedSet.has(slotKey)) expandedSet.add(slotKey);
    if (devKey && !expandedSet.has(devKey)) expandedSet.add(devKey);
    if (!isFallback && fallbackPathKey && expandedSet.has(fallbackPathKey)) {
      expandedSet.delete(fallbackPathKey);
    }
    return true;
  }
  if (!isFallback && fallbackPathKey && expandedSet.has(fallbackPathKey)) {
    // Migrate expansion from pre-detail fallback disk-stat item (e.g. Gen 1 SCSI->IDE) to real slot/device tokens.
    expandedSet.delete(fallbackPathKey);
    if (slotKey) expandedSet.add(slotKey);
    if (devKey) expandedSet.add(devKey);
    if (idKey) expandedSet.add(idKey);
    return true;
  }
  return false;
}

export function setStorageItemExpanded(expandedSet, item, nextExpanded) {
  if (!(expandedSet instanceof Set) || !item) return;
  const slotKey = getStorageItemSlotKey(item);
  const devToken = String(item.deviceToken ?? '').trim();
  const devKey = devToken ? `dev:${devToken}` : '';
  const idKey = String(item.id ?? '').trim();
  const isFallback = /^disk-stat-/i.test(idKey);
  const fallbackPathKey = getStorageFallbackDiskPathKey(item);
  if (nextExpanded) {
    if (slotKey) expandedSet.add(slotKey);
    if (devKey) expandedSet.add(devKey);
    if (idKey) expandedSet.add(idKey);
    if (isFallback && fallbackPathKey) expandedSet.add(fallbackPathKey);
  } else {
    if (slotKey) expandedSet.delete(slotKey);
    if (devKey) expandedSet.delete(devKey);
    if (idKey) expandedSet.delete(idKey);
    if (fallbackPathKey) expandedSet.delete(fallbackPathKey);
  }
}

export function getExpandedStorageIdSet(state, vmId) {
  if (!state.expandedStorageIdsByVm) state.expandedStorageIdsByVm = {};
  const rawKey = String(vmId ?? '');
  const normKey = normalizeStorageVmId(vmId);
  const existing = state.expandedStorageIdsByVm[normKey] || state.expandedStorageIdsByVm[rawKey];
  if (existing instanceof Set) {
    if (normKey && state.expandedStorageIdsByVm[normKey] !== existing) {
      state.expandedStorageIdsByVm[normKey] = existing;
    }
    state.expandedStorageIds = existing;
    return existing;
  }
  const set = new Set(Array.isArray(existing) ? existing : []);
  state.expandedStorageIdsByVm[normKey || rawKey] = set;
  state.expandedStorageIds = set;
  return set;
}

export function getVmUnresolvedStorageChange(state, vmId) {
  const map = state?.storageUnresolvedChangesByVm;
  if (!map || typeof map !== 'object') return '';
  const rawKey = String(vmId ?? '');
  const normKey = normalizeStorageVmId(vmId);
  return String(map[normKey] || map[rawKey] || '').trim();
}

export function hasVmUnresolvedStorageChange(state, vmId) {
  return Boolean(getVmUnresolvedStorageChange(state, vmId));
}

export function recordVmUnresolvedStorageChangeIfNeeded(state, vmId, errOrRes) {
  if (!state || !vmId || !errOrRes || typeof errOrRes !== 'object') return '';
  const payload = errOrRes.payload && typeof errOrRes.payload === 'object' ? errOrRes.payload : null;
  const rawKind =
    errOrRes.errorKind ??
    errOrRes.ErrorKind ??
    payload?.errorKind ??
    payload?.ErrorKind ??
    errOrRes.data?.errorKind ??
    errOrRes.data?.ErrorKind ??
    '';
  const kindStr = String(rawKind ?? '').trim();
  const isOutcomeUnknown =
    errOrRes.outcomeUnknown === true ||
    errOrRes.OutcomeUnknown === true ||
    payload?.outcomeUnknown === true ||
    payload?.OutcomeUnknown === true ||
    kindStr === 'OutcomeUnknown' ||
    kindStr === '12';
  const isCleanupRequired =
    errOrRes.cleanupRequired === true ||
    errOrRes.CleanupRequired === true ||
    payload?.cleanupRequired === true ||
    payload?.CleanupRequired === true ||
    kindStr === 'CleanupRequired' ||
    kindStr === '9';
  if (!isOutcomeUnknown && !isCleanupRequired) return '';
  const reason = isOutcomeUnknown ? t('操作结果尚未确认') : t('需要处理剩余资源');
  const detail = cleanStorageMessage(
    String(
      errOrRes.message ??
        errOrRes.error ??
        errOrRes.Error ??
        payload?.error ??
        payload?.Error ??
        payload?.message ??
        ''
    ).trim()
  );
  const warning = tf(
    '{0}。{1}\n请核对底层任务和实际资源。本次程序运行期间已停止对此虚拟机的存储修改。',
    reason,
    detail
  );
  const normKey = normalizeStorageVmId(vmId) || String(vmId);
  (state.storageUnresolvedChangesByVm ||= {})[normKey] = warning;
  return warning;
}

export function renderUnresolvedStorageBannerHtml(state, vmId) {
  const warning = getVmUnresolvedStorageChange(state, vmId);
  if (!warning) return '';
  return `<div style="white-space:pre-line;">${renderStorageInlineBannerHtml({ severity: 'error', text: warning })}</div>`;
}

export function resolveVmStoragePowerState(vm) {
  const raw = String(vm?.state || '').trim().toLowerCase();
  if (raw === 'running' || raw === '2') return 'Running';
  if (raw === 'off' || raw === 'poweredoff' || raw === '3') return 'PoweredOff';
  if (raw === 'saved' || raw === '6') return 'Saved';
  if (raw === 'paused' || raw === '9') return 'Paused';
  if (raw && raw !== 'unknown') return 'Other';
  if (vm?.saved === true) return 'Saved';
  if (vm?.paused === true) return 'Paused';
  if (vm?.running === true) return 'Running';
  return 'PoweredOff';
}

export function isVmStoragePoweredOff(vm) {
  return resolveVmStoragePowerState(vm) === 'PoweredOff';
}

export function getStorageMediaModificationCondition(item, vm) {
  if (item?.diskType === 'Physical') {
    return { canModify: false, reason: t('物理直通磁盘无法修改路径，请移除后重新添加') };
  }
  const powerState = resolveVmStoragePowerState(vm);
  if (item?.driveType === 'DvdDrive' && powerState === 'Running') {
    return { canModify: true, reason: '' };
  }
  if (powerState === 'PoweredOff') {
    return { canModify: true, reason: '' };
  }
  return { canModify: false, reason: t('此设置项要求虚拟机处于关机状态') };
}

export function getStorageRemovalCondition(item, vm) {
  const powerState = resolveVmStoragePowerState(vm);
  if (item?.controllerType === 'SCSI' && powerState === 'Running') {
    return { canModify: true, reason: '' };
  }
  if (powerState === 'PoweredOff') {
    return { canModify: true, reason: '' };
  }
  return { canModify: false, reason: t('此设置项要求虚拟机处于关机状态') };
}

export function formatStorageBytesBinary(bytes, maxDecimals = 2) {
  const num = Number(bytes);
  if (!Number.isFinite(num) || num <= 0) return '0 B';
  const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
  let value = num;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  if (unit === 0) return `${Math.max(1, Math.round(value))} B`;
  const clamped = Math.max(0, Math.min(2, Number(maxDecimals) || 0));
  const fixed = value.toFixed(clamped);
  const trimmed = clamped > 0 ? fixed.replace(/\.?0+$/, '') : fixed;
  return `${trimmed} ${units[unit]}`;
}

export function formatStorageFromGiBBinary(gib, decimals = 1) {
  const num = Number(gib);
  if (!Number.isFinite(num) || num <= 0) return t('容量未知');
  const clamped = Math.max(0, Math.min(2, Number(decimals) || 0));
  if (num >= 1024) return `${(num / 1024).toFixed(clamped)} TiB`;
  if (num >= 1) return `${num.toFixed(clamped)} GiB`;
  const mib = num * 1024;
  if (mib >= 1 && mib < 10) return `${mib.toFixed(clamped)} MiB`;
  return formatStorageBytesBinary(num * 1073741824, clamped);
}

export function toBinaryStorageUnitText(rawText) {
  const raw = String(rawText || '').trim();
  if (!raw || raw === '--') return raw;
  return raw.replace(/\b(TB|GB|MB|KB)\b/g, (u) => ({
    TB: 'TiB',
    GB: 'GiB',
    MB: 'MiB',
    KB: 'KiB'
  }[u] || u));
}

export function parseStorageSizeGiB(sizeStr) {
  const raw = String(sizeStr || '').replace(/,/g, '').trim();
  if (!raw) return null;
  const match = raw.match(/(\d+(?:\.\d+)?)\s*(TiB|TB|GiB|GB|MiB|MB|KiB|KB|B)\b/i);
  if (!match) return parseStorageSizeGb(raw);
  const num = Number.parseFloat(match[1]);
  if (!Number.isFinite(num) || num <= 0) return null;
  const unit = match[2].toUpperCase();
  if (unit === 'TIB' || unit === 'TB') return num * 1024;
  if (unit === 'GIB' || unit === 'GB') return num;
  if (unit === 'MIB' || unit === 'MB') return num / 1024;
  if (unit === 'KIB' || unit === 'KB') return num / (1024 * 1024);
  return num / (1024 * 1024 * 1024);
}

export function isAbsoluteStoragePath(pathStr) {
  const raw = String(pathStr || '').trim();
  return /^(?:[a-zA-Z]:[\\/]|\\\\[^\\/]+[\\/][^\\/]+)/.test(raw);
}

export function planBestStorageSlot(generation, running, driveType, items) {
  const types = getStorageControllerTypes(generation, running, driveType);
  for (const type of types) {
    for (const num of getStorageControllerNumbers(type)) {
      const locs = getAvailableStorageLocations(type, num, items);
      if (locs.length > 0) {
        return { controllerType: type, controllerNumber: num, location: locs[0] };
      }
    }
  }
  return null;
}

export function planStorageSlotBatch(count, { f, activeSlot, generation, running, driveType, items }) {
  const total = Math.max(0, Number(count) || 0);
  if (total === 0) return [];
  const occupied = (Array.isArray(items) ? items : []).map((x) => ({
    controllerType: x.controllerType,
    controllerNumber: Number(x.controllerNumber),
    controllerLocation: Number(x.controllerLocation)
  }));
  const isUsed = (s) =>
    occupied.some(
      (o) =>
        o.controllerType === s.controllerType &&
        Number(o.controllerNumber) === Number(s.controllerNumber) &&
        Number(o.controllerLocation) === Number(s.location)
    );
  const reserve = (s) => {
    if (!s || isUsed(s)) return null;
    const normalized = {
      controllerType: s.controllerType,
      controllerNumber: Number(s.controllerNumber),
      location: Number(s.location)
    };
    occupied.push({
      controllerType: normalized.controllerType,
      controllerNumber: normalized.controllerNumber,
      controllerLocation: normalized.location
    });
    return normalized;
  };
  const slots = [];
  for (let i = 0; i < total; i++) {
    let picked = null;
    if (i === 0 && activeSlot) {
      picked = reserve(activeSlot);
    } else if (f && !f.autoLocation && activeSlot) {
      const sameCtrlLocs = getAvailableStorageLocations(activeSlot.controllerType, activeSlot.controllerNumber, occupied);
      const afterStart = sameCtrlLocs.find((loc) => loc > Number(activeSlot.location));
      const fallbackLoc = afterStart !== undefined ? afterStart : sameCtrlLocs[0];
      if (fallbackLoc !== undefined) {
        picked = reserve({
          controllerType: activeSlot.controllerType,
          controllerNumber: activeSlot.controllerNumber,
          location: fallbackLoc
        });
      }
    }
    if (!picked) {
      picked = reserve(planBestStorageSlot(generation, running, driveType, occupied));
    }
    if (!picked) break;
    slots.push(picked);
  }
  return slots;
}

export function ensureSelectedStorageSlot(form, generation, running, driveType, items) {
  const types = getStorageControllerTypes(generation, running, driveType);
  if (!types.includes(form.controllerType)) form.controllerType = types[0];
  const numbers = getStorageControllerNumbers(form.controllerType);
  if (!numbers.includes(Number(form.controllerNumber))) form.controllerNumber = numbers[0];
  let locs = getAvailableStorageLocations(form.controllerType, form.controllerNumber, items);
  if (locs.length === 0) {
    const bestNum = numbers.find((n) => getAvailableStorageLocations(form.controllerType, n, items).length > 0);
    if (bestNum !== undefined) {
      form.controllerNumber = bestNum;
      locs = getAvailableStorageLocations(form.controllerType, form.controllerNumber, items);
    }
  }
  if (!locs.includes(Number(form.location))) {
    form.location = locs.length > 0 ? locs[0] : 0;
  }
  return { types, numbers, locs };
}

export function normalizeVirtualDiskType(item) {
  return normalizeStorageVhdMeta(item);
}

function normalizePhysicalDrivePath(item) {
  const raw = String(item?.path || '').trim();
  const num = Number(item?.diskNumber);
  if (Number.isFinite(num) && (!raw || /^PhysicalDisk\s+\d+$/i.test(raw))) {
    return `\\\\.\\PhysicalDrive${num}`;
  }
  return raw;
}

export function inferVirtualDiskLockFromPath(pathStr) {
  const raw = String(pathStr || '').trim();
  if (!raw) return { kind: 'none', detail: '' };
  if (/(?:missing|notfound|丢失)/i.test(raw)) {
    return { kind: 'missing', detail: '' };
  }
  if (/(?:host[-_]?mounted|mounted)/i.test(raw)) {
    return { kind: 'host-mounted', detail: t('宿主机磁盘管理器') };
  }
  if (/(?:in[-_]?use|locked[-_]?vm|vm[-_]?locked)/i.test(raw)) {
    return { kind: 'locked-vm', detail: 'Win11-Prod' };
  }
  if (/(?:locked|busy)/i.test(raw)) {
    return { kind: 'locked-process', detail: 'wslservice.exe' };
  }
  if (/(?:parent[-_]?dep|has[-_]?child|shared[-_]?parent)/i.test(raw)) {
    return { kind: 'parent-in-use', detail: 'win11_dev_diff.vhdx' };
  }
  return { kind: 'none', detail: '' };
}

function normalizeCoreDiskAccessKind(rawKind) {
  const s = String(rawKind ?? '').trim();
  const map = {
    '0': 'Normal',
    Normal: 'Normal',
    '1': 'Missing',
    Missing: 'Missing',
    '2': 'VmSavedOrPaused',
    VmSavedOrPaused: 'VmSavedOrPaused',
    '3': 'VmRunning',
    VmRunning: 'VmRunning',
    '4': 'HostMounted',
    HostMounted: 'HostMounted',
    '5': 'LockedExternal',
    LockedExternal: 'LockedExternal',
    '6': 'ParentInUse',
    ParentInUse: 'ParentInUse',
    '7': 'Unavailable',
    Unavailable: 'Unavailable'
  };
  return map[s] || 'Unavailable';
}

function normalizeCoreChainStatus(rawStatus) {
  const s = String(rawStatus ?? '').trim();
  const map = {
    '0': 'Complete',
    Complete: 'Complete',
    '1': 'Missing',
    Missing: 'Missing',
    '2': 'Locked',
    Locked: 'Locked',
    '3': 'HostMounted',
    HostMounted: 'HostMounted',
    '4': 'FormatMismatch',
    FormatMismatch: 'FormatMismatch',
    '5': 'IdMismatch',
    IdMismatch: 'IdMismatch',
    '6': 'Cycle',
    Cycle: 'Cycle',
    '7': 'Unavailable',
    Unavailable: 'Unavailable'
  };
  return map[s] || 'Unavailable';
}

export function normalizeCoreLayoutMode(rawMode) {
  const s = String(rawMode ?? '').trim();
  const map = {
    '0': 'Unavailable',
    Unavailable: 'Unavailable',
    '1': 'Regular',
    Regular: 'Regular',
    '2': 'NoTailSpace',
    NoTailSpace: 'NoTailSpace',
    '3': 'Empty',
    Empty: 'Empty',
    '4': 'Conservative',
    Conservative: 'Conservative',
    '5': 'Corrupt',
    Corrupt: 'Corrupt'
  };
  return map[s] || 'Unavailable';
}

export function mapLiveDiskInspectionToAccess(rawData, item, { running = false, isSavedOrPaused = false } = {}) {
  const coreKind = normalizeCoreDiskAccessKind(rawData?.kind ?? rawData?.Kind);
  const message = String(rawData?.message ?? rawData?.Message ?? '').trim();
  const boolOr = (pKey, cKey, fallback = false) => {
    const v = rawData?.[cKey] ?? rawData?.[pKey];
    return typeof v === 'boolean' ? v : fallback;
  };
  const kindMap = {
    Normal: 'none',
    Missing: 'missing',
    VmSavedOrPaused: 'vm-saved',
    VmRunning: 'running',
    HostMounted: 'host-mounted',
    LockedExternal: 'locked-external',
    ParentInUse: 'parent-in-use',
    Unavailable: 'unavailable'
  };
  const uiKind = kindMap[coreKind] || 'unavailable';
  let bannerSeverity = null;
  let bannerText = message;
  let bannerAction = null;
  if (uiKind === 'missing') {
    bannerSeverity = 'error';
    bannerText = message || t('未找到虚拟磁盘文件');
    bannerAction = { id: 'stSetLocateMediaBtn', label: t('定位路径') };
  } else if (uiKind === 'host-mounted') {
    bannerSeverity = 'warning';
    bannerText = message || t('已挂载到宿主机，卸载后可调整配置或删除');
    bannerAction = { id: 'stSetDismountHostBtn', label: t('卸载挂载') };
  } else if (uiKind === 'locked-external') {
    bannerSeverity = 'warning';
    bannerText = message || t('磁盘文件正被占用，暂不可修改');
    bannerAction = { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') };
  } else if (uiKind === 'parent-in-use') {
    bannerSeverity = 'warning';
    bannerText = message || t('正作为其他差异磁盘的父盘，部分操作已锁定');
  } else if (uiKind === 'unavailable') {
    bannerSeverity = 'warning';
    bannerText = message || t('暂时无法确认磁盘访问状态');
    bannerAction = { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') };
  } else {
    bannerText = '';
  }
  return {
    kind: uiKind,
    detail: message,
    isSavedOrPaused: uiKind === 'vm-saved' || isSavedOrPaused,
    canOpenFile: boolOr('CanOpenFile', 'canOpenFile', false),
    canExpand: boolOr('CanExpand', 'canExpand', false),
    canShrink: boolOr('CanShrink', 'canShrink', false),
    canChangeType: boolOr('CanChangeType', 'canChangeType', false),
    canCompact: boolOr('CanCompact', 'canCompact', false),
    canUpgradeVhdx: boolOr('CanUpgradeVhdx', 'canUpgradeVhdx', false),
    canExport: boolOr('CanExport', 'canExport', false),
    canMerge: boolOr('CanMerge', 'canMerge', false),
    canEditParentPath: boolOr('CanEditParentPath', 'canEditParentPath', false),
    canDeleteFile: boolOr('CanDeleteFile', 'canDeleteFile', false),
    canEditSlot: boolOr('CanEditSlot', 'canEditSlot', !running && !isSavedOrPaused),
    canEditMedia: boolOr('CanEditMedia', 'canEditMedia', item?.driveType === 'DvdDrive' ? !isSavedOrPaused : !running && !isSavedOrPaused),
    bannerSeverity,
    bannerText,
    bannerAction,
    source: 'live'
  };
}

export function resolveVirtualDiskLockInfo(item, items = [], { isLive = false } = {}) {
  const explicit = String(item?.lockState || '').trim();
  let kind = explicit;
  let detail = String(item?.lockDetail || '').trim();
  if (!kind && isLive) {
    const metaState = String(item?.metadataState ?? item?.MetadataState ?? '').trim();
    if (metaState === 'Missing' || metaState === '2') kind = 'missing';
    else if (metaState === 'Locked' || metaState === '3') kind = 'locked-external';
    else kind = 'none';
  }
  if (!kind && !isLive) {
    const inferred = inferVirtualDiskLockFromPath(item?.path);
    kind = inferred.kind;
    if (!detail) detail = inferred.detail;
  }
  if (kind === 'none' && !isLive && Array.isArray(items) && item?.path) {
    const selfLower = String(item.path).trim().toLowerCase();
    const dependentChild = items.find(
      (other) =>
        other &&
        other.id !== item.id &&
        String(other.parentPath || '').trim().toLowerCase() === selfLower
    );
    if (dependentChild) {
      kind = 'parent-in-use';
      detail = dependentChild.displayName || formatStorageFileName(dependentChild.path, t('子差异磁盘'));
    }
  }
  return { kind: kind || 'none', detail };
}

export function resolveStorageTypeMeta(item, items = [], { isLive = false } = {}) {
  const isDvd = item.driveType === 'DvdDrive';
  const isPhysical = item.diskType === 'Physical';
  const isStale = isPhysical && Boolean(item.isPassthroughStale);
  const resolvedPath = isPhysical && !isDvd ? normalizePhysicalDrivePath(item) : String(item.path || '').trim();
  const hasPath = Boolean(resolvedPath);
  const isEmptyOptical = isDvd && !isPhysical && !hasPath;
  const glyph = isDvd ? '&#xE958;' : '&#xEC59;';
  const slotDisplay = `${item.controllerType} ${item.controllerNumber}:${item.controllerLocation}`;
  const slotDetailDisplay = tf('{0} 控制器 {1}（位置 {2}）', item.controllerType, item.controllerNumber, item.controllerLocation);

  const rawFileBytes = item.fileSizeBytes ?? item.currentSizeBytes;
  const hasFileBytes = rawFileBytes != null && rawFileBytes !== '' && Number.isFinite(Number(rawFileBytes)) && Number(rawFileBytes) >= 0;
  const rawCapGiB = item.virtualCapacityGiB;
  const hasCapGiB = rawCapGiB != null && rawCapGiB !== '' && Number.isFinite(Number(rawCapGiB)) && Number(rawCapGiB) > 0;
  const rawCapBytes = item.capacityBytes ?? item.virtualCapacityBytes;
  const hasCapBytes = rawCapBytes != null && rawCapBytes !== '' && Number.isFinite(Number(rawCapBytes)) && Number(rawCapBytes) > 0;
  const rawSizeBin = String(item.sizeTextBinary || '').trim();
  const rawSizeTxt = String(item.sizeText || '').trim();
  const rawCapBin = String(item.capacityTextBinary || '').trim();
  const rawCapTxt = String(item.capacityText || '').trim();

  const headerFileSize = hasFileBytes
    ? formatStorageBytesBinary(Number(rawFileBytes), 1)
    : rawSizeBin && rawSizeBin !== '--'
      ? rawSizeBin
      : rawSizeTxt && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(rawSizeTxt)
        : '';
  const detailFileSize = hasFileBytes
    ? formatStorageBytesBinary(Number(rawFileBytes), 2)
    : rawSizeBin && rawSizeBin !== '--'
      ? rawSizeBin
      : rawSizeTxt && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(rawSizeTxt)
        : '';
  const resolvedVirtualCap = hasCapGiB
    ? formatStorageFromGiBBinary(Number(rawCapGiB), 1)
    : hasCapBytes
      ? formatStorageFromGiBBinary(Number(rawCapBytes) / 1073741824, 1)
      : rawCapBin && rawCapBin !== '--'
        ? rawCapBin
        : rawCapTxt && rawCapTxt !== '--'
          ? toBinaryStorageUnitText(rawCapTxt)
          : '';

  const subParts = [];
  let sourceLabel = t('虚拟介质文件');
  let diskTypeLabel = '';
  let isDifferencing = false;
  let sizeDisplay = headerFileSize;
  let fileSizeDetailText = detailFileSize;
  let virtualCapText = '';
  let serialText = '';
  let parentPath = '';
  let pathText = resolvedPath;
  let fileStatusText = '';
  let statusText = '';
  const vhdFormatRaw = String(item.vhdFormatRaw || '').replace(/^\./, '').trim().toUpperCase();

  if (isPhysical && isDvd) {
    sourceLabel = t('宿主机物理设备');
    sizeDisplay =
      rawSizeTxt && rawSizeTxt !== '物理光驱' && rawSizeTxt !== t('物理光驱') && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(t(rawSizeTxt))
        : '';
    serialText = String(item.serialNumber || '').trim();
    pathText = resolvedPath || '\\\\.\\CDROM0';
    if (sizeDisplay) subParts.push(sizeDisplay);
    if (isStale) {
      statusText = t('直通引用失效');
      subParts.push(statusText);
    }
  } else if (isPhysical) {
    sourceLabel = t('宿主机物理设备');
    diskTypeLabel = t('物理直通');
    sizeDisplay = headerFileSize || resolvedVirtualCap || t('容量未知');
    serialText = String(item.serialNumber || '').trim();
    subParts.push(sizeDisplay);
    if (isStale) {
      statusText = t('直通引用失效');
      subParts.push(statusText);
    }
  } else if (isDvd) {
    sourceLabel = isEmptyOptical ? t('空光驱') : t('虚拟介质文件');
    diskTypeLabel = t('虚拟光驱');
    sizeDisplay = isEmptyOptical ? '' : headerFileSize;
    fileSizeDetailText = isEmptyOptical ? '' : (detailFileSize || t('容量未知'));
    if (isEmptyOptical) {
      subParts.push(t('未挂载'));
    } else if (sizeDisplay) {
      subParts.push(sizeDisplay);
    }
    if (!isEmptyOptical) {
      const lockInfo = resolveVirtualDiskLockInfo(item, items, { isLive });
      if (lockInfo.kind === 'missing') fileStatusText = t('文件缺失');
      else if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process' || lockInfo.kind === 'locked-external') {
        fileStatusText = t('介质被占用');
      }
      if (fileStatusText) {
        statusText = fileStatusText;
        subParts.push(fileStatusText);
      }
    }
  } else {
    sourceLabel = t('虚拟介质文件');
    const vhdMeta = normalizeVirtualDiskType(item);
    diskTypeLabel = vhdMeta.label;
    isDifferencing = vhdMeta.vhdType === 'Differencing';
    parentPath = String(item.parentPath || '').trim();
    const currentDisplay = headerFileSize || t('容量未知');
    virtualCapText = resolvedVirtualCap || '';
    fileSizeDetailText = detailFileSize || t('容量未知');
    if (virtualCapText) {
      sizeDisplay = `${currentDisplay} / ${virtualCapText}`;
    } else {
      sizeDisplay = currentDisplay;
    }
    subParts.push(sizeDisplay);
    const lockInfo = resolveVirtualDiskLockInfo(item, items, { isLive });
    if (lockInfo.kind === 'missing') fileStatusText = t('文件缺失');
    else if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process' || lockInfo.kind === 'locked-external') {
      fileStatusText = t('介质被占用');
    }
    if (fileStatusText) {
      statusText = fileStatusText;
      subParts.push(fileStatusText);
    }
  }

  return {
    isDvd,
    isPhysical,
    isStale,
    isDifferencing,
    hasPath,
    isEmptyOptical,
    hasCaution: Boolean(statusText),
    glyph,
    slotDisplay,
    slotDetailDisplay,
    sourceLabel,
    diskTypeLabel,
    vhdFormatRaw,
    sizeDisplay,
    fileSizeDetailText,
    virtualCapText,
    serialText,
    parentPath,
    pathText,
    fileStatusText,
    statusText,
    subParts,
    subtitle: subParts.join(' ')
  };
}

export function renderStorageIconBadgeHtml(meta, size = 38) {
  const fontSize = Math.max(15, Math.round(size * 0.45));
  const dimCls = meta.isEmptyOptical ? 'is-dimmed' : '';
  return `<div class="tc-head-icon-box ${dimCls}" style="width:${size}px;height:${size}px;font-size:${fontSize}px;"><span class="fi">${meta.glyph}</span></div>`;
}

export function renderStorageDetailGridHtml(meta, renderTitleFirstKvItemHtml) {
  const safeKv = (opts) =>
    renderTitleFirstKvItemHtml({
      ...opts,
      stateText: escapeDeviceHtml(opts.stateText ?? ''),
      copyVal: opts.copyVal ? escapeDeviceHtml(opts.copyVal) : '',
      revealVal: opts.revealVal ? escapeDeviceHtml(opts.revealVal) : ''
    });

  const shortDefs = [
    { title: t('存储来源'), stateText: meta.sourceLabel },
    { title: t('类型'), stateText: meta.diskTypeLabel || (meta.isDvd ? (meta.isPhysical ? t('物理光驱') : t('虚拟光驱')) : t('虚拟硬盘')) },
    { title: t('插槽'), stateText: meta.slotDetailDisplay }
  ];
  const pathDefs = [];

  if (meta.isPhysical) {
    shortDefs.push({ title: t('序列号'), stateText: meta.serialText || '--', copyVal: meta.serialText || '' });
    if (meta.pathText) {
      pathDefs.push({
        title: t('介质路径'),
        stateText: meta.pathText,
        copyVal: meta.isStale ? '' : meta.pathText,
        wide: true
      });
    }
  } else if (!meta.isEmptyOptical) {
    const extMatch = String(meta.pathText || '').match(/\.([a-z0-9]+)$/i);
    const formatText = meta.isDvd ? 'ISO' : (meta.vhdFormatRaw || (extMatch ? extMatch[1].toUpperCase() : '--'));
    shortDefs.push({ title: t('格式'), stateText: formatText || '--' });
    const fileSizeVal = meta.fileSizeDetailText || (meta.sizeDisplay ? String(meta.sizeDisplay).split(/\s*\/\s*/)[0] : '') || t('容量未知');
    shortDefs.push({ title: t('文件大小'), stateText: fileSizeVal });
    if (!meta.isDvd) {
      shortDefs.push({ title: t('虚拟容量'), stateText: meta.virtualCapText || t('容量未知') });
    }
    if (meta.isDifferencing) {
      pathDefs.push({
        title: t('父盘路径'),
        stateText: meta.parentPath || '--',
        copyVal: meta.parentPath || '',
        revealVal: meta.parentPath || '',
        wide: true
      });
    }
    if (meta.pathText) {
      pathDefs.push({
        title: t('介质路径'),
        stateText: meta.pathText,
        copyVal: meta.pathText,
        revealVal: meta.pathText,
        wide: true
      });
    }
  }

  const kvItems = [...shortDefs, ...pathDefs].map(safeKv);
  return `<div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>`;
}

export function renderStorageAddRowCardHtml(isEmpty = false, disabled = false) {
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="stOpenAddBtn" type="button" ${disabled ? 'disabled' : ''}>
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${t('添加存储')}</div>
        </div>
      </div>
    </button>
  `;
}

export function ensureStorageState(state, vm, initialItems) {
  if (!state.storageItemsByVm) state.storageItemsByVm = {};
  if (!state.storageItemsByVm[vm.id]) {
    if (vm.id === 'vm-test' && Array.isArray(state.storageItems)) {
      state.storageItemsByVm[vm.id] = state.storageItems;
    } else if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(vm.storageItems));
    } else if (Array.isArray(vm.disks) && vm.disks.length > 0) {
      state.storageItemsByVm[vm.id] = vm.disks.map((d, i) => {
        const vhdMeta = normalizeVirtualDiskType(d);
        return {
          id: d.key || `st-${vm.id}-${i}`,
          driveType: d.driveType || 'HardDisk',
          diskType: d.diskType || 'Virtual',
          vhdType: vhdMeta.vhdType,
          vhdFormat: vhdMeta.label,
          displayName: d.title || formatStorageFileName(d.path, t('虚拟磁盘.vhdx')),
          sizeText: d.fileSizeText || d.capacityText || t('容量未知'),
          capacityText: d.capacityText || '',
          parentPath: d.parentPath || '',
          basePath: d.basePath || '',
          diffDepth: d.diffDepth,
          controllerType: d.controllerType || 'SCSI',
          controllerNumber: d.controllerNumber ?? 0,
          controllerLocation: d.controllerLocation ?? i,
          path: d.path || '',
          hasIsoMedia: Boolean(d.hasIsoMedia),
          isPassthroughStale: false,
          shrinkFloorGb: d.shrinkFloorGb,
          partitionMode: d.partitionMode,
          lockState: d.lockState,
          lockDetail: d.lockDetail,
          expanded: false
        };
      });
    } else {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(initialItems || []));
    }
  }
  if (!state.storageMode) state.storageMode = 'list';
  if (!state.storageAddIntent) state.storageAddIntent = 'existing';
  if (!state.storageAddVariant) state.storageAddVariant = 'pivot-2x3';
  if (!state.storageForm) {
    state.storageForm = {
      driveType: 'HardDisk',
      sourceMode: 'existing',
      filePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      existingFilePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      newDiskPath: 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx',
      isoPath: '',
      vhdType: 'Dynamic',
      sizeGb: '128',
      sectorFormat: 'Default',
      blockSize: 'Default',
      parentPath: '',
      showAdvancedDiskOptions: false,
      isoSourceDir: 'C:\\Drivers\\Qualcomm_GPU',
      isoVolumeLabel: 'Qualcomm_GPU',
      isoOutputPath: 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso',
      isoOutputCustom: false,
      physicalKind: 'disk',
      selectedPhysicalDiskNumber: 2,
      selectedPhysicalOpticalId: 'opt-0',
      autoLocation: true,
      controllerType: 'SCSI',
      controllerNumber: 0,
      location: 3
    };
  }
  if (state.storageForm.existingFilePath === undefined) {
    state.storageForm.existingFilePath = state.storageForm.filePath || 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx';
  }
  if (state.storageForm.newDiskPath === undefined) {
    state.storageForm.newDiskPath = 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx';
  }
  if (!state.storageForm.sourceMode) {
    state.storageForm.sourceMode = deriveMatrixFromState(state, state.storageForm).sourceMode;
  }
  return state.storageItemsByVm[vm.id];
}

export const ST_CAPACITY_STOPS = [16, 32, 40, 50, 64, 80, 100, 128, 160, 200, 256, 320, 512, 768, 1024, 1536, 2048, 4096];

export const ST_SECTOR_STOPS = [
  { value: 'Default', get label() { return t('默认'); }, get tip() { return t('默认'); } },
  { value: '512n', label: '512n', tip: '512n' },
  { value: '512e', label: '512e', tip: '512e' },
  { value: '4kn', label: '4Kn', tip: '4Kn' }
];

export const ST_BLOCK_STOPS = [
  { value: 'Default', get num() { return t('默认'); }, unit: '', get tip() { return t('默认'); } },
  { value: '1048576', num: '1', unit: 'MiB', tip: '1 MiB' },
  { value: '2097152', num: '2', unit: 'MiB', tip: '2 MiB' },
  { value: '4194304', num: '4', unit: 'MiB', tip: '4 MiB' },
  { value: '8388608', num: '8', unit: 'MiB', tip: '8 MiB' },
  { value: '16777216', num: '16', unit: 'MiB', tip: '16 MiB' },
  { value: '33554432', num: '32', unit: 'MiB', tip: '32 MiB' },
  { value: '67108864', num: '64', unit: 'MiB', tip: '64 MiB' },
  { value: '134217728', num: '128', unit: 'MiB', tip: '128 MiB' },
  { value: '268435456', num: '256', unit: 'MiB', tip: '256 MiB' }
];

export function getCapacityStopPos(gb) {
  return getSteppedStopPos(ST_CAPACITY_STOPS, gb);
}

export function formatCapacityEquiv() {
  return '';
}

export function syncVmDisksFromStorageState(state, vm) {
  if (!vm) return;
  const items = state.storageItemsByVm?.[vm.id];
  if (!Array.isArray(items)) return;
  const prevDisks = Array.isArray(vm.disks) ? vm.disks : [];
  vm.storageItems = items;
  vm.disks = storageItemsToVmDisks(items, prevDisks);
  vm.configText = formatVmSummaryConfigText(vm);
}

export const ST_PARENT_DISK_SCENARIOS = [
  { key: 'idmismatch', label: tk('父盘 ID 不一致'), path: 'D:\\Hyper-V\\Base\\Win11_24H2_Base_Copy.vhdx' },
  { key: 'valid', label: tk('有效 VHDX'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\base_win11.vhdx' },
  { key: 'chain2', label: tk('二级差异链'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\child_stage.vhdx' },
  { key: 'chain4', label: tk('四级差异链'), path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage4.vhdx' },
  { key: 'mismatch', label: tk('格式冲突'), path: 'D:\\Hyper-V\\Base\\Legacy_System.vhd' },
  { key: 'locked', label: tk('占用中'), path: 'D:\\Hyper-V\\VMs\\win11_running\\os.vhdx' },
  { key: 'broken', label: tk('上游断链'), path: 'D:\\Hyper-V\\VMs\\broken_diff.vhdx' }
];

export function inspectParentDiskState(f, opts = {}) {
  const mode = opts.mode === 'edit' ? 'edit' : 'create';
  const raw = String(f?.parentPath || '').trim();
  if (!raw) {
    return { severity: 'info', title: t('未选择父盘'), chain: null, fixExt: '' };
  }

  const lower = raw.toLowerCase();
  const targetPath =
    mode === 'edit' ? String(opts.targetPath || f?.newDiskPath || '').trim() : getStorageAddNewDiskPath(f).trim();
  const targetExt = /\.(?:a?vhd)$/i.test(targetPath) ? '.vhd' : /\.(?:a?vhdx)$/i.test(targetPath) ? '.vhdx' : '';
  const hasDiskExt = /\.(?:a?vhdx?)$/i.test(lower);

  if (!hasDiskExt) {
    const hasOtherExt = /\.[a-z0-9]{1,8}$/i.test(raw);
    return hasOtherExt
      ? { severity: 'error', title: t('请选择 VHD 或 VHDX 磁盘文件'), chain: null, fixExt: '' }
      : { severity: 'info', title: t('输入 .vhd 或 .vhdx 文件路径'), chain: null, fixExt: '' };
  }

  if (mode === 'edit' && targetPath && lower === targetPath.toLowerCase()) {
    return { severity: 'error', title: t('父盘路径不能指向当前磁盘自身'), chain: null, fixExt: '' };
  }

  const targetName = formatStorageFileName(targetPath, 'new_disk.vhdx');
  const targetNode = { name: targetName, path: targetPath || targetName };
  const fileName = formatStorageFileName(raw, 'parent.vhdx');
  const parentNode = { name: fileName, path: raw };

  if (opts.isLive) {
    const liveChain = opts.liveChain || null;
    if (!liveChain || liveChain.status === 'idle') {
      return { severity: 'info', title: t('正在准备父盘链检查…'), chain: null, fixExt: '', uninspected: true };
    }
    if (liveChain.status === 'loading') {
      return { severity: 'info', title: t('正在检查父盘链…'), chain: null, fixExt: '', loading: true };
    }
    if (liveChain.status === 'error' || !liveChain.data) {
      return {
        severity: 'error',
        title: liveChain.error || t('无法检查父盘链状态'),
        chain: null,
        fixExt: ''
      };
    }
    const rawData = liveChain.data;
    const chainStatus = normalizeCoreChainStatus(rawData.status ?? rawData.Status);
    const msg = String(rawData.message ?? rawData.Message ?? '').trim();
    const rawNodes = Array.isArray(rawData.nodes ?? rawData.Nodes) ? (rawData.nodes ?? rawData.Nodes) : [];
    const mappedNodes = rawNodes.map((n, idx) => {
      const nodePath = String(n?.path ?? n?.Path ?? '').trim();
      return {
        name: formatStorageFileName(nodePath, `node_${idx}.vhdx`),
        path: nodePath,
        format: String(n?.format ?? n?.Format ?? '').trim(),
        missing: chainStatus === 'Missing' && idx === rawNodes.length - 1
      };
    });
    const displayNodes =
      mode === 'create' && mappedNodes.length >= 1
        ? [targetNode, ...mappedNodes]
        : mappedNodes.length >= 2
          ? mappedNodes
          : null;
    const firstNodeFormat = String(rawNodes[0]?.format ?? rawNodes[0]?.Format ?? '').trim().toLowerCase();
    const inferredParentExt = firstNodeFormat === '.vhd' || firstNodeFormat === 'vhd'
      ? '.vhd'
      : firstNodeFormat === '.vhdx' || firstNodeFormat === 'vhdx'
        ? '.vhdx'
        : lower.endsWith('.vhd')
          ? '.vhd'
          : '.vhdx';
    const inferredParentFormat = inferredParentExt === '.vhd' ? 'VHD' : 'VHDX';

    if (chainStatus === 'Complete') {
      if (mode === 'create' && targetExt && targetExt !== inferredParentExt) {
        return {
          severity: 'warning',
          title: tf('保存后缀与父盘 {0} 不一致', inferredParentFormat),
          chain: displayNodes,
          fixExt: inferredParentExt,
          idMismatch: false,
          forceAllowed: false
        };
      }
      if (mode === 'edit' && targetExt && targetExt !== inferredParentExt) {
        return {
          severity: 'error',
          title: tf('父盘格式 {0} 与当前磁盘不一致', inferredParentFormat),
          chain: displayNodes,
          fixExt: '',
          idMismatch: false,
          forceAllowed: false
        };
      }
      return {
        severity: 'success',
        title: f?.ignoreParentId && mode === 'edit' ? t('已允许忽略 ID 强制连接') : msg || t('已连接到父盘'),
        chain: displayNodes,
        fixExt: '',
        idMismatch: Boolean(mode === 'edit' && f?.ignoreParentId && rawNodes.length === 2),
        forceAllowed: Boolean(f?.ignoreParentId)
      };
    }
    if (chainStatus === 'IdMismatch') {
      const allowForce = mode === 'edit' && rawNodes.length === 2;
      return {
        severity: 'warning',
        title: msg || (f?.ignoreParentId ? t('已允许忽略 ID 强制连接') : t('父盘 ID 不一致')),
        chain: displayNodes,
        fixExt: '',
        idMismatch: allowForce,
        forceAllowed: allowForce && Boolean(f?.ignoreParentId)
      };
    }
    if (chainStatus === 'Locked' || chainStatus === 'HostMounted') {
      return {
        severity: 'warning',
        title: msg || t('父盘文件正被占用'),
        chain: displayNodes,
        fixExt: '',
        locked: true
      };
    }
    if (chainStatus === 'Unavailable') {
      return {
        severity: 'warning',
        title: msg || t('暂时无法确认父盘链状态'),
        chain: displayNodes,
        fixExt: ''
      };
    }
    return {
      severity: 'error',
      title: msg || (chainStatus === 'Missing' ? t('上游父盘缺失') : chainStatus === 'Cycle' ? t('父盘链存在循环引用') : t('父盘链检查未通过')),
      chain: displayNodes,
      fixExt: ''
    };
  }

  if (lower.includes('broken') || lower.includes('missing')) {
    return {
      severity: 'error',
      title: t('上游父盘缺失'),
      chain: [
        targetNode,
        parentNode,
        { name: 'missing_base.vhdx', path: 'D:\\Hyper-V\\Base\\missing_base.vhdx', missing: true }
      ],
      fixExt: ''
    };
  }

  const parentIsVhd = /\.(?:a?vhd)$/i.test(lower);
  const parentExt = parentIsVhd ? '.vhd' : '.vhdx';
  const parentFormat = parentIsVhd ? 'VHD' : 'VHDX';

  if (lower.includes('running') || lower.includes('locked')) {
    return {
      severity: 'warning',
      title: t('父盘文件正被占用'),
      chain: [targetNode, parentNode],
      fixExt: mode === 'create' && targetExt && targetExt !== parentExt ? parentExt : ''
    };
  }

  const isChain4 = lower.includes('stage4') || (lower.includes('4') && lower.includes('stage'));
  const isChain3 = !isChain4 && lower.includes('win11_24h2_base');
  const isChain2 = !isChain4 && !isChain3 && (lower.includes('child') || lower.includes('diff'));
  const chainNodes = isChain4
    ? [
        targetNode,
        parentNode,
        { name: 'stage3.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage3.vhdx' },
        { name: 'stage2.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage2.vhdx' },
        { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
      ]
    : isChain3
      ? [
          targetNode,
          parentNode,
          { name: 'Win11_24H2_Sysprep.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Sysprep.vhdx' },
          { name: 'Win11_24H2_Golden.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Golden.vhdx' }
        ]
      : isChain2
        ? [
            targetNode,
            parentNode,
            { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
          ]
        : [targetNode, parentNode];

  if (targetExt && targetExt !== parentExt) {
    if (mode === 'edit') {
      return {
        severity: 'error',
        title: tf('父盘格式 {0} 与当前磁盘不一致', parentFormat),
        chain: chainNodes,
        fixExt: ''
      };
    }
    return {
      severity: 'warning',
      title: tf('保存后缀与父盘 {0} 不一致', parentFormat),
      chain: chainNodes,
      fixExt: parentExt
    };
  }

  const linkedLower = String(opts.linkedParentPath || '').trim().toLowerCase();
  const isIdMismatch = mode === 'edit' && /(?:copy|clone|rebuilt|id[-_]?mismatch)/i.test(raw) && lower !== linkedLower;
  if (isIdMismatch) {
    const allowForce = chainNodes.length === 2;
    return {
      severity: 'warning',
      title: allowForce && f?.ignoreParentId ? t('已允许忽略 ID 强制连接') : t('父盘 ID 不一致'),
      chain: chainNodes,
      fixExt: '',
      idMismatch: allowForce,
      forceAllowed: allowForce && Boolean(f?.ignoreParentId)
    };
  }

  return {
    severity: 'success',
    title: t('已连接到父盘'),
    chain: chainNodes,
    fixExt: '',
    idMismatch: false,
    forceAllowed: false
  };
}

function renderInlineChainHtml(chain) {
  if (!Array.isArray(chain) || chain.length < 2) return { html: '', title: '' };
  const fullChainTitle = chain.map((n) => (n.missing ? tf('{0} (缺失)', n.path) : n.path)).join(' → ');
  const visible =
    chain.length > 3
      ? [chain[0], chain[1], { name: '…' }, chain[chain.length - 1]]
      : chain;
  const parts = visible.map((node) => {
    if (node.missing) {
      return `<span class="st-pinspect-missing">${escapeDeviceHtml(tf('{0} (缺失)', node.name))}</span>`;
    }
    return escapeDeviceHtml(node.name);
  });
  return {
    html: `<span class="st-pinspect-chain">${parts.join(' &#x2192; ')}</span>`,
    title: fullChainTitle
  };
}

export function inspectExistingPathState(f, effectiveDriveType) {
  const isDisk = effectiveDriveType === 'HardDisk';
  const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
  if (!raw) {
    return isDisk ? null : { severity: 'info', text: t('将连接空光驱'), valid: true };
  }
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (isDisk ? /\.(?:a?vhdx?)$/i.test(raw) : /\.iso$/i.test(raw)) return null;
  return {
    severity: 'error',
    text: isDisk ? t('请选择 VHD 或 VHDX 磁盘文件') : t('请选择 .iso 文件'),
    valid: false
  };
}

export function inspectCreateDiskPathState(rawPath, { items = [], isLive = false } = {}) {
  const raw = String(rawPath || '').trim();
  if (!raw) return null;
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (!/\.vhdx?$/i.test(raw)) {
    return { severity: 'error', text: t('新磁盘须使用 .vhd 或 .vhdx 扩展名'), valid: false };
  }
  const lower = raw.toLowerCase();
  if (Array.isArray(items) && items.some((x) => x?.path && String(x.path).trim().toLowerCase() === lower)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  if (!isLive) {
    if (/(?:^|[\\/])missing[-_]?dir(?:[\\/]|$)/i.test(raw)) {
      return { severity: 'error', text: t('目标文件夹不存在'), valid: false };
    }
    if (/(?:already[-_]?exists|existing[-_]?target)/i.test(raw)) {
      return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
    }
  }
  return null;
}

export function inspectNewDiskPathState(f, opts = {}) {
  return inspectCreateDiskPathState(getStorageAddNewDiskPath(f), opts);
}

export function inspectNewDiskCapState(f) {
  if ((f.vhdType || 'Dynamic') === 'Differencing') return null;
  const path = getStorageAddNewDiskPath(f).trim();
  const isVhd = /\.vhd$/i.test(path);
  const max = isVhd ? 2040 : 65536;
  const raw = String(f.sizeGb ?? '').trim();
  const isInt = /^\d+$/.test(raw);
  const sizeVal = isInt ? Number.parseInt(raw, 10) : NaN;
  if (isInt && Number.isFinite(sizeVal) && sizeVal >= 1 && sizeVal <= max) return null;
  if (isVhd && isInt && Number.isFinite(sizeVal) && sizeVal > 2040) {
    return { severity: 'warning', text: t('VHD 格式上限为 2040 GiB'), fixVhdx: true };
  }
  return { severity: 'warning', text: tf('容量须为 1 至 {0} GiB 的整数', max), fixVhdx: false };
}

export function inspectNewIsoOutputState(f, { items = [], isLive = false } = {}) {
  const raw = String(f.isoOutputPath || '').trim();
  if (!raw) return null;
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (!/\.iso$/i.test(raw)) {
    return { severity: 'error', text: t('请选择 .iso 文件'), valid: false };
  }
  const lower = raw.toLowerCase();
  if (Array.isArray(items) && items.some((x) => x?.path && String(x.path).trim().toLowerCase() === lower)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  if (!isLive && /(?:already[-_]?exists|existing[-_]?target)/i.test(raw)) {
    return { severity: 'error', text: t('目标路径已存在，请选择新的文件名'), valid: false };
  }
  return null;
}

export function renderParentInspectHtml(f, opts = {}) {
  const insp = inspectParentDiskState(f, opts);
  const sevCls = insp.severity === 'error' ? '' : `is-${insp.severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[insp.severity] || ST_PARENT_BADGE_GLYPHS.info;
  const inlineChain = renderInlineChainHtml(insp.chain);
  const canShowForceBtn = Boolean(
    insp.forceAllowed || (insp.idMismatch && Array.isArray(insp.chain) && insp.chain.length === 2)
  );
  const forceDisabledAttr = opts.forceDisabled ? 'disabled' : '';
  const forceBtnHtml = canShowForceBtn
    ? insp.forceAllowed
      ? `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="false" ${forceDisabledAttr}>${t('取消强制')}</button>`
      : `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="true" title="${t('若确认父盘内容完全一致，可跳过 ID 校验直接连接')}" ${forceDisabledAttr}>${t('强制连接')}</button>`
    : '';
  const fixBtnHtml = insp.fixExt
    ? `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-fix-ext="${insp.fixExt}">${tf('改为 {0}', insp.fixExt)}</button>`
    : forceBtnHtml;

  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="st-pinspect-line" title="${escapeDeviceHtml(inlineChain.title || insp.title)}">
        <span class="st-pinspect-title">${escapeDeviceHtml(insp.title)}</span>
        ${inlineChain.html}
      </div>
      ${fixBtnHtml}
    </div>
  `;
}

export function deriveMatrixFromState(state, f) {
  const intent = state.storageAddIntent || 'existing';
  if (intent === 'new-disk') return { driveType: 'HardDisk', sourceMode: 'create' };
  if (intent === 'new-iso') return { driveType: 'DvdDrive', sourceMode: 'create' };
  if (intent === 'physical') {
    return { driveType: f.physicalKind === 'optical' ? 'DvdDrive' : 'HardDisk', sourceMode: 'physical' };
  }
  return { driveType: f.driveType === 'DvdDrive' ? 'DvdDrive' : 'HardDisk', sourceMode: 'existing' };
}

export function applyMatrixSelection(state, f, driveType, sourceMode) {
  const nextDrive = driveType === 'DvdDrive' ? 'DvdDrive' : 'HardDisk';
  const nextSource = sourceMode === 'create' || sourceMode === 'physical' ? sourceMode : 'existing';
  f.driveType = nextDrive;
  f.sourceMode = nextSource;
  if (nextSource === 'existing') {
    state.storageAddIntent = 'existing';
  } else if (nextSource === 'create') {
    state.storageAddIntent = nextDrive === 'DvdDrive' ? 'new-iso' : 'new-disk';
  } else {
    state.storageAddIntent = 'physical';
    f.physicalKind = nextDrive === 'DvdDrive' ? 'optical' : 'disk';
  }
}

export function getStorageAddExistingDiskPath(f) {
  return String(f.existingFilePath ?? f.filePath ?? '');
}

export function getStorageAddNewDiskPath(f) {
  const fallbackDir = String(f?.defaultVhdDir || 'D:\\Hyper-V\\Virtual Hard Disks').replace(/[\\/]+$/, '');
  return String(f.newDiskPath ?? `${fallbackDir}\\new_disk.vhdx`);
}

export function syncIsoOutputFromVolume(f) {
  if (f.isoOutputCustom) return false;
  const vol = String(f.isoVolumeLabel || 'NewISO').trim() || 'NewISO';
  const safeVol = vol.replace(/[\\/:*?"<>|]/g, '_');
  const fallbackDir = String(f?.defaultVhdDir || 'D:\\Hyper-V\\ISO').replace(/[\\/]+$/, '');
  f.isoOutputPath = `${fallbackDir}\\${safeVol}.iso`;
  return true;
}

export function resolvePhysicalSelection(HOST_PHYSICAL_DISKS, items, f) {
  const attachedDiskNums = new Set(
    items.filter((x) => x.diskType === 'Physical' && Number.isFinite(Number(x.diskNumber))).map((x) => Number(x.diskNumber))
  );
  const selectableDisks = HOST_PHYSICAL_DISKS.filter((d) => d.canPassthrough && !attachedDiskNums.has(d.number));
  const selectableSet = new Set(selectableDisks.map((d) => d.number));
  if (!Array.isArray(f.selectedPhysicalDiskNumbers)) {
    const legacyNum = Number(f.selectedPhysicalDiskNumber);
    if (Number.isFinite(legacyNum) && selectableSet.has(legacyNum)) {
      f.selectedPhysicalDiskNumbers = [legacyNum];
    } else {
      f.selectedPhysicalDiskNumbers = selectableDisks[0] ? [selectableDisks[0].number] : [];
    }
  } else {
    f.selectedPhysicalDiskNumbers = f.selectedPhysicalDiskNumbers.map(Number).filter((n) => selectableSet.has(n));
  }
  const activeDiskNum = f.selectedPhysicalDiskNumbers[0] ?? null;
  f.selectedPhysicalDiskNumber = activeDiskNum;
  return {
    attachedDiskNums,
    selectableDisks,
    selectedNumbers: f.selectedPhysicalDiskNumbers,
    selectedSet: new Set(f.selectedPhysicalDiskNumbers),
    activeDiskNum
  };
}

export function resolvePhysicalOpticalSelection(HOST_OPTICAL_DRIVES, items, f) {
  const attachedOpticalIds = new Set(
    items.filter((x) => x.diskType === 'Physical' && x.driveType === 'DvdDrive').map((x) => String(x.pnpDeviceId || x.displayName || '').trim())
  );
  const isOpticalAttached = (o) =>
    attachedOpticalIds.has(String(o.pnpDeviceId || '').trim()) || attachedOpticalIds.has(String(o.model || '').trim());
  const selectableOpticals = HOST_OPTICAL_DRIVES.filter((o) => o.canPassthrough !== false && !isOpticalAttached(o));
  const selectableSet = new Set(selectableOpticals.map((o) => o.id));
  if (!Array.isArray(f.selectedPhysicalOpticalIds)) {
    const legacyId = String(f.selectedPhysicalOpticalId || '');
    if (legacyId && selectableSet.has(legacyId)) {
      f.selectedPhysicalOpticalIds = [legacyId];
    } else {
      f.selectedPhysicalOpticalIds = selectableOpticals[0] ? [selectableOpticals[0].id] : [];
    }
  } else {
    f.selectedPhysicalOpticalIds = f.selectedPhysicalOpticalIds.filter((id) => selectableSet.has(id));
  }
  f.selectedPhysicalOpticalId = f.selectedPhysicalOpticalIds[0] ?? null;
  return {
    isOpticalAttached,
    selectableOpticals,
    selectedIds: f.selectedPhysicalOpticalIds,
    selectedSet: new Set(f.selectedPhysicalOpticalIds)
  };
}

export function isAddStorageConfirmDisabled({
  intent,
  effectiveDriveType,
  generation,
  running,
  vm = null,
  f,
  activeSlot,
  items = [],
  isLive = false,
  liveCreateParentChain = null,
  canWrite = true
}) {
  if (!canWrite) return true;
  const vmStateRaw = String(vm?.state || '').toLowerCase();
  if (vmStateRaw === 'saved' || vmStateRaw === 'paused' || vm?.saved === true || vm?.paused === true) return true;
  if (generation === 1 && running && effectiveDriveType === 'DvdDrive') return true;
  if (!activeSlot) return true;
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
    if (isDisk) {
      if (!raw) return true;
      return inspectExistingPathState(f, effectiveDriveType)?.severity === 'error';
    }
    if (!raw) return false;
    return inspectExistingPathState(f, effectiveDriveType)?.severity === 'error';
  }
  if (intent === 'new-disk') {
    const rawNew = getStorageAddNewDiskPath(f).trim();
    if (!rawNew || inspectNewDiskPathState(f, { items, isLive })?.severity === 'error') return true;
    if (f.vhdType === 'Differencing') {
      return inspectParentDiskState(f, { isLive, liveChain: liveCreateParentChain }).severity !== 'success';
    }
    return Boolean(inspectNewDiskCapState(f));
  }
  if (intent === 'new-iso') {
    const srcRaw = String(f.isoSourceDir || '').trim();
    const outRaw = String(f.isoOutputPath || '').trim();
    if (!srcRaw || !outRaw) return true;
    return inspectNewIsoOutputState(f, { items, isLive })?.severity === 'error';
  }
  if (intent === 'physical') {
    if (f.physicalKind === 'optical') {
      if (generation !== 1 || !Array.isArray(f.selectedPhysicalOpticalIds) || f.selectedPhysicalOpticalIds.length === 0) {
        return true;
      }
      const planned = planStorageSlotBatch(f.selectedPhysicalOpticalIds.length, {
        f,
        activeSlot,
        generation,
        running,
        driveType: 'DvdDrive',
        items
      });
      return planned.length < f.selectedPhysicalOpticalIds.length;
    }
    if (!Array.isArray(f.selectedPhysicalDiskNumbers) || f.selectedPhysicalDiskNumbers.length === 0) return true;
    const planned = planStorageSlotBatch(f.selectedPhysicalDiskNumbers.length, {
      f,
      activeSlot,
      generation,
      running,
      driveType: 'HardDisk',
      items
    });
    return planned.length < f.selectedPhysicalDiskNumbers.length;
  }
  return false;
}

function renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation }) {
  const isDvd = matrixDrive === 'DvdDrive';
  const labels = isDvd
    ? { existing: t('连接文件'), create: t('新建 ISO'), physical: t('物理光驱') }
    : { existing: t('连接文件'), create: t('新建硬盘'), physical: t('物理磁盘') };
  const physDisabled = isDvd && generation !== 1;
  const physMuted = physDisabled ? 'is-muted' : '';

  return `
    <div class="winui-card-row">
      <div class="setting-row-title">${t('添加方式')}</div>
      <div class="isa-pill-track cols-3 st-source-track" role="tablist">
        <button class="isa-pill-btn ${matrixSource === 'existing' ? 'active' : ''}" data-st-matrix-source="existing" type="button">${labels.existing}</button>
        <button class="isa-pill-btn ${matrixSource === 'create' ? 'active' : ''}" data-st-matrix-source="create" type="button">${labels.create}</button>
        <button class="isa-pill-btn ${matrixSource === 'physical' ? 'active' : ''} ${physMuted}" data-st-matrix-source="physical" type="button" ${physDisabled ? t('disabled title="仅第 1 代虚拟机支持直通物理光驱"') : ''}>${labels.physical}</button>
      </div>
    </div>
  `;
}

function renderStorageAddBodyRowsHtml({
  f,
  intent,
  effectiveDriveType,
  generation,
  items,
  HOST_PHYSICAL_DISKS = [],
  HOST_OPTICAL_DRIVES = [],
  headerRowsHtml,
  renderSettingLabelHtml,
  vm = null,
  activeSlot = null,
  running = false,
  isLive = false,
  liveCreateParentChain = null
}) {
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const activePath = isDisk ? getStorageAddExistingDiskPath(f) : String(f.isoPath || '');
    const pathState = inspectExistingPathState(f, effectiveDriveType);
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${isDisk ? t('虚拟磁盘文件路径') : t('ISO 映像文件')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stExistingPathInput" value="${escapeDeviceHtml(activePath)}" placeholder="${isDisk ? 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx' : t('D:\\ISO\\system.iso（可留空以添加空光驱）')}" />
            <button class="winui-btn" id="stExistingBrowseBtn" type="button">${t('浏览')}</button>
          </div>
          <div id="stExistingInspectHost">${pathState ? renderStorageInlineBannerHtml(pathState) : ''}</div>
        </div>
      </div>
    `;
  }

  if (intent === 'new-disk') {
    const vhdType = f.vhdType || 'Dynamic';
    const isDiff = vhdType === 'Differencing';
    const curSizeRaw = String(f.sizeGb ?? '128').trim();
    const curSizeNum = Math.max(1, Number.parseInt(curSizeRaw, 10) || 128);
    const capPos = getCapacityStopPos(curSizeNum);
    const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
    const capEquiv = formatCapacityEquiv(curSizeNum);
    const sectorIdx = getStopIndex(ST_SECTOR_STOPS, f.sectorFormat);
    const sectorStop = ST_SECTOR_STOPS[sectorIdx];
    const blockIdx = getStopIndex(ST_BLOCK_STOPS, f.blockSize);
    const blockStop = ST_BLOCK_STOPS[blockIdx];
    const advOpen = Boolean(f.showAdvancedDiskOptions);
    const savePathState = inspectNewDiskPathState(f, { items, isLive });
    const capNoticeState = inspectNewDiskCapState(f);
    const capNoticeHtml = capNoticeState
      ? renderStorageInlineBannerHtml({
          severity: capNoticeState.severity,
          text: capNoticeState.text,
          actionHtml: capNoticeState.fixVhdx
            ? `<button class="winui-btn st-pinspect-fix-btn" type="button" id="stCapFixVhdxBtn">${t('改存 .vhdx')}</button>`
            : ''
        })
      : '';
    const diskTypeDesc =
      t('动态扩展：按写入块动态分配宿主机空间。\n') +
      t('固定大小：创建时按逻辑容量一次性预分配全部空间。\n') +
      t('差异磁盘：链接只读父盘，仅记录增量写入块。');

    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('虚拟磁盘文件路径')}</span>
            <span class="st-field-hint">${t('按文件扩展名区分 .vhd / .vhdx')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stNewDiskPathInput" value="${escapeDeviceHtml(getStorageAddNewDiskPath(f))}" placeholder="D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx" />
            <button class="winui-btn" id="stNewDiskBrowseBtn" type="button">${t('保存到')}</button>
          </div>
          <div id="stNewDiskPathInspectHost">${savePathState ? renderStorageInlineBannerHtml(savePathState) : ''}</div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml(t('磁盘类型'), diskTypeDesc)}
          <div class="isa-pill-track cols-3 inline-width" role="tablist">
            <button class="isa-pill-btn ${vhdType === 'Dynamic' ? 'active' : ''}" data-st-vhdtype="Dynamic" type="button">${t('动态扩展')}</button>
            <button class="isa-pill-btn ${vhdType === 'Fixed' ? 'active' : ''}" data-st-vhdtype="Fixed" type="button">${t('固定大小')}</button>
            <button class="isa-pill-btn ${vhdType === 'Differencing' ? 'active' : ''}" data-st-vhdtype="Differencing" type="button">${t('差异磁盘')}</button>
          </div>
        </div>
        ${isDiff
            ? `
              <div class="st-field-stack">
                <div class="st-field-head">
                  <span class="st-field-title">${t('父盘路径')}</span>
                  <span class="st-field-hint">${t('容量与扇区格式自动继承父盘')}</span>
                </div>
                <div class="st-input-group">
                  <input type="text" class="winui-textbox is-mono" id="stParentDiskInput" value="${escapeDeviceHtml(f.parentPath || '')}" placeholder="${t('选择只读父盘文件 (.vhd / .vhdx)')}" />
                  <button class="winui-btn" id="stParentBrowseBtn" type="button">${t('浏览')}</button>
                </div>
                <div id="stParentInspectHost">${renderParentInspectHtml(f, { isLive, liveChain: liveCreateParentChain })}</div>
              </div>
            `
            : `
              <div class="st-slider-block">
                <div class="energy-card-head">
                  ${renderSettingLabelHtml(t('虚拟容量'), t('暴露给虚拟机系统的逻辑容量（GiB），.vhd 上限 2040 GiB，.vhdx 上限 64 TiB'))}
                  <div class="energy-val-inline">
                    <input
                      type="text"
                      class="energy-num-input compact-num"
                      id="stNewDiskSizeInput"
                      value="${escapeDeviceHtml(curSizeRaw)}"
                      style="width:${Math.max(2, curSizeRaw.length + 0.5)}ch;"
                    />
                    <span class="energy-num-unit">GiB</span>
                  </div>
                </div>
                ${renderEnergySliderTrackHtml({
                  id: 'stCapacitySlider',
                  max: ST_CAPACITY_STOPS.length - 1,
                  value: Math.round(capPos),
                  ratio: capRatio,
                  tooltipText: `${curSizeNum} GiB${capEquiv}`,
                  tooltipId: 'stCapacityTooltip'
                })}
                <div id="stNewDiskCapInspectHost">${capNoticeHtml}</div>
              </div>
              <div class="winui-card-row" id="stAdvancedToggleRow" style="cursor:pointer;">
                <div class="setting-row-title">${t('高级格式参数')}</div>
                <span class="fi" style="font-size:12px;color:var(--TextFillColorSecondaryBrush);">${advOpen ? '&#xE70E;' : '&#xE70D;'}</span>
              </div>
              ${advOpen
                  ? `
                    <div class="st-adv-slider-grid">
                      <div class="st-adv-slider-col">
                        <div class="energy-card-head">
                          ${renderSettingLabelHtml(
                            t('物理扇区格式'),
                            t('逻辑扇区为来宾寻址单位，物理扇区为底层写入对齐单位：\n默认：不指定扇区参数，采用创建器默认配置。\n512n：逻辑 512 B / 物理 512 B\n512e：逻辑 512 B / 物理 4096 B\n4Kn：逻辑 4096 B / 物理 4096 B')
                          )}
                          <div class="energy-val-inline">
                            <span class="energy-num-input compact-num is-readonly" id="stSectorValText">${escapeDeviceHtml(sectorStop.label)}</span>
                          </div>
                        </div>
                        ${renderEnergySliderTrackHtml({
                          id: 'stSectorSlider',
                          max: ST_SECTOR_STOPS.length - 1,
                          value: sectorIdx,
                          ratio: sectorIdx / Math.max(1, ST_SECTOR_STOPS.length - 1),
                          tooltipText: sectorStop.tip,
                          tooltipId: 'stSectorTooltip'
                        })}
                      </div>
                      <div class="st-adv-slider-col">
                        <div class="energy-card-head">
                          ${renderSettingLabelHtml(
                            t('虚拟块大小'),
                            t('.vhdx 块分配表（BAT）单个有效载荷块大小：\n默认：不指定块大小参数，采用创建器默认配置。\n块越小，稀疏分配粒度越细。块越大，元数据开销越低。')
                          )}
                          <div class="energy-val-inline">
                            <span class="energy-num-input compact-num is-readonly" id="stBlockNumText">${escapeDeviceHtml(blockStop.num)}</span>
                            <span class="energy-num-unit" id="stBlockUnitText" style="${blockStop.unit ? '' : 'display:none;'}">${escapeDeviceHtml(blockStop.unit)}</span>
                          </div>
                        </div>
                        ${renderEnergySliderTrackHtml({
                          id: 'stBlockSlider',
                          max: ST_BLOCK_STOPS.length - 1,
                          value: blockIdx,
                          ratio: blockIdx / Math.max(1, ST_BLOCK_STOPS.length - 1),
                          tooltipText: blockStop.tip,
                          tooltipId: 'stBlockTooltip'
                        })}
                      </div>
                    </div>
                  `
                  : ''}
            `}
      </div>
    `;
  }

  if (intent === 'new-iso') {
    const isoOutState = inspectNewIsoOutputState(f, { items, isLive });
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('来源目录')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoSourceInput" value="${escapeDeviceHtml(f.isoSourceDir || '')}" placeholder="C:\\Drivers\\Package" />
            <button class="winui-btn" id="stIsoFolderBrowseBtn" type="button">${t('浏览')}</button>
          </div>
        </div>
        <div class="winui-card-row">
          <div class="setting-row-title">${t('卷标')}</div>
          <input type="text" class="winui-textbox" id="stIsoVolumeInput" style="width:240px;" value="${escapeDeviceHtml(f.isoVolumeLabel || '')}" placeholder="NewISO" />
        </div>
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('输出路径')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoOutputInput" value="${escapeDeviceHtml(f.isoOutputPath || '')}" placeholder="D:\\Hyper-V\\ISO\\output.iso" />
            <button class="winui-btn" id="stIsoOutputBrowseBtn" type="button">${t('保存到')}</button>
          </div>
          <div id="stNewIsoInspectHost">${isoOutState ? renderStorageInlineBannerHtml(isoOutState) : ''}</div>
        </div>
      </div>
    `;
  }

  // intent === 'physical' (merged inside the same GroupedCard as headerRowsHtml per WinUI 3 VmStorageSettingsView.Add.cs)
  const safePhysicalDisks = Array.isArray(HOST_PHYSICAL_DISKS) ? HOST_PHYSICAL_DISKS : [];
  const safeOpticalDrives = Array.isArray(HOST_OPTICAL_DRIVES) ? HOST_OPTICAL_DRIVES : [];
  const { attachedDiskNums, selectedSet: selectedDiskSet } = resolvePhysicalSelection(safePhysicalDisks, items, f);
  const showOptical = f.physicalKind === 'optical';
  const { isOpticalAttached, selectedSet: selectedOpticalSet } = resolvePhysicalOpticalSelection(safeOpticalDrives, items, f);

  const sortedPhysicalDisks = sortPickerByAvailability(safePhysicalDisks, (d) => {
    const assignedElsewhere = Boolean(d.ownerVmId && vm?.id && String(d.ownerVmId).toLowerCase() !== String(vm.id).toLowerCase());
    if (d.canPassthrough && !attachedDiskNums.has(d.number) && !assignedElsewhere) return 0;
    return attachedDiskNums.has(d.number) || assignedElsewhere ? 1 : 2;
  });

  const diskPickerHtml =
    sortedPhysicalDisks.length === 0
      ? `<div class="st-phys-empty" style="font-size:13px;color:var(--TextFillColorSecondaryBrush);opacity:0.65;padding:4px 0;">${t('未检测到宿主机物理磁盘')}</div>`
      : sortedPhysicalDisks.map((d) => {
          const alreadyAddedHere = attachedDiskNums.has(d.number) || Boolean(d.ownerVmId && vm?.id && String(d.ownerVmId).toLowerCase() === String(vm.id).toLowerCase());
          const assignedElsewhere = !alreadyAddedHere && Boolean(d.ownerVmId);
          const disabled = !d.canPassthrough || alreadyAddedHere || assignedElsewhere;
          const sel = !disabled && selectedDiskSet.has(d.number);
          const isOnline = d.isOffline === false || String(d.status || '').toLowerCase() === 'online';
          const isOffline = d.isOffline === true || String(d.status || '').toLowerCase() === 'offline';
          const statusText = isOnline ? t('联机') : isOffline ? t('脱机') : (d.status ? t(d.status) : '');
          const reasonText = t(d.unavailabilityReason) || t('当前不可作为直通磁盘');
          const tagHtml = alreadyAddedHere
            ? `<span class="dev-picker-tag">${t('已分配给当前虚拟机')}</span>`
            : assignedElsewhere
              ? `<span class="dev-picker-tag">${t('已分配给其他虚拟机')}</span>`
              : !d.canPassthrough
                ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">${t('不可直通')}</span><button class="setting-info-btn" style="width:20px;height:20px;min-width:20px;min-height:20px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
                : `<span class="dev-picker-tag">${t('可直通')}</span>`;
          const subSpans = [tf('磁盘 {0}', d.number), statusText]
            .filter(Boolean)
            .map((part) => `<span class="dev-b-sub-part">${escapeDeviceHtml(part)}</span>`)
            .join('');
          const tagName = disabled ? 'div' : 'button';
          return `
            <${tagName}
              class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
              ${disabled ? '' : `data-phys-disk="${d.number}" type="button"`}
            >
              <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
              <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xEC59;</span></div>
              <div style="min-width:0;">
                <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(d.friendlyName)}</div>
                <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  ${subSpans}
                </div>
              </div>
              <div class="dev-picker-meta-right">
                ${tagHtml}
                <span class="dev-status-muted">${escapeDeviceHtml(d.sizeText)}</span>
              </div>
            </${tagName}>
          `;
        }).join('');

  const opticalPickerHtml =
    generation !== 1
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status">
          <span class="winui-floating-banner-badge">${ST_PARENT_BADGE_GLYPHS.warning}</span>
          <div class="st-pinspect-line">
            <span class="st-pinspect-title">${t('第 2 代虚拟机不支持物理光驱直通（仅第 1 代 IDE 支持）')}</span>
          </div>
          <button class="winui-btn st-pinspect-fix-btn" id="stSwitchToVirtualDvdBtn" type="button">${t('改用连接文件')}</button>
        </div>
      `
      : safeOpticalDrives.length === 0
        ? `<div class="st-phys-empty" style="font-size:13px;color:var(--TextFillColorSecondaryBrush);opacity:0.65;padding:4px 0;">${t('未检测到宿主机物理光驱')}</div>`
        : sortPickerByAvailability(safeOpticalDrives, (o) => {
            const added = isOpticalAttached(o);
            const assignedElsewhere = !added && Boolean(o.ownerVmId && vm?.id && String(o.ownerVmId).toLowerCase() !== String(vm.id).toLowerCase());
            const canPass = o.canPassthrough !== false;
            if (!added && !assignedElsewhere && canPass) return 0;
            return added || assignedElsewhere ? 1 : 2;
          }).map((o) => {
            const alreadyAddedHere = isOpticalAttached(o) || Boolean(o.ownerVmId && vm?.id && String(o.ownerVmId).toLowerCase() === String(vm.id).toLowerCase());
            const assignedElsewhere = !alreadyAddedHere && Boolean(o.ownerVmId);
            const canPass = o.canPassthrough !== false;
            const disabled = !canPass || alreadyAddedHere || assignedElsewhere;
            const sel = !disabled && selectedOpticalSet.has(o.id);
            const reasonText = t(o.unavailabilityReason) || t('当前不可作为直通光驱');
            const tagHtml = alreadyAddedHere
              ? `<span class="dev-picker-tag">${t('已分配给当前虚拟机')}</span>`
              : assignedElsewhere
                ? `<span class="dev-picker-tag">${t('已分配给其他虚拟机')}</span>`
                : !canPass
                  ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">${t('不可直通')}</span><button class="setting-info-btn" style="width:20px;height:20px;min-width:20px;min-height:20px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
                  : `<span class="dev-picker-tag">${t('可直通')}</span>`;
            const tagName = disabled ? 'div' : 'button';
            return `
              <${tagName}
                class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
                ${disabled ? '' : `data-phys-optical="${escapeDeviceHtml(o.id)}" type="button"`}
              >
                <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
                <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xE958;</span></div>
                <div style="min-width:0;">
                  <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(o.model)}</div>
                  ${o.drive ? `<div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"><span class="dev-b-sub-part">${escapeDeviceHtml(o.drive)}</span></div>` : ''}
                </div>
                <div class="dev-picker-meta-right">
                  ${tagHtml}
                  <span class="dev-status-muted">${escapeDeviceHtml(o.drive || '')}</span>
                </div>
              </${tagName}>
            `;
          }).join('');

  const selectedBatchCount = showOptical
    ? (generation === 1 ? selectedOpticalSet.size : 0)
    : selectedDiskSet.size;
  const plannedBatchSlots = selectedBatchCount > 0
    ? planStorageSlotBatch(selectedBatchCount, {
        f,
        activeSlot,
        generation,
        running,
        driveType: showOptical ? 'DvdDrive' : 'HardDisk',
        items
      })
    : [];
  let batchFeedbackHtml = '';
  if (!(showOptical && generation !== 1) && selectedBatchCount > 0) {
    if (plannedBatchSlots.length < selectedBatchCount) {
      batchFeedbackHtml = `<div style="margin-top:8px;">${renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('可用插槽不足，请减少所选设备')
      })}</div>`;
    } else if (selectedBatchCount > 1) {
      batchFeedbackHtml = `<div style="margin-top:8px;">${renderStorageInlineBannerHtml({
        severity: 'info',
        text: tf('已选 {0} 项，将从所选插槽起依次挂载', selectedBatchCount)
      })}</div>`;
    }
  }

  const physInnerHtml =
    showOptical && generation !== 1
      ? `<div class="st-field-stack st-phys-group-row">${opticalPickerHtml}</div>`
      : `
        <div class="st-field-stack st-phys-group-row" style="padding:12px 16px;">
          <div class="dev-picker-list">
            ${showOptical ? opticalPickerHtml : diskPickerHtml}
          </div>
          ${batchFeedbackHtml}
        </div>
      `;

  return `
    <div class="winui-card" style="margin-bottom:0;">
      ${headerRowsHtml || ''}
      ${physInnerHtml}
    </div>
  `;
}

export function renderStorageSlotGridHtml({
  slotMeta,
  controllerType,
  controllerNumber,
  location,
  generation = null,
  typeAttr = 'data-st-ctrl-type',
  numberId = 'stCtrlNumberSelect',
  locationId = 'stCtrlLocationSelect',
  disabled = false
}) {
  const supportsScsi = slotMeta.types.includes('SCSI');
  const supportsIde = slotMeta.types.includes('IDE');
  const showIdePill = generation === 1 ? true : generation === 2 ? false : supportsIde;
  const selDisabledAttr = disabled ? 'disabled' : '';

  return `
    <div class="dev-slot-grid">
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('控制器')}</label>
        <div class="isa-pill-track">
          <button class="isa-pill-btn ${controllerType === 'SCSI' ? 'active' : ''}" ${typeAttr}="SCSI" ${disabled || !supportsScsi ? 'disabled' : ''} type="button">SCSI</button>
          ${showIdePill ? `<button class="isa-pill-btn ${controllerType === 'IDE' ? 'active' : ''}" ${typeAttr}="IDE" ${disabled || !supportsIde ? 'disabled' : ''} type="button">IDE</button>` : ''}
        </div>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('编号')}</label>
        <select class="winui-select" id="${numberId}" ${selDisabledAttr}>
          ${slotMeta.numbers.map((n) => `<option value="${n}" ${Number(controllerNumber) === n ? 'selected' : ''}>${tf('控制器 {0}', n)}</option>`).join('')}
        </select>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('位置')}</label>
        <select class="winui-select" id="${locationId}" ${selDisabledAttr}>
          ${slotMeta.locs.length > 0
              ? slotMeta.locs.map((loc) => `<option value="${loc}" ${Number(location) === loc ? 'selected' : ''}>${tf('位置 {0}', loc)}</option>`).join('')
              : `<option value="" disabled selected>${t('无空闲位置')}</option>`}
        </select>
      </div>
    </div>
  `;
}

function renderManualSlotGridHtml({ f, slotMeta, generation = null }) {
  return renderStorageSlotGridHtml({
    slotMeta,
    controllerType: f.controllerType,
    controllerNumber: f.controllerNumber,
    location: f.location,
    generation
  });
}

function renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount = 1, renderSettingLabelHtml }) {
  const autoPreview =
    f.autoLocation && activeSlot
      ? batchCount > 1
        ? tf('{0} 控制器 {1}（起始位置 {2}）', activeSlot.controllerType, activeSlot.controllerNumber, activeSlot.location)
        : tf('{0} 控制器 {1}（位置 {2}）', activeSlot.controllerType, activeSlot.controllerNumber, activeSlot.location)
      : '';
  const autoSlotHelp = t('开启后自动分配可用控制器与位置，关闭后可手动指定控制器、编号和插槽位置');

  return `
    <div class="winui-card" style="margin-bottom:0;">
      <div class="winui-card-row">
        ${
          typeof renderSettingLabelHtml === 'function'
            ? renderSettingLabelHtml(t('自动选择插槽'), autoSlotHelp)
            : `<div class="setting-row-title">${t('自动选择插槽')}</div>`
        }
        <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
          ${autoPreview ? `<span style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(autoPreview)}</span>` : ''}
          <div class="winui-switch ${f.autoLocation ? 'on' : ''}" id="stAutoSlotSwitch" data-custom-switch="true" role="switch" aria-checked="${f.autoLocation}">
            <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
          </div>
        </div>
      </div>
      ${!f.autoLocation ? renderManualSlotGridHtml({ f, slotMeta, generation }) : ''}
    </div>
  `;
}

export function renderStorageAddLayoutHtml({ state, f, intent, effectiveDriveType, slotMeta, activeSlot, generation, running, vm = null, items, HOST_PHYSICAL_DISKS, HOST_OPTICAL_DRIVES, renderSettingLabelHtml, addActionBtnsHtml = '', setPageTabsTrailingAction = null, isLive = false, liveCreateParentChain = null, unresolvedBannerHtml = '' }) {
  const { driveType: matrixDrive, sourceMode: matrixSource } = deriveMatrixFromState(state, f);
  const hideSlotBecauseGen2Optical = intent === 'physical' && f.physicalKind === 'optical' && generation !== 1;
  const gen1RunningDvdBlocked = generation === 1 && running && effectiveDriveType === 'DvdDrive';
  const hideSlotCard = hideSlotBecauseGen2Optical || gen1RunningDvdBlocked;
  const pivotOpts = { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction };

  const topNavHtml = renderPivotTrackHtml(
    `
      <button class="st-pivot-btn ${matrixDrive === 'HardDisk' ? 'active' : ''}" data-st-matrix-drive="HardDisk" type="button" role="tab" aria-selected="${matrixDrive === 'HardDisk'}">
        <span class="fi" style="font-size:15px;">&#xEDA2;</span>
        <span>${t('硬盘')}</span>
      </button>
      <button class="st-pivot-btn ${matrixDrive === 'DvdDrive' ? 'active' : ''}" data-st-matrix-drive="DvdDrive" type="button" role="tab" aria-selected="${matrixDrive === 'DvdDrive'}">
        <span class="fi" style="font-size:15px;">&#xE958;</span>
        <span>${t('光驱')}</span>
      </button>
    `,
    addActionBtnsHtml,
    pivotOpts
  );
  const headerRowsHtml = renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation });

  const bodyRowsHtml = renderStorageAddBodyRowsHtml({
    f,
    intent,
    effectiveDriveType,
    generation,
    items,
    HOST_PHYSICAL_DISKS,
    HOST_OPTICAL_DRIVES,
    headerRowsHtml,
    renderSettingLabelHtml,
    vm,
    activeSlot,
    running,
    isLive,
    liveCreateParentChain
  });
  const vmStateRaw = String(vm?.state || '').toLowerCase();
  const isInvalidAddState = vmStateRaw === 'saved' || vmStateRaw === 'paused' || vm?.saved === true || vm?.paused === true;
  const addStateNoticeHtml = isInvalidAddState
    ? renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('请在虚拟机已关机或正在运行时添加设备')
      })
    : '';
  const gen1RunningDvdNoticeHtml = gen1RunningDvdBlocked
    ? renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('第 1 代虚拟机运行中不支持热添加光驱，请先关机')
      })
    : '';
  const batchCount =
    intent === 'physical'
      ? f.physicalKind === 'optical'
        ? (f.selectedPhysicalOpticalIds?.length || 0)
        : (f.selectedPhysicalDiskNumbers?.length || 0)
      : 1;

  return `
    <div class="dev-stack">
      ${unresolvedBannerHtml}
      ${topNavHtml}
      ${bodyRowsHtml}
      ${gen1RunningDvdNoticeHtml}
      ${addStateNoticeHtml}
      ${hideSlotCard ? '' : renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount, renderSettingLabelHtml })}
    </div>
  `;
}

export function ensureStorageSettingsDraft(state, vm, item) {
  const prev = state.storageSettingsDraft;
  const itemKey = getStorageItemStableKey(item);
  if (prev && prev.vmId === vm.id && (prev.itemId === item.id || (itemKey && prev.itemKey === itemKey))) {
    prev.itemId = item.id;
    prev.itemKey = itemKey;
    return prev;
  }
  const vhdMeta = normalizeVirtualDiskType(item);
  const rawCapGiB = Number(item.virtualCapacityGiB);
  const capGb = Math.max(
    1,
    Math.round(
      (Number.isFinite(rawCapGiB) && rawCapGiB > 0
        ? rawCapGiB
        : parseStorageSizeGiB(item.capacityTextBinary || item.capacityText || item.sizeTextBinary || item.sizeText)) || 128
    )
  );
  const rawItemPath = String(item.path || 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx');
  const defaultExportPath = /\.(vhdx?|vhd)$/i.test(rawItemPath)
    ? rawItemPath.replace(/(?:_diff)?(\.(?:vhdx?|vhd))$/i, '_full$1')
    : `${rawItemPath}_full.vhdx`;
  const draft = {
    vmId: vm.id,
    itemId: item.id,
    itemKey,
    parentPath: item.parentPath || '',
    ignoreParentId: false,
    exportOpen: false,
    exportPath: defaultExportPath,
    mergeDepth: 1,
    mergeConfirm: false,
    resizeGb: String(capGb),
    targetVhdType: vhdMeta.vhdType === 'Fixed' ? 'Fixed' : 'Dynamic',
    mediaPath: item.path || '',
    controllerType: item.controllerType || 'SCSI',
    controllerNumber: Number(item.controllerNumber ?? 0),
    controllerLocation: Number(item.controllerLocation ?? 0),
    activeTab: 'disk'
  };
  state.storageSettingsDraft = draft;
  return draft;
}
