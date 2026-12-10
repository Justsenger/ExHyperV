/* Shared backend condition snapshot normalization, isomorphic Demo/offline fallback evaluator,
 * binary storage unit formatter, and UMA shared VRAM helper for ExHyperV.WoW.
 * DOM-free and safe to import directly from both Node and browser environments.
 */

import { t, tf } from './i18n.js';
import {
  isVmPoweredOff,
  isVmPoweredOffOrRunning,
  isVmVersionBelow,
  normalizeVmState
} from './vm-state.js';

const hasOwn = Object.prototype.hasOwnProperty;
const FORBIDDEN_KEYS = new Set(['__proto__', 'constructor', 'prototype']);

export const UMA_VRAM_THRESHOLD_BYTES = 512 * 1024 * 1024; // 536870912 B (0.5 GiB)
const UMA_VRAM_THRESHOLD_GIB = 0.5;
const UMA_VRAM_THRESHOLD_MIB = 512;
const BYTES_PER_GIB = 1024 ** 3;

const RUNTIME_PROCESSOR_PROPS = new Set([
  'Reservation',
  'Limit',
  'RelativeWeight',
  'EnableHostResourceProtection',
  'PerfCpuFreqMinMhz',
  'PerfCpuFreqDesiredMhz',
  'PerfCpuEnergyPerformancePreference',
  'PerfCpuAutonomousActivityWindow',
  'PerfCpuIgnoreHostMaxFrequency'
]);

const PROCESSOR_MIN_VERSIONS = Object.freeze({
  ExposeVirtualizationExtensions: '8.0',
  CompatibilityForMigrationMode: '10.0',
  CpuBrandString: '10.0',
  PerfCpuFreqCapMhz: '10.0',
  PerfCpuFreqMinMhz: '12.3',
  PerfCpuFreqDesiredMhz: '12.3',
  PerfCpuEnergyPerformancePreference: '12.3',
  PerfCpuAutonomousActivityWindow: '12.3',
  PerfCpuIgnoreHostMaxFrequency: '12.3'
});

const X64_ONLY_PROCESSOR_PROPS = new Set([
  'CompatibilityForOlderOperatingSystemsEnabled',
  'CompatibilityForMigrationEnabled',
  'CompatibilityForMigrationMode',
  'CpuBrandString',
  'ApicMode'
]);

const PROCESSOR_WMI_ALIASES = Object.freeze({
  Count: ['Count', 'VirtualQuantity']
});

const MEMORY_WMI_ALIASES = Object.freeze({
  Startup: ['Startup', 'VirtualQuantity'],
  Minimum: ['Minimum', 'Reservation'],
  Maximum: ['Maximum', 'Limit'],
  Buffer: ['Buffer', 'TargetMemoryBuffer']
});

const SGX_SUB_PROPS = new Set([
  'SgxLaunchControlMode',
  'SgxSize',
  'SgxLaunchControlDefault'
]);

const RUNTIME_MEMORY_PROPS = new Set([
  'Weight',
  'Minimum',
  'Maximum',
  'Buffer'
]);

function pickOwn(obj, ...keys) {
  if (!obj || typeof obj !== 'object') return undefined;
  for (const key of keys) {
    if (hasOwn.call(obj, key) && obj[key] !== undefined) {
      return obj[key];
    }
  }
  return undefined;
}

function makeLocalCondition({
  available = true,
  canModify = true,
  reasonCode = 'None',
  reasonArgs = [],
  reason = '',
  requiredState = null,
  isHardUnsupported = false
} = {}) {
  return {
    available: Boolean(available),
    canModify: Boolean(canModify),
    reasonCode: String(reasonCode ?? (canModify ? 'None' : '')),
    reasonArgs: Array.isArray(reasonArgs) ? reasonArgs.map((x) => String(x ?? '')) : [],
    reason: String(reason ?? '').trim(),
    requiredState: requiredState ? String(requiredState) : null,
    isHardUnsupported: Boolean(isHardUnsupported),
    source: 'local'
  };
}

function hasSupportedProp(supportedList, propName, aliasMap) {
  if (!Array.isArray(supportedList)) return true;
  const lowered = new Set(supportedList.map((item) => String(item ?? '').trim().toLowerCase()).filter(Boolean));
  const candidates = aliasMap[propName] || [propName];
  return candidates.some((name) => lowered.has(name.toLowerCase()));
}

