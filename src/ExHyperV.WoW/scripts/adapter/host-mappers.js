import { pickField } from '../server-client.js';

const UMA_DEDICATED_THRESHOLD_BYTES = 512 * 1024 * 1024;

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

const SCHEDULER_ENUM = ['Classic', 'Core', 'Root', 'NotRunning', 'LaunchFailed', 'Unreadable'];
function mapSchedulerType(raw) {
  if (raw === null || raw === undefined) return null;
  if (typeof raw === 'number' && Number.isInteger(raw)) {
    return SCHEDULER_ENUM[raw] ?? 'Unreadable';
  }
  if (typeof raw === 'object') return null;
  const s = String(raw).trim();
  if (!s) return null;
  if (/^\d+$/.test(s)) return SCHEDULER_ENUM[Number(s)] ?? 'Unreadable';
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

export { sanitizeDiagnosticText, cleanVendorName, normalizeGpuDeviceId, UMA_DEDICATED_THRESHOLD_BYTES, mapSchedulerType, resolveHyperVDiagnostics, extractPcieCardKey };
