/**
 * Mode switcher + Live Server state/operations adapter for ExHyperV.WoW.
 * Default mode is 'demo' (offline static demo data, zero network probes).
 * Switching to 'live' connects to ExHyperV.Server and maps Core APIs & telemetry into the UI.
 */

import { OS_TYPES } from './ui-design-data.js';
import { createServerClient, pickField } from './server-client.js';
import { getLocaleTag, t, tf, tk } from './i18n.js';
import { RUNNING_STATES, isVmRunningState, normalizeVmState } from './vm-state.js';
import { normalizeWorkspaceConditions } from './vm-conditions.js';

const STORAGE_PROFILES_KEY = 'exhyperv.wow.remoteProfiles';
const STORAGE_PREFS_KEY = 'exhyperv.wow.remotePrefs';

function mapVmStateText(state) {
  const map = {
    Running: t('运行中'),
    PoweredOff: t('已关机'),
    Saved: t('已保存'),
    FastSaved: t('已保存'),
    Hibernated: t('已休眠'),
    Suspended: t('已暂停'),
    Paused: t('已暂停'),
    Starting: t('正在启动'),
    WaitingToStart: t('等待启动'),
    ShuttingDown: t('正在关机'),
    Stopping: t('正在停止'),
    Saving: t('正在保存'),
    FastSaving: t('正在保存'),
    Suspending: t('正在暂停'),
    Resuming: t('正在恢复'),
    MergingDisks: t('正在合并磁盘'),
    ForceShuttingDown: t('正在强制关机'),
    ForceRestarting: t('正在重启'),
    Processing: t('正在处理'),
    NotApplicable: t('不适用'),
    InTest: t('测试中'),
    Deferred: t('已延期'),
    Unknown: t('未知状态'),
    Other: t('其他状态')
  };
  return map[state] || state || t('未知状态');
}

export function resolveOsDisplay(osType) {
  const raw = String(osType || '').trim();
  if (!raw) return { osText: 'Windows', osIcon: 'Windows.svg', osImage: '/ui-design/os/Windows.svg' };
  const exact = OS_TYPES.find((item) => item.toLowerCase() === raw.toLowerCase());
  const matched = exact || OS_TYPES.find((item) => raw.toLowerCase().includes(item.toLowerCase()));
  const iconName = matched ? `${matched}.svg` : 'Windows.svg';
  return {
    osText: matched || raw,
    osIcon: iconName,
    osImage: `/ui-design/os/${iconName}`
  };
}

export function formatTimespanText(raw) {
  if (!raw) return '00:00:00';
  if (typeof raw === 'string') {
    const match = raw.trim().match(/^(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})/);
    if (match) {
      const days = Number(match[1] || 0);
      const hours = days * 24 + Number(match[2] || 0);
      return `${String(hours).padStart(2, '0')}:${match[3]}:${match[4]}`;
    }
    return raw.split('.')[0] || '00:00:00';
  }
  return '00:00:00';
}

const UMA_DEDICATED_THRESHOLD_BYTES = 512 * 1024 * 1024;
const BYTES_PER_GIB = 1024 ** 3;

function formatTrimmedDecimals(val, maxDecimals = 2) {
  return Number(val.toFixed(maxDecimals)).toString();
}

export function formatBytesCompact(bytes, { binary = false, maxDecimals = 2 } = {}) {
  const units = binary ? ['B', 'KiB', 'MiB', 'GiB', 'TiB'] : ['B', 'KB', 'MB', 'GB', 'TB'];
  const val = Number(bytes);
  if (!Number.isFinite(val) || val <= 0) return `0 ${units[0]}`;
  let unit = 0;
  let cur = val;
  while (cur >= 1024 && unit < units.length - 1) {
    cur /= 1024;
    unit++;
  }
  if (unit === 0) return `${Math.max(1, Math.round(cur))} ${units[0]}`;
  const clamped = Math.max(0, Math.min(2, Number(maxDecimals) || 0));
  return `${formatTrimmedDecimals(cur, clamped)} ${units[unit]}`;
}

export function formatBytesBinary(bytes, maxDecimals = 2) {
  return formatBytesCompact(bytes, { binary: true, maxDecimals });
}

export function formatRateBytes(bytesPerSec) {
  const val = Number(bytesPerSec);
  if (!Number.isFinite(val) || val <= 0) return '0 B/s';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  let cur = val;
  while (cur >= 1024 && unit < units.length - 1) {
    cur /= 1024;
    unit++;
  }
  if (unit === 0 && cur < 1) {
    return `${formatTrimmedDecimals(Math.max(0.01, cur), 2)} B/s`;
  }
  return `${formatTrimmedDecimals(cur, 2)} ${units[unit]}/s`;
}

export function formatBitRate(bytesPerSec) {
  const bits = Number(bytesPerSec || 0) * 8;
  if (!Number.isFinite(bits) || bits <= 0) return '0 Kbps';
  if (bits >= 1e9) return `${(bits / 1e9).toFixed(2)} Gbps`;
  if (bits >= 1e6) return `${(bits / 1e6).toFixed(1)} Mbps`;
  if (bits >= 1e3) return `${Math.round(bits / 1e3)} Kbps`;
  return `${Math.max(1, Math.round(bits))} bps`;
}

function toNullableBool(value) {
  return typeof value === 'boolean' ? value : null;
}

function toNullableNumber(value) {
  if (value === null || value === undefined || value === '') return null;
  const n = Number(value);
  return Number.isFinite(n) ? n : null;
}

function toNullablePercent(value) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return null;
  return Number(Math.max(0, value).toFixed(1));
}

function cleanVendorName(raw) {
  const s = String(raw ?? '').trim();
  if (!s) return '';
  const low = s.toLowerCase();
  return low === 'default' || low === 'unknown' ? '' : s;
}