/**
 * Returns true when dedicated VRAM is positive and <= 0.5 GiB (512 MiB / 536870912 B),
 * indicating a unified / shared memory adapter (UMA).
 */
/** @param {{dedicatedBytes?: number | string | null, dedicatedGiB?: number | string | null, dedicatedMiB?: number | string | null}} [memory] */
export function isUmaSharedVram({ dedicatedBytes, dedicatedGiB, dedicatedMiB } = {}) {
  if (dedicatedBytes !== undefined && dedicatedBytes !== null && dedicatedBytes !== '') {
    const b = Number(dedicatedBytes);
    if (Number.isFinite(b) && b > 0) return b <= UMA_VRAM_THRESHOLD_BYTES;
  }
  if (dedicatedGiB !== undefined && dedicatedGiB !== null && dedicatedGiB !== '') {
    const g = Number(dedicatedGiB);
    if (Number.isFinite(g) && g > 0) return g <= UMA_VRAM_THRESHOLD_GIB;
  }
  if (dedicatedMiB !== undefined && dedicatedMiB !== null && dedicatedMiB !== '') {
    const m = Number(dedicatedMiB);
    if (Number.isFinite(m) && m > 0) return m <= UMA_VRAM_THRESHOLD_MIB;
  }
  return false;
}

/**
 * Returns the canonical UMA shared VRAM label for the given language tag.
 */
export function getUmaSharedVramLabel(lang) {
  const norm = String(lang || '').trim().replaceAll('_', '-').toLowerCase();
  return norm === 'en' || norm.startsWith('en-') ? 'Shared VRAM' : '共享显存';
}

/**
 * Formats a byte count using binary IEC units (B, KiB, MiB, GiB, TiB),
 * matching Core ByteSizeFormatter.FormatBytes(..., binary: true).
 */
export function formatBinaryBytes(bytes, maxDecimals = 2) {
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
  const parsedDec = maxDecimals === undefined || maxDecimals === null ? 2 : Number(maxDecimals);
  const clamped = Math.max(0, Math.min(2, Number.isFinite(parsedDec) ? parsedDec : 2));
  const fixed = value.toFixed(clamped);
  const trimmed = clamped > 0 ? fixed.replace(/\.?0+$/, '') : fixed;
  return `${trimmed} ${units[unit]}`;
}

/**
 * Formats a GiB count using binary IEC units, promoting >= 1024 GiB to TiB
 * with fixed decimal precision matching Core ByteSizeFormatter.FormatFromGiB(..., binary: true).
 */
export function formatBinaryFromGiB(gib, decimals = 1) {
  const num = Number(gib);
  if (!Number.isFinite(num) || num <= 0) return '0 B';
  const parsedDec = decimals === undefined || decimals === null ? 1 : Number(decimals);
  const clamped = Math.max(0, Math.min(2, Number.isFinite(parsedDec) ? parsedDec : 1));
  if (num >= 1024) return `${(num / 1024).toFixed(clamped)} TiB`;
  if (num >= 1) return `${num.toFixed(clamped)} GiB`;
  const mib = num * 1024;
  if (mib >= 1 && mib < 10) return `${mib.toFixed(clamped)} MiB`;
  return formatBinaryBytes(num * BYTES_PER_GIB, clamped);
}

/**
 * Normalizes decimal unit labels (TB/GB/MB/KB) to binary IEC labels (TiB/GiB/MiB/KiB)
 * and promotes any GB/GiB value >= 1024 to TiB with 1 decimal place.
 */
export function normalizeBinaryStorageUnitText(rawText) {
  const raw = String(rawText ?? '').trim();
  if (!raw || raw === '--') return raw;
  const promoted = raw.replace(/(\d[\d,]*(?:\.\d+)?)\s*(GiB|GB)\b/g, (match, numStr) => {
    const parsed = Number.parseFloat(numStr.replaceAll(',', ''));
    if (Number.isFinite(parsed) && parsed >= 1024) {
      return `${(parsed / 1024).toFixed(1)} TiB`;
    }
    return `${numStr} GiB`;
  });
  return promoted.replace(/\b(TB|GB|MB|KB)\b/g, (u) => ({
    TB: 'TiB',
    GB: 'GiB',
    MB: 'MiB',
    KB: 'KiB'
  }[u] || u));
}

