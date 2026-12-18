import { formatStorageFileName, getSteppedStopPos, renderStorageInlineBannerHtml } from './shared.js';
import { t, tf } from '../i18n.js';
import { normalizeStorageVhdMeta, parseStorageSizeGb } from '../ui-design-data.js';
import { formatBinaryBytes, formatBinaryFromGiB, normalizeBinaryStorageUnitText } from '../vm-conditions.js';
import { isVmPoweredOff, normalizeVmStateKey } from '../vm-state.js';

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
    '{0}。{1}\n请检查操作是否完成，并核对磁盘和设备的当前状态。本次运行期间，ExHyperV 已暂停对这台虚拟机的存储设置更改。',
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
  if (!vm || typeof vm !== 'object' || vm._empty) return 'Unknown';
  const key = normalizeVmStateKey(vm);
  if (key === 'saved' || key === 'fastsaved' || key === 'hibernated' || vm.saved === true) return 'Saved';
  if (key === 'paused' || key === 'suspended' || vm.paused === true) return 'Paused';
  if (key === 'running') return 'Running';
  if (key === 'poweredoff' || key === 'off') {
    return isVmPoweredOff(vm) ? 'PoweredOff' : 'Other';
  }
  if (!key || key === 'unknown') return 'Unknown';
  return 'Other';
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
  return formatBinaryBytes(bytes, maxDecimals);
}

export function formatStorageFromGiBBinary(gib, decimals = 1) {
  const num = Number(gib);
  if (!Number.isFinite(num) || num <= 0) return t('容量未知');
  return formatBinaryFromGiB(num, decimals);
}

export function toBinaryStorageUnitText(rawText) {
  return normalizeBinaryStorageUnitText(rawText);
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

export const ST_CAPACITY_STOPS = [16, 32, 40, 50, 64, 80, 100, 128, 160, 200, 256, 320, 512, 768, 1024, 1536, 2048, 4096];

export function isAttachedDisk(path, items, replacing = null) {
  return matchesAttachment(path, items, replacing, 'path');
}

export function isAttachedAncestor(path, items, replacing = null) {
  return matchesAttachment(path, items, replacing, 'parentPath');
}

function matchesAttachment(path, items, replacing, field) {
  const normalize = value => String(value || '').trim().replaceAll('/', '\\').toLowerCase();
  const target = normalize(path);
  return !!target && items.some(d => d.driveType === 'HardDisk' && d.diskType === 'Virtual' &&
    d !== replacing && (replacing?.id == null || d.id !== replacing.id) && normalize(d[field]) === target);
}

export function findAttachedParent(f, items) {
  const normalize = value => String(value || '').trim().replaceAll('/', '\\').toLowerCase();
  const path = normalize(f.parentPath);
  if (f.vhdType !== 'Differencing' || !path) return null;
  return items.find(item => item.driveType === 'HardDisk' && item.diskType === 'Virtual' &&
    normalize(item.path) === path) || null;
}

export function isNewDiskVhd(f) {
  return /\.vhd$/i.test(getStorageAddNewDiskPath(f).trim());
}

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

export { normalizeCoreChainStatus, normalizePhysicalDrivePath };
