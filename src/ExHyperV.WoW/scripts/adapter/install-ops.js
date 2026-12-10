import { toNullableBool } from './formatters.js';
import { sanitizeDiagnosticText } from './host-mappers.js';
import { pickField } from '../server-client.js';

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

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createInstallOps(context) {
  const { client } = context;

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
        creation: context.handleStore.rawArg(args.creation),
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
    await context.vmQuery.refreshVmList();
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
    await context.vmQuery.refreshVmList();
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

  return {
    probeInstallMedia, isValidUnattendedAdminName, startUnattendedInstall, getUnattendedInstallStatus,
    attachUnattendedInstall, exitUnattendedInstall, dismissFailedUnattendedInstall,
    retryUnattendedCleanup
  };
}