/**
 * Normalizes a single field condition snapshot (handling both camelCase and PascalCase).
 */
export function normalizeConditionSnapshot(raw, defaultSource = 'server') {
  if (!raw || typeof raw !== 'object') {
    return {
      available: false,
      canModify: false,
      reasonCode: 'UnknownSetting',
      reasonArgs: [],
      reason: '',
      requiredState: null,
      isHardUnsupported: false,
      source: defaultSource
    };
  }
  const rawCanModify = pickOwn(raw, 'canModify', 'CanModify');
  const canModify = Boolean(rawCanModify);
  const rawAvailable = pickOwn(raw, 'available', 'Available');
  const available = typeof rawAvailable === 'boolean' ? rawAvailable : true;
  const rawReasonCode = pickOwn(raw, 'reasonCode', 'ReasonCode');
  const reasonCode = rawReasonCode != null && String(rawReasonCode).trim() !== ''
    ? String(rawReasonCode).trim()
    : (canModify ? 'None' : '');
  const rawArgs = pickOwn(raw, 'reasonArgs', 'ReasonArgs');
  const reasonArgs = Array.isArray(rawArgs) ? rawArgs.map((item) => String(item ?? '')) : [];
  const rawReason = pickOwn(raw, 'reason', 'Reason');
  const reason = rawReason != null ? String(rawReason).trim() : '';
  const rawReqState = pickOwn(raw, 'requiredState', 'RequiredState');
  const requiredState = rawReqState != null && String(rawReqState).trim() !== ''
    ? String(rawReqState).trim()
    : null;
  const rawHard = pickOwn(raw, 'isHardUnsupported', 'IsHardUnsupported');
  const isHardUnsupported = Boolean(rawHard);
  const rawSource = pickOwn(raw, 'source');
  const source = rawSource === 'server' || rawSource === 'local' ? rawSource : defaultSource;
  return {
    available,
    canModify,
    reasonCode,
    reasonArgs,
    reason,
    requiredState,
    isHardUnsupported,
    source
  };
}

/**
 * Normalizes VmWorkspaceConditionsSnapshot (unwrapping ApiResponse<T> defensively if needed,
 * supporting both camelCase and PascalCase).
 */
export function normalizeWorkspaceConditions(raw) {
  if (!raw || typeof raw !== 'object') return null;
  let payload = raw;
  const successFlag = pickOwn(raw, 'success', 'Success');
  if (successFlag === false) return null;
  const hasDataFlag = pickOwn(raw, 'hasData', 'HasData');
  const innerData = pickOwn(raw, 'data', 'Data');
  if (hasDataFlag !== undefined || innerData !== undefined) {
    if (hasDataFlag === false || !innerData || typeof innerData !== 'object') return null;
    payload = innerData;
  }
  const rawFields = pickOwn(payload, 'fields', 'Fields');
  if (!rawFields || typeof rawFields !== 'object') return null;
  const fields = Object.create(null);
  for (const key of Object.keys(rawFields)) {
    if (FORBIDDEN_KEYS.has(key)) continue;
    const entry = rawFields[key];
    if (entry && typeof entry === 'object') {
      fields[key] = normalizeConditionSnapshot(entry, 'server');
    }
  }
  const rawGen = pickOwn(payload, 'generation', 'Generation');
  const genNum = rawGen === null || rawGen === undefined || rawGen === '' ? null : Number(rawGen);
  return {
    vmId: String(pickOwn(payload, 'vmId', 'VmId') ?? '').trim(),
    state: normalizeVmState(pickOwn(payload, 'state', 'State')),
    generation: Number.isFinite(genNum) ? genNum : null,
    configurationVersion: String(pickOwn(payload, 'configurationVersion', 'ConfigurationVersion') ?? '').trim(),
    vmRevision: String(pickOwn(payload, 'vmRevision', 'VmRevision') ?? '').trim(),
    fields
  };
}

/**
 * Pure isomorphic local condition evaluator (used in Demo / offline mode and when the server
 * has not yet supplied an authoritative field entry). Matches Core condition rules 100%.
 */