function normalizeGpuDeviceId(raw) {
  let id = String(raw ?? '').trim().toUpperCase();
  if (!id) return '';
  if (id.startsWith('\\\\?\\')) id = id.slice(4);
  const braceIdx = id.indexOf('{');
  if (braceIdx !== -1) id = id.slice(0, braceIdx);
  return id.replace(/\\/g, '#').replace(/#+$/, '');
}

function extractPcieCardKey(path) {
  const s = String(path ?? '').trim();
  if (!s) return '';
  return /#PCI\([0-9a-f]{4}\)$/i.test(s) ? s.slice(0, -3).toUpperCase() : '';
}

function sanitizeDiagnosticText(text) {
  return String(text ?? '')
    .trim()
    .replace(/\uFF1B/g, '\uFF0C')
    .replace(/;/g, ',')
    .replace(/\u00B7/g, ',');
}

export function resolveDiskNumberForPath(filePath, hostDisks = []) {
  const raw = String(filePath ?? '').trim();
  if (!raw) return null;
  const physMatch = raw.match(/PhysicalDrive(\d+)/i);
  if (physMatch) return Number(physMatch[1]);
  if (!Array.isArray(hostDisks) || hostDisks.length === 0) return null;
  const normalized = (raw.startsWith('\\\\?\\') ? raw.slice(4) : raw).replace(/\//g, '\\');
  const lowPath = normalized.toLowerCase();
  let bestDisk = null;
  let bestLen = -1;
  for (const disk of hostDisks) {
    if (!disk || disk.offline === true || disk.isOffline === true) continue;
    const roots = Array.isArray(disk.volumePaths) ? disk.volumePaths : [];
    for (const rootRaw of roots) {
      const cleaned = String(rootRaw ?? '').trim().replace(/\//g, '\\');
      if (!cleaned) continue;
      const root = cleaned.endsWith('\\') ? cleaned : `${cleaned}\\`;
      if (lowPath.startsWith(root.toLowerCase()) && root.length > bestLen) {
        bestLen = root.length;
        bestDisk = Number(disk.number);
      }
    }
  }
  return Number.isFinite(bestDisk) ? bestDisk : null;
}

const SCHEDULER_ENUM = ['Classic', 'Core', 'Root', 'Unknown'];
function mapSchedulerType(raw) {
  if (raw === null || raw === undefined) return null;
  if (typeof raw === 'number' && Number.isInteger(raw)) {
    return SCHEDULER_ENUM[raw] ?? 'Unknown';
  }
  if (typeof raw === 'object') return null;
  const s = String(raw).trim();
  if (!s) return null;
  if (/^\d+$/.test(s)) return SCHEDULER_ENUM[Number(s)] ?? 'Unknown';
  const hit = SCHEDULER_ENUM.find((item) => item.toLowerCase() === s.toLowerCase());
  return hit || s;
}

const HV_CHECK_STATE_ENUM = ['NotChecked', 'Passed', 'NotReady', 'Unknown'];
function mapHyperVCheckState(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return HV_CHECK_STATE_ENUM[raw] ?? 'Unknown';
  const s = String(raw ?? '').trim();
  if (!s) return 'Unknown';
  if (/^\d+$/.test(s)) return HV_CHECK_STATE_ENUM[Number(s)] ?? 'Unknown';
  return HV_CHECK_STATE_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const HV_DIAG_KIND_ENUM = [
  'None',
  'NotRunning',
  'NotFound',
  'Timeout',
  'AccessDenied',
  'InvalidNamespace',
  'InvalidClass',
  'ProviderFailure',
  'ConnectionFailure',
  'InvalidData',
  'QueryFailed',
  'ServiceDisabled',
  'ExecutableMissing'
];
function mapHyperVDiagnosticKind(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return HV_DIAG_KIND_ENUM[raw] ?? 'None';
  const s = String(raw ?? '').trim();
  if (!s) return 'None';
  if (/^\d+$/.test(s)) return HV_DIAG_KIND_ENUM[Number(s)] ?? 'None';
  return HV_DIAG_KIND_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

function mapHyperVCheckResult(raw, stageFallback) {
  if (!raw || typeof raw !== 'object') {
    return { stage: stageFallback, state: 'NotChecked', diagnosticKind: 'None', message: '' };
  }
  return {
    stage: String(pickField(raw, 'Stage', 'stage') ?? stageFallback),
    state: mapHyperVCheckState(pickField(raw, 'State', 'state')),
    diagnosticKind: mapHyperVDiagnosticKind(pickField(raw, 'DiagnosticKind', 'diagnosticKind')),
    message: sanitizeDiagnosticText(pickField(raw, 'Message', 'message')),
    failure: pickField(raw, 'Failure', 'failure') ?? null
  };
}

function resolveHyperVDiagnostics(hvDiag) {
  if (!hvDiag || typeof hvDiag !== 'object') {
    return { serviceState: 'unknown', isReady: false, isInstalled: null, diagnostics: null };
  }
  const hasStructuredStages =
    pickField(hvDiag, 'Hypervisor', 'hypervisor') != null ||
    pickField(hvDiag, 'Vmms', 'vmms') != null ||
    pickField(hvDiag, 'Wmi', 'wmi') != null;
  const hvReady = pickField(hvDiag, 'IsReady', 'isReady') === true;
  const hvInstalledRaw = pickField(hvDiag, 'IsInstalled', 'isInstalled');
  const hvInstalled = typeof hvInstalledRaw === 'boolean' ? hvInstalledRaw : null;
  const hypervisor = mapHyperVCheckResult(pickField(hvDiag, 'Hypervisor', 'hypervisor'), 'Hypervisor');
  const vmms = mapHyperVCheckResult(pickField(hvDiag, 'Vmms', 'vmms'), 'Vmms');
  const wmi = mapHyperVCheckResult(pickField(hvDiag, 'Wmi', 'wmi'), 'Wmi');
  const vmmsServiceRaw = pickField(hvDiag, 'VmmsService', 'vmmsService') || null;
  const vmmsImageRaw = vmmsServiceRaw ? pickField(vmmsServiceRaw, 'Image', 'image') || null : null;
  const vmmsResolvedPath = String(pickField(vmmsImageRaw, 'ResolvedPath', 'resolvedPath') || '').trim();
  const statusText = sanitizeDiagnosticText(pickField(hvDiag, 'StatusText', 'statusText'));

  let serviceState = 'unknown';
  let message = statusText;
  if (hvReady) {
    serviceState = 'ready';
    message = '';
  } else if (hasStructuredStages) {
    if (hypervisor.state === 'NotReady') {
      serviceState = 'inactive';
      message = hypervisor.message || statusText;
    } else if (hypervisor.state !== 'Passed') {
      serviceState = 'unknown';
      message = hypervisor.message || statusText;
    } else if (vmms.state === 'NotReady') {
      message = vmms.message || statusText;
      if (vmms.diagnosticKind === 'NotRunning') serviceState = 'vmms-stopped';
      else if (vmms.diagnosticKind === 'ServiceDisabled') serviceState = 'vmms-disabled';
      else if (vmms.diagnosticKind === 'ExecutableMissing') serviceState = 'vmms-exe-missing';
      else if (vmms.diagnosticKind === 'NotFound') serviceState = 'vmms-missing';
      else serviceState = 'unknown';
    } else if (vmms.state !== 'Passed') {
      serviceState = 'unknown';
      message = vmms.message || statusText;
    } else if (wmi.diagnosticKind === 'Timeout' || wmi.diagnosticKind === 'AccessDenied') {
      serviceState = 'unknown';
      message = wmi.message || statusText;
    } else {
      serviceState = 'wmi-error';
      message = wmi.message || statusText;
    }
  } else {
    const legacyVmmsState = String(pickField(vmmsServiceRaw, 'State', 'state') || '');
    if (hvInstalled === false) serviceState = 'vmms-missing';
    else if (legacyVmmsState && legacyVmmsState !== 'Running') serviceState = 'vmms-stopped';
    else serviceState = 'unknown';
  }

  return {
    serviceState,
    isReady: hvReady,
    isInstalled: hvInstalled,
    diagnostics: {
      isReady: hvReady,
      isInstalled: hvInstalled,
      statusText,
      message,
      hypervisor,
      vmms,
      wmi,
      vmmsService: vmmsServiceRaw,
      vmmsResolvedPath,
      firstIssue: pickField(hvDiag, 'FirstIssue', 'firstIssue') ?? null
    }
  };
}

const DISK_ACCESS_KIND_ENUM = [
  'Normal',
  'Missing',
  'VmSavedOrPaused',
  'VmRunning',
  'HostMounted',
  'LockedExternal',
  'ParentInUse',
  'Unavailable'
];
function mapDiskAccessKind(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return DISK_ACCESS_KIND_ENUM[raw] ?? 'Unavailable';
  const s = String(raw ?? '').trim();
  if (!s) return 'Unavailable';
  if (/^\d+$/.test(s)) return DISK_ACCESS_KIND_ENUM[Number(s)] ?? 'Unavailable';
  return DISK_ACCESS_KIND_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const PARTITION_LAYOUT_ENUM = ['Unavailable', 'Regular', 'NoTailSpace', 'Empty', 'Conservative', 'Corrupt'];
function mapPartitionLayoutMode(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PARTITION_LAYOUT_ENUM[raw] ?? 'Unavailable';
  const s = String(raw ?? '').trim();
  if (!s) return 'Unavailable';
  if (/^\d+$/.test(s)) return PARTITION_LAYOUT_ENUM[Number(s)] ?? 'Unavailable';
  return PARTITION_LAYOUT_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const DISK_CHAIN_STATUS_ENUM = [
  'Complete',
  'Missing',
  'Locked',
  'HostMounted',
  'FormatMismatch',
  'IdMismatch',
  'Cycle',
  'Unavailable'
];
function mapDiskChainStatus(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return DISK_CHAIN_STATUS_ENUM[raw] ?? 'Unavailable';
  const s = String(raw ?? '').trim();
  if (!s) return 'Unavailable';
  if (/^\d+$/.test(s)) return DISK_CHAIN_STATUS_ENUM[Number(s)] ?? 'Unavailable';
  return DISK_CHAIN_STATUS_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

function normalizeDiskInspection(raw) {
  if (!raw || typeof raw !== 'object') return raw ?? null;
  const kind = mapDiskAccessKind(pickField(raw, 'Kind', 'kind'));
  const message = sanitizeDiagnosticText(pickField(raw, 'Message', 'message'));
  const vmState = String(pickField(raw, 'VmState', 'vmState') ?? '');
  const isLocked = kind === 'LockedExternal' || kind === 'HostMounted' || kind === 'ParentInUse';
  return {
    ...raw,
    kind,
    Kind: kind,
    message,
    vmState,
    isLocked,
    IsLocked: isLocked,
    isMissing: kind === 'Missing',
    isHostMounted: kind === 'HostMounted',
    canOpenFile: Boolean(pickField(raw, 'CanOpenFile', 'canOpenFile')),
    canExpand: Boolean(pickField(raw, 'CanExpand', 'canExpand')),
    canShrink: Boolean(pickField(raw, 'CanShrink', 'canShrink')),
    canChangeType: Boolean(pickField(raw, 'CanChangeType', 'canChangeType')),
    canCompact: Boolean(pickField(raw, 'CanCompact', 'canCompact')),
    canUpgradeVhdx: Boolean(pickField(raw, 'CanUpgradeVhdx', 'canUpgradeVhdx')),
    canExport: Boolean(pickField(raw, 'CanExport', 'canExport')),
    canMerge: Boolean(pickField(raw, 'CanMerge', 'canMerge')),
    canEditParentPath: Boolean(pickField(raw, 'CanEditParentPath', 'canEditParentPath')),
    canDeleteFile: Boolean(pickField(raw, 'CanDeleteFile', 'canDeleteFile')),
    canEditSlot: Boolean(pickField(raw, 'CanEditSlot', 'canEditSlot')),
    canEditMedia: Boolean(pickField(raw, 'CanEditMedia', 'canEditMedia'))
  };
}

function normalizeResizeSafety(raw) {
  if (!raw || typeof raw !== 'object') return raw ?? null;
  const access = normalizeDiskInspection(pickField(raw, 'Access', 'access'));
  const currentCapacityBytes = toNullableNumber(pickField(raw, 'CurrentCapacityBytes', 'currentCapacityBytes'));
  const currentCapacityGiB =
    toNullableNumber(pickField(raw, 'CurrentCapacityGiB', 'currentCapacityGiB')) ??
    (currentCapacityBytes != null ? currentCapacityBytes / BYTES_PER_GIB : null);
  const maximumGiB = toNullableNumber(pickField(raw, 'MaximumGiB', 'maximumGiB'));
  const minimumInternalSizeBytes = toNullableNumber(pickField(raw, 'MinimumInternalSizeBytes', 'minimumInternalSizeBytes'));
  const lastPartitionEndBytes = toNullableNumber(pickField(raw, 'LastPartitionEndBytes', 'lastPartitionEndBytes'));
  const safeMinimumGiB = toNullableNumber(pickField(raw, 'SafeMinimumGiB', 'safeMinimumGiB'));
  const layout = mapPartitionLayoutMode(pickField(raw, 'Layout', 'layout'));
  const message = sanitizeDiagnosticText(pickField(raw, 'Message', 'message'));
  return {
    ...raw,
    access,
    currentCapacityBytes,
    currentCapacityGiB,
    maximumGiB,
    minimumInternalSizeBytes,
    minimumSizeBytes: minimumInternalSizeBytes,
    MinimumSizeBytes: minimumInternalSizeBytes,
    lastPartitionEndBytes,
    safeMinimumGiB,
    layout,
    Layout: layout,
    message,
    isLocked: Boolean(access?.isLocked),
    IsLocked: Boolean(access?.isLocked),
    canExpand: Boolean(pickField(raw, 'CanExpand', 'canExpand')),
    canShrink: Boolean(pickField(raw, 'CanShrink', 'canShrink'))
  };
}

function normalizeDifferencingChain(raw) {
  if (!raw || typeof raw !== 'object') return raw ?? null;
  const status = mapDiskChainStatus(pickField(raw, 'Status', 'status'));
  const rawNodes = Array.isArray(pickField(raw, 'Nodes', 'nodes')) ? pickField(raw, 'Nodes', 'nodes') : [];
  const nodes = rawNodes.map((node, idx) => ({
    ...node,
    depth: Number(pickField(node, 'Depth', 'depth') ?? idx),
    path: String(pickField(node, 'Path', 'path') || ''),
    format: pickField(node, 'Format', 'format') ?? null,
    vhdType: pickField(node, 'VhdType', 'vhdType') ?? null,
    linkageId: pickField(node, 'LinkageId', 'linkageId') ?? null,
    parentIdentifier: pickField(node, 'ParentIdentifier', 'parentIdentifier') ?? null,
    idMismatchIgnored: Boolean(pickField(node, 'IdMismatchIgnored', 'idMismatchIgnored'))
  }));
  const isComplete = pickField(raw, 'IsComplete', 'isComplete') === true || status === 'Complete';
  const parentPath = nodes[1]?.path || null;
  const message = sanitizeDiagnosticText(pickField(raw, 'Message', 'message'));
  return {
    ...raw,
    status,
    Status: status,
    isComplete,
    IsComplete: isComplete,
    parentPath,
    ParentPath: parentPath,
    message,
    nodes
  };
}

const PCIE_STEP_ENUM = [
  'Ready',
  'ConfirmLastGpu',
  'ConfirmOfflineDisks',
  'ConfirmCompanions',
  'Completed',
  'Cancelled',
  'Failed',
  'ConfirmMmio'
];
function mapPcieStep(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PCIE_STEP_ENUM[raw] ?? 'Failed';
  const s = String(raw ?? '').trim();
  if (!s) return 'Ready';
  if (/^\d+$/.test(s)) return PCIE_STEP_ENUM[Number(s)] ?? 'Failed';
  return PCIE_STEP_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const PCIE_ERROR_ENUM = ['None', 'MmioCheck', 'MmioUpdate', 'SystemDisk', 'Execution'];
function mapPcieError(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return PCIE_ERROR_ENUM[raw] ?? 'None';
  const s = String(raw ?? '').trim();
  if (!s) return 'None';
  if (/^\d+$/.test(s)) return PCIE_ERROR_ENUM[Number(s)] ?? 'None';
  return PCIE_ERROR_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

const INSTALL_PHASE_ENUM = [
  'Preparing',
  'WaitingForGuest',
  'WaitingForFirstManualLogon',
  'OutcomeUnknown',
  'CleanupPending',
  'Completed',
  'Exited'
];
function mapInstallPhase(raw) {
  if (typeof raw === 'number' && Number.isInteger(raw)) return INSTALL_PHASE_ENUM[raw] ?? 'OutcomeUnknown';
  const s = String(raw ?? '').trim();
  if (!s) return 'Preparing';
  if (/^\d+$/.test(s)) return INSTALL_PHASE_ENUM[Number(s)] ?? 'OutcomeUnknown';
  return INSTALL_PHASE_ENUM.find((x) => x.toLowerCase() === s.toLowerCase()) || s;
}

function normalizeInstallStatus(raw) {
  if (!raw || typeof raw !== 'object') return raw ?? null;
  const phase = mapInstallPhase(pickField(raw, 'Phase', 'phase'));
  const errorRaw = pickField(raw, 'Error', 'error');
  return {
    ...raw,
    vmId: String(pickField(raw, 'VmId', 'vmId') || ''),
    phase,
    Phase: phase,
    coldBootStarted: Boolean(pickField(raw, 'ColdBootStarted', 'coldBootStarted')),
    powerOnConfirmed: Boolean(pickField(raw, 'PowerOnConfirmed', 'powerOnConfirmed')),
    systemDvd: String(pickField(raw, 'SystemDvd', 'systemDvd') || ''),
    answerDvd: String(pickField(raw, 'AnswerDvd', 'answerDvd') || ''),
    answerIsoDeleted: Boolean(pickField(raw, 'AnswerIsoDeleted', 'answerIsoDeleted')),
    isServerCore: Boolean(pickField(raw, 'IsServerCore', 'isServerCore')),
    IsServerCore: Boolean(pickField(raw, 'IsServerCore', 'isServerCore')),
    error: errorRaw != null ? sanitizeDiagnosticText(errorRaw) : null
  };
}

function normalizeInstallMediaProbe(raw) {
  if (!raw || typeof raw !== 'object') return raw ?? null;
  const rawEditions = Array.isArray(pickField(raw, 'Editions', 'editions')) ? pickField(raw, 'Editions', 'editions') : [];
  const editions = rawEditions.map((ed) => {
    const installType = String(pickField(ed, 'InstallationType', 'installationType') || '');
    const rawCore = pickField(ed, 'IsServerCore', 'isServerCore');
    const isServerCore = typeof rawCore === 'boolean' ? rawCore : installType.toLowerCase() === 'server core';
    const rawLangs = pickField(ed, 'Languages', 'languages');
    const languages = Array.isArray(rawLangs) ? rawLangs.map(String) : [];
    const editionId = String(pickField(ed, 'EditionId', 'editionId') || '');
    const isSingleLanguage =
      toNullableBool(pickField(ed, 'IsSingleLanguage', 'isSingleLanguage')) ??
      editionId.toLowerCase().endsWith('singlelanguage');
    const isLanguageLocked =
      toNullableBool(pickField(ed, 'IsLanguageLocked', 'isLanguageLocked')) ??
      (isSingleLanguage || languages.length <= 1);
    const requiresPassword =
      toNullableBool(pickField(ed, 'RequiresPassword', 'requiresPassword')) ??
      (isServerCore || installType.toLowerCase() === 'server');
    return {
      ...ed,
      index: Number(pickField(ed, 'Index', 'index') ?? 0),
      displayName: String(pickField(ed, 'DisplayName', 'displayName') || ''),
      editionId,
      installationType: installType,
      architecture: String(pickField(ed, 'Architecture', 'architecture') || ''),
      version: pickField(ed, 'Version', 'version') ?? null,
      languages,
      isSingleLanguage,
      isLanguageLocked,
      requiresPassword,
      requiresKeyWarning: Boolean(pickField(ed, 'RequiresKeyWarning', 'requiresKeyWarning')),
      isServerCore,
      IsServerCore: isServerCore,
      isCompatible: Boolean(pickField(ed, 'IsCompatible', 'isCompatible'))
    };
  });
  const unsupportedReason = pickField(raw, 'UnsupportedReason', 'unsupportedReason') ?? null;
  const isSupported = toNullableBool(pickField(raw, 'IsSupported', 'isSupported')) ?? (unsupportedReason == null);
  return {
    ...raw,
    isSupported,
    IsSupported: isSupported,
    unsupportedReason,
    hasEmbeddedAutounattend: Boolean(pickField(raw, 'HasEmbeddedAutounattend', 'hasEmbeddedAutounattend')),
    hasEiCfg: Boolean(pickField(raw, 'HasEiCfg', 'hasEiCfg')),
    hasPidTxt: Boolean(pickField(raw, 'HasPidTxt', 'hasPidTxt')),
    editions
  };
}

const networkId = (value) => String(value ?? '').trim().replace(/^\{|\}$/g, '').toLowerCase();
const ipList = (value) => Array.isArray(value) ? value.filter(Boolean) : value ? [String(value)] : [];
const appendNetworkPoint = (series, point) => [...(series || []).slice(-59), point];

function previousNetworkSample(previous) {
  return {
    sample: previous?.sample ?? null,
    sendPts: previous?.sendPts ?? [], recvPts: previous?.recvPts ?? [],
    sendRate: previous?.sendRate ?? '--', recvRate: previous?.recvRate ?? '--'
  };
}

export function mapHostInterface(raw, previous) {
  const field = (key) => pickField(raw, key);
  const id = networkId(field('ConnectionId'));
  const ipv4Addresses = ipList(field('Ipv4Addresses'));
  const ipv6Addresses = ipList(field('Ipv6Addresses'));
  const linkSpeedBps = field('LinkSpeed') ?? null;
  return {
    id, connectionId: id, deviceId: field('DeviceId'), name: field('Name') || id, description: field('Description') || '',
    media: String(field('MediaKind') || 'Other').toLowerCase(), mediaNote: field('MediaKind'),
    linkUp: field('LinkUp') === true, canBridge: field('CanBridge') === true, linkSpeedBps,
    speed: linkSpeedBps > 0 ? formatBitRate(linkSpeedBps / 8) : '--',
    interfaceIndex: field('InterfaceIndex'), metric: field('InterfaceMetric') ?? null,
    interfaceMetric: field('InterfaceMetric') ?? null, hasDefaultRoute: field('HasDefaultRoute') ?? null,
    effectiveRouteMetric: field('EffectiveRouteMetric') ?? null, defaultRouteNextHop: field('DefaultRouteNextHop'),
    isPrimaryExit: field('IsPrimaryExit') === true, isManagementPort: field('IsManagementPort') === true,
    hasApipa: field('HasApipa') === true, ipv4Addresses, ipv6Addresses,
    ipv4: ipv4Addresses.find(ip => !ip.startsWith('169.254.')) || '', ipv6: ipv6Addresses[0] || '',
    mac: field('MacAddress') || '--', connectionProfileName: field('ConnectionProfileName'),
    hasInternetAccess: field('InternetAccessKnown') ? field('HasInternetAccess') : null,
    _raw: raw,
    ...previousNetworkSample(previous?.linkUp === (field('LinkUp') === true) ? previous : null)
  };
}

export function applyNetworkReading(target, reading, packetTime) {
  const sample = pickField(reading, 'sample') || { state: 'Unavailable', observedAtUtc: packetTime };
  const state = pickField(sample, 'state');
  const observedAtUtc = pickField(sample, 'observedAtUtc');
  if (observedAtUtc && target.sample?.observedAtUtc === observedAtUtc && target.sample?.state === state) return;
  target.sample = { state, observedAtUtc };
  const throughput = pickField(reading, 'throughput');
  const valid = state === 'Valid' || state === 1;
  for (const [direction, property] of [['send', 'bytesSentPerSec'], ['recv', 'bytesReceivedPerSec']]) {
    const rate = pickField(throughput, property);
    const measured = valid && Number.isFinite(rate) && rate >= 0;
    target[direction + 'Rate'] = measured ? formatBitRate(rate) : '--';
    target[direction + 'Pts'] = appendNetworkPoint(target[direction + 'Pts'], measured ? rate * 8 / 1e6 : null);
  }
}

function pushSeries(arr, val, maxLen = 60) {
  const list = Array.isArray(arr) ? arr.slice(-(maxLen - 1)) : [];
  const n = Number(val);
  list.push(Number.isFinite(n) ? Math.max(0, Math.min(100, n)) : 0);
  return list;
}

function readLocalJson(key, fallback) {
  try {
    if (typeof localStorage === 'undefined') return fallback;
    const raw = localStorage.getItem(key);
    return raw ? JSON.parse(raw) : fallback;
  } catch {
    return fallback;
  }
}

function writeLocalJson(key, value) {
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(key, JSON.stringify(value));
    }
  } catch {}
}

export async function requestConsoleConnection(client, vmId, mode, watchOnly = false, ceiling = null) {
  const info = client.serverInfo;
  const backendId = mode === 'enhanced' ? 'RdpEnhanced' : mode === 'external' ? info.extensionBackends?.[0] || 'External' : 'RdpBasic';
  const scoped = Boolean(vmId && info.consoleProtocolVersions?.includes(2) && info.authenticationMode !== 'loopback');
  if (!scoped && (watchOnly || ceiling || info.readOnly || mode === 'external')) {
    throw new Error(mode === 'external' ? t('宿主扩展不可达（EXT-001），请在宿主桌面端查看扩展状态') : t('此连接无法授权仅观看会话'));
  }
  let scope = {}, extension = null;
  if (scoped) {
    const directory = await client.consoleBackends(vmId);
    const entry = directory.backends.find((item) => item.backendId === backendId);
    if (!entry?.rights?.includes('Watch')) {
      const id = entry?.extension?.diagnosticId;
      const reason = entry?.extension?.reason || t('扩展不可用');
      throw new Error(mode === 'external' ? reason + t('，请在宿主桌面端查看') + (/^[a-z0-9-]{1,32}$/i.test(id || '') ? '（' + id + '）' : '') : t('观看权限未获准'));
    }
    extension = entry.extension;
    const allowed = Array.isArray(ceiling) ? entry.rights.filter(right => ceiling.includes(right)) : entry.rights;
    if (!allowed.includes('Watch')) throw new Error(t('观看权限未获准'));
    scope = { vmId, backendId, channel: 'console', requestedRights: watchOnly ? ['Watch'] : allowed };
  }
  const { ticket, serverUrl } = await client.issueWsTicket(scope);
  return { mode: 'live', serverUrl, ticket, backendId, protocol: scoped ? 2 : 1, rights: scope.requestedRights, extension, supportedEncodings: info.supportedConsoleEncodings };
}

export function createServerAdapter(hooks = {}) {
  const client = createServerClient({
    onUnauthorized: (err) => handleUnauthorizedSession(err)
  });

  const savedPrefs = readLocalJson(STORAGE_PREFS_KEY, {});
  const savedProfiles = readLocalJson(STORAGE_PROFILES_KEY, []);

  const adapterState = {
    mode: 'demo', // 'demo' | 'live'
    status: 'demo', // 'demo' | 'connecting' | 'connected' | 'error'
    serverUrl: typeof savedPrefs.lastUrl === 'string' && savedPrefs.lastUrl ? savedPrefs.lastUrl : 'http://127.0.0.1:5191',
    rememberSession: Boolean(savedPrefs.rememberSession),
    profiles: Array.isArray(savedProfiles) ? savedProfiles : [],
    serverInfo: null,
    lastError: '',
    lastProbeResult: null,
    lastConnectedAt: '',
    vmQueryHandle: null,
    vmGpuHandle: null,
    telemetrySocket: null,
    telemetryKey: '',
    telemetryRetryTimer: null,
    liveHostSnapshot: null,
    liveVms: [],
    vmDetailsByVm: {},
    checkpointPendingWritesByVm: {},
    secureBootTemplates: null
  };
  const inflightVmDetails = new Map();
  const scopeHandles = new Map();
  const activeHandlePins = new Map();
  const deferredReleaseHandles = new Set();
  let vmQueryFieldHandlesPromise = null;
  let livePollTimer = null;
  let inflightVmPoll = null;
  let inflightSlowHostPoll = null;
  let lastSlowPollAt = 0;
  let lastVisibilityResumeAt = 0;
  let telemetryPausedByVisibility = false;
  let desiredTelemetryArgs = null;
  let telemetryGeneration = 0;
  let visibilityHandler = null;
  const FAST_POLL_MS = 4000;
  const SLOW_POLL_MS = 16000;
  const VISIBILITY_RESUME_COOLDOWN_MS = 2500;

  function collectTreeHandles(node, out = new Set()) {
    if (!node || typeof node !== 'object') return out;
    if (Array.isArray(node)) {
      for (const item of node) collectTreeHandles(item, out);
      return out;
    }
    const h = pickField(node, '$handle');
    if (typeof h === 'string' && h) out.add(h);
    for (const [k, v] of Object.entries(node)) {
      if (k !== '$handle' && v && typeof v === 'object') collectTreeHandles(v, out);
    }
    return out;
  }

  function pinHandlesFrom(value) {
    const handles = Array.from(collectTreeHandles(value));
    for (const h of handles) {
      activeHandlePins.set(h, (activeHandlePins.get(h) || 0) + 1);
      deferredReleaseHandles.delete(h);
    }
    return () => {
      for (const h of handles) {
        const nextCount = (activeHandlePins.get(h) || 0) - 1;
        if (nextCount > 0) {
          activeHandlePins.set(h, nextCount);
        } else {
          activeHandlePins.delete(h);
          if (deferredReleaseHandles.delete(h) && client.isConnected) {
            void client.releaseObject(h);
          }
        }
      }
    };
  }

  async function withPinnedHandles(values, fn) {
    const unpin = pinHandlesFrom(values);
    try {
      return await fn();
    } finally {
      unpin?.();
    }
  }

  function releaseUnusedHandles(candidates) {
    if (!candidates || candidates.size === 0 || !client.isConnected) return;
    const pinned = new Set();
    if (adapterState.vmQueryHandle) pinned.add(adapterState.vmQueryHandle);
    if (adapterState.vmGpuHandle) pinned.add(adapterState.vmGpuHandle);
    for (const set of scopeHandles.values()) {
      for (const h of set) pinned.add(h);
    }
    for (const h of candidates) {
      if (!pinned.has(h)) {
        if ((activeHandlePins.get(h) || 0) > 0) {
          deferredReleaseHandles.add(h);
        } else {
          void client.releaseObject(h);
        }
      }
    }
  }

  function replaceScopeHandles(scopeKey, payload) {
    const prev = scopeHandles.get(scopeKey);
    const next = collectTreeHandles(payload);
    if (next.size > 0) scopeHandles.set(scopeKey, next);
    else scopeHandles.delete(scopeKey);
    if (prev && prev.size > 0) {
      const obsolete = new Set();
      for (const h of prev) {
        if (!next.has(h)) obsolete.add(h);
      }
      releaseUnusedHandles(obsolete);
    }
  }

  function clearAllScopeHandles() {
    scopeHandles.clear();
    deferredReleaseHandles.clear();
    activeHandlePins.clear();
    vmQueryFieldHandlesPromise = null;
  }

  function rawArg(item) {
    if (!item || typeof item !== 'object') return item;
    const raw = item._raw || item;
    const h = pickField(raw, '$handle');
    if (typeof h === 'string' && h) return { $handle: h };
    return raw;
  }

  function formatDashedMac(raw = '') {
    const clean = String(raw || '').replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) return clean.match(/.{1,2}/g).join('-');
    return String(raw || '');
  }

  function mapSwitchTypeLabel(modeVal = '') {
    const m = String(modeVal || '').trim().toLowerCase();
    if (m === 'bridge' || m === 'external') return t('外部桥接');
    if (m === 'nat') return 'NAT';
    if (m === 'internal') return t('内部网络');
    if (m === 'isolated' || m === 'private') return t('仅内网');
    if (!m || m === 'unknown') return '--';
    return modeVal;
  }

  function emitStateChange(extra = {}) {
    hooks.onStatusChange?.({
      mode: adapterState.mode,
      status: adapterState.status,
      serverUrl: adapterState.serverUrl,
      serverInfo: adapterState.serverInfo,
      lastError: adapterState.lastError,
      lastProbeResult: adapterState.lastProbeResult,
      lastConnectedAt: adapterState.lastConnectedAt,
      rememberSession: adapterState.rememberSession,
      profiles: adapterState.profiles,
      ...extra
    });
  }

  function rememberProfile(url) {
    const clean = String(url || '').trim().replace(/\/+$/, '');
    if (!clean) return;
    const list = [clean, ...adapterState.profiles.filter((u) => u !== clean)].slice(0, 8);
    adapterState.profiles = list;
    adapterState.serverUrl = clean;
    writeLocalJson(STORAGE_PROFILES_KEY, list);
    writeLocalJson(STORAGE_PREFS_KEY, {
      lastUrl: clean,
      rememberSession: adapterState.rememberSession
    });
  }

  function hasToolset(name) {
    const list = adapterState.serverInfo?.toolsets;
    return Array.isArray(list) ? list.includes(name) : true;
  }

  function isStaleHandleError(err) {
    if (!err) return false;
    const msg = String(err.message || '');
    const errKind = String(pickField(err.payload, 'errorKind', 'ErrorKind') || '');
    return (
      msg.includes('对象编号已失效') ||
      msg.includes('对象句柄') ||
      (err.status === 404 && /objects|handle|对象/i.test(msg)) ||
      (errKind === 'NotFound' && /handle|对象/i.test(msg)) ||
      /object\s*(?:id|handle).*(?:invalid|expired|not\s*found)/i.test(msg)
    );
  }

  function invalidateCachedHandles() {
    if (adapterState.vmQueryHandle) {
      client.forgetHandle?.(adapterState.vmQueryHandle);
      adapterState.vmQueryHandle = null;
    }
    if (adapterState.vmGpuHandle) {
      client.forgetHandle?.(adapterState.vmGpuHandle);
      adapterState.vmGpuHandle = null;
    }
    clearAllScopeHandles();
  }

  const VM_DETAIL_QUERY_KEYS = [
    'StorageGlobal.AllowFullScsiCommandSet',
    'PowerBattery.EnableHibernation',
    'PowerBattery.TurnOffOnGuestRestart',
    'Console.LockOnDisconnect',
    'Identity.ConfigurationFilePath',
    'Identity.GuestStateFilePath',
    'Identity.RuntimeStateFilePath'
  ];

  async function ensureVmQueryFields() {
    if (vmQueryFieldHandlesPromise) return vmQueryFieldHandlesPromise;
    const pending = (async () => {
      const entries = await Promise.all(
        VM_DETAIL_QUERY_KEYS.map(async (key) => {
          try {
            const raw = await client.call('M:ExHyperV.Services.VmQueryFields.Find(System.String)', { id: key }, { retainResult: true, raw: true });
            const h = pickField(raw, '$handle');
            return h ? [key, h] : null;
          } catch {
            return null;
          }
        })
      );
      const map = {};
      for (const item of entries) {
        if (item) map[item[0]] = item[1];
      }
      if (Object.keys(map).length === 0 && VM_DETAIL_QUERY_KEYS.length > 0 && vmQueryFieldHandlesPromise === pending) {
        vmQueryFieldHandlesPromise = null;
      }
      return map;
    })().catch(() => {
      if (vmQueryFieldHandlesPromise === pending) {
        vmQueryFieldHandlesPromise = null;
      }
      return {};
    });
    vmQueryFieldHandlesPromise = pending;
    return pending;
  }

  async function readVmQueryFieldValues(vmId) {
    const fieldMap = await ensureVmQueryFields();
    const fieldHandles = Object.values(fieldMap).map((h) => ({ $handle: h }));
    if (fieldHandles.length === 0) return {};
    let reqHandle = null;
    try {
      const reqRaw = await client.call(
        'M:ExHyperV.Services.VmQueryRequest.#ctor(System.Collections.Generic.IEnumerable{ExHyperV.Services.VmQueryField},System.Collections.Generic.IEnumerable{System.Guid})',
        { fields: fieldHandles, vmIds: [vmId] },
        { retainResult: true, raw: true }
      );
      reqHandle = pickField(reqRaw, '$handle');
      if (!reqHandle) return {};
      const res = await callWithVmQueryHandle(
        'M:ExHyperV.Services.VmQueryService.QueryAsync(ExHyperV.Services.VmQueryRequest,System.Threading.CancellationToken)',
        { request: { $handle: reqHandle } }
      );
      const rows = Array.isArray(pickField(res, 'VirtualMachines', 'virtualMachines'))
        ? pickField(res, 'VirtualMachines', 'virtualMachines')
        : [];
      const row = rows[0];
      const vals = pickField(row, 'Values', 'values') || {};
      const out = {};
      for (const [k, entry] of Object.entries(vals)) {
        const hasVal = pickField(entry, 'HasValue', 'hasValue');
        const state = pickField(entry, 'State', 'state');
        if (hasVal === true || state === 'Available' || state === 0) {
          out[k] = pickField(entry, 'UntypedValue', 'untypedValue', 'Value', 'value');
        }
      }
      return out;
    } catch {
      return {};
    } finally {
      if (reqHandle) void client.releaseObject(reqHandle);
    }
  }

  async function ensureVmQueryHandle() {
    if (adapterState.vmQueryHandle) return adapterState.vmQueryHandle;
    adapterState.vmQueryHandle = await client.retainService('M:ExHyperV.Services.VmQueryService.#ctor');
    return adapterState.vmQueryHandle;
  }

  async function callWithVmQueryHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmQueryHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmQueryHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  async function ensureVmGpuHandle() {
    if (adapterState.vmGpuHandle) return adapterState.vmGpuHandle;
    try {
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      const vmQueryHandle = await ensureVmQueryHandle();
      adapterState.vmGpuHandle = await client.retainService(
        'M:ExHyperV.Services.VmGpuService.#ctor(ExHyperV.Services.VmQueryService)',
        { queryService: { $handle: vmQueryHandle } }
      );
      return adapterState.vmGpuHandle;
    }
  }

  async function callWithVmGpuHandle(apiId, args = {}, opts = {}) {
    let handle = await ensureVmGpuHandle();
    try {
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      invalidateCachedHandles();
      handle = await ensureVmGpuHandle();
      return await client.call(apiId, args, { ...opts, targetObjectId: handle });
    }
  }

  function closeTelemetrySocket() {
    telemetryGeneration++;
    if (adapterState.telemetryRetryTimer) {
      clearTimeout(adapterState.telemetryRetryTimer);
      adapterState.telemetryRetryTimer = null;
    }
    adapterState.telemetryKey = '';
    const sock = adapterState.telemetrySocket;
    adapterState.telemetrySocket = null;
    if (sock) {
      try {
        if (sock.readyState === 1) sock.send(JSON.stringify({ type: 'unsubscribe' }));
      } catch {}
      try {
        sock.close();
      } catch {}
    }
  }

  function mapDiskTypeLabel(rawType, isDvd) {
    if (isDvd) return t('光盘映像');
    const low = String(rawType || '').toLowerCase();
    if (low.includes('fixed') || low.includes('固定')) return tk('固定大小');
    if (low.includes('diff') || low.includes('差')) return tk('差异');
    if (low.includes('phys')) return tk('物理磁盘');
    return t('动态扩展');
  }

  function mapStorageAttachmentPair(st, idx, rawDiskStats = [], prevDisk = null) {
    const driveType = String(pickField(st, 'DriveType', 'driveType') || 'HardDisk');
    const diskType = String(pickField(st, 'DiskType', 'diskType') || 'Virtual');
    const isDvd = driveType === 'DvdDrive';
    const isPhysical = diskType === 'Physical';
    const pathVal = String(pickField(st, 'PathOrDiskNumber', 'pathOrDiskNumber') || '');
    const diskNum = pickField(st, 'DiskNumber', 'diskNumber');
    const diskModel = String(pickField(st, 'DiskModel', 'diskModel') || '');
    const capBytesRaw = pickField(st, 'VirtualCapacityBytes', 'virtualCapacityBytes');
    const capGbRaw = pickField(st, 'VirtualCapacityGiB', 'virtualCapacityGiB') ?? pickField(st, 'DiskSizeGiB', 'diskSizeGiB');
    const fileBytesRaw = pickField(st, 'FileSizeBytes', 'fileSizeBytes');
    const stat = rawDiskStats.find((d) => {
      const dp = String(pickField(d, 'Path', 'path') || '');
      return dp && pathVal && dp.toLowerCase() === pathVal.toLowerCase();
    });
    const capBytes = capBytesRaw ?? pickField(stat, 'MaxSize', 'maxSize') ?? (capGbRaw ? capGbRaw * 1024 ** 3 : null);
    const fileBytes = fileBytesRaw ?? pickField(stat, 'CurrentSize', 'currentSize');
    const parentPath = String(pickField(st, 'ParentPath', 'parentPath') || '');
    const basePath = String(pickField(st, 'BasePath', 'basePath') || '');
    const isCheckpointAvhd = !isDvd && !isPhysical && /\.(avhdx|avhd)$/i.test(pathVal);
    const rawVhdType = String(pickField(st, 'VhdType', 'vhdType') || pickField(stat, 'DiskType', 'diskType') || (isDvd ? 'ISO' : 'Dynamic'));
    const vhdType = !isDvd && !isPhysical && (isCheckpointAvhd || Boolean(parentPath)) && !rawVhdType.toLowerCase().includes('fixed')
      ? 'Differencing'
      : rawVhdType;
    const rawDiffDepth = pickField(st, 'DiffDepth', 'diffDepth', 'ChainDepth', 'chainDepth');
    const diffDepth = !isDvd && !isPhysical
      ? rawDiffDepth != null && Number.isFinite(Number(rawDiffDepth))
        ? Math.max(0, Number(rawDiffDepth))
        : vhdType === 'Differencing' || Boolean(parentPath) || isCheckpointAvhd
          ? null
          : 0
      : 0;
    const rawFormat = String(pickField(st, 'VhdFormat', 'vhdFormat') || '').replace(/^\./, '').toUpperCase();
    const vhdFormat = rawFormat || (pathVal.toLowerCase().endsWith('.vhd') ? 'VHD' : pathVal.toLowerCase().endsWith('.vhdx') ? 'VHDX' : '');
    const vhdLabel = mapDiskTypeLabel(vhdType, isDvd);
    const hasIsoMedia = isDvd ? Boolean(pickField(st, 'HasIsoMedia', 'hasIsoMedia') || pathVal) : false;
    const ctrlType = String(pickField(st, 'ControllerType', 'controllerType') || 'SCSI');
    const ctrlNum = Number(pickField(st, 'ControllerNumber', 'controllerNumber') ?? 0);
    const ctrlLoc = Number(pickField(st, 'ControllerLocation', 'controllerLocation') ?? idx);
    const fileName = isPhysical
      ? (diskModel || `PhysicalDrive${diskNum ?? idx}`)
      : pathVal
        ? pathVal.split(/[\\/]/).pop()
        : isDvd
          ? t('空光驱')
          : tf('磁盘 {0}', idx + 1);
    const capBytesNum = toNullableNumber(capBytes);
    const fileBytesNum = toNullableNumber(fileBytes);
    const capGiBNum = capGbRaw != null && Number.isFinite(Number(capGbRaw)) && Number(capGbRaw) > 0
      ? Number(capGbRaw)
      : capBytesNum != null && capBytesNum > 0
        ? capBytesNum / BYTES_PER_GIB
        : null;
    const effectiveCapBytes = capBytesNum != null && capBytesNum > 0
      ? capBytesNum
      : capGiBNum != null
        ? Math.round(capGiBNum * BYTES_PER_GIB)
        : null;
    const capText = effectiveCapBytes != null ? formatBytesCompact(effectiveCapBytes) : '--';
    const capTextBinary = effectiveCapBytes != null ? formatBytesBinary(effectiveCapBytes) : '--';
    const fileSizeText = fileBytesNum != null ? formatBytesCompact(fileBytesNum) : isPhysical ? capText : '--';
    const fileSizeTextBinary = fileBytesNum != null ? formatBytesBinary(fileBytesNum) : isPhysical ? capTextBinary : '--';
    const rawReadBps = stat ? toNullableNumber(pickField(stat, 'ReadBytesPerSecond', 'readBytesPerSecond')) : null;
    const rawWriteBps = stat ? toNullableNumber(pickField(stat, 'WriteBytesPerSecond', 'writeBytesPerSecond')) : null;
    const hasReadSample = rawReadBps != null && rawReadBps >= 0;
    const hasWriteSample = rawWriteBps != null && rawWriteBps >= 0;
    const hasIoSample = Boolean(prevDisk?.hasIoSample || hasReadSample || hasWriteSample);
    const readBytesPerSec = prevDisk?.readBytesPerSec ?? (hasReadSample ? rawReadBps : null);
    const writeBytesPerSec = prevDisk?.writeBytesPerSec ?? (hasWriteSample ? rawWriteBps : null);
    const readRate = prevDisk?.hasIoSample
      ? prevDisk.readRate
      : hasReadSample
        ? formatRateBytes(rawReadBps)
        : '--';
    const writeRate = prevDisk?.hasIoSample
      ? prevDisk.writeRate
      : hasWriteSample
        ? formatRateBytes(rawWriteBps)
        : '--';
    const key = String(pickField(st, 'SelectionToken', 'selectionToken') || prevDisk?.key || `disk-${ctrlType}-${ctrlNum}-${ctrlLoc}`);
    const deviceToken = String(pickField(st, 'DeviceToken', 'deviceToken') || '');
    const serialNumber = String(pickField(st, 'SerialNumber', 'serialNumber') || '');
    const isStale = Boolean(pickField(st, 'IsPassthroughStale', 'isPassthroughStale'));
    const isHostDiskOffline = toNullableBool(pickField(st, 'IsHostDiskOffline', 'isHostDiskOffline'));
    const passthroughStatus = sanitizeDiagnosticText(pickField(st, 'PassthroughStatus', 'passthroughStatus'));
    const metadataState = pickField(st, 'MetadataState', 'metadataState') ?? null;
    const metadataMessage = sanitizeDiagnosticText(pickField(st, 'MetadataMessage', 'metadataMessage'));
    const hostDiskNumber = isPhysical && diskNum != null && Number.isFinite(Number(diskNum))
      ? Number(diskNum)
      : resolveDiskNumberForPath(pathVal, adapterState.liveHostSnapshot?.disks);

    const diskView = {
      key,
      deviceToken,
      title: fileName || t('虚拟磁盘'),
      subtitle: vhdLabel,
      controllerLoc: `${ctrlType} ${ctrlNum}:${ctrlLoc}`,
      controllerType: ctrlType,
      controllerNumber: ctrlNum,
      controllerLocation: ctrlLoc,
      driveType,
      diskType,
      vhdType,
      vhdFormat: vhdLabel,
      glyph: isDvd ? '\uE958' : isPhysical ? '\uEDA2' : '\uEC59',
      fileSizeBytes: fileBytesNum,
      currentSizeBytes: fileBytesNum,
      capacityBytes: effectiveCapBytes,
      virtualCapacityBytes: effectiveCapBytes,
      virtualCapacityGiB: capGiBNum,
      fileSizeText,
      sizeText: fileSizeText,
      sizeTextBinary: fileSizeTextBinary,
      capacityText: capText,
      capacityTextBinary: capTextBinary,
      ratio: effectiveCapBytes != null && effectiveCapBytes > 0 && fileBytesNum != null
        ? Math.max(0, Math.min(1, fileBytesNum / effectiveCapBytes))
        : 0,
      hasIoSample,
      readBytesPerSec,
      writeBytesPerSec,
      readRate,
      writeRate,
      readPts: Array.isArray(prevDisk?.readPts) ? prevDisk.readPts : [],
      writePts: Array.isArray(prevDisk?.writePts) ? prevDisk.writePts : [],
      readIops: stat ? toNullableNumber(pickField(stat, 'ReadOperationsPerSecond', 'readOperationsPerSecond')) : null,
      writeIops: stat ? toNullableNumber(pickField(stat, 'WriteOperationsPerSecond', 'writeOperationsPerSecond')) : null,
      queueLength: stat ? toNullableNumber(pickField(stat, 'QueueLength', 'queueLength')) : null,
      parentPath,
      basePath,
      diffDepth,
      hasIsoMedia,
      isPassthroughStale: isStale,
      isHostDiskOffline,
      passthroughStatus,
      metadataState,
      metadataMessage,
      hostDiskNumber,
      physicalInfo: isPhysical
        ? {
            model: diskModel || fileName,
            diskNumber: diskNum ?? 0,
            serialNumber: serialNumber || '--',
            capacityText: capText,
            capacityTextBinary: capTextBinary,
            readRate,
            writeRate,
            readBytesPerSec,
            writeBytesPerSec,
            hasIoSample,
            readIops: stat ? toNullableNumber(pickField(stat, 'ReadOperationsPerSecond', 'readOperationsPerSecond')) : null,
            writeIops: stat ? toNullableNumber(pickField(stat, 'WriteOperationsPerSecond', 'writeOperationsPerSecond')) : null
          }
        : undefined,
      path: pathVal,
      _raw: st
    };

    const storageItem = {
      id: key,
      deviceToken,
      driveType,
      diskType,
      vhdType,
      vhdFormat: `${vhdFormat} ${vhdLabel}`.trim(),
      vhdFormatRaw: vhdFormat || '',
      displayName: fileName,
      fileSizeBytes: fileBytesNum,
      currentSizeBytes: fileBytesNum,
      capacityBytes: effectiveCapBytes,
      virtualCapacityBytes: effectiveCapBytes,
      virtualCapacityGiB: capGiBNum,
      sizeText: fileSizeText,
      sizeTextBinary: fileSizeTextBinary,
      capacityText: capText,
      capacityTextBinary: capTextBinary,
      parentPath,
      basePath,
      diffDepth,
      controllerType: ctrlType,
      controllerNumber: ctrlNum,
      controllerLocation: ctrlLoc,
      path: isPhysical && diskNum != null && !pathVal ? `PhysicalDrive${diskNum}` : pathVal,
      hasIsoMedia,
      isPassthroughStale: isStale,
      isHostDiskOffline,
      passthroughStatus,
      metadataState,
      metadataMessage,
      hostDiskNumber,
      diskNumber: diskNum,
      diskModel,
      serialNumber,
      expanded: false,
      _raw: st
    };

    return { diskView, storageItem };
  }

  function mapFallbackDiskPair(stat, idx, prevDisk = null) {
    const rawDiskType = String(pickField(stat, 'DiskType', 'diskType') || 'Dynamic');
    const rawPath = String(pickField(stat, 'Path', 'path') || '');
    const rawName = String(pickField(stat, 'Name', 'name') || '');
    const isIso = rawDiskType.toUpperCase() === 'ISO' || rawPath.toLowerCase().endsWith('.iso');
    const isPhysical = rawDiskType.toLowerCase().includes('physical');
    const driveType = isIso ? 'DvdDrive' : 'HardDisk';
    const diskType = isPhysical ? 'Physical' : 'Virtual';
    const maxSize = Number(pickField(stat, 'MaxSize', 'maxSize') || 0);
    const curSize = Number(pickField(stat, 'CurrentSize', 'currentSize') || 0);
    const isCheckpointAvhd = !isIso && !isPhysical && /\.(avhdx|avhd)$/i.test(rawPath);
    const vhdType = rawDiskType.toLowerCase().includes('fixed')
      ? 'Fixed'
      : rawDiskType.toLowerCase().includes('diff') || isCheckpointAvhd
        ? 'Differencing'
        : isIso
          ? 'ISO'
          : 'Dynamic';
    const vhdLabel = mapDiskTypeLabel(vhdType === 'Differencing' ? 'Differencing' : rawDiskType, isIso);
    const diffDepth = vhdType === 'Differencing' ? null : 0;
    const vhdFormat = rawPath.toLowerCase().endsWith('.vhd') ? 'VHD' : rawPath.toLowerCase().endsWith('.vhdx') ? 'VHDX' : '';
    const capBytesNum = maxSize > 0 ? maxSize : null;
    const fileBytesNum = curSize > 0 ? curSize : null;
    const capText = capBytesNum != null ? formatBytesCompact(capBytesNum) : '--';
    const capTextBinary = capBytesNum != null ? formatBytesBinary(capBytesNum) : '--';
    const fileSizeText = fileBytesNum != null ? formatBytesCompact(fileBytesNum) : isIso ? capText : '--';
    const fileSizeTextBinary = fileBytesNum != null ? formatBytesBinary(fileBytesNum) : isIso ? capTextBinary : '--';
    const numMatch = rawPath.match(/PhysicalDrive(\d+)/i);
    const diskNumber = isPhysical && numMatch ? Number(numMatch[1]) : null;
    const rawReadBps = toNullableNumber(pickField(stat, 'ReadBytesPerSecond', 'readBytesPerSecond'));
    const rawWriteBps = toNullableNumber(pickField(stat, 'WriteBytesPerSecond', 'writeBytesPerSecond'));
    const hasReadSample = rawReadBps != null && rawReadBps >= 0;
    const hasWriteSample = rawWriteBps != null && rawWriteBps >= 0;
    const hasIoSample = Boolean(prevDisk?.hasIoSample || hasReadSample || hasWriteSample);
    const readBytesPerSec = prevDisk?.readBytesPerSec ?? (hasReadSample ? rawReadBps : null);
    const writeBytesPerSec = prevDisk?.writeBytesPerSec ?? (hasWriteSample ? rawWriteBps : null);
    const readRate = prevDisk?.hasIoSample
      ? prevDisk.readRate
      : hasReadSample
        ? formatRateBytes(rawReadBps)
        : '--';
    const writeRate = prevDisk?.hasIoSample
      ? prevDisk.writeRate
      : hasWriteSample
        ? formatRateBytes(rawWriteBps)
        : '--';
    const key = prevDisk?.key || `disk-stat-${idx}`;
    const fileName = rawName || (rawPath ? rawPath.split(/[\\/]/).pop() : tf('磁盘 {0}', idx + 1));
    const hostDiskNumber = isPhysical
      ? (numMatch ? Number(numMatch[1]) : null)
      : resolveDiskNumberForPath(rawPath, adapterState.liveHostSnapshot?.disks);

    const diskView = {
      key,
      title: fileName,
      subtitle: vhdLabel,
      controllerLoc: `SCSI 0:${idx}`,
      controllerType: 'SCSI',
      controllerNumber: 0,
      controllerLocation: idx,
      driveType,
      diskType,
      vhdType,
      vhdFormat: vhdLabel,
      glyph: isIso ? '\uE958' : isPhysical ? '\uEDA2' : '\uEC59',
      fileSizeBytes: fileBytesNum,
      currentSizeBytes: fileBytesNum,
      capacityBytes: capBytesNum,
      virtualCapacityBytes: capBytesNum,
      virtualCapacityGiB: capBytesNum != null ? capBytesNum / BYTES_PER_GIB : null,
      fileSizeText,
      sizeText: fileSizeText,
      sizeTextBinary: fileSizeTextBinary,
      capacityText: capText,
      capacityTextBinary: capTextBinary,
      ratio: capBytesNum != null && fileBytesNum != null ? Math.max(0, Math.min(1, fileBytesNum / capBytesNum)) : 0,
      hasIoSample,
      readBytesPerSec,
      writeBytesPerSec,
      readRate,
      writeRate,
      readPts: Array.isArray(prevDisk?.readPts) ? prevDisk.readPts : [],
      writePts: Array.isArray(prevDisk?.writePts) ? prevDisk.writePts : [],
      readIops: toNullableNumber(pickField(stat, 'ReadOperationsPerSecond', 'readOperationsPerSecond')),
      writeIops: toNullableNumber(pickField(stat, 'WriteOperationsPerSecond', 'writeOperationsPerSecond')),
      queueLength: toNullableNumber(pickField(stat, 'QueueLength', 'queueLength')),
      parentPath: '',
      basePath: '',
      diffDepth,
      hasIsoMedia: isIso && Boolean(rawPath),
      isPassthroughStale: false,
      hostDiskNumber,
      physicalInfo: isPhysical
        ? {
            model: rawName || `PhysicalDrive${diskNumber}`,
            diskNumber,
            serialNumber: String(pickField(stat, 'PnpDeviceId', 'pnpDeviceId') || '--'),
            capacityText: capText,
            capacityTextBinary: capTextBinary,
            readRate,
            writeRate,
            readBytesPerSec,
            writeBytesPerSec,
            hasIoSample,
            readIops: toNullableNumber(pickField(stat, 'ReadOperationsPerSecond', 'readOperationsPerSecond')),
            writeIops: toNullableNumber(pickField(stat, 'WriteOperationsPerSecond', 'writeOperationsPerSecond'))
          }
        : undefined,
      path: rawPath,
      _raw: stat
    };

    const storageItem = {
      id: key,
      driveType,
      diskType,
      vhdType,
      vhdFormat: `${vhdFormat} ${vhdLabel}`.trim(),
      vhdFormatRaw: vhdFormat || '',
      displayName: fileName,
      fileSizeBytes: fileBytesNum,
      currentSizeBytes: fileBytesNum,
      capacityBytes: capBytesNum,
      virtualCapacityBytes: capBytesNum,
      virtualCapacityGiB: capBytesNum != null ? capBytesNum / BYTES_PER_GIB : null,
      sizeText: fileSizeText,
      sizeTextBinary: fileSizeTextBinary,
      capacityText: capText,
      capacityTextBinary: capTextBinary,
      parentPath: '',
      basePath: '',
      diffDepth,
      controllerType: 'SCSI',
      controllerNumber: 0,
      controllerLocation: idx,
      path: rawPath,
      hasIsoMedia: isIso && Boolean(rawPath),
      isPassthroughStale: false,
      hostDiskNumber,
      diskNumber,
      diskModel: isPhysical ? rawName : '',
      serialNumber: '',
      expanded: false,
      _raw: stat
    };

    return { diskView, storageItem };
  }

  function mapVmAdapters(raw, prevAdapters) {
    const hostSwitches = Array.isArray(adapterState.liveHostSnapshot?.switches)
      ? adapterState.liveHostSnapshot.switches
      : [];
    if (!Array.isArray(raw)) return prevAdapters;
    return raw.map(n => {
      const key = networkId(pickField(n, 'DeviceId'));
      const prevNet = prevAdapters.find((a) => (a.deviceId || a.key || a.id) === key);
      const hasFullPolicy = pickField(n, 'VlanMode', 'vlanMode') !== undefined;
      const isConnRaw = pickField(n, 'IsConnected', 'isConnected');
      const isConn = isConnRaw !== undefined ? Boolean(isConnRaw) : Boolean(prevNet?.isConnected);
      const switchNameRaw = String(pickField(n, 'SwitchName', 'switchName') || prevNet?.switchName || '');
      const rawSwitchId = pickField(n, 'SwitchId');
      const switchId = rawSwitchId !== undefined ? networkId(rawSwitchId) : (prevNet?.switchId || '');
      const connectedReal = isConn && Boolean(switchId);
      const swObj = connectedReal ? hostSwitches.find((s) => s.id === switchId) : null;
      const rawMac = String(pickField(n, 'MacAddress', 'macAddress') || prevNet?.macAddress || '');
      const nicName = String(pickField(n, 'Name', 'name') || prevNet?.name || t('网络适配器'));
      const ips = Array.isArray(pickField(n, 'IpAddresses', 'ipAddresses'))
        ? pickField(n, 'IpAddresses', 'ipAddresses')
        : prevNet?.ips || [];

      const vlanRaw = hasFullPolicy ? String(pickField(n, 'VlanMode', 'vlanMode') || 'Unknown') : null;
      const vlanMode = hasFullPolicy
        ? (vlanRaw === 'Untagged' ? 'Off' : vlanRaw)
        : (prevNet?.vlanMode || 'Off');
      const accessVlanId = hasFullPolicy
        ? Number(pickField(n, 'AccessVlanId', 'accessVlanId') || 0)
        : Number(prevNet?.accessVlanId || 0);
      const trunkArr = hasFullPolicy ? pickField(n, 'TrunkAllowedVlanIds', 'trunkAllowedVlanIds') : null;
      const limitBps = hasFullPolicy
        ? Number(pickField(n, 'BandwidthLimitBitsPerSecond', 'bandwidthLimitBitsPerSecond') || 0)
        : Number(prevNet?.bandwidthLimitBitsPerSecond ?? (Number(prevNet?.bandwidthLimitMbps || 0) * 1_000_000));
      const bandwidthLimitMbps = hasFullPolicy
        ? (limitBps > 0 ? Number((limitBps / 1_000_000).toFixed(3)) : 0)
        : Number(prevNet?.bandwidthLimitMbps || 0);
      const resolvedSwitchMode = connectedReal ? (swObj?.mode || 'Unknown') : '';

      return {
        key,
        id: key, deviceId: key, switchId,
        name: nicName,
        title: nicName,
        isConnected: connectedReal,
        switchName: switchId ? switchNameRaw : '',
        switchMode: resolvedSwitchMode,
        switchType: connectedReal ? mapSwitchTypeLabel(resolvedSwitchMode) : '--',
        subtitle: connectedReal ? switchNameRaw : t('未连接'),
        mac: rawMac,
        macAddress: rawMac,
        isStaticMac: hasFullPolicy ? Boolean(pickField(n, 'IsStaticMac', 'isStaticMac')) : Boolean(prevNet?.isStaticMac),
        isLegacy: hasFullPolicy ? Boolean(pickField(n, 'IsLegacy', 'isLegacy')) : Boolean(prevNet?.isLegacy),
        vlanMode,
        accessVlanId,
        nativeVlanId: hasFullPolicy ? Number(pickField(n, 'NativeVlanId', 'nativeVlanId') ?? 0) : Number(prevNet?.nativeVlanId ?? 0),
        trunkAllowedVlans: hasFullPolicy ? (Array.isArray(trunkArr) ? trunkArr.join(',') : '') : (prevNet?.trunkAllowedVlans || ''),
        pvlanMode: hasFullPolicy ? String(pickField(n, 'PvlanMode', 'pvlanMode') || 'Isolated') : (prevNet?.pvlanMode || 'Isolated'),
        pvlanPrimaryId: hasFullPolicy ? Number(pickField(n, 'PvlanPrimaryId', 'pvlanPrimaryId') ?? 0) : Number(prevNet?.pvlanPrimaryId ?? 0),
        pvlanSecondaryId: hasFullPolicy ? Number(pickField(n, 'PvlanSecondaryId', 'pvlanSecondaryId') ?? 0) : Number(prevNet?.pvlanSecondaryId ?? 0),
        vlanText: vlanMode === 'Access' && accessVlanId > 0
          ? `VLAN ${accessVlanId}`
          : vlanMode === 'Trunk'
            ? 'VLAN Trunk'
            : vlanMode === 'Private'
              ? 'PVLAN'
              : vlanMode === 'Unknown'
                ? t('未知')
                : t('未启用'),
        bandwidthLimitBitsPerSecond: limitBps > 0 ? limitBps : 0,
        bandwidthLimitMbps,
        macSpoofing: hasFullPolicy ? Boolean(pickField(n, 'MacSpoofingAllowed', 'macSpoofingAllowed')) : Boolean(prevNet?.macSpoofing),
        teamingAllowed: hasFullPolicy ? Boolean(pickField(n, 'TeamingAllowed', 'teamingAllowed')) : Boolean(prevNet?.teamingAllowed),
        dhcpGuard: hasFullPolicy ? Boolean(pickField(n, 'DhcpGuardEnabled', 'dhcpGuardEnabled')) : Boolean(prevNet?.dhcpGuard),
        routerGuard: hasFullPolicy ? Boolean(pickField(n, 'RouterGuardEnabled', 'routerGuardEnabled')) : Boolean(prevNet?.routerGuard),
        monitorMode: hasFullPolicy ? String(pickField(n, 'MonitorMode', 'monitorMode') || 'None') : (prevNet?.monitorMode || 'None'),
        stormLimit: hasFullPolicy ? Number(pickField(n, 'StormLimit', 'stormLimit') || 0) : Number(prevNet?.stormLimit || 0),
        sriovEnabled: hasFullPolicy ? Boolean(pickField(n, 'SriovEnabled', 'sriovEnabled')) : Boolean(prevNet?.sriovEnabled),
        vmqEnabled: hasFullPolicy ? Boolean(pickField(n, 'VmqEnabled', 'vmqEnabled')) : Boolean(prevNet?.vmqEnabled),
        ipsecOffloadEnabled: hasFullPolicy ? Boolean(pickField(n, 'IpsecOffloadEnabled', 'ipsecOffloadEnabled')) : Boolean(prevNet?.ipsecOffloadEnabled),
        ips,
        ipv4: ips.filter((x) => x && !x.includes(':')),
        ipv6: ips.filter((x) => x && x.includes(':')),
        sendBytesPerSecond: prevNet?.sendBytesPerSecond ?? null,
        receiveBytesPerSecond: prevNet?.receiveBytesPerSecond ?? null,
        hasNetworkSpeedSample: Boolean(prevNet?.hasNetworkSpeedSample),
        sendRate: prevNet?.sendRate || '--',
        recvRate: prevNet?.recvRate || '--',
        txRate: prevNet?.txRate || '--',
        rxRate: prevNet?.rxRate || '--',
        sendPts: prevNet?.sendPts || [],
        recvPts: prevNet?.recvPts || [],
        sendBytesPts: prevNet?.sendBytesPts || [],
        recvBytesPts: prevNet?.recvBytesPts || [],
        expanded: Boolean(prevNet?.expanded),
        _raw: hasFullPolicy ? n : (prevNet?._raw || n)
      };
    });
  }

  function mapVmInstance(rawVm, existingVm) {
    const id = String(pickField(rawVm, 'Id', 'id') || '');
    const name = String(pickField(rawVm, 'Name', 'name') || id);
    const rawStateField = pickField(rawVm, 'State', 'state');
    const rawStateTrimmed = rawStateField === null || rawStateField === undefined ? '' : String(rawStateField).trim();
    const canonicalState = normalizeVmState(rawStateTrimmed);
    const stateStr = rawStateTrimmed || 'Unknown';
    const isRunning = Boolean(pickField(rawVm, 'IsRunning', 'isRunning')) || RUNNING_STATES.has(canonicalState) || isVmRunningState(canonicalState);
    const generation = Number(pickField(rawVm, 'Generation', 'generation') || 2);
    const version = String(pickField(rawVm, 'Version', 'version') || '');
    const osType = String(pickField(rawVm, 'OsType', 'osType') || 'Windows');
    const osMeta = resolveOsDisplay(osType);
    const cores = Math.max(1, Number(pickField(rawVm, 'CpuCount', 'cpuCount') || 1));
    const memGb = Number(pickField(rawVm, 'MemoryGiB', 'memoryGiB') || 0);
    const assignedGb = Number(pickField(rawVm, 'AssignedMemoryGiB', 'assignedMemoryGiB') || memGb);
    const demandGb = Number(pickField(rawVm, 'DemandMemoryGiB', 'demandMemoryGiB') || 0);
    const rawUptime = pickField(rawVm, 'RawUptime', 'rawUptime');
    const ip = String(pickField(rawVm, 'IpAddress', 'ipAddress') || '');
    const mac = String(pickField(rawVm, 'MacAddress', 'macAddress') || '');

    const rawStorage = Array.isArray(pickField(rawVm, 'StorageItems', 'storageItems'))
      ? pickField(rawVm, 'StorageItems', 'storageItems')
      : [];
    const rawDiskStats = Array.isArray(pickField(rawVm, 'Disks', 'disks'))
      ? pickField(rawVm, 'Disks', 'disks')
      : [];
    const cachedDetail = adapterState.vmDetailsByVm[id];
    const effectiveStorage =
      rawStorage.length > 0
        ? rawStorage
        : Array.isArray(cachedDetail?.storageRaw) && cachedDetail.storageRaw.length > 0
          ? cachedDetail.storageRaw
          : [];

    const prevDisks = Array.isArray(existingVm?.disks) ? existingVm.disks : [];
    const pairs =
      effectiveStorage.length > 0
        ? effectiveStorage.map((st, idx) => mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
        : rawDiskStats.map((stat, idx) => mapFallbackDiskPair(stat, idx, prevDisks[idx]));
    const disks = pairs.map((p) => p.diskView);
    const storageItems = pairs.map((p) => p.storageItem);

    const rawNets = pickField(rawVm, 'NetworkAdapters');
    const adapters = mapVmAdapters(rawNets, existingVm?.adapters || cachedDetail?.networkAdapters || []);

    const rawGpus = Array.isArray(pickField(rawVm, 'AssignedGpus', 'assignedGpus'))
      ? pickField(rawVm, 'AssignedGpus', 'assignedGpus')
      : [];
    const gpus = rawGpus.length > 0
      ? mapVmGpuAssignments(rawGpus, existingVm?.gpus || cachedDetail?.gpus || [])
      : Array.isArray(cachedDetail?.gpus)
        ? cachedDetail.gpus
        : Array.isArray(existingVm?.gpus)
          ? existingVm.gpus
          : [];

    const diskSpecs = disks.slice(0, 3).map((d) => d.capacityText).filter((t) => t && t !== '--');
    const memLabel = memGb > 0 && memGb < 1 ? formatBytesCompact(memGb * 1024 ** 3) : `${memGb.toFixed(memGb % 1 === 0 ? 0 : 1)} GB`;
    const configParts = [tf('{0} 核', cores), memLabel];
    if (diskSpecs.length > 0) configParts.push(diskSpecs.join(' + '));

    const prev = existingVm && existingVm.id === id ? existingVm : null;
    const cpuHist = Array.isArray(prev?.telemetry?.cpuHistory) ? prev.telemetry.cpuHistory : [];
    const memHist = Array.isArray(prev?.telemetry?.memHistory) ? prev.telemetry.memHistory : [];
    const rawDemandGb = toNullableNumber(pickField(rawVm, 'DemandMemoryGiB', 'demandMemoryGiB'));

    return {
      id,
      guid: id.toUpperCase(),
      name,
      gen: generation,
      generation,
      versionText: version ? tf('版本 {0}', version) : '',
      osImage: osMeta.osImage,
      osIcon: osMeta.osIcon,
      osText: osMeta.osText,
      running: isRunning,
      state: canonicalState,
      stateRaw: stateStr,
      stateText: mapVmStateText(canonicalState),
      uptime: isRunning ? formatTimespanText(rawUptime) : '00:00:00',
      liveUptime: isRunning ? formatTimespanText(rawUptime) : '00:00:00',
      cores,
      memoryGb: assignedGb || memGb,
      assignedMemoryMiB: prev?.assignedMemoryMiB ?? (assignedGb > 0 ? Math.round(assignedGb * 1024) : null),
      usedMemoryGb: prev?.usedMemoryGb ?? (rawDemandGb != null ? rawDemandGb : 0),
      demandMemoryGb: prev?.demandMemoryGb !== undefined ? prev.demandMemoryGb : rawDemandGb,
      demandMemoryMiB: prev?.demandMemoryMiB !== undefined
        ? prev.demandMemoryMiB
        : (rawDemandGb != null ? Math.round(rawDemandGb * 1024) : null),
      hasDemandSample: Boolean(prev?.hasDemandSample || rawDemandGb != null),
      guestAvailableMiB: prev?.guestAvailableMiB ?? null,
      availableMemoryPercent: prev?.availableMemoryPercent ?? null,
      pressurePct: prev?.pressurePct ?? null,
      smartPagingMiB: prev?.smartPagingMiB ?? null,
      hasMemorySample: Boolean(prev?.hasMemorySample),
      configText: configParts.join(' / '),
      generationText: '',
      gpuText: String(pickField(rawVm, 'GpuName', 'gpuName') || gpus[0]?.title || ''),
      ipWhenRunning: ip || adapters.flatMap((a) => a.ips).find((x) => x && !x.includes(':')) || '--',
      ipv6WhenRunning: adapters.flatMap((a) => a.ips).find((x) => x && x.includes(':')) || '',
      macAddress: mac,
      gpus,
      disks,
      storageItems,
      adapters,
      processorRaw: pickField(rawVm, 'Processor', 'processor') || cachedDetail?.procRaw || null,
      memoryRaw: pickField(rawVm, 'MemorySettings', 'memorySettings') || cachedDetail?.memRaw || null,
      mmioRaw: pickField(rawVm, 'MmioSettings', 'mmioSettings') || cachedDetail?.mmioRaw || null,
      telemetry: {
        cpuPct: prev?.telemetry?.cpuPct ?? null,
        cpuHistory: cpuHist,
        perCorePct: prev?.telemetry?.perCorePct || {},
        perCoreHistories: prev?.telemetry?.perCoreHistories || {},
        memPct: prev?.telemetry?.memPct ?? null,
        memHistory: memHist,
        gpu3dPct: prev?.telemetry?.gpu3dPct ?? null,
        gpuCopyPct: prev?.telemetry?.gpuCopyPct ?? null,
        gpuEncPct: prev?.telemetry?.gpuEncPct ?? null,
        gpuDecPct: prev?.telemetry?.gpuDecPct ?? null,
        gpuComputePct: prev?.telemetry?.gpuComputePct ?? null,
        gpuHasEngineInstance: prev?.telemetry?.gpuHasEngineInstance ?? null,
        gpuDedicatedMemoryUsedBytes: prev?.telemetry?.gpuDedicatedMemoryUsedBytes ?? null,
        gpuSharedMemoryUsedBytes: prev?.telemetry?.gpuSharedMemoryUsedBytes ?? null,
        gpuLocalMemoryUsedBytes: prev?.telemetry?.gpuLocalMemoryUsedBytes ?? null,
        gpuCommittedMemoryBytes: prev?.telemetry?.gpuCommittedMemoryBytes ?? null,
        gpu3dHistory: Array.isArray(prev?.telemetry?.gpu3dHistory) ? prev.telemetry.gpu3dHistory : [],
        gpuCopyHistory: Array.isArray(prev?.telemetry?.gpuCopyHistory) ? prev.telemetry.gpuCopyHistory : [],
        gpuEncHistory: Array.isArray(prev?.telemetry?.gpuEncHistory) ? prev.telemetry.gpuEncHistory : [],
        gpuDecHistory: Array.isArray(prev?.telemetry?.gpuDecHistory) ? prev.telemetry.gpuDecHistory : [],
        gpuComputeHistory: Array.isArray(prev?.telemetry?.gpuComputeHistory) ? prev.telemetry.gpuComputeHistory : [],
        gpuHistory: Array.isArray(prev?.telemetry?.gpuHistory) ? prev.telemetry.gpuHistory : []
      },
      _raw: rawVm
    };
  }

  function mapVmGpuAssignments(rawList, prevList = []) {
    const arr = Array.isArray(rawList) ? rawList : [];
    const hostGpus = Array.isArray(adapterState.liveHostSnapshot?.gpus) ? adapterState.liveHostSnapshot.gpus : [];
    const prevArr = Array.isArray(prevList) ? prevList : [];
    const normalizeDeviceKind = (rawKind) => {
      if (rawKind === 1 || String(rawKind || '').toLowerCase() === 'npu') return 'npu';
      return 'gpu';
    };
    return arr.map((gpu, idx) => {
      const memBytes = toNullableNumber(pickField(gpu, 'MemoryBytes', 'memoryBytes'));
      const sharedBytes = toNullableNumber(pickField(gpu, 'SharedSystemMemoryBytes', 'sharedSystemMemoryBytes'));
      const kind = normalizeDeviceKind(pickField(gpu, 'DeviceKind', 'deviceKind'));
      const isNpu = kind === 'npu';
      const rawName = String(pickField(gpu, 'Name', 'name') || '').trim();
      const name = rawName && rawName.toLowerCase() !== 'unknown device'
        ? rawName
        : isNpu ? 'NPU' : 'GPU';
      const manu = cleanVendorName(pickField(gpu, 'Manu', 'manu'));
      const vendor = cleanVendorName(pickField(gpu, 'Vendor', 'vendor'));
      const instanceId = String(pickField(gpu, 'HostDeviceInstanceId', 'hostDeviceInstanceId') || '');
      const normInst = normalizeGpuDeviceId(instanceId);
      const matchedHost = normInst
        ? hostGpus.find((hg) => normalizeGpuDeviceId(hg.instanceId || hg.id) === normInst) || null
        : null;
      const guestDriver = String(pickField(gpu, 'GuestDriverVersion', 'guestDriverVersion') || '').trim();
      const rawHostDriver = String(pickField(gpu, 'DriverVersion', 'driverVersion') || '').trim();
      const matchedHostDriver = matchedHost && matchedHost.driverVersion && matchedHost.driverVersion !== '--'
        ? String(matchedHost.driverVersion).trim()
        : '';
      const hostDriver = rawHostDriver || matchedHostDriver;
      const rawHasUpdate = toNullableBool(pickField(gpu, 'HasDriverUpdate', 'hasDriverUpdate'));
      const versionDiffers = Boolean(guestDriver && hostDriver && guestDriver.toLowerCase() !== hostDriver.toLowerCase());
      const hasDriverUpdate = rawHasUpdate !== null ? rawHasUpdate : versionDiffers;
      const driverMismatch = Boolean(hasDriverUpdate || versionDiffers);
      const adapterId = String(pickField(gpu, 'AdapterId', 'adapterId') || `${kind}-${idx}`);
      const prevGpu = prevArr.find((p) => (p.id || p.key) === adapterId) ||
        (normInst ? prevArr.find((p) => normalizeGpuDeviceId(p.instanceId) === normInst) : null) ||
        null;
      const isUma = isNpu || (memBytes != null && memBytes <= UMA_DEDICATED_THRESHOLD_BYTES);
      // NPU uses shared system memory only; never falls back to dedicated memoryBytes.
      const effectiveMemBytes = isNpu
        ? (sharedBytes != null && sharedBytes > 0 ? sharedBytes : null)
        : isUma
          ? (sharedBytes != null && sharedBytes > 0 ? sharedBytes : memBytes)
          : (memBytes != null && memBytes > 0 ? memBytes : sharedBytes);
      return {
        id: adapterId,
        key: adapterId,
        deviceKind: kind,
        isUma,
        name,
        title: name,
        manu,
        vendor,
        memoryBytes: isNpu ? null : memBytes,
        dedicatedMemoryBytes: isNpu ? null : memBytes,
        sharedSystemMemoryBytes: sharedBytes,
        memoryText: effectiveMemBytes != null && effectiveMemBytes > 0 ? formatBytesCompact(effectiveMemBytes) : '--',
        sharedMemoryText: sharedBytes != null && sharedBytes > 0 ? formatBytesCompact(sharedBytes) : '',
        vramTotalGb: effectiveMemBytes != null && effectiveMemBytes > 0 ? effectiveMemBytes / BYTES_PER_GIB : null,
        sharedTotalGb: sharedBytes != null && sharedBytes > 0 ? sharedBytes / BYTES_PER_GIB : null,
        guestDriverVersion: guestDriver,
        hostDriverVersion: hostDriver,
        driverVersion: guestDriver || hostDriver || '--',
        hasDriverUpdate,
        driverMismatch,
        instanceId,
        partitionPath: String(pickField(gpu, 'PartitionableGpuPath', 'partitionableGpuPath') || ''),
        pct: prevGpu?.pct ?? null,
        pct3d: prevGpu?.pct3d ?? null,
        pctCopy: prevGpu?.pctCopy ?? null,
        pctEnc: prevGpu?.pctEnc ?? null,
        pctDec: prevGpu?.pctDec ?? null,
        pctCompute: prevGpu?.pctCompute ?? null,
        engineBound: prevGpu?.engineBound ?? null,
        dedicatedMemoryUsedBytes: prevGpu?.dedicatedMemoryUsedBytes ?? null,
        sharedMemoryUsedBytes: prevGpu?.sharedMemoryUsedBytes ?? null,
        localMemoryUsedBytes: prevGpu?.localMemoryUsedBytes ?? null,
        committedMemoryBytes: prevGpu?.committedMemoryBytes ?? null,
        memoryUsedBytes: prevGpu?.memoryUsedBytes ?? null,
        memoryUsedText: prevGpu?.memoryUsedText ?? '',
        vramUsedGb: prevGpu?.vramUsedGb ?? null,
        pts3d: Array.isArray(prevGpu?.pts3d) ? prevGpu.pts3d : [],
        ptsCopy: Array.isArray(prevGpu?.ptsCopy) ? prevGpu.ptsCopy : [],
        ptsEnc: Array.isArray(prevGpu?.ptsEnc) ? prevGpu.ptsEnc : [],
        ptsDec: Array.isArray(prevGpu?.ptsDec) ? prevGpu.ptsDec : [],
        ptsCompute: Array.isArray(prevGpu?.ptsCompute) ? prevGpu.ptsCompute : [],
        _raw: gpu
      };
    });
  }

  function updateHostGpuAssignments(hostGpus, vms) {
    for (const hg of hostGpus || []) {
      const normInst = normalizeGpuDeviceId(hg.instanceId || hg.id);
      if (!normInst) continue;
      hg.assignedVms = (vms || [])
        .filter((vm) => (vm.gpus || []).some((vg) => normalizeGpuDeviceId(vg.instanceId) === normInst))
        .map((vm) => vm.name);
    }
  }

  function updateVmDiskOwnership(vms, hostDisks) {
    if (!Array.isArray(vms) || !Array.isArray(hostDisks) || hostDisks.length === 0) return;
    for (const vm of vms) {
      for (const disk of vm.disks || []) {
        if (disk.diskType === 'Physical' && disk.physicalInfo?.diskNumber != null) {
          disk.hostDiskNumber = Number(disk.physicalInfo.diskNumber);
        } else {
          disk.hostDiskNumber = resolveDiskNumberForPath(disk.path, hostDisks);
        }
      }
      for (const item of vm.storageItems || []) {
        if (item.diskType === 'Physical' && item.diskNumber != null) {
          item.hostDiskNumber = Number(item.diskNumber);
        } else {
          item.hostDiskNumber = resolveDiskNumberForPath(item.path, hostDisks);
        }
      }
    }
  }

  function updateSwitchEndpoints(switches, vms) {
    for (const sw of switches || []) {
      sw.endpoints = vms.filter(vm => vm.adapters.some(a => a.isConnected && a.switchId === sw.id)).map(vm => vm.name);
    }
  }

  async function refreshVmList() {
    if (adapterState.mode !== 'live' || !client.isConnected) return [];
    if (!hasToolset('vm')) return [];
    if (inflightVmPoll) return inflightVmPoll;
    inflightVmPoll = (async () => {
      try {
        const rawResult = await callWithVmQueryHandle('M:ExHyperV.Services.VmQueryService.GetVmListAsync', {});
        if (adapterState.mode !== 'live' || !client.isConnected) return [];
        const list = Array.isArray(rawResult)
          ? rawResult
          : pickField(rawResult, 'VirtualMachines', 'virtualMachines');
        replaceScopeHandles('vmList', list);
        const prevById = new Map(adapterState.liveVms.map((v) => [v.id, v]));
        const next = Array.isArray(list) ? list.map((raw) => mapVmInstance(raw, prevById.get(String(pickField(raw, 'Id', 'id') || '')))) : [];
        adapterState.liveVms = next;
        if (adapterState.liveHostSnapshot?.sys) {
          const snap = adapterState.liveHostSnapshot;
          snap.liveVms = next;
          updateSwitchEndpoints(snap.switches, next);
          updateHostGpuAssignments(snap.gpus, next);
          updateVmDiskOwnership(next, snap.disks);
          snap.sys.runningVmCount = next.filter((v) => v.running).length;
          snap.sys.totalVmCount = next.length;
          snap.sys.vmAllocatedRamGb = Number(next.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1));
          snap.sys.vmAllocatedVcpu = next.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0);
        }
        hooks.onVmsUpdated?.(next);
        return next;
      } catch (err) {
        if (err?.status === 401) {
          handleUnauthorizedSession(err);
          return [];
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || t('刷新虚拟机列表失败');
          emitStateChange();
        }
        return adapterState.liveVms;
      }
    })().finally(() => {
      inflightVmPoll = null;
    });
    return inflightVmPoll;
  }

  async function safeCall(apiId, args = {}, fallback = null, opts = {}) {
    try {
      return await client.call(apiId, args, opts);
    } catch {
      return fallback;
    }
  }

  async function readNetworkInventory() {
    try {
      const value = await client.call('M:ExHyperV.Services.HyperVSwitchService.GetNetworkInfoAsync');
      return { value };
    } catch (error) {
      return { value: null, issue: error?.message || t('宿主网络清单读取失败') };
    }
  }

  function mapNetworkInventory({ value: netInfoTuple, issue }) {
    const switchesRaw = Array.isArray(pickField(netInfoTuple, 'Item1', 'item1')) ? pickField(netInfoTuple, 'Item1', 'item1') : [];
    const upstreamsRaw = Array.isArray(pickField(netInfoTuple, 'Item2', 'item2')) ? pickField(netInfoTuple, 'Item2', 'item2') : [];

    const previous = adapterState.liveHostSnapshot;
    const oldInterfaces = new Map([...(previous?.nics || []), ...(previous?.switches || []).flatMap(s => s.hostPorts || [])]
      .map(n => [n.id, n]));
    const mapNic = raw => mapHostInterface(raw, oldInterfaces.get(networkId(pickField(raw, 'ConnectionId'))));
    const mappedSwitches = switchesRaw.map((raw) => {
      const field = key => pickField(raw, key);
      const id = networkId(field('Id'));
      const old = previous?.switches?.find(s => s.id === id);
      const stateError = field('StateError') || '';
      const kind = field('SwitchKind') || 'Unknown';
      const reportedMode = field('SwitchType');
      const mode = stateError && (kind === 'Unknown' || reportedMode === 'Bridge' && !field('Uplinks')?.length)
        ? 'Unknown' : reportedMode || 'Unknown';
      const hostPorts = (field('HostPorts') || []).map(n => ({ ...mapNic(n), boundSwitch: field('SwitchName'), mediaNote: t('宿主管理接口') }));
      const uplinks = (field('Uplinks') || []).map(mapNic);
      const upstream = field('Upstream');
      const upstreamName = uplinks.map(n => n.name).join(t('，')) || pickField(upstream, 'Name') || '';
      return {
        id, name: field('SwitchName'), mode, switchKind: kind, stateError,
        natEngine: field('NatEngine') || 'None', subnetPrefix: field('SubnetPrefix') || null,
        desc: mapSwitchTypeLabel(mode), allowManagementOs: field('AllowManagementOS') === true,
        upstream: upstreamName || '--', upstreamName, upstreamId: networkId(pickField(upstream, 'ConnectionId')),
        natHostPortIds: (field('NatHostPortIds') || []).map(networkId),
        uplinks, hostPorts, hostIpv4: hostPorts.flatMap(n => n.ipv4Addresses).join(t('，')),
        expanded: old?.expanded ?? false, endpoints: [], ...previousNetworkSample(old)
      };
    });
    updateSwitchEndpoints(mappedSwitches, adapterState.liveVms);
    const mappedNics = upstreamsRaw.map(mapNic);
    for (const nic of mappedNics) {
      const bound = mappedSwitches.filter(sw => sw.uplinks.some(n => n.id === nic.id));
      nic.boundSwitch = bound.map(s => s.name).join(t('，')) || tk('空闲');
      nic.isBound = bound.length > 0;
    }

    return { nics: mappedNics, switches: mappedSwitches, networkIssue: issue || (netInfoTuple ? '' : t('宿主网络清单读取失败')) };
  }

  let networkPoll;
  let networkPollGeneration = 0;
  function pollNetworkInventory() {
    const snapshot = adapterState.liveHostSnapshot;
    if (!snapshot || networkPoll || !hasToolset('host')) return;
    const gen = networkPollGeneration;
    networkPoll = readNetworkInventory().then(raw => {
      if (gen !== networkPollGeneration || adapterState.mode !== 'live' || snapshot !== adapterState.liveHostSnapshot) return;
      replaceScopeHandles('hostNetwork', raw?.value);
      Object.assign(snapshot, mapNetworkInventory(raw));
      hooks.onHostTelemetryTick?.(snapshot);
    }).catch(() => {}).finally(() => { networkPoll = null; });
  }

  async function refreshHostSnapshot() {
    if (adapterState.mode !== 'live' || !client.isConnected) return null;
    if (!hasToolset('host')) return null;

    const readPendingProductSwitch = async () => {
      try {
        const rawReply = await client.call(
          'M:ExHyperV.Services.HostProductTypeService.GetPendingSwitch',
          {},
          { raw: true, retainResult: true }
        );
        if (rawReply && typeof rawReply === 'object' && pickField(rawReply, 'Success', 'success') === false) {
          return {
            ok: false,
            rawReply,
            data: null,
            error: sanitizeDiagnosticText(pickField(rawReply, 'Error', 'error')) || t('读取待处理系统类型切换失败')
          };
        }
        const hasDataFlag = pickField(rawReply, 'HasData', 'hasData');
        const innerData = pickField(rawReply, 'Data', 'data');
        const isEnvelope =
          pickField(rawReply, 'Success', 'success') !== undefined ||
          hasDataFlag !== undefined ||
          innerData !== undefined;
        const data = isEnvelope
          ? (hasDataFlag === false ? null : (innerData ?? null))
          : (rawReply && typeof rawReply === 'object' ? rawReply : null);
        return { ok: true, rawReply, data, error: null };
      } catch (err) {
        return {
          ok: false,
          rawReply: null,
          data: null,
          error: sanitizeDiagnosticText(err?.message) || t('读取待处理系统类型切换失败')
        };
      }
    };

    const [
      sysInfo,
      memTuple,
      hvDiag,
      virtEnabled,
      iommuEnabled,
      gpuPvVerSupported,
      schedRunningRaw,
      schedConfiguredRaw,
      hostSettings,
      numaSpanning,
      autoMount,
      gpusRaw,
      disksRaw,
      opticalDrivesRaw,
      netInfoTuple,
      cpuGroupsRaw,
      affinityProcs,
      pcieInfoRes,
      vmGroupsRes,
      serverProduct,
      pendingSwitchRes,
      nativeNvmeSupportedRaw,
      nativeNvmeRaw,
      openHcl,
      pciePolicyRelaxed,
      memSpec
    ] = await Promise.all([
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetSystemInfoAsync'),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.TryReadHostMemoryMiB'),
      safeCall('M:ExHyperV.Services.HyperVHostService.GetHyperVDiagnosticsAsync'),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsVirtualizationEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsIommuEnabled', {}, null),
      hasToolset('devices')
        ? safeCall('M:ExHyperV.Services.HostGpuService.IsGpuPartitioningVersionSupported(System.Nullable{System.Int32})', { buildNumber: null }, null)
        : Promise.resolve(null),
      safeCall('M:ExHyperV.Services.HyperVSchedulerService.GetSchedulerType', {}, null),
      safeCall('M:ExHyperV.Services.HyperVSchedulerService.GetConfiguredSchedulerType', {}, null),
      safeCall('M:ExHyperV.Services.HyperVHostSettingsService.GetAsync'),
      safeCall('M:ExHyperV.Services.HyperVNumaService.GetNumaSpanningEnabledAsync', {}, null),
      safeCall('M:ExHyperV.Services.HostVolumeAutoMountService.GetState', {}, null),
      safeCall('M:ExHyperV.Services.HostGpuService.GetHostGpusAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostDiskService.GetHostDisksAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostDiskService.GetHostOpticalDrivesAsync', {}, []),
      readNetworkInventory(),
      safeCall('M:ExHyperV.Services.HostCpuGroupService.GetAllAsync(System.Threading.CancellationToken)', {}, []),
      safeCall('M:ExHyperV.Services.HostProcessorService.GetAffinityProcessorsAsync', {}, []),
      safeCall('M:ExHyperV.Services.HostPcieService.GetPCIeInfoAsync', {}, null),
      safeCall('M:ExHyperV.Services.VmGroupService.ReadAsync', {}, null),
      safeCall('M:ExHyperV.Services.HostProductTypeService.IsServerSystem', {}, null),
      readPendingProductSwitch(),
      safeCall('M:ExHyperV.Services.HostNvmeService.IsNativeNvmeSupported(System.Nullable{System.Int32})', { buildNumber: null }, null),
      safeCall('M:ExHyperV.Services.HostNvmeService.IsNativeNvmeEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HostOpenHclService.IsFirmwareLoadFromFileEnabled', {}, null),
      hasToolset('devices')
        ? safeCall('M:ExHyperV.Services.HostGpuService.GetAssignmentRestrictionsRelaxed', {}, null)
        : Promise.resolve(null),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetMemoryDisplaySpecAsync', {}, '')
    ]);

    const pendingSwitchData = pendingSwitchRes?.ok ? pendingSwitchRes.data : null;
    const productSwitchReadError = pendingSwitchRes?.ok ? null : (pendingSwitchRes?.error || null);
    let canApplyProductSwitch = null;
    if (pendingSwitchRes?.ok) {
      if (pendingSwitchData) {
        const pendingArg = rawArg(pendingSwitchData);
        const canApplyRaw = await withPinnedHandles(pendingArg, () =>
          safeCall(
            'M:ExHyperV.Services.HostProductTypeService.CanApplySwitch(ExHyperV.Services.HostProductTypePendingSwitch)',
            { pending: pendingArg },
            null
          )
        );
        canApplyProductSwitch = toNullableBool(canApplyRaw);
      } else {
        const canApplyRaw = await safeCall(
          'M:ExHyperV.Services.HostProductTypeService.CanApplySwitch(ExHyperV.Services.HostProductTypePendingSwitch)',
          { pending: null },
          true
        );
        canApplyProductSwitch = toNullableBool(canApplyRaw);
      }
    }
    const pendingProductSwitch = pendingSwitchData
      ? {
          targetType: String(pickField(pendingSwitchData, 'TargetType', 'targetType') || ''),
          isConfirmed: Boolean(pickField(pendingSwitchData, 'IsConfirmed', 'isConfirmed')),
          recoveryPaths: Array.isArray(pickField(pendingSwitchData, 'RecoveryPaths', 'recoveryPaths'))
            ? pickField(pendingSwitchData, 'RecoveryPaths', 'recoveryPaths').map(String)
            : [],
          _raw: pendingSwitchData
        }
      : null;

    const runningScheduler = mapSchedulerType(schedRunningRaw);
    const configuredScheduler = mapSchedulerType(schedConfiguredRaw);
    const schedulerType = configuredScheduler ?? runningScheduler;
    const nativeNvmeSupported = toNullableBool(nativeNvmeSupportedRaw);
    const nativeNvme = nativeNvmeSupported === false ? null : toNullableBool(nativeNvmeRaw);
    const gpuPvSupported = toNullableBool(gpuPvVerSupported);

    const totalMiB = toNullableNumber(pickField(memTuple, 'Item2', 'TotalMiB', 'item2')) ?? 0;
    const availMiB = toNullableNumber(pickField(memTuple, 'Item1', 'AvailableMiB', 'item1')) ?? 0;
    const totalGb = totalMiB > 0 ? totalMiB / 1024 : 16;
    const usedGb = totalMiB > 0 ? Math.max(0, (totalMiB - availMiB) / 1024) : 0;
    const memPct = totalGb > 0 ? Math.round((usedGb / totalGb) * 100) : 0;
    const lpCount = Array.isArray(affinityProcs) && affinityProcs.length > 0 ? affinityProcs.length : 12;
    const physicalCores = Array.isArray(affinityProcs) && affinityProcs.length > 0
      ? new Set(affinityProcs.map((p) => pickField(p, 'CoreId', 'coreId')).filter((x) => x !== null && x !== undefined)).size || lpCount
      : lpCount;

    const hvResolved = resolveHyperVDiagnostics(hvDiag);
    const hvServiceState = hvResolved.serviceState;
    const hvReady = hvResolved.isReady;
    const hvInstalled = hvResolved.isInstalled;

    const prevHostGpus = Array.isArray(adapterState.liveHostSnapshot?.gpus) ? adapterState.liveHostSnapshot.gpus : [];
    const mappedGpus = (Array.isArray(gpusRaw) ? gpusRaw : []).map((g, idx) => {
      const memBytes = toNullableNumber(pickField(g, 'MemoryBytes', 'memoryBytes'));
      const sharedBytes = toNullableNumber(pickField(g, 'SharedSystemMemoryBytes', 'sharedSystemMemoryBytes'));
      const rawKind = pickField(g, 'DeviceKind', 'deviceKind');
      const deviceKind = rawKind === 1 || String(rawKind || '').toLowerCase() === 'npu' ? 'npu' : 'gpu';
      const isNpu = deviceKind === 'npu';
      const instanceId = String(pickField(g, 'InstanceId', 'instanceId') || `${deviceKind}-${idx}`);
      const normInst = normalizeGpuDeviceId(instanceId);
      const prevGpu = prevHostGpus.find((pg) => normalizeGpuDeviceId(pg.instanceId || pg.id) === normInst) || null;
      const assignedVms = adapterState.liveVms
        .filter((vm) =>
          (vm.gpus || []).some((vg) => normalizeGpuDeviceId(vg.instanceId) === normInst)
        )
        .map((vm) => vm.name);
      const rawHostGpuName = String(pickField(g, 'Name', 'name') || '').trim();
      const manu = cleanVendorName(pickField(g, 'Manu', 'manu'));
      const vendor = cleanVendorName(pickField(g, 'Vendor', 'vendor'));
      const rawDriver = String(pickField(g, 'DriverVersion', 'driverVersion') || '').trim();
      const isUma = isNpu || (memBytes != null ? memBytes <= UMA_DEDICATED_THRESHOLD_BYTES : (sharedBytes != null && sharedBytes > 0));
      const dedicatedTotalGb = !isNpu && memBytes != null ? memBytes / BYTES_PER_GIB : null;
      const sharedTotalGb = sharedBytes != null ? sharedBytes / BYTES_PER_GIB : null;
      // NPU uses shared memory only; UMA GPU uses shared system memory when available.
      const vramTotalGb = isNpu
        ? sharedTotalGb
        : isUma
          ? (sharedTotalGb != null && sharedTotalGb > 0 ? sharedTotalGb : dedicatedTotalGb)
          : dedicatedTotalGb;
      const effectiveTotalBytes = isNpu
        ? (sharedBytes != null && sharedBytes > 0 ? sharedBytes : null)
        : isUma
          ? (sharedBytes != null && sharedBytes > 0 ? sharedBytes : memBytes)
          : memBytes;
      const prevDedicatedUsedGb = prevGpu?.dedicatedUsedGb ?? null;
      const prevSharedUsedGb = prevGpu?.sharedUsedGb ?? prevGpu?.sharedVramUsedGb ?? null;
      const prevVramUsedGb = isUma ? prevSharedUsedGb : prevDedicatedUsedGb;
      return {
        id: instanceId,
        deviceKind,
        isUma,
        name: rawHostGpuName && rawHostGpuName.toLowerCase() !== 'unknown device'
          ? rawHostGpuName
          : (isNpu ? 'NPU' : 'GPU'),
        manu,
        vendor,
        vram: effectiveTotalBytes != null ? formatBytesCompact(effectiveTotalBytes) : '--',
        vramBytes: isNpu ? null : memBytes,
        sharedVramBytes: sharedBytes,
        memoryText: effectiveTotalBytes != null ? formatBytesCompact(effectiveTotalBytes) : '--',
        sharedMemoryText: sharedBytes != null ? formatBytesCompact(sharedBytes) : '',
        vramGb: prevVramUsedGb,
        vramTotalGb,
        vramUsedGb: prevVramUsedGb,
        dedicatedTotalGb,
        dedicatedUsedGb: prevDedicatedUsedGb,
        sharedTotalGb,
        sharedUsedGb: prevSharedUsedGb,
        sharedVramUsedGb: prevSharedUsedGb,
        dedicatedMemoryUsedBytes: prevGpu?.dedicatedMemoryUsedBytes ?? null,
        sharedMemoryUsedBytes: prevGpu?.sharedMemoryUsedBytes ?? null,
        localMemoryUsedBytes: prevGpu?.localMemoryUsedBytes ?? null,
        committedMemoryBytes: prevGpu?.committedMemoryBytes ?? null,
        engines: prevGpu?.engines
          ? { ...prevGpu.engines }
          : { d3: null, copy: null, enc: null, dec: null, compute: null },
        driver: rawDriver || '--',
        driverVersion: rawDriver || '',
        instanceId,
        partitionPath: String(pickField(g, 'PartitionableGpuPath', 'partitionableGpuPath') || ''),
        partitionable: Boolean(pickField(g, 'IsPartitionable', 'isPartitionable')),
        assignedVms,
        pct: prevGpu?.pct ?? null,
        pts3d: Array.isArray(prevGpu?.pts3d) ? prevGpu.pts3d : [],
        ptsCopy: Array.isArray(prevGpu?.ptsCopy) ? prevGpu.ptsCopy : [],
        ptsEnc: Array.isArray(prevGpu?.ptsEnc) ? prevGpu.ptsEnc : [],
        ptsDec: Array.isArray(prevGpu?.ptsDec) ? prevGpu.ptsDec : [],
        ptsCompute: Array.isArray(prevGpu?.ptsCompute) ? prevGpu.ptsCompute : [],
        _raw: g
      };
    });

    const prevHostDisks = Array.isArray(adapterState.liveHostSnapshot?.disks) ? adapterState.liveHostSnapshot.disks : [];
    const mappedDisks = (Array.isArray(disksRaw) ? disksRaw : []).map((d, idx) => {
      const num = Number(pickField(d, 'Number', 'number') ?? idx);
      const prevDisk = prevHostDisks.find((pd) => Number(pd.number) === num) || null;
      const sizeBytesRaw = toNullableNumber(pickField(d, 'SizeBytes', 'sizeBytes'));
      const sizeGiBRaw = toNullableNumber(pickField(d, 'SizeGiB', 'sizeGiB'));
      const sizeBytes = sizeBytesRaw != null && sizeBytesRaw > 0
        ? sizeBytesRaw
        : sizeGiBRaw != null && sizeGiBRaw > 0
          ? Math.round(sizeGiBRaw * BYTES_PER_GIB)
          : null;
      const usedBytesRaw = toNullableNumber(pickField(d, 'UsedBytes', 'usedBytes'));
      const usedBytes = usedBytesRaw != null && usedBytesRaw >= 0 ? usedBytesRaw : null;
      const sizeGb = sizeBytes != null ? sizeBytes / BYTES_PER_GIB : (sizeGiBRaw != null && sizeGiBRaw > 0 ? sizeGiBRaw : null);
      const usedGb = usedBytes != null ? usedBytes / BYTES_PER_GIB : null;
      const volumePathsRaw = pickField(d, 'VolumePaths', 'volumePaths');
      const volumePaths = Array.isArray(volumePathsRaw)
        ? volumePathsRaw.map((p) => String(p ?? '').trim()).filter(Boolean)
        : [];
      const sizeText = sizeBytes != null ? formatBytesCompact(sizeBytes) : '0 B';
      const sizeTextBinary = sizeBytes != null ? formatBytesBinary(sizeBytes) : '0 B';
      const usedText = usedBytes != null ? formatBytesCompact(usedBytes) : '--';
      const isOffline = toNullableBool(pickField(d, 'IsOffline', 'isOffline'));
      const offline = isOffline === true;
      const canPassthrough = Boolean(pickField(d, 'CanPassthrough', 'canPassthrough'));
      const friendlyName = String(pickField(d, 'FriendlyName', 'friendlyName') || tf('物理磁盘 {0}', num));
      const serial = String(pickField(d, 'SerialNumber', 'serialNumber') || '--');
      const uniqueId = String(pickField(d, 'UniqueId', 'uniqueId') || '');
      const busType = String(pickField(d, 'BusType', 'busType') || 'Disk');
      const statusText = String(pickField(d, 'Status', 'status') || (offline ? 'Offline' : 'Online'));
      return {
        id: `disk-${num}`,
        number: num,
        name: friendlyName,
        friendlyName,
        model: friendlyName,
        busType,
        sizeBytes,
        SizeBytes: sizeBytes,
        usedBytes,
        UsedBytes: usedBytes,
        sizeGiB: sizeGiBRaw ?? sizeGb,
        sizeGb,
        usedGb,
        volumePaths,
        VolumePaths: volumePaths,
        sizeText,
        sizeTextBinary,
        usedText,
        uniqueId,
        serial,
        serialNumber: serial,
        path: `\\\\.\\PhysicalDrive${num}`,
        status: statusText,
        isOffline,
        offline,
        readOnly: false,
        canPassthrough,
        unavailabilityReason: canPassthrough ? '' : String(pickField(d, 'UnavailabilityReason', 'unavailabilityReason') || t('包含系统引导卷或当前不可直通')),
        pct: prevDisk?.pct ?? null,
        hasIoSample: Boolean(prevDisk?.hasIoSample),
        readBytesPerSec: prevDisk?.readBytesPerSec ?? null,
        writeBytesPerSec: prevDisk?.writeBytesPerSec ?? null,
        readRate: prevDisk?.readRate ?? '--',
        writeRate: prevDisk?.writeRate ?? '--',
        readPts: Array.isArray(prevDisk?.readPts) ? prevDisk.readPts : [],
        writePts: Array.isArray(prevDisk?.writePts) ? prevDisk.writePts : [],
        _raw: d
      };
    });

    const mappedOpticalDrives = (Array.isArray(opticalDrivesRaw) ? opticalDrivesRaw : []).map((o, idx) => ({
      id: `opt-${idx}`,
      number: idx,
      drive: String(pickField(o, 'Drive', 'drive') || ''),
      model: String(pickField(o, 'Model', 'model') || tf('物理光驱 {0}', idx)),
      busType: 'CDROM',
      mediaStatus: t('在位'),
      pnpDeviceId: String(pickField(o, 'PnpDeviceId', 'pnpDeviceId') || ''),
      canPassthrough: true,
      unavailabilityReason: ''
    }));

    const mapPcieGlyph = (cls) => {
      const c = String(cls || '').toLowerCase();
      if (c.includes('display')) return '\uF211';
      if (c.includes('net')) return '\uE839';
      if (c.includes('scsi') || c.includes('disk')) return '\uEC59';
      if (c.includes('usb')) return '\uECF0';
      return '\uE964';
    };

    const mapIncludedPcieDevices = (raw) => {
      const list = pickField(raw, 'IncludedDevices', 'includedDevices');
      if (!Array.isArray(list)) return [];
      return list
        .map((item) => ({
          name: String(pickField(item, 'Name', 'name') || '').trim(),
          classType: String(pickField(item, 'ClassType', 'classType') || '').trim()
        }))
        .filter((item) => item.name.length > 0);
    };

    const pcieRawDevs = Array.isArray(pickField(pcieInfoRes, 'Devices', 'devices'))
      ? pickField(pcieInfoRes, 'Devices', 'devices')
      : [];
    const mappedPcieDevices = pcieRawDevs.map((pd, idx) => {
      const assign = pickField(pd, 'Assignment', 'assignment') || {};
      const assignKind = String(pickField(assign, 'Kind', 'kind') || 'Host');
      const ownerVmId = String(pickField(assign, 'VirtualMachineId', 'virtualMachineId') || '');
      const ownerVmName = String(pickField(assign, 'VirtualMachineName', 'virtualMachineName') || '');
      const ownerKind = assignKind === 'VirtualMachine' ? 'vm' : assignKind === 'Host' ? 'host' : 'unassigned';
      const ownerVmObj = ownerKind === 'vm' && ownerVmId
        ? adapterState.liveVms.find((v) => v.id.toLowerCase() === ownerVmId.toLowerCase()) || null
        : null;
      const instId = String(pickField(pd, 'InstanceId', 'instanceId') || `host-pcie-${idx}`);
      const cls = String(pickField(pd, 'ClassType', 'classType') || '');
      const pathVal = String(pickField(pd, 'Path', 'path') || '');
      return {
        id: instId,
        name: String(pickField(pd, 'FriendlyName', 'friendlyName') || t('PCIe 设备')),
        classType: cls,
        displayClassType: String(pickField(pd, 'DisplayClassType', 'displayClassType') || cls),
        includedDevices: mapIncludedPcieDevices(pd),
        companions: [],
        cardKey: extractPcieCardKey(pathVal),
        glyph: mapPcieGlyph(cls),
        vendor: cleanVendorName(pickField(pd, 'Vendor', 'vendor')),
        instanceId: instId,
        path: pathVal,
        ownerKind,
        ownerVmId,
        ownerVmName,
        ownerVmState: ownerVmObj?.stateRaw || (ownerKind === 'vm' ? 'Unknown' : ''),
        ownerName: ownerKind === 'vm' ? ownerVmName : ownerKind === 'host' ? t('宿主') : t('已从宿主卸下（待分配）'),
        canPassthrough: Boolean(pickField(pd, 'CanPassthrough', 'canPassthrough') ?? true),
        unavailabilityReason: '',
        expanded: false,
        _raw: pd
      };
    });
    for (const dev of mappedPcieDevices) {
      if (!dev.cardKey) continue;
      dev.companions = mappedPcieDevices
        .filter((other) =>
          other.instanceId.toLowerCase() !== dev.instanceId.toLowerCase() &&
          other.cardKey === dev.cardKey &&
          other.ownerKind === dev.ownerKind &&
          (other.ownerKind !== 'vm' || other.ownerVmId.toLowerCase() === dev.ownerVmId.toLowerCase())
        )
        .map((other) => ({
          id: other.id,
          name: other.name,
          classType: other.classType,
          displayClassType: other.displayClassType,
          vendor: other.vendor,
          instanceId: other.instanceId,
          path: other.path,
          ownerKind: other.ownerKind,
          ownerVmId: other.ownerVmId,
          ownerVmName: other.ownerVmName
        }));
    }

    const vmGroupRaw = Array.isArray(pickField(vmGroupsRes, 'Groups', 'groups'))
      ? pickField(vmGroupsRes, 'Groups', 'groups')
      : [];
    const mappedVmGroups = vmGroupRaw.map((g, idx) => ({
      id: String(pickField(g, 'Id', 'id') || `vg-${idx}`),
      name: String(pickField(g, 'Name', 'name') || t('分组')),
      kind: String(pickField(g, 'Kind', 'kind') || 'VirtualMachines'),
      children: pickField(g, 'Children', 'children') || [],
      vms: pickField(g, 'VmIds', 'vmIds') || []
    }));

    const mappedAffinityProcs = (Array.isArray(affinityProcs) ? affinityProcs : []).map((p, idx) => ({
      index: Number(pickField(p, 'Index', 'index') ?? idx),
      packageId: Number(pickField(p, 'PackageId', 'packageId') ?? 0),
      coreId: Number(pickField(p, 'CoreId', 'coreId') ?? idx),
      numaNode: Number(pickField(p, 'NumaNode', 'numaNode') ?? 0),
      coreType: String(pickField(p, 'CoreType', 'coreType') || 'Unknown')
    }));

    const mappedCpuGroups = (Array.isArray(cpuGroupsRaw) ? cpuGroupsRaw : []).map((grp) => ({
      groupId: String(pickField(grp, 'GroupId', 'groupId') || ''),
      revision: String(pickField(grp, 'Revision', 'revision') || ''),
      logicalProcessors: pickField(grp, 'LogicalProcessors', 'logicalProcessors') || [],
      cpuCap: pickField(grp, 'CpuCap', 'cpuCap'),
      priority: pickField(grp, 'Priority', 'priority'),
      idleProcessorReserve: pickField(grp, 'IdleProcessorReserve', 'idleProcessorReserve'),
      relativeWeight: pickField(grp, 'RelativeWeight', 'relativeWeight'),
      members: pickField(grp, 'Members', 'members') || []
    }));

    const infoUrlHost = (() => {
      try {
        return new URL(adapterState.serverUrl).host;
      } catch {
        return 'HYPERV-HOST';
      }
    })();

    const cleanSysField = (raw) => {
      const s = String(raw ?? '').trim();
      return s && s.toUpperCase() !== 'N/A' ? s : '';
    };
    const resolvedCpuModel = cleanSysField(pickField(sysInfo, 'CpuModel', 'cpuModel'));
    const rawArch = cleanSysField(pickField(sysInfo, 'OSArchitecture', 'osArchitecture')) || adapterState.serverInfo?.osArchitecture || 'x64';
    const isArm64 = /arm64|aarch64/i.test(rawArch);
    const archNormalized = isArm64 ? 'arm64' : rawArch.toLowerCase();
    const numaNodeCount = mappedAffinityProcs.length > 0
      ? Math.max(1, new Set(mappedAffinityProcs.map((p) => p.numaNode)).size)
      : 1;

    const hostSys = {
      os: cleanSysField(pickField(sysInfo, 'Caption', 'caption')) || '--',
      arch: rawArch,
      archNormalized,
      isArm64,
      gpuPvOk: gpuPvSupported,
      gpuPvSupported,
      hostName: infoUrlHost,
      uptime: '--',
      cpu: resolvedCpuModel || 'CPU',
      cpuShort: (resolvedCpuModel || 'CPU').slice(0, 28),
      cores: physicalCores,
      threads: lpCount,
      baseClock: '--',
      curClock: '--',
      numaNodes: numaNodeCount,
      totalMiB: totalMiB > 0 ? totalMiB : null,
      availableMiB: totalMiB > 0 ? availMiB : null,
      memoryGb: Number(totalGb.toFixed(1)),
      usedMemoryGb: Number(usedGb.toFixed(1)),
      cpuPct: adapterState.liveHostSnapshot?.sys?.cpuPct || 0,
      cpuHistory: adapterState.liveHostSnapshot?.sys?.cpuHistory || [],
      coreHistories: adapterState.liveHostSnapshot?.sys?.coreHistories || Array.from({ length: lpCount }, () => []),
      memHistory: adapterState.liveHostSnapshot?.sys?.memHistory || (totalMiB > 0 ? [memPct] : []),
      memPct,
      memNote: pickField(sysInfo, 'MemCap', 'memCap') || tf('物理内存 {0} GB', totalGb.toFixed(1)),
      memSpec: String(memSpec || '').trim(),
      runningVmCount: adapterState.liveVms.filter((v) => v.running).length,
      totalVmCount: adapterState.liveVms.length,
      vmAllocatedRamGb: Number(adapterState.liveVms.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1)),
      vmAllocatedVcpu: adapterState.liveVms.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0)
    };

    const policy = {
      schedulerType,
      configuredScheduler,
      runningScheduler,
      numaSpanning: toNullableBool(numaSpanning),
      defaultVmPath: String(pickField(hostSettings, 'DefaultVirtualMachinePath', 'defaultVirtualMachinePath') || ''),
      defaultVhdPath: String(pickField(hostSettings, 'DefaultVirtualHardDiskPath', 'defaultVirtualHardDiskPath') || ''),
      enhancedSession: toNullableBool(pickField(hostSettings, 'EnhancedSessionModeEnabled', 'enhancedSessionModeEnabled')),
      volumeAutoMount: toNullableBool(autoMount),
      macMin: formatDashedMac(pickField(hostSettings, 'MinimumMacAddress', 'minimumMacAddress')) || '',
      macMax: formatDashedMac(pickField(hostSettings, 'MaximumMacAddress', 'maximumMacAddress')) || '',
      pciePolicyUnlocked: toNullableBool(pciePolicyRelaxed),
      serverProductTypeSpoof: toNullableBool(serverProduct),
      nativeNvme,
      nativeNvmeSupported,
      openHclFirmware: toNullableBool(openHcl),
      pendingProductSwitch,
      canApplyProductSwitch,
      productSwitchReadError
    };

    const snapshot = {
      sys: hostSys,
      hyperVServiceState: hvServiceState,
      hyperVDiagnostics: hvResolved.diagnostics,
      hyperVEnabled: hvReady || hvInstalled === true,
      cpuVirtOk: toNullableBool(virtEnabled),
      gpuPvOk: gpuPvSupported,
      gpuPvSupported,
      iommuOk: toNullableBool(iommuEnabled),
      isWindowsServer: toNullableBool(serverProduct),
      runningScheduler,
      configuredScheduler,
      nativeNvmeSupported,
      pendingProductSwitch,
      canApplyProductSwitch,
      productSwitchReadError,
      policy,
      saved: {
        scheduler: schedulerType || '',
        schedulerType,
        configuredScheduler,
        runningScheduler,
        numaSpanning: policy.numaSpanning,
        defaultVmPath: policy.defaultVmPath,
        defaultVhdPath: policy.defaultVhdPath,
        enhancedSession: policy.enhancedSession,
        volumeAutoMount: policy.volumeAutoMount,
        macMin: policy.macMin,
        macMax: policy.macMax,
        pciePolicyUnlocked: policy.pciePolicyUnlocked,
        serverProductTypeSpoof: policy.serverProductTypeSpoof,
        nativeNvme: policy.nativeNvme,
        nativeNvmeSupported: policy.nativeNvmeSupported,
        openHclFirmware: policy.openHclFirmware,
        pendingProductSwitch,
        canApplyProductSwitch,
        productSwitchReadError
      },
      ...mapNetworkInventory(netInfoTuple),
      gpus: mappedGpus,
      disks: mappedDisks,
      opticalDrives: mappedOpticalDrives,
      pcieDevices: mappedPcieDevices,
      vmGroups: mappedVmGroups,
      affinityProcs: mappedAffinityProcs,
      cpuGroups: mappedCpuGroups,
      liveVms: adapterState.liveVms
    };

    adapterState.liveVms.forEach((vm) => {
      (vm.adapters || []).forEach((a) => {
        if (a.isConnected && a.switchId) {
          const sw = snapshot.switches.find((s) => s.id === a.switchId);
          a.switchMode = sw?.mode || 'Unknown';
          a.switchType = mapSwitchTypeLabel(a.switchMode);
        }
      });
    });
    updateVmDiskOwnership(adapterState.liveVms, mappedDisks);

    networkPollGeneration++;
    replaceScopeHandles('hostSnapshot', {
      gpusRaw,
      disksRaw,
      netValue: netInfoTuple?.value,
      pcieInfoRes,
      pendingSwitchReply: pendingSwitchRes?.rawReply
    });
    replaceScopeHandles('hostNetwork', null);
    adapterState.liveHostSnapshot = snapshot;
    hooks.onHostUpdated?.(snapshot);
    return snapshot;
  }

  function applyTelemetryPacket(msg) {
    if (!msg || msg.type !== 'telemetry' || adapterState.mode !== 'live') return;

    if (msg.host && adapterState.liveHostSnapshot) {
      const h = msg.host;
      const snap = adapterState.liveHostSnapshot;
      const sys = snap.sys;

      if (Array.isArray(h.cpu) && h.cpu.length > 0) {
        let sum = 0;
        let validCount = 0;
        const nextCores = Array.isArray(sys.coreHistories) ? [...sys.coreHistories] : [];
        h.cpu.forEach((c, idx) => {
          const coreIdx = typeof c.coreId === 'number' ? c.coreId : idx;
          const usage = typeof c.usage === 'number' ? c.usage : null;
          if (usage !== null) {
            sum += usage;
            validCount++;
            nextCores[coreIdx] = pushSeries(nextCores[coreIdx], Math.round(usage));
          }
        });
        if (validCount > 0) {
          const avg = Math.round(sum / validCount);
          sys.cpuPct = avg;
          sys.cpuHistory = pushSeries(sys.cpuHistory, avg);
          sys.coreHistories = nextCores;
          sys.threads = Math.max(sys.threads || 1, h.cpu.length);
        }
      }

      if (h.memory && typeof h.memory.totalMiB === 'number' && h.memory.totalMiB > 0) {
        const totalGb = h.memory.totalMiB / 1024;
        const usedGb = Math.max(0, (h.memory.totalMiB - (h.memory.availableMiB || 0)) / 1024);
        const pct = Math.round((usedGb / totalGb) * 100);
        sys.memoryGb = Number(totalGb.toFixed(1));
        sys.usedMemoryGb = Number(usedGb.toFixed(1));
        sys.memPct = pct;
        sys.memHistory = pushSeries(sys.memHistory, pct);
      }

      if (h.gpu && typeof h.gpu === 'object' && !h.gpu.issue) {
        const gpuEntries = Object.entries(h.gpu);
        snap.gpus.forEach((gpu) => {
          const normGpuId = normalizeGpuDeviceId(gpu.instanceId || gpu.id);
          const reading =
            h.gpu[gpu.id] ||
            gpuEntries.find(([k]) => k.toLowerCase() === String(gpu.id || '').toLowerCase())?.[1] ||
            (normGpuId ? gpuEntries.find(([k]) => normalizeGpuDeviceId(k) === normGpuId)?.[1] : null);
          if (reading && !reading.issue) {
            const isNpu = gpu.deviceKind === 'npu';
            const pCompute = toNullablePercent(pickField(reading, 'pctCompute', 'PctCompute'));
            const p3d = isNpu ? pCompute : toNullablePercent(pickField(reading, 'pct3D', 'Pct3D'));
            const pCopy = isNpu ? null : toNullablePercent(pickField(reading, 'pctCopy', 'PctCopy'));
            const pEnc = isNpu ? null : toNullablePercent(pickField(reading, 'pctEnc', 'PctEnc'));
            const pDec = isNpu ? null : toNullablePercent(pickField(reading, 'pctDec', 'PctDec'));
            gpu.engines = {
              d3: p3d,
              copy: pCopy,
              enc: pEnc,
              dec: pDec,
              compute: pCompute
            };
            const validPcts = (isNpu ? [pCompute] : [p3d, pCopy, pEnc, pDec]).filter((v) => v !== null);
            gpu.pct = validPcts.length > 0 ? Math.max(...validPcts) : null;
            if (p3d !== null) gpu.pts3d = pushSeries(gpu.pts3d, p3d);
            if (pCopy !== null) gpu.ptsCopy = pushSeries(gpu.ptsCopy, pCopy);
            if (pEnc !== null) gpu.ptsEnc = pushSeries(gpu.ptsEnc, pEnc);
            if (pDec !== null) gpu.ptsDec = pushSeries(gpu.ptsDec, pDec);
            if (pCompute !== null) gpu.ptsCompute = pushSeries(gpu.ptsCompute, pCompute);

            const dedUsedRaw = toNullableNumber(pickField(reading, 'dedicatedMemoryUsedBytes', 'DedicatedMemoryUsedBytes'));
            const localUsedRaw = toNullableNumber(pickField(reading, 'localMemoryUsedBytes', 'LocalMemoryUsedBytes'));
            const sharedUsedRaw = toNullableNumber(pickField(reading, 'sharedMemoryUsedBytes', 'SharedMemoryUsedBytes'));
            const committedRaw = toNullableNumber(pickField(reading, 'committedMemoryBytes', 'CommittedMemoryBytes'));
            const dedUsedBytes = dedUsedRaw != null && dedUsedRaw >= 0 ? dedUsedRaw : null;
            const localUsedBytes = localUsedRaw != null && localUsedRaw >= 0 ? localUsedRaw : null;
            const sharedUsedBytes = sharedUsedRaw != null && sharedUsedRaw >= 0 ? sharedUsedRaw : null;
            const committedBytes = committedRaw != null && committedRaw >= 0 ? committedRaw : null;
            const effectiveDedBytes = isNpu ? null : (dedUsedBytes ?? localUsedBytes);
            const effectiveSharedBytes = sharedUsedBytes ?? committedBytes;

            gpu.dedicatedMemoryUsedBytes = dedUsedBytes;
            gpu.localMemoryUsedBytes = localUsedBytes;
            gpu.sharedMemoryUsedBytes = sharedUsedBytes;
            gpu.committedMemoryBytes = committedBytes;
            gpu.dedicatedUsedGb = effectiveDedBytes != null ? effectiveDedBytes / BYTES_PER_GIB : null;
            gpu.sharedUsedGb = effectiveSharedBytes != null ? effectiveSharedBytes / BYTES_PER_GIB : null;
            gpu.sharedVramUsedGb = gpu.sharedUsedGb;
            gpu.vramUsedGb = gpu.isUma || isNpu ? gpu.sharedUsedGb : gpu.dedicatedUsedGb;
            gpu.vramGb = gpu.vramUsedGb;
          }
        });
      }

      if (h.disk && typeof h.disk === 'object' && !h.disk.issue) {
        snap.disks.forEach((disk) => {
          const reading = h.disk[String(disk.number)] ?? h.disk[disk.number];
          if (reading && !reading.issue) {
            const activeRaw = toNullableNumber(pickField(reading, 'activePercent', 'ActivePercent'));
            const readRaw = toNullableNumber(pickField(reading, 'readBytesPerSec', 'ReadBytesPerSec'));
            const writeRaw = toNullableNumber(pickField(reading, 'writeBytesPerSec', 'WriteBytesPerSec'));
            const pct = activeRaw != null ? Math.min(100, Math.max(0, Math.round(activeRaw))) : null;
            const readBps = readRaw != null && readRaw >= 0 ? readRaw : null;
            const writeBps = writeRaw != null && writeRaw >= 0 ? writeRaw : null;
            disk.hasIoSample = pct !== null || readBps !== null || writeBps !== null;
            disk.pct = pct;
            disk.readBytesPerSec = readBps;
            disk.writeBytesPerSec = writeBps;
            disk.readRate = readBps != null ? formatRateBytes(readBps) : '--';
            disk.writeRate = writeBps != null ? formatRateBytes(writeBps) : '--';
            if (pct !== null || readBps !== null) {
              disk.readPts = pushSeries(disk.readPts, Math.min(100, Math.round(pct ?? (readBps / (1024 * 1024)))));
            }
            if (writeBps !== null) {
              disk.writePts = pushSeries(disk.writePts, Math.min(100, Math.round(writeBps / (1024 * 1024))));
            }
          }
        });
      }

      if ('network' in h) {
        const entries = h.network || {};
        const byId = new Map(Object.entries(entries).map(([key, entry]) => [networkId(entry?.connectionId || key), entry]));
        const bySwitch = new Map(Object.entries(entries.switches || {}).map(([id, entry]) => [networkId(id), entry]));
        for (const nic of [...snap.nics, ...snap.switches.flatMap(sw => sw.hostPorts)]) {
          applyNetworkReading(nic, byId.get(nic.id)?.reading, msg.timestamp);
        }
        for (const sw of snap.switches) applyNetworkReading(sw, bySwitch.get(sw.id)?.reading, msg.timestamp);
      }

      if (h.hostThreads && Array.isArray(h.hostThreads.threads)) {
        snap.liveHostThreadReport = h.hostThreads;
      }

      sys.runningVmCount = adapterState.liveVms.filter((v) => v.running).length;
      sys.totalVmCount = adapterState.liveVms.length;
      hooks.onHostTelemetryTick?.(snap);
    }

    if (msg.vms && typeof msg.vms === 'object') {
      let changed = false;
      const isValidSample = (entry) =>
        entry &&
        typeof entry.value === 'number' &&
        Number.isFinite(entry.value) &&
        (entry.state === 'Available' || entry.state === 'Valid' || entry.state === 1 || entry.state == null);
      for (const [vmId, vmMetrics] of Object.entries(msg.vms)) {
        const vm = adapterState.liveVms.find((v) => v.id.toLowerCase() === vmId.toLowerCase());
        if (!vm || !vmMetrics || typeof vmMetrics !== 'object') continue;
        changed = true;
        const cpuVals = vmMetrics.cpu?.values || {};
        const cpuUsageObj = Object.values(cpuVals).find((x) => isValidSample(x));
        if (cpuUsageObj) {
          const pct = Number(Math.max(0, Math.min(100, cpuUsageObj.value)).toFixed(1));
          vm.telemetry.cpuPct = pct;
          vm.telemetry.cpuHistory = pushSeries(vm.telemetry.cpuHistory, pct);
        }
        const coreRows = vmMetrics.cpu?.collections?.Processors?.rows;
        if (Array.isArray(coreRows)) {
          vm.telemetry.perCorePct ||= {};
          vm.telemetry.perCoreHistories ||= {};
          coreRows.forEach((row, idx) => {
            const keyIdx = Number(String(row.key || '').split(':').pop());
            const coreIdx = Number.isFinite(keyIdx) ? keyIdx : idx;
            const cVal = Object.values(row.values || {}).find((x) => isValidSample(x));
            if (cVal) {
              const corePct = Number(Math.max(0, Math.min(100, cVal.value)).toFixed(1));
              vm.telemetry.perCorePct[coreIdx] = corePct;
              vm.telemetry.perCoreHistories[coreIdx] = pushSeries(
                vm.telemetry.perCoreHistories[coreIdx],
                corePct
              );
            }
          });
        }
        const memVals = vmMetrics.memory?.values || {};
        if (vmMetrics.memory && typeof vmMetrics.memory === 'object') {
          const assignedEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('assigned'));
          const demandEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('demand'));
          const availPctEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('availablepercent'));
          const guestAvailEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('guestavailable'));
          const pressureEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('pressure'));
          const smartPagingEntry = Object.entries(memVals).find(([k]) => k.toLowerCase().includes('smartpaging'));
          const assignedMiB = isValidSample(assignedEntry?.[1]) ? Number(assignedEntry[1].value) : null;
          const demandMiB = isValidSample(demandEntry?.[1]) ? Number(demandEntry[1].value) : null;
          const availPct = isValidSample(availPctEntry?.[1]) ? Number(availPctEntry[1].value) : null;
          const guestAvailMiB = isValidSample(guestAvailEntry?.[1]) ? Number(guestAvailEntry[1].value) : null;
          const pressurePct = isValidSample(pressureEntry?.[1]) ? Number(pressureEntry[1].value) : null;
          const smartPagingMiB = isValidSample(smartPagingEntry?.[1]) ? Number(smartPagingEntry[1].value) : null;

          if (assignedMiB !== null && assignedMiB > 0) {
            vm.assignedMemoryMiB = assignedMiB;
            vm.memoryGb = Number((assignedMiB / 1024).toFixed(2));
          }
          if (demandMiB !== null && demandMiB >= 0) {
            vm.demandMemoryMiB = demandMiB;
            vm.demandMemoryGb = Number((demandMiB / 1024).toFixed(2));
            vm.hasDemandSample = true;
          }
          vm.guestAvailableMiB = guestAvailMiB;
          vm.availableMemoryPercent = availPct;
          // Preserve null when pressure telemetry is absent; never substitute memPct.
          vm.pressurePct = pressurePct !== null && Number.isFinite(pressurePct) ? Math.round(pressurePct) : null;
          vm.smartPagingMiB = smartPagingMiB !== null && Number.isFinite(smartPagingMiB)
            ? Math.max(0, Math.round(smartPagingMiB))
            : null;

          let nextMemPct = null;
          if (availPct !== null && vm.memoryGb > 0) {
            nextMemPct = Math.min(100, Math.max(0, Math.round(100 - availPct)));
            vm.usedMemoryGb = Number(((vm.memoryGb * nextMemPct) / 100).toFixed(2));
          } else if (guestAvailMiB !== null && vm.memoryGb > 0) {
            const usedGiB = Math.max(0, Math.min(vm.memoryGb, vm.memoryGb - guestAvailMiB / 1024));
            vm.usedMemoryGb = Number(usedGiB.toFixed(2));
            nextMemPct = Math.min(100, Math.max(0, Math.round((usedGiB / vm.memoryGb) * 100)));
          } else if (demandMiB !== null && vm.memoryGb > 0) {
            const clampedGiB = Math.max(0, Math.min(vm.memoryGb, demandMiB / 1024));
            vm.usedMemoryGb = Number(clampedGiB.toFixed(2));
            nextMemPct = Math.min(100, Math.max(0, Math.round((clampedGiB / vm.memoryGb) * 100)));
          }
          if (nextMemPct !== null) {
            vm.hasMemorySample = true;
            vm.telemetry.memPct = nextMemPct;
            vm.telemetry.memHistory = pushSeries(vm.telemetry.memHistory, nextMemPct);
          }
        }

        const diskRows = vmMetrics.disk?.collections?.Storage?.rows;
        if (Array.isArray(diskRows) && Array.isArray(vm.disks) && vm.disks.length > 0) {
          diskRows.forEach((row, idx) => {
            const rVals = row.values || {};
            const readEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('readbytes'))?.[1];
            const writeEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('writebytes'))?.[1];
            const fileSizeEntry = Object.entries(rVals).find(([k]) => k.toLowerCase().includes('filesizebytes'))?.[1];
            const keyParts = String(row.key || '').split('\\');
            const locCandidate = keyParts.length >= 4 ? Number(keyParts[keyParts.length - 2]) : NaN;
            const targetDisk =
              vm.disks.find((d) => Number.isFinite(locCandidate) && d.controllerLocation === locCandidate) || vm.disks[idx];
            if (targetDisk) {
              if (isValidSample(fileSizeEntry) && fileSizeEntry.value != null) {
                const nextBytes = Number(fileSizeEntry.value);
                if (Number.isFinite(nextBytes) && nextBytes >= 0) {
                  const formatted = formatBytesCompact(nextBytes);
                  const formattedBinary = formatBytesBinary(nextBytes);
                  targetDisk.fileSizeBytes = nextBytes;
                  targetDisk.currentSizeBytes = nextBytes;
                  targetDisk.fileSizeText = formatted;
                  targetDisk.sizeText = formatted;
                  targetDisk.sizeTextBinary = formattedBinary;
                  if (targetDisk.capacityBytes != null && targetDisk.capacityBytes > 0) {
                    targetDisk.ratio = Math.max(0, Math.min(1, nextBytes / targetDisk.capacityBytes));
                  }
                  const matchedStorageItem = (vm.storageItems || []).find((si) => si.id === targetDisk.key);
                  if (matchedStorageItem) {
                    matchedStorageItem.fileSizeBytes = nextBytes;
                    matchedStorageItem.currentSizeBytes = nextBytes;
                    matchedStorageItem.sizeText = formatted;
                    matchedStorageItem.sizeTextBinary = formattedBinary;
                  }
                }
              }
              const hasRead = isValidSample(readEntry) && Number(readEntry.value) >= 0;
              const hasWrite = isValidSample(writeEntry) && Number(writeEntry.value) >= 0;
              if (hasRead) {
                const readBps = Number(readEntry.value);
                targetDisk.hasIoSample = true;
                targetDisk.readBytesPerSec = readBps;
                targetDisk.readRate = formatRateBytes(readBps);
                targetDisk.readPts = pushSeries(targetDisk.readPts, Math.min(100, Number((readBps / (512 * 1024)).toFixed(1))));
                if (targetDisk.physicalInfo) {
                  targetDisk.physicalInfo.hasIoSample = true;
                  targetDisk.physicalInfo.readBytesPerSec = readBps;
                  targetDisk.physicalInfo.readRate = targetDisk.readRate;
                }
              }
              if (hasWrite) {
                const writeBps = Number(writeEntry.value);
                targetDisk.hasIoSample = true;
                targetDisk.writeBytesPerSec = writeBps;
                targetDisk.writeRate = formatRateBytes(writeBps);
                targetDisk.writePts = pushSeries(targetDisk.writePts, Math.min(100, Number((writeBps / (512 * 1024)).toFixed(1))));
                if (targetDisk.physicalInfo) {
                  targetDisk.physicalInfo.hasIoSample = true;
                  targetDisk.physicalInfo.writeBytesPerSec = writeBps;
                  targetDisk.physicalInfo.writeRate = targetDisk.writeRate;
                }
              }
            }
          });
        }

        const netRows = vmMetrics.network?.collections?.NetworkAdapters?.rows;
        if (Array.isArray(netRows) && Array.isArray(vm.adapters)) {
          netRows.forEach((row) => {
            const nVals = row.values || {};
            const sendEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('sendbytes'))?.[1];
            const recvEntry = Object.entries(nVals).find(([k]) => k.toLowerCase().includes('receivebytes'))?.[1];
            const macVal = String(Object.entries(nVals).find(([k]) => k.toLowerCase().includes('macaddress'))?.[1]?.value || '');
            const reportedId = Object.entries(nVals).find(([k]) => k.toLowerCase().endsWith('deviceid'))?.[1]?.value;
            const deviceId = networkId(reportedId || row.key);
            const matchingMac = vm.adapters.filter(a => macVal && a.mac.replace(/[^a-f0-9]/gi, '').toLowerCase() === macVal.replace(/[^a-f0-9]/gi, '').toLowerCase());
            const adapter = vm.adapters.find(a => a.deviceId === deviceId) || (!reportedId && matchingMac.length === 1 ? matchingMac[0] : null);
            if (adapter) {
              const sendVal = isValidSample(sendEntry) && Number(sendEntry.value) >= 0 ? Number(sendEntry.value) : null;
              const recvVal = isValidSample(recvEntry) && Number(recvEntry.value) >= 0 ? Number(recvEntry.value) : null;
              adapter.sendBytesPerSecond = sendVal;
              adapter.receiveBytesPerSecond = recvVal;
              adapter.hasNetworkSpeedSample = sendVal !== null || recvVal !== null;
              adapter.sendRate = adapter.txRate = sendVal == null ? '--' : formatRateBytes(sendVal);
              adapter.recvRate = adapter.rxRate = recvVal == null ? '--' : formatRateBytes(recvVal);
              adapter.sendPts = appendNetworkPoint(adapter.sendPts, sendVal == null ? null : sendVal / 1048576);
              adapter.recvPts = appendNetworkPoint(adapter.recvPts, recvVal == null ? null : recvVal / 1048576);
              adapter.sendBytesPts = appendNetworkPoint(adapter.sendBytesPts, sendVal);
              adapter.recvBytesPts = appendNetworkPoint(adapter.recvBytesPts, recvVal);
              if (typeof row.observedIPv4 === 'string' && row.observedIPv4) {
                adapter.ipv4 = [...new Set([row.observedIPv4, ...ipList(adapter.ipv4)])];
                if (!adapter.ips.includes(row.observedIPv4)) adapter.ips = [row.observedIPv4, ...adapter.ips];
                vm.ipWhenRunning = row.observedIPv4;
              }
            }
          });
        }

        const netIp = vmMetrics.network?.observedIPv4;
        if (typeof netIp === 'string' && netIp) {
          vm.ipWhenRunning = netIp;
        }
        const isValidBoolSample = (entry) =>
          entry &&
          typeof entry.value === 'boolean' &&
          (entry.state === 'Available' || entry.state === 'Valid' || entry.state === 1 || entry.state == null);
        const applyGpuCardMemory = (card, dedB, sharedB, localB, committedB) => {
          const isNpu = card.deviceKind === 'npu';
          card.dedicatedMemoryUsedBytes = isNpu ? null : dedB;
          card.sharedMemoryUsedBytes = sharedB;
          card.localMemoryUsedBytes = isNpu ? null : localB;
          card.committedMemoryBytes = committedB;
          const effectiveUsed = isNpu || card.isUma
            ? (sharedB ?? committedB)
            : (dedB ?? localB);
          card.memoryUsedBytes = effectiveUsed;
          card.vramUsedGb = effectiveUsed != null ? effectiveUsed / BYTES_PER_GIB : null;
          card.memoryUsedText = effectiveUsed != null ? formatBytesCompact(effectiveUsed) : '';
        };
        const gpuVals = vmMetrics.gpu?.values || {};
        const findVal = (vals, needle) =>
          Object.entries(vals).find(([k]) => k.toLowerCase() === `gpuperformance.${needle}`)?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().endsWith(`.${needle}`))?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().endsWith(needle))?.[1] ||
          Object.entries(vals).find(([k]) => k.toLowerCase().includes(needle))?.[1];
        const g3dEntry = findVal(gpuVals, 'gpu3d');
        const gCopyEntry = findVal(gpuVals, 'gpucopy');
        const gEncEntry = findVal(gpuVals, 'gpuencode');
        const gDecEntry = findVal(gpuVals, 'gpudecode');
        const gCompEntry = findVal(gpuVals, 'gpucompute');
        const gBoundEntry = findVal(gpuVals, 'hasgpuengineinstance');
        const gDedEntry = findVal(gpuVals, 'dedicatedmemoryusedbytes');
        const gSharedEntry = findVal(gpuVals, 'sharedmemoryusedbytes');
        const gLocalEntry = findVal(gpuVals, 'localmemoryusedbytes');
        const gCommittedEntry = findVal(gpuVals, 'committedmemorybytes');
        const gDedMemEntry = gDedEntry;
        const gSharedMemEntry = gSharedEntry;

        if (isValidBoolSample(gBoundEntry)) vm.telemetry.gpuHasEngineInstance = gBoundEntry.value;
        if (isValidSample(gDedEntry)) vm.telemetry.gpuDedicatedMemoryUsedBytes = Math.max(0, Number(gDedEntry.value));
        if (isValidSample(gSharedEntry)) vm.telemetry.gpuSharedMemoryUsedBytes = Math.max(0, Number(gSharedEntry.value));
        if (isValidSample(gLocalEntry)) vm.telemetry.gpuLocalMemoryUsedBytes = Math.max(0, Number(gLocalEntry.value));
        if (isValidSample(gCommittedEntry)) vm.telemetry.gpuCommittedMemoryBytes = Math.max(0, Number(gCommittedEntry.value));
        if (isValidSample(g3dEntry) || isValidSample(gCopyEntry) || isValidSample(gEncEntry) || isValidSample(gDecEntry) || isValidSample(gCompEntry)) {
          const readPct = (entry) => (isValidSample(entry) ? Number(Math.max(0, Math.min(100, entry.value)).toFixed(1)) : null);
          const g3d = readPct(g3dEntry);
          const gCopy = readPct(gCopyEntry);
          const gEnc = readPct(gEncEntry);
          const gDec = readPct(gDecEntry);
          const gComp = readPct(gCompEntry);
          if (g3d !== null) {
            vm.telemetry.gpu3dPct = g3d;
            vm.telemetry.gpu3dHistory = pushSeries(vm.telemetry.gpu3dHistory, g3d);
            vm.telemetry.gpuHistory = vm.telemetry.gpu3dHistory;
          }
          if (gCopy !== null) {
            vm.telemetry.gpuCopyPct = gCopy;
            vm.telemetry.gpuCopyHistory = pushSeries(vm.telemetry.gpuCopyHistory, gCopy);
          }
          if (gEnc !== null) {
            vm.telemetry.gpuEncPct = gEnc;
            vm.telemetry.gpuEncHistory = pushSeries(vm.telemetry.gpuEncHistory, gEnc);
          }
          if (gDec !== null) {
            vm.telemetry.gpuDecPct = gDec;
            vm.telemetry.gpuDecHistory = pushSeries(vm.telemetry.gpuDecHistory, gDec);
          }
          if (gComp !== null) {
            vm.telemetry.gpuComputePct = gComp;
            vm.telemetry.gpuComputeHistory = pushSeries(vm.telemetry.gpuComputeHistory, gComp);
          }
        }

        const gpuAssignRows = vmMetrics.gpu?.collections?.GpuAssignments?.rows;
        if (Array.isArray(gpuAssignRows) && Array.isArray(vm.gpus) && vm.gpus.length > 0) {
          gpuAssignRows.forEach((row) => {
            const rv = row.values || {};
            const rowKey = String(row.key || '').trim();
            const normKey = normalizeGpuDeviceId(rowKey);
            const card = vm.gpus.find((g) =>
              (g.key && rowKey && g.key.toLowerCase() === rowKey.toLowerCase()) ||
              (g.id && rowKey && g.id.toLowerCase() === rowKey.toLowerCase()) ||
              (normKey && normalizeGpuDeviceId(g.instanceId) === normKey)
            );
            if (!card) return;
            const isNpu = card.deviceKind === 'npu';
            const r3d = findVal(rv, 'adaptergpu3d');
            const rCopy = findVal(rv, 'adaptergpucopy');
            const rEnc = findVal(rv, 'adaptergpuencode');
            const rDec = findVal(rv, 'adaptergpudecode');
            const rComp = findVal(rv, 'adaptergpucompute');
            const rBound = findVal(rv, 'adapterhasengineinstance');
            const rDed = findVal(rv, 'adapterdedicatedmemoryusedbytes');
            const rShared = findVal(rv, 'adaptersharedmemoryusedbytes');
            const rLocal = findVal(rv, 'adapterlocalmemoryusedbytes');
            const rComm = findVal(rv, 'adaptercommittedmemorybytes');
            if (isValidBoolSample(rBound)) card.engineBound = rBound.value;
            const clamp1 = (entry) => (isValidSample(entry) ? Number(Math.max(0, Math.min(100, entry.value)).toFixed(1)) : null);
            const pComp = clamp1(rComp);
            const p3d = isNpu ? pComp : clamp1(r3d);
            const pCopy = isNpu ? null : clamp1(rCopy);
            const pEnc = isNpu ? null : clamp1(rEnc);
            const pDec = isNpu ? null : clamp1(rDec);
            if (p3d !== null) { card.pct3d = p3d; card.pts3d = pushSeries(card.pts3d, p3d); }
            if (pCopy !== null) { card.pctCopy = pCopy; card.ptsCopy = pushSeries(card.ptsCopy, pCopy); }
            if (pEnc !== null) { card.pctEnc = pEnc; card.ptsEnc = pushSeries(card.ptsEnc, pEnc); }
            if (pDec !== null) { card.pctDec = pDec; card.ptsDec = pushSeries(card.ptsDec, pDec); }
            if (pComp !== null) { card.pctCompute = pComp; card.ptsCompute = pushSeries(card.ptsCompute, pComp); }
            const vals = (isNpu ? [card.pctCompute] : [card.pct3d, card.pctCopy, card.pctEnc, card.pctDec]).filter((v) => v !== null);
            card.pct = vals.length > 0 ? Math.max(...vals) : null;
            const dedB = isValidSample(rDed) ? Math.max(0, Number(rDed.value)) : card.dedicatedMemoryUsedBytes;
            const sharedB = isValidSample(rShared) ? Math.max(0, Number(rShared.value)) : card.sharedMemoryUsedBytes;
            const localB = isValidSample(rLocal) ? Math.max(0, Number(rLocal.value)) : card.localMemoryUsedBytes;
            const commB = isValidSample(rComm) ? Math.max(0, Number(rComm.value)) : card.committedMemoryBytes;
            if (isValidSample(rDed) || isValidSample(rShared) || isValidSample(rLocal) || isValidSample(rComm)) {
              applyGpuCardMemory(card, dedB, sharedB, localB, commB);
            }
          });
        } else if (Array.isArray(vm.gpus) && vm.gpus.length === 1) {
          // Single-card fallback when Server telemetry only sends VM-level aggregate counters.
          const card = vm.gpus[0];
          const isNpu = card.deviceKind === 'npu';
          if (vm.telemetry.gpuHasEngineInstance !== null) card.engineBound = vm.telemetry.gpuHasEngineInstance;
          if (isNpu && vm.telemetry.gpuComputePct !== null) {
            card.pctCompute = vm.telemetry.gpuComputePct;
            card.pct3d = vm.telemetry.gpuComputePct;
            card.ptsCompute = vm.telemetry.gpuComputeHistory;
            card.pts3d = vm.telemetry.gpuComputeHistory;
            card.pct = vm.telemetry.gpuComputePct;
          } else if (!isNpu) {
            card.pct3d = vm.telemetry.gpu3dPct;
            card.pctCopy = vm.telemetry.gpuCopyPct;
            card.pctEnc = vm.telemetry.gpuEncPct;
            card.pctDec = vm.telemetry.gpuDecPct;
            card.pctCompute = vm.telemetry.gpuComputePct;
            card.pts3d = vm.telemetry.gpu3dHistory;
            card.ptsCopy = vm.telemetry.gpuCopyHistory;
            card.ptsEnc = vm.telemetry.gpuEncHistory;
            card.ptsDec = vm.telemetry.gpuDecHistory;
            card.ptsCompute = vm.telemetry.gpuComputeHistory;
            const vals = [card.pct3d, card.pctCopy, card.pctEnc, card.pctDec].filter((v) => v !== null);
            card.pct = vals.length > 0 ? Math.max(...vals) : null;
          }
          if (
            vm.telemetry.gpuDedicatedMemoryUsedBytes !== null ||
            vm.telemetry.gpuSharedMemoryUsedBytes !== null ||
            vm.telemetry.gpuLocalMemoryUsedBytes !== null ||
            vm.telemetry.gpuCommittedMemoryBytes !== null
          ) {
            applyGpuCardMemory(
              card,
              vm.telemetry.gpuDedicatedMemoryUsedBytes,
              vm.telemetry.gpuSharedMemoryUsedBytes,
              vm.telemetry.gpuLocalMemoryUsedBytes,
              vm.telemetry.gpuCommittedMemoryBytes
            );
          }
        }
        if (isValidSample(gDedMemEntry)) {
          vm.telemetry.gpuDedicatedUsedGb = Number((Math.max(0, Number(gDedMemEntry.value)) / 1073741824).toFixed(2));
        }
        if (isValidSample(gSharedMemEntry)) {
          vm.telemetry.gpuSharedUsedGb = Number((Math.max(0, Number(gSharedMemEntry.value)) / 1073741824).toFixed(2));
        }
        const gpuAdapterRows =
          vmMetrics.gpu?.collections?.GpuAssignments?.rows ||
          vmMetrics.gpu?.collections?.gpuAssignments?.rows ||
          null;
        if (Array.isArray(gpuAdapterRows)) {
          const byDevice = {};
          const normKey = (raw) => {
            let s = String(raw || '').trim().toUpperCase();
            if (s.startsWith('\\\\?\\')) s = s.slice(4);
            const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
            if (brace >= 0) s = s.slice(0, brace);
            return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
          };
          for (const row of gpuAdapterRows) {
            const rv = row?.values || {};
            const hostDevEntry = rv['Gpu.HostDeviceInstanceId'] || Object.entries(rv).find(([k]) => k.toLowerCase().endsWith('hostdeviceinstanceid'))?.[1];
            const devKey = normKey(hostDevEntry?.value);
            if (!devKey) continue;
            const r3d = rv['GpuPerformance.AdapterGpu3d'];
            const rCopy = rv['GpuPerformance.AdapterGpuCopy'];
            const rEnc = rv['GpuPerformance.AdapterGpuEncode'];
            const rDec = rv['GpuPerformance.AdapterGpuDecode'];
            const rComp = rv['GpuPerformance.AdapterGpuCompute'];
            const rDed = rv['GpuPerformance.AdapterDedicatedMemoryUsedBytes'];
            const rShared = rv['GpuPerformance.AdapterSharedMemoryUsedBytes'];
            const prev = byDevice[devKey] || { d3: 0, copy: 0, enc: 0, dec: 0, compute: 0, dedicatedGb: null, sharedGb: null };
            if (isValidSample(r3d)) prev.d3 = Math.min(100, prev.d3 + Math.round(Math.max(0, Number(r3d.value))));
            if (isValidSample(rCopy)) prev.copy = Math.min(100, prev.copy + Math.round(Math.max(0, Number(rCopy.value))));
            if (isValidSample(rEnc)) prev.enc = Math.min(100, prev.enc + Math.round(Math.max(0, Number(rEnc.value))));
            if (isValidSample(rDec)) prev.dec = Math.min(100, prev.dec + Math.round(Math.max(0, Number(rDec.value))));
            if (isValidSample(rComp)) prev.compute = Math.min(100, prev.compute + Math.round(Math.max(0, Number(rComp.value))));
            if (isValidSample(rDed)) prev.dedicatedGb = Number(((prev.dedicatedGb || 0) + Math.max(0, Number(rDed.value)) / 1073741824).toFixed(2));
            if (isValidSample(rShared)) prev.sharedGb = Number(((prev.sharedGb || 0) + Math.max(0, Number(rShared.value)) / 1073741824).toFixed(2));
            byDevice[devKey] = prev;
          }
          vm.telemetry.gpuByDevice = byDevice;
        }
      }
      if (changed) hooks.onVmTelemetryTick?.(adapterState.liveVms);
    }
  }

  async function syncTelemetrySubscription({ host = false, vmIds = [] } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) {
      desiredTelemetryArgs = null;
      telemetryPausedByVisibility = false;
      closeTelemetrySocket();
      return;
    }

    const wantHost = Boolean(host) && hasToolset('host');
    const cleanVmIds = hasToolset('vm')
      ? Array.from(new Set(vmIds.map((x) => String(x || '').trim()).filter((x) => /^[0-9a-f-]{36}$/i.test(x)))).slice(0, 256)
      : [];

    if (!wantHost && cleanVmIds.length === 0) {
      desiredTelemetryArgs = null;
      telemetryPausedByVisibility = false;
      closeTelemetrySocket();
      return;
    }

    desiredTelemetryArgs = { host: wantHost, vmIds: cleanVmIds };
    if (typeof document !== 'undefined' && document.hidden) {
      telemetryPausedByVisibility = true;
      closeTelemetrySocket();
      return;
    }
    telemetryPausedByVisibility = false;

    const metrics = wantHost
      ? ['cpu', 'memory', 'disk', 'network', 'gpu', 'hostThreads']
      : ['cpu', 'memory', 'disk', 'network', 'gpu'];
    const subMsg = { type: 'subscribe', host: wantHost, vmIds: cleanVmIds, metrics, intervalMs: 1000 };
    const nextKey = JSON.stringify(subMsg);

    if (adapterState.telemetrySocket && adapterState.telemetrySocket.readyState === 1) {
      if (adapterState.telemetryKey === nextKey) return;
      adapterState.telemetryKey = nextKey;
      adapterState.telemetrySocket.send(nextKey);
      return;
    }

    closeTelemetrySocket();
    const gen = ++telemetryGeneration;
    try {
      const sock = await client.openWebSocket('telemetry');
      if (gen !== telemetryGeneration || adapterState.mode !== 'live' || !client.isConnected) {
        try { sock.close(); } catch {}
        return;
      }
      adapterState.telemetrySocket = sock;
      adapterState.telemetryKey = nextKey;
      sock.addEventListener('open', () => {
        if (adapterState.telemetrySocket === sock && adapterState.mode === 'live' && sock.readyState === 1) {
          sock.send(nextKey);
        }
      });
      sock.addEventListener('message', (ev) => {
        if (adapterState.telemetrySocket !== sock || typeof ev.data !== 'string') return;
        try {
          applyTelemetryPacket(JSON.parse(ev.data));
        } catch {}
      });
      sock.addEventListener('close', () => {
        if (adapterState.telemetrySocket === sock) {
          adapterState.telemetrySocket = null;
          adapterState.telemetryKey = '';
          if (adapterState.mode === 'live' && client.isConnected && !(typeof document !== 'undefined' && document.hidden)) {
            adapterState.telemetryRetryTimer = setTimeout(() => {
              syncTelemetrySubscription({ host: wantHost, vmIds: cleanVmIds }).catch(() => {});
            }, 3000);
          } else if (adapterState.mode === 'live' && client.isConnected && typeof document !== 'undefined' && document.hidden) {
            telemetryPausedByVisibility = true;
          }
        }
      });
    } catch {}
  }

  function stopLivePolling() {
    if (livePollTimer) {
      clearInterval(livePollTimer);
      livePollTimer = null;
    }
  }

  function runPollTick({ forceSlow = false } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) {
      stopLivePolling();
      return;
    }
    const ctx = hooks.getSyncContext?.() || {};
    void refreshVmList();
    const isHostNetView =
      !ctx.navTarget ||
      (ctx.navTarget === 'host' &&
        (!ctx.hostActiveTab || (ctx.hostActiveTab === 'overview' && (!ctx.hostOverviewResource || ctx.hostOverviewResource === 'net'))));
    if (isHostNetView) {
      pollNetworkInventory();
    }
    const now = Date.now();
    if (forceSlow || lastSlowPollAt === 0 || now - lastSlowPollAt >= SLOW_POLL_MS) {
      lastSlowPollAt = now;
      if (hasToolset('host') && !inflightSlowHostPoll) {
        inflightSlowHostPoll = refreshHostSnapshot()
          .catch(() => null)
          .finally(() => {
            inflightSlowHostPoll = null;
          });
      }
      if (ctx.navTarget === 'vm' && ctx.selectedVmId && !ctx.skipDetailPoll) {
        void loadVmDetails(ctx.selectedVmId, true).catch(() => {});
      }
    }
  }

  function startLivePolling() {
    stopLivePolling();
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) return;
    livePollTimer = setInterval(() => {
      runPollTick({ forceSlow: false });
    }, FAST_POLL_MS);
  }

  function ensureVisibilitySyncBound() {
    if (visibilityHandler || typeof document === 'undefined' || typeof document.addEventListener !== 'function') return;
    visibilityHandler = () => {
      if (adapterState.mode !== 'live' || !client.isConnected) return;
      if (document.hidden) {
        stopLivePolling();
        if (adapterState.telemetrySocket || adapterState.telemetryRetryTimer || desiredTelemetryArgs) {
          telemetryPausedByVisibility = true;
          closeTelemetrySocket();
        }
        return;
      }
      if (telemetryPausedByVisibility && desiredTelemetryArgs) {
        telemetryPausedByVisibility = false;
        syncTelemetrySubscription(desiredTelemetryArgs).catch(() => {});
      }
      startLivePolling();
      const now = Date.now();
      if (lastVisibilityResumeAt === 0 || now - lastVisibilityResumeAt >= VISIBILITY_RESUME_COOLDOWN_MS) {
        lastVisibilityResumeAt = now;
        runPollTick({ forceSlow: true });
      }
    };
    document.addEventListener('visibilitychange', visibilityHandler);
  }

  function syncActiveContext({ forceSlow = false } = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return;
    if (typeof document !== 'undefined' && document.hidden) return;
    if (forceSlow) {
      lastSlowPollAt = 0;
    }
    runPollTick({ forceSlow });
  }

  async function probeServer(url) {
    adapterState.serverUrl = String(url || '').trim();
    adapterState.lastError = '';
    adapterState.lastProbeResult = null;
    try {
      const health = await client.probeHealth(adapterState.serverUrl);
      adapterState.lastProbeResult = {
        ok: true,
        version: pickField(health, 'version') || t('未知版本'),
        authRequired: Boolean(pickField(health, 'authRequired'))
      };
      emitStateChange();
      return adapterState.lastProbeResult;
    } catch (err) {
      adapterState.lastProbeResult = { ok: false, error: err.message };
      adapterState.lastError = err.message;
      emitStateChange();
      throw err;
    }
  }

  async function connectToServer({ url, password = '', rootToken = '', rememberSession = false, useStoredSession = true } = {}) {
    closeTelemetrySocket();
    adapterState.serverUrl = String(url || adapterState.serverUrl || '').trim();
    adapterState.rememberSession = Boolean(rememberSession);
    adapterState.status = 'connecting';
    adapterState.lastError = '';
    emitStateChange();

    try {
      const session = await client.connect({
        url: adapterState.serverUrl,
        password,
        rootToken,
        rememberSession,
        useStoredSession
      });
      rememberProfile(session.url);
      adapterState.mode = 'live';
      adapterState.status = 'connected';
      adapterState.serverInfo = session.info;
      adapterState.lastConnectedAt = new Date().toLocaleTimeString(getLocaleTag(), { hour12: false });
      adapterState.lastProbeResult = {
        ok: true,
        version: session.health?.version || session.info?.version || '',
        authRequired: Boolean(session.health?.authRequired)
      };

      await refreshVmList();
      await refreshHostSnapshot();
      lastSlowPollAt = Date.now();
      ensureVisibilitySyncBound();
      startLivePolling();
      emitStateChange();
      hooks.onModeSwitched?.('live');
      return session;
    } catch (err) {
      stopLivePolling();
      desiredTelemetryArgs = null;
      telemetryPausedByVisibility = false;
      adapterState.mode = 'demo';
      adapterState.status = 'error';
      adapterState.serverInfo = null;
      adapterState.lastError = err.message || t('连接 ExHyperV.Server 失败');
      emitStateChange();
      throw err;
    }
  }

  function handleUnauthorizedSession(err) {
    if (adapterState.mode !== 'live' && adapterState.status !== 'connected') return;
    stopLivePolling();
    desiredTelemetryArgs = null;
    telemetryPausedByVisibility = false;
    networkPollGeneration++;
    closeTelemetrySocket();
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    clearAllScopeHandles();
    if (adapterState.serverUrl) {
      client.clearStoredSession(adapterState.serverUrl);
    }
    adapterState.mode = 'demo';
    adapterState.status = 'error';
    adapterState.serverInfo = null;
    adapterState.lastError = err?.message || t('访问口令或令牌无效，或会话已过期');
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.checkpointPendingWritesByVm = {};
    adapterState.secureBootTemplates = null;
    inflightVmDetails.clear();
    emitStateChange({ authExpired: true });
    hooks.onModeSwitched?.('demo', { reason: 'unauthorized', error: adapterState.lastError });
  }

  async function switchToDemoMode() {
    adapterState.mode = 'demo';
    adapterState.status = 'demo';
    networkPollGeneration++;
    stopLivePolling();
    desiredTelemetryArgs = null;
    telemetryPausedByVisibility = false;
    closeTelemetrySocket();
    const pendingInflight = [inflightVmPoll, networkPoll, ...inflightVmDetails.values()].filter(Boolean);
    if (pendingInflight.length > 0) {
      await Promise.race([
        Promise.allSettled(pendingInflight),
        new Promise((resolve) => setTimeout(resolve, 1500))
      ]);
    }
    adapterState.vmQueryHandle = null;
    adapterState.vmGpuHandle = null;
    clearAllScopeHandles();
    await client.disconnect();
    adapterState.serverInfo = null;
    adapterState.lastError = '';
    adapterState.liveHostSnapshot = null;
    adapterState.liveVms = [];
    adapterState.vmDetailsByVm = {};
    adapterState.checkpointPendingWritesByVm = {};
    adapterState.secureBootTemplates = null;
    inflightVmDetails.clear();
    emitStateChange();
    hooks.onModeSwitched?.('demo');
  }

  async function executeVmPower(vmId, actionName) {
    const mapAction = {
      start: 'Start',
      stop: 'Stop',
      shutdown: 'Stop',
      turnoff: 'TurnOff',
      restart: 'Restart',
      save: 'Save',
      pause: 'Suspend',
      suspend: 'Suspend'
    };
    const action = mapAction[String(actionName || '').toLowerCase()] || actionName;
    await client.call(
      'M:ExHyperV.Services.VmPowerService.ExecuteControlActionAsync(System.Guid,ExHyperV.Models.VmPowerAction)',
      { vmId, action }
    );
    await refreshVmList();
  }

  async function setVmOsType(vmId, osType) {
    await client.call(
      'M:ExHyperV.Services.VmMetadataService.SetOperatingSystemTypeAsync(System.Guid,System.String)',
      { vmId, osType }
    );
    await refreshVmList();
  }

  async function executeHostAction(action, payload = {}) {
    if (adapterState.mode !== 'live' || !client.isConnected) return false;
    switch (action) {
      case 'scheduler':
        await client.call('M:ExHyperV.Services.HyperVSchedulerService.SetSchedulerTypeAsync(ExHyperV.Services.HyperVSchedulerType)', {
          type: payload.type
        });
        break;
      case 'defaultUnifiedVmPath':
        await client.call('M:ExHyperV.Services.HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(System.String)', {
          path: payload.path
        });
        await client.call('M:ExHyperV.Services.HostDiskService.SetDefaultVirtualHardDiskPathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'defaultVmPath':
        await client.call('M:ExHyperV.Services.HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'defaultVhdPath':
        await client.call('M:ExHyperV.Services.HostDiskService.SetDefaultVirtualHardDiskPathAsync(System.String)', {
          path: payload.path
        });
        break;
      case 'enhancedSession':
        await client.call('M:ExHyperV.Services.HostConsoleService.SetEnhancedSessionModeEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'numaSpanning':
        await client.call('M:ExHyperV.Services.HyperVNumaService.SetNumaSpanningEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'volumeAutoMount':
        await client.call('M:ExHyperV.Services.HostVolumeAutoMountService.SetEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'pciePolicyUnlocked':
        await client.call('M:ExHyperV.Services.HostGpuService.SetAssignmentRestrictionsRelaxed(System.Boolean)', {
          relaxed: Boolean(payload.enabled)
        });
        break;
      case 'nativeNvme':
        await client.call('M:ExHyperV.Services.HostNvmeService.SetNativeNvmeEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'serverProductTypeSpoof': {
        const res = await client.call(
          'M:ExHyperV.Services.HostProductTypeService.ApplySwitch(System.Boolean)',
          { toServer: Boolean(payload.enabled) },
          { raw: true }
        );
        if (res && typeof res === 'object' && pickField(res, 'Success', 'success') === false) {
          const innerResp = pickField(res, 'Response', 'response');
          const errMsg =
            pickField(innerResp, 'Error', 'error') ||
            pickField(res, 'Error', 'error') ||
            t('切换系统产品类型失败');
          const err = new Error(sanitizeDiagnosticText(errMsg));
          err.switchState = pickField(res, 'State', 'state') ?? null;
          err.recoveryPaths = pickField(res, 'RecoveryPaths', 'recoveryPaths') || [];
          err.result = res;
          throw err;
        }
        break;
      }
      case 'openHclFirmware': {
        const res = await client.call('M:ExHyperV.Services.HostOpenHclService.SetFirmwareLoadFromFileEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        if (res && typeof res === 'object' && pickField(res, 'Item1', 'item1') === false) {
          throw new Error(pickField(res, 'Item2', 'item2') || t('设置 OpenHCL 固件加载策略失败'));
        }
        break;
      }
      case 'refreshNetwork':
        break;
      case 'macRange':
        await client.call('M:ExHyperV.Services.HostNetworkService.SetDynamicMacAddressRangeAsync(System.String,System.String)', {
          minimum: payload.minMac,
          maximum: payload.maxMac
        });
        break;
      case 'createSwitch': {
        const modeMap = { Bridge: 'Bridge', External: 'Bridge', NAT: 'NAT', Internal: 'NAT', Isolated: 'Isolated', Private: 'Isolated' };
        const nicObj = payload.upstream || adapterState.liveHostSnapshot?.nics?.find((n) => n.id === payload.upstreamId);
        const upstreamArg = rawArg(nicObj) || null;
        await withPinnedHandles(upstreamArg, () =>
          client.call(
            'M:ExHyperV.Services.HyperVSwitchService.CreateSwitchAsync(System.String,ExHyperV.Models.SwitchMode,ExHyperV.Models.SwitchUpstreamAdapter)',
            { name: payload.name, mode: modeMap[payload.mode] || payload.mode || 'Isolated', upstream: upstreamArg }
          )
        );
        break;
      }
      case 'updateSwitch': {
        if (payload.nameChanged && payload.name) {
          await client.call(
            'M:ExHyperV.Services.HyperVSwitchService.RenameSwitchAsync(System.Guid,System.String)',
            { switchId: payload.id, newName: payload.name }
          );
        }
        if (payload.configChanged) {
          const modeMap = { Bridge: 'Bridge', External: 'Bridge', NAT: 'NAT', Internal: 'NAT', Isolated: 'Isolated', Private: 'Isolated' };
          const nicObj = payload.upstream || adapterState.liveHostSnapshot?.nics?.find((n) => n.id === payload.upstreamId);
          const upstreamArg = rawArg(nicObj) || null;
          await withPinnedHandles(upstreamArg, () =>
            client.call(
              'M:ExHyperV.Services.HyperVSwitchService.UpdateSwitchConfigurationAsync(System.Guid,ExHyperV.Models.SwitchMode,ExHyperV.Models.SwitchUpstreamAdapter,System.Boolean)',
              {
                switchId: payload.id,
                mode: modeMap[payload.mode] || payload.mode || 'Isolated',
                upstream: upstreamArg,
                allowManagementOS: Boolean(payload.allowManagementOs)
              }
            )
          );
        }
        break;
      }
      case 'deleteSwitch':
        await client.call(
          'M:ExHyperV.Services.HyperVSwitchService.DeleteSwitchAsync(System.Guid)',
          { switchId: payload.id }
        );
        break;
      case 'cpuGroupCap':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetCpuCapAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, cpuCap: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupWeight':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetRelativeWeightAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, weight: Number(payload.value || 100), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupPriority':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetPriorityAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, priority: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'cpuGroupIdleReserve':
        await client.call(
          'M:ExHyperV.Services.HostCpuGroupService.SetIdleProcessorReserveAsync(System.Guid,System.UInt32,System.String,System.Threading.CancellationToken)',
          { groupId: payload.groupId, count: Number(payload.value || 0), expectedRevision: String(payload.revision || '') }
        );
        break;
      case 'toggleHyperV':
        await client.call('M:ExHyperV.Services.HyperVHostService.SetHyperVEnabledAsync(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      default:
        return false;
    }
    networkPollGeneration++;
    await refreshHostSnapshot();
    return true;
  }

  const READONLY_SETTINGS_META_KEYS = new Set([
    '$type',
    '$handle',
    'SupportedCapabilities',
    'supportedCapabilities',
    'SupportsBackingPageSize',
    'supportsBackingPageSize'
  ]);

  function sanitizeSettingsPayload(base, overrides = {}) {
    const out = {};
    for (const [k, v] of Object.entries(base || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    for (const [k, v] of Object.entries(overrides || {})) {
      if (!READONLY_SETTINGS_META_KEYS.has(k) && v !== undefined) {
        out[k] = v;
      }
    }
    return out;
  }

  async function saveProcessorSettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.procRaw || {};
    const overrides = {};
    for (const k of changedProperties) {
      if (k === 'Reservation' || k === 'Limit') {
        overrides[k] = Math.round(Number(values[k] ?? 0) * 1000);
      } else {
        overrides[k] = values[k];
      }
    }
    const payload = sanitizeSettingsPayload(base, overrides);
    await client.call(
      'M:ExHyperV.Services.VmProcessorService.SetVmProcessorAsync(System.Guid,ExHyperV.Models.VmProcessorSettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  async function saveProcessorCount(vmId, rawSettings, nextCount) {
    await saveProcessorSettings(vmId, { Count: Number(nextCount) }, ['Count']);
  }

  async function saveCpuAffinity(vmId, coreIndices = []) {
    const res = await client.call(
      'M:ExHyperV.Services.CpuAffinityService.SaveAsync(System.Guid,System.Collections.Generic.List{System.Int32})',
      { vmId, coreIndices: (coreIndices || []).map((n) => Number(n)) }
    );
    const status = pickField(res, 'Status', 'status');
    if (status === 'Failed' || status === 2) {
      throw new Error(pickField(res, 'Error', 'error', 'CleanupError', 'cleanupError') || t('保存核心绑定失败'));
    }
    await loadVmDetails(vmId, true);
    return res;
  }

  async function saveMemorySettings(vmId, values = {}, changedProperties = []) {
    if (!changedProperties || changedProperties.length === 0) return;
    const base = adapterState.vmDetailsByVm[vmId]?.memRaw || {};
    const payload = sanitizeSettingsPayload(base, values);
    await client.call(
      'M:ExHyperV.Services.VmMemoryService.SetVmMemorySettingsAsync(System.Guid,ExHyperV.Models.VmMemorySettings,System.Collections.Generic.IReadOnlyCollection{System.String})',
      { vmId, newSettings: payload, changedProperties }
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  const MMIO_PROP_API = {
    LowSizeMiB: 'P:ExHyperV.Models.VmMmioSettings.LowSizeMiB',
    HighSizeMiB: 'P:ExHyperV.Models.VmMmioSettings.HighSizeMiB',
    HighBaseMiB: 'P:ExHyperV.Models.VmMmioSettings.HighBaseMiB'
  };

  function unwrapMmioReply(reply) {
    if (!reply || typeof reply !== 'object') return null;
    if (pickField(reply, 'Success', 'success') === false) return null;
    const hasDataFlag = pickField(reply, 'HasData', 'hasData');
    const inner = pickField(reply, 'Data', 'data');
    if (hasDataFlag !== undefined || inner !== undefined) {
      return hasDataFlag === false ? null : (inner ?? null);
    }
    if (
      pickField(reply, 'LowSizeMiB', 'lowSizeMiB') !== undefined ||
      pickField(reply, 'HighSizeMiB', 'highSizeMiB') !== undefined ||
      pickField(reply, 'HighBaseMiB', 'highBaseMiB') !== undefined ||
      pickField(reply, '$handle')
    ) {
      return reply;
    }
    return null;
  }

  function normalizeMmioSettings(raw) {
    if (!raw || typeof raw !== 'object') return null;
    const lowSizeMiB = toNullableNumber(pickField(raw, 'LowSizeMiB', 'lowSizeMiB'));
    const highSizeMiB = toNullableNumber(pickField(raw, 'HighSizeMiB', 'highSizeMiB'));
    const highBaseMiB = toNullableNumber(pickField(raw, 'HighBaseMiB', 'highBaseMiB'));
    return {
      LowSizeMiB: lowSizeMiB,
      HighSizeMiB: highSizeMiB,
      HighBaseMiB: highBaseMiB,
      lowSizeMiB,
      highSizeMiB,
      highBaseMiB,
      _raw: raw
    };
  }

  async function saveMmioSetting(vmId, propName, value) {
    const propApiId = MMIO_PROP_API[propName];
    if (!propApiId) throw new Error(t('不支持的 MMIO 属性名称'));
    const numVal = toNullableNumber(value);
    if (numVal === null || numVal < 0) throw new Error(t('MMIO 容量或基址必须为非负整数'));
    const intVal = Math.trunc(numVal);

    const fetchFreshMmio = async () => {
      const reply = await client.call(
        'M:ExHyperV.Services.VmMmioService.GetSettingsAsync(System.Guid)',
        { vmId },
        { raw: true, retainResult: true }
      );
      const data = unwrapMmioReply(reply);
      return { reply, data };
    };

    const applyWith = async (sourceObj) => {
      const arg = rawArg(sourceObj);
      return withPinnedHandles(arg, async () => {
        const targetHandle = pickField(arg, '$handle');
        if (targetHandle) {
          await client.setProp(propApiId, intVal, targetHandle);
          await client.call(
            'M:ExHyperV.Services.VmMmioService.SetSettingAsync(System.Guid,ExHyperV.Models.VmMmioSettings,System.String)',
            { vmId, settings: { $handle: targetHandle }, propertyName: propName }
          );
        } else {
          const payload = sanitizeSettingsPayload(sourceObj || {}, { [propName]: intVal });
          await client.call(
            'M:ExHyperV.Services.VmMmioService.SetSettingAsync(System.Guid,ExHyperV.Models.VmMmioSettings,System.String)',
            { vmId, settings: payload, propertyName: propName }
          );
        }
      });
    };

    let current = adapterState.vmDetailsByVm[vmId]?.mmioRaw || null;
    let tempReply = null;
    try {
      if (!current) {
        const fresh = await fetchFreshMmio();
        tempReply = fresh.reply;
        current = fresh.data || {};
      }
      try {
        await applyWith(current);
      } catch (err) {
        if (!isStaleHandleError(err)) throw err;
        const fresh = await fetchFreshMmio();
        if (tempReply) releaseUnusedHandles(collectTreeHandles(tempReply));
        tempReply = fresh.reply;
        current = fresh.data || {};
        await applyWith(current);
      }
    } finally {
      if (tempReply) releaseUnusedHandles(collectTreeHandles(tempReply));
    }
    const refreshed = await loadVmDetails(vmId, true);
    return refreshed?.mmio ?? null;
  }

  async function checkVmMmioSpace(vmId) {
    return client.call('M:ExHyperV.Services.VmMmioService.CheckMmioSpaceAsync(System.Guid)', { vmId });
  }

  async function updateVmMmioSpace(vmId) {
    const res = await client.call('M:ExHyperV.Services.VmMmioService.UpdateMmioSpaceAsync(System.Guid)', { vmId });
    await loadVmDetails(vmId, true);
    return res;
  }

  async function checkVmForGpu(vmId) {
    return callWithVmGpuHandle('M:ExHyperV.Services.VmGpuService.CheckVmForGpuAsync(System.Guid)', { vmId });
  }

  const KNOWN_SB_TEMPLATE_GUIDS = {
    'Microsoft Windows': '1734c6e8-3154-4dda-ba5f-a874cc483422',
    'Microsoft UEFI 证书颁发机构': '272e7447-90a4-4563-a4b9-8e4ab00526ce',
    '受防护的开源 VM': '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3'
  };

  async function saveSecuritySetting(vmId, key, value) {
    if (key === 'secureBoot') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'secureBootTemplate') {
      const templates = adapterState.secureBootTemplates || [];
      const rawVal = String(value ?? '').trim();
      let templateId = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(rawVal)
        ? rawVal
        : (KNOWN_SB_TEMPLATE_GUIDS[rawVal] || '');
      if (!templateId) {
        const hit = templates.find((tpl) => {
          const tplName = String(pickField(tpl, 'Name', 'name') ?? '');
          const tplId = String(pickField(tpl, 'Id', 'id') ?? '');
          return tplName === rawVal || (tplId && tplId.toLowerCase() === rawVal.toLowerCase());
        });
        templateId = hit ? String(pickField(hit, 'Id', 'id') ?? '') : '';
      }
      if (!templateId) throw new Error(t('未能解析安全启动模板 GUID'));
      await client.call('M:ExHyperV.Services.VmSecurityService.SetSecureBootTemplateAsync(System.Guid,System.Guid)', {
        vmId,
        templateId
      });
    } else if (key === 'encryptState') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetEncryptionAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'shielding') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetShieldingAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else if (key === 'tpmEnabled') {
      await client.call('M:ExHyperV.Services.VmSecurityService.SetTpmAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(value)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await loadVmDetails(vmId, true);
  }

  async function savePowerSetting(vmId, key, enabled) {
    if (key === 'hibernation') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetHibernationEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'turnOffOnRestart') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetTurnOffOnGuestRestartAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'batteryPassthrough') {
      await client.call('M:ExHyperV.Services.VmPowerService.SetBatteryEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await loadVmDetails(vmId, true);
  }

  async function saveConsoleSetting(vmId, key, val) {
    if (key === 'consoleSupport') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetConsoleSupportAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(val)
      });
    } else if (key === 'lockOnDisconnect') {
      await client.call('M:ExHyperV.Services.VmConsoleSupportService.SetLockOnDisconnectAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(val)
      });
    } else if (key === 'enhancedFeatures') {
      await client.call(
        'M:ExHyperV.Services.VmConsoleSupportService.SetEnhancedFeaturesAsync(System.Guid,System.Boolean,System.Boolean,System.Boolean)',
        {
          vmId,
          clipboard: val?.clipboard !== false,
          audioOutput: val?.audioOutput !== false,
          audioInput: val?.audioInput !== false
        }
      );
    } else if (key === 'resolution') {
      if (val && typeof val === 'object') {
        const rt = Number(pickField(val, 'ResolutionType', 'resolutionType') ?? 4);
        const width = rt === 3 ? Number(pickField(val, 'Width', 'width') ?? 0) : 0;
        const height = rt === 3 ? Number(pickField(val, 'Height', 'height') ?? 0) : 0;
        await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
          vmId,
          resolutionType: rt,
          width,
          height
        });
      } else {
        const strVal = String(val || '').trim();
        const lowVal = strVal.toLowerCase();
        const m = strVal.match(/^(\d+)\s*[xX×]\s*(\d+)$/);
        if (m) {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 3,
            width: Number(m[1]),
            height: Number(m[2])
          });
        } else if (lowVal === 'maximum' || lowVal === 'max' || lowVal === '2' || strVal.startsWith('最大分辨率')) {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 2,
            width: 0,
            height: 0
          });
        } else {
          await client.call('M:ExHyperV.Services.VmDisplaySettingsService.SetResolutionAsync(System.Guid,System.Int32,System.Int32,System.Int32)', {
            vmId,
            resolutionType: 4,
            width: 0,
            height: 0
          });
        }
      }
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await loadVmDetails(vmId, true);
  }

  async function saveCompatSetting(vmId, key, enabled) {
    if (key === 'fullScsi') {
      await client.call('M:ExHyperV.Services.VmStorageService.SetFullScsiCommandSetEnabledAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'bootVpci') {
      await client.call('M:ExHyperV.Services.VmPcieService.SetBootPciExpressAsync(System.Guid,System.Boolean)', {
        vmId,
        enabled: Boolean(enabled)
      });
    } else if (key === 'numLock') {
      await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
        vmId,
        enable: Boolean(enabled)
      });
    } else {
      throw new Error(tf('不支持的设置项：{0}', String(key ?? '')));
    }
    await loadVmDetails(vmId, true);
  }

  async function saveSerialPort(vmId, portNumber, pipePath, debuggerMode = null) {
    const normalizedPipe = String(pipePath ?? '').trim();
    if (!normalizedPipe) {
      // Closing the serial pipe must never overwrite or clear debuggerMode.
      await client.call(
        'M:ExHyperV.Services.VmSerialPortService.SetPipePathAsync(System.Guid,System.Int32,System.String)',
        { vmId, portNumber: Number(portNumber), pipePath: '' }
      );
    } else {
      await client.call(
        'M:ExHyperV.Services.VmSerialPortService.SetPortSettingsAsync(System.Guid,System.Int32,System.String,System.Nullable{System.Boolean})',
        {
          vmId,
          portNumber: Number(portNumber),
          pipePath: normalizedPipe,
          debuggerMode: typeof debuggerMode === 'boolean' ? debuggerMode : null
        }
      );
    }
    await loadVmDetails(vmId, true);
  }

  function clearCheckpointPendingWrite(vmId) {
    if (!vmId) return;
    delete adapterState.checkpointPendingWritesByVm[vmId];
    const cached = adapterState.vmDetailsByVm[vmId];
    if (cached) {
      cached.pendingWrite = null;
      cached.hasPendingWrites = false;
    }
  }

  function checkCheckpointWriteResponse(vmId, action, rawResp, node = null) {
    if (!rawResp || typeof rawResp !== 'object') return rawResp;
    if (pickField(rawResp, 'Success', 'success') === false) {
      const errorKind = String(pickField(rawResp, 'ErrorKind', 'errorKind') || 'OperationFailed');
      const errorText = sanitizeDiagnosticText(pickField(rawResp, 'Error', 'error')) || t('快照操作失败');
      const steps = Array.isArray(pickField(rawResp, 'Steps', 'steps')) ? pickField(rawResp, 'Steps', 'steps') : [];
      const outcomeUnknown = errorKind === 'OutcomeUnknown';
      const cleanupRequired = errorKind === 'CleanupRequired';
      let pendingWrite = null;
      if (outcomeUnknown || cleanupRequired) {
        pendingWrite = {
          vmId,
          action,
          errorKind,
          outcomeUnknown,
          cleanupRequired,
          error: errorText,
          steps,
          node: node || null,
          recordedAt: new Date().toISOString()
        };
        adapterState.checkpointPendingWritesByVm[vmId] = pendingWrite;
        const cached = adapterState.vmDetailsByVm[vmId];
        if (cached) {
          cached.pendingWrite = pendingWrite;
          cached.hasPendingWrites = true;
        }
      }
      const err = new Error(errorText);
      err.errorKind = errorKind;
      err.outcomeUnknown = outcomeUnknown;
      err.cleanupRequired = cleanupRequired;
      err.pendingWrite = pendingWrite;
      err.steps = steps;
      throw err;
    }
    return rawResp;
  }

  async function executeCheckpointAction(vmId, action, payload = {}) {
    let rawResp = null;
    if (action === 'create') {
      rawResp = await client.call('M:ExHyperV.Services.VmCheckpointService.CreateSnapshotAsync(System.Guid)', { vmId }, { raw: true });
      checkCheckpointWriteResponse(vmId, action, rawResp);
      const settleMs = payload.settleMs !== undefined ? Number(payload.settleMs) : 1000;
      if (Number.isFinite(settleMs) && settleMs > 0) {
        await new Promise((resolve) => setTimeout(resolve, settleMs));
      }
    } else if (action === 'setEnabled') {
      rawResp = await client.call(
        'M:ExHyperV.Services.VmCheckpointService.SetCheckpointsEnabledAsync(System.Guid,System.Boolean)',
        { vmId, enabled: Boolean(payload.enabled) },
        { raw: true }
      );
      checkCheckpointWriteResponse(vmId, action, rawResp);
    } else if (action === 'restore' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      // Pass all real Core CheckpointNode instances (including Core's Current node if present), omitting only client-only placeholders without raw backing.
      const nodes = (adapterState.vmDetailsByVm[vmId]?.checkpointNodes || [])
        .filter((n) => n && (n._raw || n.$handle))
        .map((n) => rawArg(n))
        .filter(Boolean);
      rawResp = await withPinnedHandles({ node: nodeArg, nodes }, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.ApplySnapshotAsync(ExHyperV.Models.CheckpointNode,System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.CheckpointNode})',
          { node: nodeArg, vmId, nodes },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'rename' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      rawResp = await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.RenameSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode,System.String)',
          { vmId, node: nodeArg, newName: payload.newName || '' },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'delete' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      rawResp = await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DeleteSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'merge' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      rawResp = await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MergeSnapshotAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'mountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      rawResp = await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.MountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, targetNode: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
    } else if (action === 'dismountDisk' && (payload.node?._raw || payload.node?.$handle)) {
      const nodeArg = rawArg(payload.node);
      rawResp = await withPinnedHandles(nodeArg, () =>
        client.call(
          'M:ExHyperV.Services.VmCheckpointService.DismountHistoricalDiskAsync(System.Guid,ExHyperV.Models.CheckpointNode)',
          { vmId, node: nodeArg },
          { raw: true }
        )
      );
      checkCheckpointWriteResponse(vmId, action, rawResp, payload.node);
      clearCheckpointPendingWrite(vmId);
    }
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
    return rawResp;
  }

  async function removeVmGpu(vmId, gpuAssignmentRaw) {
    const assignmentArg = rawArg(gpuAssignmentRaw);
    await withPinnedHandles(assignmentArg, () =>
      callWithVmGpuHandle(
        'M:ExHyperV.Services.VmGpuService.RemoveGpuPartitionAsync(System.Guid,ExHyperV.Models.VmGpuAssignment)',
        { vmId, assignment: assignmentArg }
      )
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true), refreshHostSnapshot()]);
  }

  function mapBootKindGlyph(kind) {
    const k = String(kind ?? '').trim().toLowerCase();
    if (k === 'floppy' || k === '1') return '\uE74E';
    if (k === 'opticaldrive' || k === '2') return '\uE958';
    if (k === 'harddisk' || k === '3') return '\uEDA2';
    if (k === 'network' || k === '4') return '\uE774';
    if (k === 'firmwarefile' || k === '5') return '\uE74C';
    if (k === 'firmware' || k === '6') return '\uE713';
    return '\uE9CE';
  }

  function mapCheckpointNodes(rawList) {
    const arr = Array.isArray(rawList) ? rawList : [];
    const mapped = arr.map((n, idx) => {
      const rawType = String(pickField(n, 'NodeType', 'nodeType') || 'Snapshot');
      const isCurrent = Boolean(pickField(n, 'IsCurrent', 'isCurrent'));
      const rawDate = String(pickField(n, 'CreatedDate', 'createdDate') || '');
      const dateMatch = rawDate.match(/^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}:\d{2})/);
      const dateStr = dateMatch ? `${dateMatch[1]} ${dateMatch[2]}` : rawDate.slice(0, 19).replace('T', ' ');
      const vhdPath = String(pickField(n, 'VhdPath', 'vhdPath') || '');
      const isHistoricalDiskMounted = Boolean(pickField(n, 'IsHistoricalDiskMounted', 'isHistoricalDiskMounted'));
      return {
        id: String(pickField(n, 'Id', 'id') || `cp-${idx}`),
        parentId: pickField(n, 'ParentId', 'parentId') || null,
        name: String(pickField(n, 'Name', 'name') || t('快照')),
        date: dateStr,
        type: rawType === 'Origin' ? 'Origin' : rawType === 'Current' ? 'Current' : 'Snapshot',
        isCurrent,
        historicalDisk: isHistoricalDiskMounted,
        isHistoricalDiskMounted,
        diskName: vhdPath ? vhdPath.split(/[\\/]/).pop() : '',
        vhdPath,
        note: vhdPath || '',
        _raw: n
      };
    });
    if (mapped.length > 0 && !mapped.some((m) => m.type === 'Current')) {
      const activeLeaf = mapped.find((m) => m.isCurrent) || mapped[mapped.length - 1];
      mapped.push({
        id: 'CURRENT_STATE',
        parentId: activeLeaf?.id || null,
        name: t('当前运行状态'),
        date: t('现在'),
        type: 'Current',
        isCurrent: true,
        historicalDisk: false,
        isHistoricalDiskMounted: false,
        note: ''
      });
    }
    return mapped;
  }

  async function loadVmDetails(vmId, force = false) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected || !hasToolset('vm')) return null;
    if (!force && adapterState.vmDetailsByVm[vmId]) {
      return adapterState.vmDetailsByVm[vmId];
    }
    if (!force && inflightVmDetails.has(vmId)) {
      return inflightVmDetails.get(vmId);
    }
    while (inflightVmDetails.has(vmId)) {
      await inflightVmDetails.get(vmId).catch(() => {});
    }

    const reqPromise = (async () => {
      const args = { vmId };
      const [
        storageRes,
        bootRes,
        numLockRes,
        cpRes,
        cpEnabledRes,
        procRes,
        memRes,
        mmioReply,
        affinityRes,
        netAdaptersRes,
        secRes,
        vtpmRes,
        serialRes,
        consoleRes,
        consoleSupportRes,
        consoleFeaturesRes,
        displayRes,
        batteryRes,
        pcieRes,
        gpuAssignsRes,
        sbTemplates,
        queryFieldVals,
        conditionsRes
      ] = await Promise.all([
        safeCall('M:ExHyperV.Services.VmStorageService.GetVmStorageItemsAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmBootService.GetBootOrderAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmBootService.GetBootNumLockAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointNodesAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointsEnabledAsync(System.Guid)', args, true),
        safeCall('M:ExHyperV.Services.VmProcessorService.GetVmProcessorAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmMmioService.GetSettingsAsync(System.Guid)', args, null, { raw: true, retainResult: true }),
        safeCall('M:ExHyperV.Services.CpuAffinityService.ReadStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmNetworkService.GetNetworkAdaptersAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSecurityService.GetSecuritySettingsAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSecurityService.GetVtpmStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmSerialPortService.GetSerialPortsAsync(System.Guid)', args, []),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetConsoleStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.IsConsoleSupportEnabledAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetEnhancedFeaturesAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmDisplaySettingsService.GetResolutionAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmPowerService.GetBatteryStateAsync(System.Guid)', args, null),
        safeCall('M:ExHyperV.Services.VmPcieService.GetSettingsAsync(System.Guid)', args, null),
        hasToolset('devices')
          ? callWithVmGpuHandle(
              'M:ExHyperV.Services.VmGpuService.GetVmGpuAssignmentsAsync(System.Guid)',
              args
            ).catch(() => null)
          : Promise.resolve(null),
        adapterState.secureBootTemplates
          ? Promise.resolve(adapterState.secureBootTemplates)
          : safeCall('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, []),
        readVmQueryFieldValues(vmId),
        safeCall('M:ExHyperV.Services.VmWorkspaceService.GetConditionsSnapshotAsync(System.Guid,System.Threading.CancellationToken)', args, null)
      ]);
      if (adapterState.mode !== 'live' || !client.isConnected) return null;
      const conditions = normalizeWorkspaceConditions(conditionsRes);
      const mmioRes = unwrapMmioReply(mmioReply);
      const mmio = normalizeMmioSettings(mmioRes);
      replaceScopeHandles(`vmDetail:${vmId}`, { storageRes, bootRes, cpRes, netAdaptersRes, pcieRes, gpuAssignsRes, mmioReply, mmioRes });
      if (!adapterState.secureBootTemplates && Array.isArray(sbTemplates) && sbTemplates.length > 0) {
        adapterState.secureBootTemplates = sbTemplates;
      }

      const storageRaw = Array.isArray(storageRes) ? storageRes : [];
      const vm = adapterState.liveVms.find((v) => v.id === vmId);
      const rawDiskStats = Array.isArray(pickField(vm?._raw, 'Disks', 'disks')) ? pickField(vm._raw, 'Disks', 'disks') : [];
      const prevDisks = Array.isArray(vm?.disks) ? vm.disks : [];
      const pairs =
        storageRaw.length > 0
          ? storageRaw.map((st, idx) => mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
          : rawDiskStats.map((stat, idx) => mapFallbackDiskPair(stat, idx, prevDisks[idx]));

      const disks = pairs.map((p) => p.diskView);
      const storageItems = pairs.map((p) => p.storageItem);

      const bootRaw = Array.isArray(bootRes) ? bootRes : [];
      const seenBootKeys = new Map();
      const bootEntries = bootRaw.map((b, idx) => {
        const rawKind = pickField(b, 'Kind', 'kind');
        const kind = rawKind !== undefined && rawKind !== null && String(rawKind) !== '' ? String(rawKind) : 'Unknown';
        const name = String(pickField(b, 'Name', 'name') || tf('引导项 {0}', idx + 1));
        const description = String(pickField(b, 'Description', 'description') || '');
        const key = `${kind}|${name}|${description}`;
        const occ = seenBootKeys.get(key) || 0;
        seenBootKeys.set(key, occ + 1);
        return {
          id: `boot-${vmId}-${encodeURIComponent(key)}-${occ}`,
          name,
          description,
          kind,
          glyph: mapBootKindGlyph(kind),
          _raw: b
        };
      });

      const checkpointNodes = mapCheckpointNodes(cpRes);
      const hasMountedHistoricalDisk = checkpointNodes.some((n) => n.historicalDisk === true || n.isHistoricalDiskMounted === true);
      const pendingWrite = adapterState.checkpointPendingWritesByVm[vmId] || null;
      const procValues = pickField(procRes, 'Values', 'values') || procRes || null;
      const memValues = pickField(memRes, 'Values', 'values') || memRes || null;
      const procStates = pickField(procRes, 'States', 'states') || null;
      const memStates = pickField(memRes, 'States', 'states') || null;
      const networkAdapters = mapVmAdapters(netAdaptersRes, vm?.adapters || []);

      const serialPorts = (Array.isArray(serialRes) ? serialRes : []).map((p, idx) => ({
        portNumber: Number(pickField(p, 'PortNumber', 'portNumber') || idx + 1),
        name: String(pickField(p, 'Name', 'name') || `COM ${idx + 1}`),
        pipePath: String(pickField(p, 'PipePath', 'pipePath') || ''),
        debuggerMode: Boolean(pickField(p, 'DebuggerMode', 'debuggerMode')),
        debuggerModeAvailable: Boolean(pickField(p, 'DebuggerModeAvailable', 'debuggerModeAvailable')),
        isConnected: Boolean(pickField(p, 'IsConnected', 'isConnected')),
        _raw: p
      }));

      const hostPcieList = Array.isArray(adapterState.liveHostSnapshot?.pcieDevices)
        ? adapterState.liveHostSnapshot.pcieDevices
        : [];
      const pcieDevs = (Array.isArray(pickField(pcieRes, 'Devices', 'devices')) ? pickField(pcieRes, 'Devices', 'devices') : []).map((d, idx) => {
        const instId = String(pickField(d, 'DeviceInstanceId', 'deviceInstanceId') || '');
        const pathVal = String(pickField(d, 'Path', 'path') || '');
        const cardKey = extractPcieCardKey(pathVal);
        const hostMatch = hostPcieList.find((hp) =>
          (instId && hp.instanceId && hp.instanceId.toLowerCase() === instId.toLowerCase()) ||
          (pathVal && hp.path && hp.path.toLowerCase() === pathVal.toLowerCase())
        );
        return {
          id: instId || `pcie-${idx}`,
          name: String(pickField(d, 'Name', 'name') || t('PCIe 设备')),
          classType: String(pickField(d, 'ClassType', 'classType') || ''),
          vendor: cleanVendorName(pickField(d, 'Vendor', 'vendor')),
          includedDevices: (Array.isArray(pickField(d, 'IncludedDevices', 'includedDevices')) ? pickField(d, 'IncludedDevices', 'includedDevices') : [])
            .map((item) => ({
              name: String(pickField(item, 'Name', 'name') || '').trim(),
              classType: String(pickField(item, 'ClassType', 'classType') || '').trim()
            }))
            .filter((item) => item.name.length > 0),
          companions: Array.isArray(hostMatch?.companions) ? hostMatch.companions : [],
          cardKey,
          instanceId: instId,
          path: pathVal,
          guestMode: String(pickField(d, 'GuestMode', 'guestMode') ?? '0'),
          expanded: false,
          _raw: d
        };
      });

      const normalizedVtpm = vtpmRes && typeof vtpmRes === 'object'
        ? (() => {
            const rawAuthHosts = pickField(vtpmRes, 'AuthorizedHosts', 'authorizedHosts');
            const authorizedHosts = Array.isArray(rawAuthHosts)
              ? rawAuthHosts.map((h) => {
                  const isLocal = Boolean(pickField(h, 'IsLocal', 'isLocal'));
                  const isOwnerRaw = pickField(h, 'IsOwner', 'isOwner');
                  const isOwner = typeof isOwnerRaw === 'boolean' ? isOwnerRaw : Boolean(isOwnerRaw);
                  return {
                    ...h,
                    name: String(pickField(h, 'Name', 'name') || ''),
                    signingThumbprint: String(pickField(h, 'SigningThumbprint', 'signingThumbprint') || ''),
                    encryptionThumbprint: String(pickField(h, 'EncryptionThumbprint', 'encryptionThumbprint') || ''),
                    isLocal,
                    IsLocal: isLocal,
                    isOwner,
                    IsOwner: isOwner
                  };
                })
              : [];
            const keyReadErrorRaw = pickField(vtpmRes, 'KeyReadError', 'keyReadError');
            const keyReadError = keyReadErrorRaw != null && String(keyReadErrorRaw).trim() !== ''
              ? sanitizeDiagnosticText(keyReadErrorRaw)
              : null;
            const migratablePolicy = pickField(vtpmRes, 'MigratablePolicy', 'migratablePolicy') ?? null;
            const migrationDisabledRaw = toNullableBool(pickField(vtpmRes, 'MigrationDisabled', 'migrationDisabled'));
            return {
              ...vtpmRes,
              AuthorizedHosts: rawAuthHosts ?? authorizedHosts,
              authorizedHosts,
              KeyReadError: keyReadError,
              keyReadError,
              localGuardianName: String(pickField(vtpmRes, 'LocalGuardianName', 'localGuardianName') || ''),
              localSigningThumbprint: String(pickField(vtpmRes, 'LocalSigningThumbprint', 'localSigningThumbprint') || ''),
              guestStateFile: pickField(vtpmRes, 'GuestStateFile', 'guestStateFile') ?? null,
              guestStateDescription: pickField(vtpmRes, 'GuestStateDescription', 'guestStateDescription') ?? null,
              keyProtectorConfigured: Boolean(pickField(vtpmRes, 'KeyProtectorConfigured', 'keyProtectorConfigured')),
              hasLocalKey: toNullableBool(pickField(vtpmRes, 'HasLocalKey', 'hasLocalKey')),
              hasPreviousKey: Boolean(pickField(vtpmRes, 'HasPreviousKey', 'hasPreviousKey')),
              tpmEnabled: toNullableBool(pickField(vtpmRes, 'TpmEnabled', 'tpmEnabled')),
              encryptEnabled: toNullableBool(pickField(vtpmRes, 'EncryptEnabled', 'encryptEnabled')),
              shielded: toNullableBool(pickField(vtpmRes, 'Shielded', 'shielded')),
              bindToHostTpm: toNullableBool(pickField(vtpmRes, 'BindToHostTpm', 'bindToHostTpm')),
              virtualizationBasedSecurityOptOut: toNullableBool(pickField(vtpmRes, 'VirtualizationBasedSecurityOptOut', 'virtualizationBasedSecurityOptOut')),
              migratablePolicy,
              migrationDisabled: migrationDisabledRaw
            };
          })()
        : null;

      const normalizedDisplayRes = displayRes && typeof displayRes === 'object'
        ? (() => {
            const rt = toNullableNumber(pickField(displayRes, 'ResolutionType', 'resolutionType'));
            const width = toNullableNumber(pickField(displayRes, 'Width', 'width')) ?? 0;
            const height = toNullableNumber(pickField(displayRes, 'Height', 'height')) ?? 0;
            const kind = rt === 2 ? 'maximum' : rt === 3 ? 'single' : rt === 4 ? 'default' : 'unknown';
            return {
              ...displayRes,
              ResolutionType: rt,
              Width: width,
              Height: height,
              resolutionType: rt,
              width,
              height,
              kind,
              isKnownResolution: rt === 2 || rt === 3 || rt === 4
            };
          })()
        : null;

      const prevDetailGpus = adapterState.vmDetailsByVm[vmId]?.gpus;
      const gpus = Array.isArray(gpuAssignsRes)
        ? mapVmGpuAssignments(gpuAssignsRes, prevDetailGpus || vm?.gpus || [])
        : Array.isArray(prevDetailGpus)
          ? prevDetailGpus
          : Array.isArray(vm?.gpus)
            ? vm.gpus
            : [];

      const detail = {
        vmId,
        gpus,
        storageRaw,
        disks,
        storageItems,
        bootEntries,
        numLock: numLockRes === null || numLockRes === undefined ? null : Boolean(numLockRes),
        checkpointNodes,
        checkpointsEnabled: cpEnabledRes !== false,
        hasMountedHistoricalDisk,
        pendingWrite,
        hasPendingWrites: Boolean(pendingWrite),
        procRaw: procValues,
        procStates,
        memRaw: memValues,
        memStates,
        mmio,
        mmioRaw: mmioRes || null,
        conditions,
        vmRevision: conditions?.vmRevision || '',
        affinityState: affinityRes || null,
        networkAdapters,
        sec: secRes || null,
        vtpm: normalizedVtpm,
        serialPorts,
        consoleState: consoleRes || null,
        consoleSupportEnabled: consoleSupportRes,
        consoleFeatures: consoleFeaturesRes || { clipboard: true, audioOutput: true, audioInput: true },
        displayResolution: normalizedDisplayRes,
        battery: batteryRes || null,
        pcie: pcieRes || null,
        pcieDevices: pcieDevs,
        secureBootTemplates: adapterState.secureBootTemplates || sbTemplates || [],
        allowFullScsiCommandSet: queryFieldVals['StorageGlobal.AllowFullScsiCommandSet'],
        enableHibernation: queryFieldVals['PowerBattery.EnableHibernation'],
        turnOffOnGuestRestart: queryFieldVals['PowerBattery.TurnOffOnGuestRestart'],
        lockOnDisconnect: queryFieldVals['Console.LockOnDisconnect'],
        configurationFilePath: String(queryFieldVals['Identity.ConfigurationFilePath'] || ''),
        guestStateFilePath: String(queryFieldVals['Identity.GuestStateFilePath'] || ''),
        runtimeStateFilePath: String(queryFieldVals['Identity.RuntimeStateFilePath'] || '')
      };

      adapterState.vmDetailsByVm[vmId] = detail;
      if (vm) {
        if (detail.configurationFilePath) vm.configPath = detail.configurationFilePath;
        if (detail.guestStateFilePath) vm.guestStatePath = detail.guestStateFilePath;
        if (detail.runtimeStateFilePath) vm.runtimeStatePath = detail.runtimeStateFilePath;
        vm.disks = disks;
        vm.storageItems = storageItems;
        updateVmDiskOwnership([vm], adapterState.liveHostSnapshot?.disks);
        if (Array.isArray(gpuAssignsRes)) {
          vm.gpus = gpus;
          vm.gpuText = gpus[0]?.title || '';
          updateHostGpuAssignments(adapterState.liveHostSnapshot?.gpus, adapterState.liveVms);
        }
        if (Array.isArray(netAdaptersRes)) {
          vm.adapters = networkAdapters;
          updateSwitchEndpoints(adapterState.liveHostSnapshot?.switches, adapterState.liveVms);
        }
        if (procValues) vm.processorRaw = procValues;
        if (memValues) vm.memoryRaw = memValues;
        if (mmioRes) vm.mmioRaw = mmioRes;
        if (detail.vmRevision) vm.vmRevision = detail.vmRevision;
        const diskSpecs = disks.slice(0, 3).map((d) => d.capacityText).filter((t) => t && t !== '--');
        const memLabel = vm.memoryGb > 0 && vm.memoryGb < 1 ? formatBytesCompact(vm.memoryGb * 1024 ** 3) : `${vm.memoryGb.toFixed(vm.memoryGb % 1 === 0 ? 0 : 1)} GB`;
  const parts = [tf('{0} 核', vm.cores), memLabel];
        if (diskSpecs.length > 0) parts.push(diskSpecs.join(' + '));
        vm.configText = parts.join(' / ');
      }
      hooks.onVmDetailsUpdated?.(vmId, detail);
      return detail;
    })()
      .catch((err) => {
        if (err?.status === 401) {
          handleUnauthorizedSession(err);
          return null;
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || t('读取虚拟机详情失败');
          emitStateChange();
        }
        return adapterState.vmDetailsByVm[vmId] || null;
      })
      .finally(() => {
        if (inflightVmDetails.get(vmId) === reqPromise) {
          inflightVmDetails.delete(vmId);
        }
      });

    inflightVmDetails.set(vmId, reqPromise);
    return reqPromise;
  }

  async function saveVmBootOrder(vmId, bootEntries) {
    const rawItems = (bootEntries || []).map((b) => rawArg(b)).filter(Boolean);
    await withPinnedHandles(rawItems, () =>
      client.call(
        'M:ExHyperV.Services.VmBootService.SetBootOrderAsync(System.Guid,System.Collections.Generic.List{ExHyperV.Models.BootOrderItem})',
        { vmId, items: rawItems }
      )
    );
    await loadVmDetails(vmId, true);
  }

  async function setVmBootNumLock(vmId, enabled) {
    await client.call('M:ExHyperV.Services.VmBootService.SetBootNumLockAsync(System.Guid,System.Boolean)', {
      vmId,
      enable: Boolean(enabled)
    });
    await loadVmDetails(vmId, true);
  }

  async function issueConsoleTicket(vmId, mode, watchOnly = false, ceiling = null) {
    if (adapterState.mode !== 'live' || !client.isConnected) return null;
    return requestConsoleConnection(client, vmId, mode, watchOnly, ceiling);
  }

  // ── Screenshot ──────────────────────────────────────────────────────────
  async function captureVmScreenshot(vmId, desiredWidth = 960, desiredHeight = 540) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected) return null;
    const imgRaw = await client.call(
      'M:ExHyperV.Services.VmScreenshotSource.CaptureAsync(System.Guid,System.Int32,System.Int32)',
      { vmId, desiredWidth: Number(desiredWidth || 960), desiredHeight: Number(desiredHeight || 540) },
      { retainResult: true, raw: true }
    );
    const handle = pickField(imgRaw, '$handle');
    if (!handle) return null;
    try {
      const blob = await client.getBinaryBlob(handle);
      return {
        blob,
        width: Number(pickField(imgRaw, 'Width', 'width') || desiredWidth),
        height: Number(pickField(imgRaw, 'Height', 'height') || desiredHeight)
      };
    } finally {
      await client.releaseObject(handle);
    }
  }

  // ── VM Lifecycle, Wizard, Unattended & Groups ───────────────────────────
  async function renameVm(vmId, newName) {
    await client.call('M:ExHyperV.Services.VmEditService.RenameVmAsync(System.Guid,System.String)', {
      vmId,
      newName: String(newName || '').trim()
    });
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true)]);
  }

  async function previewVmPurge(vmId) {
    return client.call('M:ExHyperV.Services.VmDeleteService.PreviewPurgeAsync(System.Guid)', { vmId });
  }

  async function deleteVm(vmId, vmName, purge = false) {
    const res = await client.call(
      purge
        ? 'M:ExHyperV.Services.VmDeleteService.PurgeVmAsync(System.String,System.Guid)'
        : 'M:ExHyperV.Services.VmDeleteService.DeleteVmAsync(System.String,System.Guid)',
      { vmName, vmId }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || pickField(res, 'CleanupError', 'cleanupError') || t('删除虚拟机失败'));
    }
    delete adapterState.vmDetailsByVm[vmId];
    delete adapterState.checkpointPendingWritesByVm[vmId];
    replaceScopeHandles(`vmDetail:${vmId}`, null);
    await Promise.all([refreshVmList(), refreshHostSnapshot()]);
    return res;
  }

  async function getVmCreationOptions() {
    const [opts, sbTemplatesRaw] = await Promise.all([
      safeCall('M:ExHyperV.Services.VmCreateService.GetCreationOptionsAsync', {}, null),
      adapterState.secureBootTemplates
        ? Promise.resolve(adapterState.secureBootTemplates)
        : safeCall('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, [])
    ]);
    if (!adapterState.secureBootTemplates && Array.isArray(sbTemplatesRaw) && sbTemplatesRaw.length > 0) {
      adapterState.secureBootTemplates = sbTemplatesRaw;
    }
    const rawTpls = Array.isArray(adapterState.secureBootTemplates)
      ? adapterState.secureBootTemplates
      : Array.isArray(sbTemplatesRaw)
        ? sbTemplatesRaw
        : [];
    const secureBootTemplates = rawTpls.map((tpl) => {
      const id = String(pickField(tpl, 'Id', 'id') || '');
      const name = String(pickField(tpl, 'Name', 'name') || '');
      const description = String(pickField(tpl, 'Description', 'description') || '');
      return { ...tpl, id, name, description, Id: id, Name: name, Description: description };
    });

    if (opts && typeof opts === 'object') {
      const versionsRaw = pickField(opts, 'Versions', 'versions');
      const versions = Array.isArray(versionsRaw) ? versionsRaw.map(String) : [];
      const isoSupported = toNullableBool(pickField(opts, 'IsolationSupported', 'isolationSupported'));
      const isoTypesRaw = pickField(opts, 'IsolationTypes', 'isolationTypes');
      const isolationTypes = Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'];
      const isolationSupport = {
        supported: isoSupported === true,
        supportedState: isoSupported,
        types: isolationTypes
      };
      return {
        ...opts,
        defaultVmPath: String(pickField(opts, 'DefaultVmPath', 'defaultVmPath') || adapterState.liveHostSnapshot?.saved?.defaultVmPath || ''),
        defaultVhdPath: String(pickField(opts, 'DefaultVhdPath', 'defaultVhdPath') || adapterState.liveHostSnapshot?.saved?.defaultVhdPath || ''),
        versions,
        Versions: versions,
        isolationSupported: isoSupported === true,
        isolationTypes,
        isolationSupport,
        hostIsolation: isolationSupport,
        switches: pickField(opts, 'Switches', 'switches') || {},
        secureBootTemplates
      };
    }

    const [paths, versionsRaw, iso] = await Promise.all([
      safeCall('M:ExHyperV.Services.VmCreateService.GetHostDefaultPathsAsync', {}, null),
      safeCall('M:ExHyperV.Services.VmCreateService.GetSupportedVersionsAsync', {}, []),
      safeCall('M:ExHyperV.Services.VmCreateService.GetIsolationSupportAsync', {}, null)
    ]);
    const versions = Array.isArray(versionsRaw) ? versionsRaw.map(String) : [];
    const isoSupported = toNullableBool(pickField(iso, 'Supported', 'supported'));
    const isoTypesRaw = pickField(iso, 'Types', 'types');
    const isolationTypes = Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'];
    const isolationSupport = {
      supported: isoSupported === true,
      supportedState: isoSupported,
      types: isolationTypes
    };
    return {
      defaultVmPath: String(pickField(paths, 'DefaultVmPath', 'defaultVmPath') || adapterState.liveHostSnapshot?.saved?.defaultVmPath || ''),
      defaultVhdPath: String(pickField(paths, 'DefaultVhdPath', 'defaultVhdPath') || adapterState.liveHostSnapshot?.saved?.defaultVhdPath || ''),
      versions,
      Versions: versions,
      isolationSupported: isoSupported === true,
      isolationTypes,
      isolationSupport,
      hostIsolation: isolationSupport,
      switches: {},
      secureBootTemplates
    };
  }

  async function validateVmCreation(parameters) {
    return client.call('M:ExHyperV.Services.VmCreateService.GetCreationError(ExHyperV.Models.VmCreationParameters)', {
      p: parameters
    });
  }

  async function createVm(parameters, onProgress) {
    const res = await client.call(
      'M:ExHyperV.Services.VmCreateService.CreateVirtualMachineAsync(ExHyperV.Models.VmCreationParameters,System.IProgress{ExHyperV.Models.VmCreationProgress})',
      { p: parameters, progress: { $callback: true } },
      { background: true, retainResult: true, raw: true, onProgress, timeoutMs: 300000 }
    );
    if (pickField(res, 'Success', 'success') === false) {
      const err = new Error(sanitizeDiagnosticText(pickField(res, 'Error', 'error')) || t('创建虚拟机失败'));
      const vmIdVal = pickField(res, 'VmId', 'vmId') ?? null;
      const outcomeUnknown = Boolean(pickField(res, 'OutcomeUnknown', 'outcomeUnknown'));
      err.vmId = vmIdVal;
      err.outcomeUnknown = outcomeUnknown;
      err.partialCreation = Boolean(vmIdVal || outcomeUnknown);
      err.configurationIssues = Array.isArray(pickField(res, 'ConfigurationIssues', 'configurationIssues'))
        ? pickField(res, 'ConfigurationIssues', 'configurationIssues')
        : [];
      err.result = res;
      throw err;
    }
    await Promise.all([refreshVmList(), refreshHostSnapshot()]);
    return res;
  }

  async function probeInstallMedia(isoPath, generation = 2) {
    const res = await client.call(
      'M:ExHyperV.Services.WindowsInstallationMedia.ProbeAsync(System.String,System.Int32,System.Threading.CancellationToken)',
      { isoPath, generation: Number(generation || 2) }
    );
    return normalizeInstallMediaProbe(res);
  }

  async function isValidUnattendedAdminName(vmId, computerName, administrator) {
    return client.call(
      'M:ExHyperV.Services.WindowsUnattendedInstallService.IsValidAdministratorName(System.Guid,System.String,System.String)',
      { vmId, computerName: String(computerName ?? ''), administrator: String(administrator ?? '') }
    );
  }

  async function startUnattendedInstall(args) {
    const res = await client.call(
      'M:ExHyperV.Services.WindowsUnattendedInstallService.StartInstallAsync(ExHyperV.Services.VmCreationResult,System.String,System.Int32,System.Int32,System.String,System.String,System.String,System.String,System.Boolean,System.Boolean,System.Boolean,System.Threading.CancellationToken)',
      {
        creation: rawArg(args.creation),
        isoPath: args.isoPath,
        generation: Number(args.generation || 2),
        imageIndex: Number(args.imageIndex || 1),
        language: args.language || 'zh-CN',
        computerName: args.computerName || 'WIN-VM',
        administrator: args.administrator || 'Administrator',
        password: args.password || null,
        autoLogon: Boolean(args.autoLogon),
        labConfig: Boolean(args.labConfig),
        bypassNro: Boolean(args.bypassNro)
      }
    );
    await refreshVmList();
    return normalizeInstallStatus(res);
  }

  async function getUnattendedInstallStatus(vmId) {
    const res = await client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.GetStatus(System.Guid)', { vmId });
    return normalizeInstallStatus(res);
  }

  async function attachUnattendedInstall(vmId) {
    const res = await client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.AttachOrRecoverAsync(System.Guid)', { vmId });
    return normalizeInstallStatus(res);
  }

  async function exitUnattendedInstall(vmId) {
    const res = await client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.ExitInstallAsync(System.Guid)', { vmId });
    await refreshVmList();
    return normalizeInstallStatus(res);
  }

  async function dismissFailedUnattendedInstall(vmId) {
    if (!vmId) return null;
    try {
      const current = await getUnattendedInstallStatus(vmId);
      if (current != null) {
        return await exitUnattendedInstall(vmId);
      }
    } catch {
      // Matches WindowsInstallCoordinator.DismissFailedAsync: ignore cleanup failure on dismiss.
    }
    return null;
  }

  async function retryUnattendedCleanup(vmId) {
    const res = await client.call('M:ExHyperV.Services.WindowsUnattendedInstallService.RetryCleanupAsync(System.Guid)', { vmId });
    return normalizeInstallStatus(res);
  }

  async function createVmGroup(name, kind = 'VirtualMachines', parentId = null) {
    const id = await client.call(
      'M:ExHyperV.Services.VmGroupService.CreateAsync(System.String,ExHyperV.Models.VmGroupKind,System.Nullable{System.Guid})',
      { name, kind, parentId }
    );
    await refreshHostSnapshot();
    return id;
  }

  async function renameVmGroup(id, name) {
    await client.call('M:ExHyperV.Services.VmGroupService.RenameAsync(System.Guid,System.String)', { id, name });
    await refreshHostSnapshot();
  }

  async function deleteVmGroup(id) {
    await client.call('M:ExHyperV.Services.VmGroupService.DeleteAsync(System.Guid)', { id });
    await refreshHostSnapshot();
  }

  async function moveVmGroup(moves, targetId = null) {
    const res = await client.call(
      'M:ExHyperV.Services.VmGroupService.MoveAsync(System.Collections.Generic.IReadOnlyList{ExHyperV.Models.VmGroupMove},System.Nullable{System.Guid})',
      { moves, targetId }
    );
    await refreshHostSnapshot();
    return res;
  }

  // ── Storage Operations ──────────────────────────────────────────────────
  async function reloadVmStorage(vmId) {
    await refreshVmList();
    await loadVmDetails(vmId, true);
  }

  function findLatestStorageAttachment(vmId, storageItem) {
    const list =
      adapterState.vmDetailsByVm[vmId]?.storageItems ||
      adapterState.liveVms.find((v) => v.id === vmId)?.storageItems ||
      [];
    if (!storageItem) return storageItem;
    const oldHandle = pickField(storageItem?._raw || storageItem, '$handle');
    if (oldHandle) {
      const byHandle = list.find((x) => pickField(x?._raw || x, '$handle') === oldHandle);
      if (byHandle) return byHandle;
    }
    const matched = list.find((x) =>
      (storageItem.id && x.id === storageItem.id) ||
      (storageItem.controllerType &&
        x.controllerType === storageItem.controllerType &&
        Number(x.controllerNumber) === Number(storageItem.controllerNumber) &&
        Number(x.controllerLocation) === Number(storageItem.controllerLocation))
    );
    return matched || storageItem;
  }

  async function callWithStorageAttachment(vmId, storageItem, invokeFn) {
    let current = findLatestStorageAttachment(vmId, storageItem);
    let driveArg = rawArg(current);
    let unpin = pinHandlesFrom(driveArg);
    try {
      return await invokeFn(driveArg);
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await loadVmDetails(vmId, true);
      current = findLatestStorageAttachment(vmId, storageItem);
      driveArg = rawArg(current);
      unpin = pinHandlesFrom(driveArg);
      return await invokeFn(driveArg);
    } finally {
      unpin?.();
    }
  }

  async function addStorageDrive(vmId, request) {
    const payloadReq = { ...request };
    if (payloadReq.physicalDisk) payloadReq.physicalDisk = rawArg(payloadReq.physicalDisk);
    const unpin = pinHandlesFrom(payloadReq);
    let slot;
    try {
      slot = await client.call(
        'M:ExHyperV.Services.VmStorageService.AddDriveAsync(System.Guid,ExHyperV.Services.VmStorageAddRequest)',
        { vmId, request: payloadReq }
      );
    } finally {
      unpin();
    }
    await refreshHostSnapshot();
    await reloadVmStorage(vmId);
    return slot;
  }

  async function removeStorageDrive(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.RemoveDriveAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    await refreshHostSnapshot();
    await reloadVmStorage(vmId);
  }

  async function modifyDvdMedia(vmId, storageItem, newIsoPath) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyDvdDrivePathAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, newIsoPath: newIsoPath ?? '' }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function modifyHardDrivePath(vmId, storageItem, newPath) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyHardDrivePathAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, newPath }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function modifyDriveSlot(vmId, storageItem, targetControllerType, targetControllerNumber, targetControllerLocation) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ModifyDriveSlotAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.Int32,System.Int32)',
        {
          vmId,
          drive,
          targetControllerType,
          targetControllerNumber: Number(targetControllerNumber),
          targetControllerLocation: Number(targetControllerLocation)
        }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function inspectDisk(vmId, storageItem) {
    const res = await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.InspectDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    return normalizeDiskInspection(res);
  }

  async function inspectResizeSafety(vmId, storageItem) {
    const res = await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.InspectResizeSafetyAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    return normalizeResizeSafety(res);
  }

  async function resizeVirtualDisk(vmId, storageItem, newSizeGiB) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ResizeVirtualDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.Int64)',
        { vmId, drive, newSizeGiB: Number(newSizeGiB) }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function convertVirtualDiskType(vmId, storageItem, targetVhdType) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ConvertVirtualDiskTypeAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String)',
        { vmId, drive, targetVhdType }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function compactDisk(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.CompactDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive },
        { background: true, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function upgradeVhdToVhdx(vmId, storageItem, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.UpgradeVhdToVhdxAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.IProgress{System.Int32})',
        { vmId, drive, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function inspectDifferencingChain(diskPath, overrideParentPath = null, ignoreParentIdMismatch = false) {
    const res = await client.call(
      'M:ExHyperV.Services.VmStorageService.InspectDifferencingChainAsync(System.String,System.String,System.Boolean)',
      { diskPath, overrideParentPath, ignoreParentIdMismatch: Boolean(ignoreParentIdMismatch) }
    );
    return normalizeDifferencingChain(res);
  }

  async function getStoragePassthroughCandidates(vmId) {
    return safeCall(
      'M:ExHyperV.Services.VmStorageService.GetPassthroughCandidatesAsync(System.Guid)',
      { vmId },
      []
    );
  }

  async function reconnectParentDisk(vmId, storageItem, newParentPath, ignoreIdMismatch = false) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ReconnectParentDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.Boolean)',
        { vmId, drive, newParentPath, ignoreIdMismatch: Boolean(ignoreIdMismatch) }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function exportDifferencingDisk(vmId, storageItem, destinationPath, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.ExportDifferencingDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.IProgress{System.ValueTuple{System.Int32,System.Int32,System.String}})',
        { vmId, drive, destinationPath, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
  }

  async function mergeDifferencingDisk(vmId, storageItem, targetAncestorPath, onProgress) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.MergeDifferencingDiskAsync(System.Guid,ExHyperV.Models.VmStorageAttachment,System.String,System.IProgress{System.ValueTuple{System.Int32,System.Int32,System.String}})',
        { vmId, drive, targetAncestorPath, progress: { $callback: true } },
        { background: true, onProgress, timeoutMs: 300000 }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function deleteAttachedMediaFile(vmId, storageItem) {
    await callWithStorageAttachment(vmId, storageItem, (drive) =>
      client.call(
        'M:ExHyperV.Services.VmStorageService.DeleteAttachedMediaFileAsync(System.Guid,ExHyperV.Models.VmStorageAttachment)',
        { vmId, drive }
      )
    );
    await reloadVmStorage(vmId);
  }

  async function findStalePassthroughDisks(vmId) {
    return client.call('M:ExHyperV.Services.VmStorageService.FindStalePassthroughDisksAsync(System.Guid)', { vmId });
  }

  async function buildUdfIso(sourceDirectory, targetIsoPath, volumeLabel) {
    await client.call(
      'M:ExHyperV.Services.IsoBuilderService.BuildUdfIso(System.String,System.String,System.String)',
      { sourceDirectory, targetIsoPath, volumeLabel: volumeLabel || 'CDROM' }
    );
  }

  async function dismountVhdx(imagePath) {
    await client.call('M:ExHyperV.Services.HostDiskService.DismountVhdxAsync(System.String)', { imagePath });
    await refreshHostSnapshot();
  }

  async function setHostDiskOffline(diskNumberOrDisk, isOffline) {
    const diskNum = typeof diskNumberOrDisk === 'number' ? diskNumberOrDisk : Number(diskNumberOrDisk?.number ?? 0);
    const ref = await client.call('M:ExHyperV.Services.HostDiskService.GetDiskReferenceAsync(System.Int32)', { diskNumber: diskNum });
    await client.call(
      'M:ExHyperV.Services.HostDiskService.SetDiskOfflineStatusAsync(ExHyperV.Services.HostDiskReference,System.Boolean)',
      { disk: ref, isOffline: Boolean(isOffline) }
    );
    await refreshHostSnapshot();
  }

  // ── Network Adapter Operations ──────────────────────────────────────────
  async function reloadVmNetwork(vmId) {
    await refreshVmList();
    await loadVmDetails(vmId, true);
  }

  function findLatestNetworkAdapter(vmId, adapter) {
    const list =
      adapterState.vmDetailsByVm[vmId]?.networkAdapters ||
      adapterState.liveVms.find((v) => v.id === vmId)?.adapters ||
      [];
    if (!adapter) return adapter;
    const oldHandle = pickField(adapter?._raw || adapter, '$handle');
    if (oldHandle) {
      const byHandle = list.find((a) => pickField(a?._raw || a, '$handle') === oldHandle);
      if (byHandle) return byHandle;
    }
    const matched = list.find((a) =>
      (adapter.id && a.id === adapter.id) ||
      (adapter.macAddress && a.macAddress === adapter.macAddress && a.name === adapter.name)
    );
    return matched || adapter;
  }

  async function callWithNetworkAdapter(vmId, adapter, invokeFn) {
    let current = findLatestNetworkAdapter(vmId, adapter);
    let adapterArg = rawArg(current);
    let unpin = pinHandlesFrom(adapterArg);
    try {
      return await invokeFn(adapterArg, current);
    } catch (err) {
      if (!isStaleHandleError(err)) throw err;
      unpin();
      unpin = null;
      await loadVmDetails(vmId, true);
      current = findLatestNetworkAdapter(vmId, adapter);
      adapterArg = rawArg(current);
      unpin = pinHandlesFrom(adapterArg);
      return await invokeFn(adapterArg, current);
    } finally {
      unpin?.();
    }
  }

  async function addNetworkAdapter(vmId, { switchId = null, isConnected = true, staticMacAddress = null, isLegacy = false } = {}) {
    const res = await client.call(
      'M:ExHyperV.Services.VmNetworkService.AddNetworkAdapterAsync(System.Guid,System.Nullable{System.Guid},System.Boolean,System.String,System.Boolean)',
      {
        vmId,
        switchId: isConnected && switchId ? switchId : null,
        isConnected: Boolean(isConnected),
        staticMacAddress: staticMacAddress || null,
        isLegacy: Boolean(isLegacy)
      }
    );
    if (pickField(res, 'Success', 'success') === false) {
      throw new Error(pickField(res, 'Error', 'error') || t('添加虚拟网卡失败'));
    }
    await reloadVmNetwork(vmId);
    return res;
  }

  async function removeNetworkAdapter(vmId, adapter) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.RemoveNetworkAdapterAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter)',
        { vmId, adapter: adapterArg }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function updateNetworkConnection(vmId, adapter, switchId) {
    const nextConnected = Boolean(switchId);
    await callWithNetworkAdapter(vmId, adapter, async (adapterArg) => {
      const targetHandle = pickField(adapterArg, '$handle');
      if (targetHandle) {
        await client.setProp('P:ExHyperV.Models.VmNetworkAdapter.IsConnected', nextConnected, targetHandle);
      } else if (adapterArg && typeof adapterArg === 'object') {
        adapterArg.IsConnected = nextConnected;
      }
      const res = await client.call(
        'M:ExHyperV.Services.VmNetworkService.UpdateConnectionAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Nullable{System.Guid})',
        { vmId, adapter: adapterArg, switchId: switchId || null }
      );
      if (pickField(res, 'Success', 'success') === false) {
        throw new Error(pickField(res, 'Error', 'error') || t('修改虚拟交换机连接失败'));
      }
      return res;
    });
    await reloadVmNetwork(vmId);
  }

  async function setAdapterMacAddress(vmId, adapter, newMac) {
    await callWithNetworkAdapter(vmId, adapter, (adapterArg) =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.SetMacAddressAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.String)',
        { vmId, adapter: adapterArg, newMac: newMac || '' }
      )
    );
    await reloadVmNetwork(vmId);
  }

  const ADAPTER_PROP_API = {
    BandwidthLimitBitsPerSecond: 'P:ExHyperV.Models.VmNetworkAdapter.BandwidthLimitBitsPerSecond',
    VlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.VlanMode',
    AccessVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.AccessVlanId',
    NativeVlanId: 'P:ExHyperV.Models.VmNetworkAdapter.NativeVlanId',
    TrunkAllowedVlanIds: 'P:ExHyperV.Models.VmNetworkAdapter.TrunkAllowedVlanIds',
    PvlanMode: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanMode',
    PvlanPrimaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanPrimaryId',
    PvlanSecondaryId: 'P:ExHyperV.Models.VmNetworkAdapter.PvlanSecondaryId',
    MacSpoofingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.MacSpoofingAllowed',
    TeamingAllowed: 'P:ExHyperV.Models.VmNetworkAdapter.TeamingAllowed',
    DhcpGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.DhcpGuardEnabled',
    RouterGuardEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.RouterGuardEnabled',
    MonitorMode: 'P:ExHyperV.Models.VmNetworkAdapter.MonitorMode',
    StormLimit: 'P:ExHyperV.Models.VmNetworkAdapter.StormLimit',
    SriovEnabled: 'P:ExHyperV.Models.VmNetworkAdapter.SriovEnabled'
  };

  async function applyAdapterPolicy(vmId, adapter, propertyValues = {}, { vlanProps = [], bandwidthProps = [], securityProps = [] } = {}) {
    await callWithNetworkAdapter(vmId, adapter, async (argAdapter) => {
      const targetHandle = pickField(argAdapter, '$handle');
      if (!targetHandle) throw new Error(t('虚拟网卡对象句柄无效，请刷新后重试'));
      for (const [propName, val] of Object.entries(propertyValues)) {
        const apiId = ADAPTER_PROP_API[propName];
        if (apiId) await client.setProp(apiId, val, targetHandle);
      }
      if (vlanProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyVlanSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: vlanProps }
        );
      }
      if (bandwidthProps.length > 0) {
        await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplyBandwidthSettingsAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: bandwidthProps }
        );
      }
      if (securityProps.length > 0) {
        const res = await client.call(
          'M:ExHyperV.Services.VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync(System.Guid,ExHyperV.Models.VmNetworkAdapter,System.Collections.Generic.IReadOnlyCollection{System.String})',
          { vmId, adapter: argAdapter, changedProperties: securityProps }
        );
        if (pickField(res, 'Success', 'success') === false) {
          throw new Error(pickField(res, 'Message', 'message') || t('安全策略应用失败'));
        }
      }
    });
    await reloadVmNetwork(vmId);
  }

  async function refreshAdapterIps(vmId) {
    const adapters = adapterState.vmDetailsByVm[vmId]?.networkAdapters || [];
    if (adapters.length === 0) return;
    const rawAdapters = adapters.map((a) => rawArg(a));
    await withPinnedHandles(rawAdapters, () =>
      client.call(
        'M:ExHyperV.Services.VmNetworkService.FillDynamicIpsAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Models.VmNetworkAdapter})',
        { vmId, adapters: rawAdapters }
      )
    );
    await reloadVmNetwork(vmId);
  }

  async function getSwitchIovCapacities() {
    return safeCall('M:ExHyperV.Services.VmNetworkService.GetSwitchIovCapacitiesAsync', {}, {});
  }

  // ── GPU / NPU Deployment & Repair ───────────────────────────────────────
  async function startGpuDeploymentSession({ vmId, vmName, gpus = [], mode = 'AddWithDrivers', onSnapshot } = {}) {
    const qHandle = await ensureVmQueryHandle();
    const gHandle = await ensureVmGpuHandle();
    const rawGpus = (Array.isArray(gpus) ? gpus : [gpus]).filter(Boolean).map((g) => rawArg(g));
    if (rawGpus.length === 0) throw new Error(t('请选择需要部署的显卡或加速器设备'));
    const sessionRaw = await withPinnedHandles(rawGpus, () =>
      rawGpus.length === 1
        ? client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,ExHyperV.Models.HostGpuInfo,ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpu: rawGpus[0], gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
        : client.call(
            'M:ExHyperV.Services.GpuDeploymentSession.#ctor(System.Guid,System.String,System.Collections.Generic.IReadOnlyList{ExHyperV.Models.HostGpuInfo},ExHyperV.Services.VmGpuService,ExHyperV.Services.VmQueryService,ExHyperV.Models.GpuDeploymentMode)',
            { vmId, vmName, gpus: rawGpus, gpuService: { $handle: gHandle }, queryService: { $handle: qHandle }, mode },
            { retainResult: true, raw: true }
          )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error(t('未能创建 GPU 部署会话'));
    let lastPendingRequestId = null;
    const normalizeGpuSnapshot = (snap) => {
      if (!snap || typeof snap !== 'object') return snap;
      const pendingRaw = pickField(snap, 'PendingDecision', 'pendingDecision') ?? null;
      const allowedRaw = pickField(snap, 'AllowedActions', 'allowedActions');
      const allowedActions = Array.isArray(allowedRaw) ? allowedRaw : [];
      const canGoBack =
        Boolean(pickField(pendingRaw, 'CanGoBack', 'canGoBack')) ||
        allowedActions.some((a) => a === 'BackToPartitions' || a === 2);
      const pendingId = pickField(pendingRaw, 'Id', 'id') ?? null;
      if (pendingId) lastPendingRequestId = pendingId;
      else lastPendingRequestId = null;
      const normalizedPending = pendingRaw && typeof pendingRaw === 'object'
        ? { ...pendingRaw, id: pendingId, canGoBack, CanGoBack: canGoBack }
        : null;
      const stepPct = toNullableNumber(pickField(snap, 'StepProgressPercent', 'stepProgressPercent'));
      return {
        ...snap,
        canGoBack,
        pendingDecision: normalizedPending,
        PendingDecision: normalizedPending,
        allowedActions,
        guestSetupCommand: pickField(snap, 'GuestSetupCommand', 'guestSetupCommand') ?? null,
        linuxIsoPath: pickField(snap, 'LinuxIsoPath', 'linuxIsoPath') ?? null,
        bundleError: pickField(snap, 'BundleError', 'bundleError') ?? null,
        stepProgressPercent: stepPct,
        outcomeUnknown: Boolean(pickField(snap, 'OutcomeUnknown', 'outcomeUnknown'))
      };
    };
    const notifySnap = (snap) => {
      const normalized = normalizeGpuSnapshot(snap);
      if (normalized && typeof normalized === 'object' && onSnapshot) onSnapshot(normalized);
      return normalized;
    };
    const normalizeFallbackAction = (rawAction) => {
      const s = String(rawAction ?? '').trim();
      if (!s || s === 'SkipDrivers' || s.toLowerCase() === 'skipdriver' || s.toLowerCase() === 'skipdrivers') {
        return 'SkipDriver';
      }
      return s;
    };
    const buildDecisionModel = (requestId, kind, payload = {}) => {
      const effectiveReqId = requestId || lastPendingRequestId;
      if (kind === 'confirmation') return { $type: 'ExHyperV.Models.GpuConfirmation', requestId: effectiveReqId, accepted: Boolean(payload.accepted) };
      if (kind === 'partition') return { $type: 'ExHyperV.Models.GpuPartitionSelection', requestId: effectiveReqId, partitionId: String(payload.partitionId || '') };
      if (kind === 'fallback') return { $type: 'ExHyperV.Models.GpuDriverFallbackSelection', requestId: effectiveReqId, action: normalizeFallbackAction(payload.action) };
      if (kind === 'linuxBundle') {
        return {
          $type: 'ExHyperV.Models.GpuLinuxBundleSelection',
          requestId: effectiveReqId,
          source: payload.source || 'LocalFile',
          localBundlePath: payload.localBundlePath || null
        };
      }
      if (kind === 'backToPartitions') return { $type: 'ExHyperV.Models.GpuBackToPartitions', requestId: effectiveReqId };
      throw new Error(t('未知的 GPU 部署决策类型'));
    };
    const refreshAfter = async () => {
      await Promise.all([refreshVmList(), vmId ? loadVmDetails(vmId, true) : Promise.resolve(), refreshHostSnapshot()]);
    };
    const handleProgressEvents = (events) => {
      for (const ev of events || []) {
        const arg = ev?.arguments?.[0];
        if (arg && typeof arg === 'object') notifySnap(arg);
      }
    };
    let activeOperationId = null;
    const runTrackedSessionCall = async (apiId, args) => {
      try {
        return await client.call(apiId, args, {
          targetObjectId: sessionHandle,
          background: true,
          timeoutMs: 600000,
          onOperationStart: (opId) => { activeOperationId = opId; },
          onProgress: handleProgressEvents
        });
      } finally {
        activeOperationId = null;
      }
    };
    const submitDecision = async (requestId, kind, payload) => {
      const snap = await runTrackedSessionCall(
        'M:ExHyperV.Services.GpuDeploymentSession.SubmitDecisionAsync(ExHyperV.Models.GpuDeploymentDecision)',
        { decision: buildDecisionModel(requestId, kind, payload) }
      );
      const normalized = notifySnap(snap);
      await refreshAfter();
      return normalized;
    };
    return {
      sessionHandle,
      start: async () => {
        const snap = await runTrackedSessionCall(
          'M:ExHyperV.Services.GpuDeploymentSession.StartAsync(System.Action{ExHyperV.Models.GpuDeploymentSnapshot})',
          { progress: { $callback: true } }
        );
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      submitDecision,
      backToPartitions: async (requestId = null) => submitDecision(requestId || lastPendingRequestId, 'backToPartitions'),
      cancel: async () => {
        const runningOp = activeOperationId;
        if (runningOp && typeof client.cancelOperation === 'function') {
          // 通过操作取消端点直接触发 CancellationToken -> RequestCancellation，绕开实例 callGate 串行锁阻塞。
          await client.cancelOperation(runningOp).catch(() => {});
        } else {
          await client.call('M:ExHyperV.Services.GpuDeploymentSession.RequestCancellation', {}, { targetObjectId: sessionHandle }).catch(() => {});
        }
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.CancelAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      retryCleanup: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.RetryCleanupAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      reconcile: async () => {
        const snap = await runTrackedSessionCall('M:ExHyperV.Services.GpuDeploymentSession.ReconcileAsync', {});
        const normalized = notifySnap(snap);
        await refreshAfter();
        return normalized;
      },
      getStatus: async () => normalizeGpuSnapshot(
        await client.call('M:ExHyperV.Services.GpuDeploymentSession.GetStatus', {}, { targetObjectId: sessionHandle })
      ),
      release: async (opts) => client.releaseObject(sessionHandle, opts)
    };
  }

  async function inspectLinuxGpuPvBundle(bundlePath) {
    const raw = await client.call(
      'M:ExHyperV.Services.VmGpuService.InspectLinuxGpuPvBundleAsync(System.String,System.Threading.CancellationToken)',
      { bundlePath }
    );
    if (!raw || typeof raw !== 'object') return raw;
    const kernelCountRaw = toNullableNumber(pickField(raw, 'KernelCount', 'kernelCount'));
    const fileSizeRaw = toNullableNumber(pickField(raw, 'FileSizeBytes', 'fileSizeBytes'));
    return {
      ...raw,
      filePath: String(pickField(raw, 'FilePath', 'filePath') || bundlePath || ''),
      fileName: String(pickField(raw, 'FileName', 'fileName') || ''),
      fileSizeBytes: fileSizeRaw,
      version: String(pickField(raw, 'Version', 'version') || ''),
      architecture: String(pickField(raw, 'Architecture', 'architecture') || ''),
      kernelCount: kernelCountRaw != null ? Math.max(0, Math.trunc(kernelCountRaw)) : 0,
      KernelCount: kernelCountRaw != null ? Math.max(0, Math.trunc(kernelCountRaw)) : 0
    };
  }

  async function findStaleGpuPartitions(vmId) {
    return client.call('M:ExHyperV.Services.VmGpuRepairService.FindStaleGpuPartitionsAsync(System.Guid)', { vmId });
  }

  async function repairStaleGpuPartitions(vmId, targets) {
    const rawTargets = (targets || []).map((t) => rawArg(t));
    const res = await withPinnedHandles(rawTargets, () =>
      client.call(
        'M:ExHyperV.Services.VmGpuRepairService.RepairAsync(System.Guid,System.Collections.Generic.IEnumerable{ExHyperV.Services.VmGpuRepairService.StaleGpuPartition})',
        { vmId, targets: rawTargets }
      )
    );
    await Promise.all([refreshVmList(), loadVmDetails(vmId, true), refreshHostSnapshot()]);
    return res;
  }

  // ── PCIe Passthrough Session & VM PCIe Settings ─────────────────────────
  async function createPcieAssignmentSession({ device, allDevices = [], targetKind = 'vm', targetVmId = null, targetVmName = null } = {}) {
    let targetObj = null;
    if (targetKind === 'host') {
      targetObj = await client.getProp('P:ExHyperV.Services.PcieAssignmentTarget.Host');
    } else if (targetKind === 'vm' && targetVmId) {
      targetObj = await client.call(
        'M:ExHyperV.Services.PcieAssignmentTarget.ForVirtualMachine(System.Guid,System.String)',
        { virtualMachineId: targetVmId, displayName: targetVmName || targetVmId },
        { raw: true }
      );
    }
    if (!targetObj) throw new Error(t('无效的 PCIe 分配目标'));
    const targetHandle = pickField(targetObj, '$handle');
    const rawDevice = rawArg(device);
    const rawDevices = (allDevices || []).map((d) => rawArg(d));
    const sessionRaw = await withPinnedHandles({ device: rawDevice, devices: rawDevices }, () =>
      client.call(
        'M:ExHyperV.Services.PcieAssignmentSession.#ctor(ExHyperV.Models.PcieDeviceInfo,System.Collections.Generic.IEnumerable{ExHyperV.Models.PcieDeviceInfo},ExHyperV.Services.PcieAssignmentTarget)',
        {
          device: rawDevice,
          devices: rawDevices,
          target: targetHandle ? { $handle: targetHandle } : targetObj
        },
        { retainResult: true, raw: true }
      )
    );
    const sessionHandle = pickField(sessionRaw, '$handle');
    if (!sessionHandle) throw new Error(t('未能创建 PCIe 直通调度会话'));
    const resolveSessionCompanions = () => {
      const devRaw = device?._raw || device || {};
      const devInst = String(device?.instanceId ?? pickField(devRaw, 'InstanceId', 'instanceId') ?? '').toLowerCase();
      const devPath = String(device?.path ?? pickField(devRaw, 'Path', 'path') ?? '');
      const cardKey = extractPcieCardKey(devPath);
      if (!cardKey) return [];
      const devAssign = pickField(devRaw, 'Assignment', 'assignment') || {};
      const devOwnerKind = device?.ownerKind || String(pickField(devAssign, 'Kind', 'kind') || 'Host').toLowerCase();
      const devOwnerVmId = String(device?.ownerVmId ?? pickField(devAssign, 'VirtualMachineId', 'virtualMachineId') ?? '').toLowerCase();
      return (Array.isArray(allDevices) ? allDevices : [])
        .filter((cand) => {
          if (!cand) return false;
          const cr = cand._raw || cand;
          const ci = String(cand.instanceId ?? pickField(cr, 'InstanceId', 'instanceId') ?? '').toLowerCase();
          if (ci && devInst && ci === devInst) return false;
          const cp = String(cand.path ?? pickField(cr, 'Path', 'path') ?? '');
          if (extractPcieCardKey(cp) !== cardKey) return false;
          const ca = pickField(cr, 'Assignment', 'assignment') || {};
          const cok = cand.ownerKind || String(pickField(ca, 'Kind', 'kind') || 'Host').toLowerCase();
          if (cok !== devOwnerKind) return false;
          if (cok === 'vm' || cok === 'virtualmachine') {
            const cov = String(cand.ownerVmId ?? pickField(ca, 'VirtualMachineId', 'virtualMachineId') ?? '').toLowerCase();
            return cov === devOwnerVmId;
          }
          return true;
        })
        .map((cand, idx) => {
          const cr = cand._raw || cand;
          const ci = String(cand.instanceId ?? pickField(cr, 'InstanceId', 'instanceId') ?? `companion-${idx}`);
          const cls = String(cand.classType ?? pickField(cr, 'ClassType', 'classType') ?? '');
          return {
            id: cand.id || ci,
            name: String(cand.name ?? pickField(cr, 'FriendlyName', 'friendlyName') ?? t('PCIe 设备')),
            classType: cls,
            displayClassType: String(cand.displayClassType ?? pickField(cr, 'DisplayClassType', 'displayClassType') ?? cls),
            vendor: cleanVendorName(cand.vendor ?? pickField(cr, 'Vendor', 'vendor')),
            instanceId: ci,
            path: String(cand.path ?? pickField(cr, 'Path', 'path') ?? '')
          };
        });
    };
    const PCIE_DECISION_STEPS = new Set([
      'ConfirmLastGpu',
      'ConfirmOfflineDisks',
      'ConfirmCompanions',
      'ConfirmMmio'
    ]);
    let lastPendingRequestId = null;
    const normalizePcieState = (res) => {
      if (!res || typeof res !== 'object') return res;
      const step = mapPcieStep(pickField(res, 'Step', 'step'));
      const error = mapPcieError(pickField(res, 'Error', 'error'));
      const title = sanitizeDiagnosticText(pickField(res, 'Title', 'title'));
      const message = sanitizeDiagnosticText(pickField(res, 'Message', 'message'));
      const requestId = pickField(res, 'RequestId', 'requestId') ?? null;
      const requiresDecision =
        pickField(res, 'RequiresDecision', 'requiresDecision') === true ||
        PCIE_DECISION_STEPS.has(step);
      const isCompleted = step === 'Completed';
      const isCancelled = step === 'Cancelled';
      const isFailed = step === 'Failed';
      const isFinished =
        pickField(res, 'IsFinished', 'isFinished') === true ||
        isCompleted ||
        isCancelled ||
        isFailed;
      lastPendingRequestId = requiresDecision ? requestId : null;
      const companions = step === 'ConfirmCompanions' ? resolveSessionCompanions() : [];
      const refreshRequired = Boolean(pickField(res, 'RefreshRequired', 'refreshRequired'));
      const outcomeUnknown = Boolean(pickField(res, 'OutcomeUnknown', 'outcomeUnknown'));
      const steps = Array.isArray(pickField(res, 'Steps', 'steps')) ? pickField(res, 'Steps', 'steps') : [];
      const failure = pickField(res, 'Failure', 'failure') ?? null;
      return {
        ...res,
        step,
        Step: step,
        decisionKind: requiresDecision ? step : null,
        error,
        Error: error,
        title,
        message,
        messageCard: requiresDecision
          ? {
              kind: step,
              title,
              message,
              requestId,
              companions
            }
          : null,
        companions,
        requestId,
        requiresDecision,
        isFinished,
        isCompleted,
        isCancelled,
        isFailed,
        outcomeUnknown,
        refreshRequired,
        steps,
        failure
      };
    };
    const buildPcieDecision = (decision) => {
      if (decision == null) return null;
      if (typeof decision === 'boolean') {
        return { requestId: lastPendingRequestId, approve: decision };
      }
      if (typeof decision === 'object') {
        const reqId = pickField(decision, 'requestId', 'RequestId') ?? lastPendingRequestId;
        const approveRaw = pickField(decision, 'approve', 'Approve', 'accepted', 'Accepted');
        return {
          requestId: reqId,
          approve: Boolean(approveRaw)
        };
      }
      return decision;
    };
    const advance = async (decision = null) => {
      const res = await client.call(
        'M:ExHyperV.Services.PcieAssignmentSession.AdvanceAsync(ExHyperV.Services.PcieAssignmentDecision)',
        { decision: buildPcieDecision(decision) },
        { targetObjectId: sessionHandle, background: true, timeoutMs: 300000 }
      );
      const normalized = normalizePcieState(res);
      if (normalized?.isFinished || normalized?.refreshRequired) {
        await Promise.all([refreshHostSnapshot(), refreshVmList(), targetVmId ? loadVmDetails(targetVmId, true) : Promise.resolve()]);
      }
      return normalized;
    };
    return {
      sessionHandle,
      advance,
      confirm: async (approve = true, requestId = null) => advance({ requestId: requestId ?? lastPendingRequestId, approve: Boolean(approve) }),
      getState: async () => normalizePcieState(
        await client.getProp('P:ExHyperV.Services.PcieAssignmentSession.State', sessionHandle)
      ),
      release: async () => {
        await client.releaseObject(sessionHandle);
        if (targetHandle) await client.releaseObject(targetHandle);
      }
    };
  }

  async function setVmPcieDeviceMode(vmId, deviceSetting, mode) {
    const rawDevice = rawArg(deviceSetting);
    await withPinnedHandles(rawDevice, () =>
      client.call(
        'M:ExHyperV.Services.VmPcieService.SetDeviceModeAsync(System.Guid,ExHyperV.Models.VmPcieDeviceSetting,ExHyperV.Models.VmPcieGuestMode)',
        { vmId, device: rawDevice, mode }
      )
    );
    await loadVmDetails(vmId, true);
  }

  async function setVmPcieSystemSettings(vmId, enableEmulation, topology) {
    await client.call(
      'M:ExHyperV.Services.VmPcieService.SetSystemSettingsAsync(System.Guid,System.Boolean,System.UInt16)',
      { vmId, enableEmulation: Boolean(enableEmulation), topology: Number(topology || 0) }
    );
    await loadVmDetails(vmId, true);
  }

  async function getHostPcieControllerDisks(controllerInstanceId) {
    return client.call('M:ExHyperV.Services.HostPcieService.GetControllerDisksAsync(System.String)', { controllerInstanceId });
  }

  // ── vTPM Key Protector & Guardian Operations ────────────────────────────
  async function reissueVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.ReissueLocalKeyProtectorAsync(System.Guid)', { vmId });
    await loadVmDetails(vmId, true);
  }

  async function restoreVtpmKey(vmId) {
    await client.call('M:ExHyperV.Services.VmSecurityService.RestorePreviousKeyProtectorAsync(System.Guid)', { vmId });
    await loadVmDetails(vmId, true);
  }

  async function setVtpmPolicy(vmId, policy, enabled) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.SetVtpmPolicyAsync(System.Guid,ExHyperV.Services.VtpmPolicy,System.Boolean)',
      { vmId, policy, enabled: Boolean(enabled) }
    );
    await loadVmDetails(vmId, true);
  }

  async function exportVtpmGuardianCert(vmId) {
    return client.exportVtpmGuardianCert(vmId);
  }

  async function grantVtpmHost(vmId, payload = {}) {
    const body = {};
    if (typeof payload === 'string') {
      body.xmlContent = payload;
    } else if (payload && typeof payload === 'object') {
      const xmlContent = pickField(payload, 'xmlContent', 'XmlContent');
      const hostPath = pickField(payload, 'hostPath', 'HostPath');
      const password = pickField(payload, 'password', 'Password');
      const metadataPath = pickField(payload, 'metadataPath', 'MetadataPath');
      if (xmlContent !== undefined && xmlContent !== null) body.xmlContent = xmlContent;
      if (hostPath !== undefined && hostPath !== null) body.hostPath = hostPath;
      if (password !== undefined && password !== null) body.password = password;
      if (metadataPath !== undefined && metadataPath !== null) body.metadataPath = metadataPath;
    }
    const res = await client.grantVtpmHost(vmId, body);
    if (res && typeof res === 'object' && pickField(res, 'success', 'Success') === false) {
      const err = new Error(sanitizeDiagnosticText(pickField(res, 'error', 'Error')) || t('授权宿主机访问失败'));
      err.errorKind = pickField(res, 'errorKind', 'ErrorKind') ?? null;
      err.diagnosticCode = pickField(res, 'diagnosticCode', 'DiagnosticCode') ?? null;
      err.payload = res;
      throw err;
    }
    await loadVmDetails(vmId, true);
    return res;
  }

  async function revokeVtpmHost(vmId, signingThumbprint, encryptionThumbprint) {
    await client.call(
      'M:ExHyperV.Services.VmSecurityService.RevokeHostAccessAsync(System.Guid,System.String,System.String)',
      { vmId, signingThumbprint, encryptionThumbprint }
    );
    await loadVmDetails(vmId, true);
  }

  return {
    client,
    get state() {
      return adapterState;
    },
    get isLive() {
      return adapterState.mode === 'live' && client.isConnected;
    },
    probeServer,
    connectToServer,
    switchToDemoMode,
    refreshVmList,
    refreshHostSnapshot,
    syncTelemetrySubscription,
    syncActiveContext,
    executeVmPower,
    setVmOsType,
    executeHostAction,
    saveProcessorSettings,
    saveProcessorCount,
    saveCpuAffinity,
    saveMemorySettings,
    saveMmioSetting,
    checkVmMmioSpace,
    updateVmMmioSpace,
    checkVmForGpu,
    saveSecuritySetting,
    savePowerSetting,
    saveConsoleSetting,
    saveCompatSetting,
    saveSerialPort,
    executeCheckpointAction,
    clearCheckpointPendingWrite,
    removeVmGpu,
    loadVmDetails,
    saveVmBootOrder,
    setVmBootNumLock,
    issueConsoleTicket,
    captureVmScreenshot,
    renameVm,
    previewVmPurge,
    deleteVm,
    getVmCreationOptions,
    validateVmCreation,
    createVm,
    probeInstallMedia,
    isValidUnattendedAdminName,
    startUnattendedInstall,
    getUnattendedInstallStatus,
    attachUnattendedInstall,
    exitUnattendedInstall,
    dismissFailedUnattendedInstall,
    retryUnattendedCleanup,
    createVmGroup,
    renameVmGroup,
    deleteVmGroup,
    moveVmGroup,
    addStorageDrive,
    removeStorageDrive,
    modifyDvdMedia,
    modifyHardDrivePath,
    modifyDriveSlot,
    inspectDisk,
    inspectResizeSafety,
    resizeVirtualDisk,
    convertVirtualDiskType,
    compactDisk,
    upgradeVhdToVhdx,
    inspectDifferencingChain,
    getStoragePassthroughCandidates,
    resolveDiskNumberForPath,
    reconnectParentDisk,
    exportDifferencingDisk,
    mergeDifferencingDisk,
    deleteAttachedMediaFile,
    findStalePassthroughDisks,
    buildUdfIso,
    dismountVhdx,
    setHostDiskOffline,
    addNetworkAdapter,
    removeNetworkAdapter,
    updateNetworkConnection,
    setAdapterMacAddress,
    applyAdapterPolicy,
    refreshAdapterIps,
    getSwitchIovCapacities,
    startGpuDeploymentSession,
    inspectLinuxGpuPvBundle,
    findStaleGpuPartitions,
    repairStaleGpuPartitions,
    createPcieAssignmentSession,
    setVmPcieDeviceMode,
    setVmPcieSystemSettings,
    getHostPcieControllerDisks,
    reissueVtpmKey,
    restoreVtpmKey,
    setVtpmPolicy,
    exportVtpmGuardianCert,
    grantVtpmHost,
    revokeVtpmHost,
    uploadCameraFile: (vmId, file) => client.uploadCameraFile(vmId, file),
    startCameraHostPath: (vmId, path) => client.changeConsoleDevice(vmId, 'camera', 'startFile', { path }),
    recoverUsbDevice: (vmId, id) => client.changeConsoleDevice(vmId, 'usb', 'recover', id),
    setRememberSession: (val) => {
      adapterState.rememberSession = Boolean(val);
      writeLocalJson(STORAGE_PREFS_KEY, {
        lastUrl: adapterState.serverUrl,
        rememberSession: adapterState.rememberSession
      });
    },
    hasToolset,
    releaseHandle: (handle) => client.releaseObject(handle)
  };
}