export function evaluateLocalFieldCondition(fieldKey, vm, ctxOrDetail = null) {
  const key = String(fieldKey ?? '').trim();
  const ctx = ctxOrDetail && typeof ctxOrDetail === 'object' ? ctxOrDetail : {};
  const genRaw = pickOwn(ctx, 'generation', 'Generation') ?? vm?.generation ?? vm?.gen ?? 2;
  const generation = Number(genRaw) === 1 ? 1 : 2;
  const isGen1 = generation === 1;
  const vmVersion = pickOwn(ctx, 'vmVersion', 'configurationVersion', 'ConfigurationVersion')
    ?? vm?.version
    ?? vm?.versionText
    ?? '';
  const poweredOff = isVmPoweredOff(vm);
  const offOrRunning = isVmPoweredOffOrRunning(vm);

  const rawArm64 = pickOwn(ctx, 'isArm64Host');
  const hostArchLower = String(pickOwn(ctx, 'hostArch') ?? '').trim().toLowerCase();
  const isArm64Host = typeof rawArm64 === 'boolean' ? rawArm64 : hostArchLower.includes('arm');
  const rawIntel = pickOwn(ctx, 'isIntelHost');
  const cpuModelLower = String(pickOwn(ctx, 'hostCpuModel') ?? '').trim().toLowerCase();
  const isIntelHost = typeof rawIntel === 'boolean'
    ? rawIntel
    : isArm64Host
      ? false
      : (cpuModelLower ? cpuModelLower.includes('intel') : true);

  const allow = () => makeLocalCondition({ available: true, canModify: true, reasonCode: 'None' });
  const deny = (reasonCode, reason, extra = {}) =>
    makeLocalCondition({ available: true, canModify: false, reasonCode, reason, ...extra });
  const requireOff = (reason = t('需要先关闭虚拟机')) =>
    (poweredOff ? allow() : deny('PoweredOffRequired', reason, { requiredState: 'PoweredOff' }));
  const requireOffOrRunning = (reason = t('仅在虚拟机已关机或正在运行时可修改此项')) =>
    (offOrRunning ? allow() : deny('PoweredOffOrRunningRequired', reason, { requiredState: 'PoweredOff' }));

  const readNullableBool = (value) => (value === null || value === undefined ? null : Boolean(value));

  switch (key) {
    case 'Power.BatteryEnabled': {
      const avail = hasOwn.call(ctx, 'batteryAvailable')
        ? ctx.batteryAvailable === true
        : hasOwn.call(ctx, 'battery')
          ? ctx.battery != null && (ctx.battery.Available ?? ctx.battery.available) !== false
          : true;
      if (!avail) {
        const isUnsupported = hasOwn.call(ctx, 'batteryAvailable')
          ? ctx.batteryAvailable === false
          : (ctx.battery != null && (ctx.battery.Available ?? ctx.battery.available) === false);
        return deny(
          'HostSettingMissing',
          isUnsupported ? t('当前虚拟机不支持电池透传') : t('当前无法读取此设置'),
          { available: false, isHardUnsupported: isUnsupported }
        );
      }
      return requireOff();
    }

    case 'Power.EnableHibernation': {
      const avail = hasOwn.call(ctx, 'hibernationAvailable')
        ? ctx.hibernationAvailable === true
        : hasOwn.call(ctx, 'enableHibernation')
          ? ctx.enableHibernation !== null && ctx.enableHibernation !== undefined
          : true;
      if (!avail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      return requireOff();
    }

    case 'Power.TurnOffOnGuestRestart': {
      const avail = hasOwn.call(ctx, 'turnOffOnGuestRestartAvailable')
        ? ctx.turnOffOnGuestRestartAvailable === true
        : hasOwn.call(ctx, 'turnOffOnGuestRestart')
          ? ctx.turnOffOnGuestRestart !== null && ctx.turnOffOnGuestRestart !== undefined
          : true;
      if (!avail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      return requireOffOrRunning();
    }

    case 'Console.BasicEnabled': {
      if (isGen1) return deny('RequiresGeneration2', t('仅支持第 2 代虚拟机'), { isHardUnsupported: true });
      const avail = hasOwn.call(ctx, 'consoleSupportAvailable')
        ? ctx.consoleSupportAvailable === true
        : hasOwn.call(ctx, 'consoleSupportEnabled')
          ? ctx.consoleSupportEnabled !== null && ctx.consoleSupportEnabled !== undefined
          : true;
      if (!avail || ctx.secAvailable === false) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      const shielded = Boolean(ctx.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded ?? false);
      if (shielded) {
        return deny(
          'ShieldedLocked',
          t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
        );
      }
      return requireOff();
    }

    case 'Console.LockOnDisconnect': {
      const avail = hasOwn.call(ctx, 'lockOnDisconnectAvailable')
        ? ctx.lockOnDisconnectAvailable === true
        : hasOwn.call(ctx, 'lockOnDisconnect')
          ? ctx.lockOnDisconnect !== null && ctx.lockOnDisconnect !== undefined
          : true;
      if (!avail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      return requireOffOrRunning();
    }

    case 'Console.Resolution': {
      const consoleAvail = hasOwn.call(ctx, 'consoleSupportAvailable')
        ? ctx.consoleSupportAvailable === true
        : hasOwn.call(ctx, 'consoleSupportEnabled')
          ? ctx.consoleSupportEnabled !== null && ctx.consoleSupportEnabled !== undefined
          : true;
      if (!consoleAvail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      const shielded = !isGen1 && Boolean(ctx.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded ?? false);
      if (shielded) {
        return deny(
          'ShieldedLocked',
          t('已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台')
        );
      }
      const consoleEnabled = hasOwn.call(ctx, 'consoleEnabled')
        ? Boolean(ctx.consoleEnabled)
        : hasOwn.call(ctx, 'consoleSupportEnabled')
          ? Boolean(ctx.consoleSupportEnabled)
          : true;
      if (!consoleEnabled) {
        return deny(
          'ConsoleDisabled',
          t('已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率')
        );
      }
      const resKnown = hasOwn.call(ctx, 'resolutionKnown')
        ? ctx.resolutionKnown !== false
        : hasOwn.call(ctx, 'displayResolution')
          ? ctx.displayResolution != null && ctx.displayResolution.isKnownResolution !== false
          : true;
      if (!resKnown) {
        return deny('UnknownResolution', t('当前分辨率策略未知或无法读取，暂不支持修改'), { available: false });
      }
      return requireOff();
    }

    case 'Console.EnhancedClipboard': {
      if (isGen1) {
        return deny('RequiresGeneration2', t('第 1 代虚拟机仅支持基本会话，无法配置增强会话资源'), { isHardUnsupported: true });
      }
      const shielded = Boolean(ctx.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded ?? false);
      if (shielded) {
        return deny(
          'ShieldedLocked',
          t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
        );
      }
      const consoleEnabled = hasOwn.call(ctx, 'consoleEnabled')
        ? Boolean(ctx.consoleEnabled)
        : hasOwn.call(ctx, 'consoleSupportEnabled')
          ? Boolean(ctx.consoleSupportEnabled)
          : true;
      if (!consoleEnabled) {
        return deny('ConsoleDisabled', t('已关闭“启用控制台”，开启控制台后才可使用增强会话'));
      }
      return allow();
    }

    case 'Compat.BootPciExpress': {
      if (isGen1) {
        return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持通过 UEFI 加载 vPCI 驱动引导'), { isHardUnsupported: true });
      }
      if (hasOwn.call(ctx, 'pcie') && ctx.pcie == null) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      const bootAvail = hasOwn.call(ctx, 'bootPciExpressAvailable')
        ? ctx.bootPciExpressAvailable === true
        : (ctx.pcie ? (ctx.pcie.BootPciExpressAvailable ?? ctx.pcie.bootPciExpressAvailable) !== false : true);
      if (!bootAvail) {
        return deny('HostSettingMissing', t('当前宿主机或虚拟机版本不支持 PCIe 设备引导'), { available: false, isHardUnsupported: true });
      }
      return requireOff();
    }

    case 'Compat.AllowFullScsiCommandSet': {
      const avail = hasOwn.call(ctx, 'fullScsiAvailable')
        ? ctx.fullScsiAvailable === true
        : hasOwn.call(ctx, 'allowFullScsiCommandSet')
          ? ctx.allowFullScsiCommandSet !== null && ctx.allowFullScsiCommandSet !== undefined
          : true;
      if (!avail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      if (!poweredOff) {
        return requireOff();
      }
      const fullScsiEnabled = Boolean(
        hasOwn.call(ctx, 'fullScsiEnabled')
          ? ctx.fullScsiEnabled
          : ctx.allowFullScsiCommandSet
      );
      if (!isGen1 && !fullScsiEnabled) {
        const shielded = hasOwn.call(ctx, 'shielded')
          ? readNullableBool(ctx.shielded)
          : readNullableBool(ctx.sec?.Shielded ?? ctx.sec?.shielded ?? ctx.vtpm?.Shielded ?? ctx.vtpm?.shielded);
        const vbsOptOut = hasOwn.call(ctx, 'vbsOptOut')
          ? readNullableBool(ctx.vbsOptOut)
          : readNullableBool(ctx.vtpm?.VirtualizationBasedSecurityOptOut ?? ctx.vtpm?.virtualizationBasedSecurityOptOut);
        if (shielded === null || vbsOptOut === null) {
          return deny('SecurityStateUnavailable', t('当前无法读取安全与 VBS 状态，暂不可启用'));
        }
        if (shielded === true) {
          return deny(
            'ShieldedLocked',
            t('已在“高级 → 安全”开启受防护模式，需先关闭受防护模式并前往“设备 → vTPM”开启“禁用 VBS”')
          );
        }
        if (vbsOptOut !== true) {
          return deny(
            'RequiresVbsOptOut',
            t('需先前往“设备 → vTPM”开启“禁用 VBS”后才能启用')
          );
        }
      }
      return allow();
    }

    case 'Compat.NumLock': {
      const avail = hasOwn.call(ctx, 'numLockAvailable')
        ? ctx.numLockAvailable === true
        : hasOwn.call(ctx, 'numLock')
          ? ctx.numLock !== null && ctx.numLock !== undefined
          : true;
      if (!avail) {
        return deny('HostSettingMissing', t('当前无法读取此设置'), { available: false });
      }
      return requireOff();
    }

    case 'Security.SecureBoot':
    case 'Security.SecureBootTemplate': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持安全启动'), { isHardUnsupported: true });
      const secAvail = hasOwn.call(ctx, 'secAvailable') ? ctx.secAvailable === true : (!hasOwn.call(ctx, 'sec') || ctx.sec != null);
      if (!secAvail) return deny('HostSettingMissing', t('当前无法读取安全设置'), { available: false });
      if (!poweredOff) return requireOff();
      if (Boolean(ctx.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定，需先关闭受防护模式才能更改'));
      }
      return allow();
    }

    case 'Security.Encryption': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持状态与迁移加密'), { isHardUnsupported: true });
      const secAvail = hasOwn.call(ctx, 'secAvailable') ? ctx.secAvailable === true : (!hasOwn.call(ctx, 'sec') || ctx.sec != null);
      if (!secAvail) return deny('HostSettingMissing', t('当前无法读取安全设置'), { available: false });
      if (!poweredOff) return requireOff();
      if (Boolean(ctx.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定开启'));
      }
      return allow();
    }

    case 'Security.Shielding': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持受防护模式'), { isHardUnsupported: true });
      const secAvail = hasOwn.call(ctx, 'secAvailable') ? ctx.secAvailable === true : (!hasOwn.call(ctx, 'sec') || ctx.sec != null);
      if (!secAvail) return deny('HostSettingMissing', t('当前无法读取安全设置'), { available: false });
      return requireOff();
    }

    case 'Security.Tpm': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持 vTPM'), { isHardUnsupported: true });
      if (!poweredOff) return requireOff(t('关闭虚拟机后可修改'));
      if (Boolean(ctx.shielded ?? ctx.vtpm?.Shielded ?? ctx.vtpm?.shielded ?? ctx.sec?.Shielded ?? ctx.sec?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定开启'));
      }
      return allow();
    }

    case 'Vtpm.ManageKeys': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持'), { isHardUnsupported: true });
      return requireOff(t('关闭虚拟机后可修改'));
    }

    case 'Vtpm.BindToHostTpm': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持'), { isHardUnsupported: true });
      if (!poweredOff) return requireOff(t('关闭虚拟机后可修改'));
      if (Boolean(ctx.shielded ?? ctx.vtpm?.Shielded ?? ctx.vtpm?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定'));
      }
      const rawVal = hasOwn.call(ctx, 'bindToHostTpm') ? ctx.bindToHostTpm : (ctx.vtpm?.BindToHostTpm ?? ctx.vtpm?.bindToHostTpm);
      if (rawVal === null) {
        return deny('HostSettingMissing', t('当前宿主机未提供可识别的策略值'), { available: false, isHardUnsupported: true });
      }
      const tpmOn = hasOwn.call(ctx, 'tpmEnabled') ? Boolean(ctx.tpmEnabled) : Boolean(ctx.vtpm?.TpmEnabled ?? ctx.vtpm?.tpmEnabled ?? true);
      if (!tpmOn) {
        return deny('RequiresTpm', t('需先开启 vTPM 后才可修改'));
      }
      return allow();
    }

    case 'Vtpm.VbsOptOut': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持'), { isHardUnsupported: true });
      if (!poweredOff) return requireOff(t('关闭虚拟机后可修改'));
      if (Boolean(ctx.shielded ?? ctx.vtpm?.Shielded ?? ctx.vtpm?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定'));
      }
      const rawVal = hasOwn.call(ctx, 'vbsOptOut')
        ? ctx.vbsOptOut
        : (ctx.vtpm?.VirtualizationBasedSecurityOptOut ?? ctx.vtpm?.virtualizationBasedSecurityOptOut);
      if (rawVal === null) {
        return deny('HostSettingMissing', t('当前宿主机未提供可识别的策略值'), { available: false, isHardUnsupported: true });
      }
      return allow();
    }

    case 'Vtpm.Migratable': {
      if (isGen1) return deny('RequiresGeneration2', t('仅第 2 代虚拟机支持'), { isHardUnsupported: true });
      if (!poweredOff) return requireOff(t('关闭虚拟机后可修改'));
      if (Boolean(ctx.shielded ?? ctx.vtpm?.Shielded ?? ctx.vtpm?.shielded)) {
        return deny('ShieldedLocked', t('已由受防护模式锁定'));
      }
      const rawVal = hasOwn.call(ctx, 'migratableDisabled')
        ? ctx.migratableDisabled
        : (ctx.vtpm?.MigrationDisabled ?? ctx.vtpm?.migrationDisabled);
      if (rawVal === null) {
        return deny('HostSettingMissing', t('当前宿主机未提供可识别的策略值'), { available: false, isHardUnsupported: true });
      }
      return allow();
    }

    case 'Boot.BootOrder':
      return isGen1 ? requireOff() : requireOffOrRunning();

    case 'Serial.Ports':
    case 'Mmio.Settings':
    case 'Network.StaticMac':
    case 'Gpu.Partitions':
      return requireOff();

    case 'Checkpoints.Enabled':
    case 'Network.TeamingAllowed':
    case 'Network.SriovEnabled':
      return requireOffOrRunning();

    case 'Network.AddSynthetic':
      return isGen1
        ? requireOff()
        : requireOffOrRunning(t('仅在虚拟机已关机或正在运行时可添加网卡'));

    case 'Network.AddLegacy':
      if (!isGen1) {
        return deny('RequiresGeneration1', t('第 2 代虚拟机不支持旧版网卡'), { isHardUnsupported: true });
      }
      return requireOff(t('关闭第 1 代虚拟机后可添加旧版网卡'));

    default:
      break;
  }

  if (key.startsWith('Processor.')) {
    const prop = key.slice('Processor.'.length);
    if (!hasSupportedProp(ctx.processorSupportedProps, prop, PROCESSOR_WMI_ALIASES)) {
      return deny('HostSettingMissing', t('当前宿主机或虚拟机版本不支持此项'), { available: false, isHardUnsupported: true });
    }
    const minVer = PROCESSOR_MIN_VERSIONS[prop];
    if (minVer && vmVersion && isVmVersionBelow(vmVersion, minVer)) {
      return deny('VmConfigVersionTooLow', tf('需要虚拟机配置版本 {0} 或更高', minVer), {
        isHardUnsupported: false,
        reasonArgs: [minVer]
      });
    }
    if (prop === 'ExposeVirtualizationExtensions' && isArm64Host) {
      const nestedOn = Boolean(
        ctx.nestedEnabled ?? ctx.procRaw?.ExposeVirtualizationExtensions ?? ctx.procRaw?.exposeVirtualizationExtensions ?? false
      );
      if (!nestedOn) {
        return deny('NestedVirtualizationUnsupportedOnArm64', t('ARM64 宿主机不支持嵌套虚拟化'), { isHardUnsupported: true });
      }
      return requireOff();
    }
    if (X64_ONLY_PROCESSOR_PROPS.has(prop) && isArm64Host) {
      return deny('RequiresX64', t('当前宿主机架构不支持'), { isHardUnsupported: true });
    }
    if (prop === 'LpiMode' && !isArm64Host && (typeof rawArm64 === 'boolean' || hostArchLower.length > 0)) {
      return deny('RequiresArm64', t('当前宿主机架构不支持'), { isHardUnsupported: true });
    }
    if (RUNTIME_PROCESSOR_PROPS.has(prop)) {
      return requireOffOrRunning();
    }
    return requireOff();
  }

  if (key.startsWith('Memory.')) {
    const prop = key.slice('Memory.'.length);
    if (!hasSupportedProp(ctx.memorySupportedProps, prop, MEMORY_WMI_ALIASES)) {
      return deny('HostSettingMissing', t('当前宿主机或虚拟机版本不支持此项'), { available: false, isHardUnsupported: true });
    }
    if (prop === 'SgxEnabled') {
      const sgxOn = Boolean(ctx.sgxEnabled ?? ctx.memRaw?.SgxEnabled ?? ctx.memRaw?.sgxEnabled ?? false);
      if (!isIntelHost && !sgxOn) {
        return deny('RequiresIntel', t('当前宿主机不支持 SGX（仅支持 Intel 处理器）'), { isHardUnsupported: true });
      }
      return requireOff();
    }
    if (SGX_SUB_PROPS.has(prop)) {
      if (!isIntelHost) {
        return deny('RequiresIntel', t('当前宿主机不支持 SGX（仅支持 Intel 处理器）'), { isHardUnsupported: true });
      }
      return requireOff();
    }
    if (prop === 'Startup') {
      const dynOn = Boolean(
        ctx.dynamicMemoryEnabled ?? ctx.memRaw?.DynamicMemoryEnabled ?? ctx.memRaw?.dynamicMemoryEnabled ?? false
      );
      return (!isGen1 && !dynOn) ? requireOffOrRunning() : requireOff();
    }
    if (RUNTIME_MEMORY_PROPS.has(prop)) {
      return requireOffOrRunning();
    }
    return requireOff();
  }

  return deny('UnknownSetting', t('当前无法读取此设置'), { available: false, isHardUnsupported: true });
}

/**
 * Resolves the authoritative modification condition for a VM field.
 * When `detail?.conditions?.fields` holds an own entry for `fieldKey` (Live backend snapshot),
 * that normalized snapshot is returned directly as the single source of truth (server wins).
 * Otherwise falls back to `fallbackFn` if supplied, or `evaluateLocalFieldCondition`.
 */
export function getVmFieldCondition(vm, detail, fieldKey, fallbackFn) {
  const key = String(fieldKey ?? '').trim();
  const condRoot = detail && typeof detail === 'object' ? (detail.conditions ?? detail.Conditions) : null;
  const serverFields = condRoot && typeof condRoot === 'object' ? (condRoot.fields ?? condRoot.Fields) : null;
  if (key && !FORBIDDEN_KEYS.has(key) && serverFields && typeof serverFields === 'object' && hasOwn.call(serverFields, key)) {
    const entry = serverFields[key];
    if (entry && typeof entry === 'object') {
      return normalizeConditionSnapshot(entry, 'server');
    }
  }
  if (typeof fallbackFn === 'function') {
    const fallbackResult = fallbackFn(vm, detail, key);
    if (fallbackResult && typeof fallbackResult === 'object') {
      return normalizeConditionSnapshot(fallbackResult, 'local');
    }
  }
  return evaluateLocalFieldCondition(key, vm, detail);
}
