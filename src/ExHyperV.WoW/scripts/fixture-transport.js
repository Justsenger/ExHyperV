/* Authoritative C#-exported workspace fixture transport for ExHyperV.WoW Demo mode.
 * Loads src/ExHyperV.Core/Contracts/Fixtures/workspace-fixtures.json identically in
 * both Vite/Astro browser bundles and Node ESM test runners. DOM-free.
 */

import workspaceFixturesBundle from '../../ExHyperV.Core/Contracts/Fixtures/workspace-fixtures.json' with { type: 'json' };
import { t, tf, tk } from './i18n.js';
import {
  formatBinaryBytes,
  formatBinaryFromGiB,
  normalizeBinaryStorageUnitText,
  normalizeWorkspaceConditions
} from './vm-conditions.js';
import { isVmRunningState, normalizeVmState } from './vm-state.js';

const hasOwn = Object.prototype.hasOwnProperty;
const FORBIDDEN_KEYS = new Set(['__proto__', 'constructor', 'prototype']);

export const FIXTURE_PRESET_NAMES = Object.freeze([
  'default',
  'saved-shielded',
  'suspended-gen2',
  'off-gen1-x64'
]);

const DEFAULT_SECURE_BOOT_TEMPLATES = Object.freeze([
  { id: '1734c6e8-3154-4dda-ba5f-a874cc483422', name: 'Microsoft Windows' },
  { id: '272e7447-90a4-4563-a4b9-8e4ab00526ce', name: 'Microsoft UEFI Certificate Authority' },
  { id: '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3', name: 'Open Source Shielded VM' }
]);

const STATE_LABEL_MAP = Object.freeze({
  Running: tk('运行中'),
  PoweredOff: tk('已关机'),
  Saved: tk('已保存'),
  FastSaved: tk('已保存'),
  Hibernated: tk('已休眠'),
  Suspended: tk('已暂停'),
  Starting: tk('正在启动'),
  WaitingToStart: tk('正在启动'),
  Stopping: tk('正在停止'),
  ShuttingDown: tk('正在关机'),
  ForceShuttingDown: tk('正在关机'),
  Saving: tk('正在保存'),
  FastSaving: tk('正在保存'),
  Suspending: tk('正在暂停'),
  Resuming: tk('正在恢复')
});

function pickOwn(obj, ...keys) {
  if (!obj || typeof obj !== 'object') return undefined;
  for (const key of keys) {
    if (!FORBIDDEN_KEYS.has(key) && hasOwn.call(obj, key) && obj[key] !== undefined) {
      return obj[key];
    }
  }
  return undefined;
}

function toNullableBool(value) {
  return value === null || value === undefined ? null : Boolean(value);
}

function toFiniteNumber(value, fallback = null) {
  if (value === null || value === undefined || value === '') return fallback;
  const num = Number(value);
  return Number.isFinite(num) ? num : fallback;
}

function toPascalKey(key) {
  if (!key) return '';
  return key.charAt(0).toUpperCase() + key.slice(1);
}

function cloneSafe(value) {
  if (value === null || value === undefined || typeof value !== 'object') return value;
  return structuredClone(value);
}

function getRawPresetsMap() {
  const raw = pickOwn(workspaceFixturesBundle, 'presets', 'Presets');
  if (!raw || typeof raw !== 'object') return Object.create(null);
  const map = Object.create(null);
  if (Array.isArray(raw)) {
    for (const item of raw) {
      const id = String(pickOwn(item, 'id', 'Id') ?? '').trim().toLowerCase();
      if (id && !FORBIDDEN_KEYS.has(id)) {
        map[id] = item;
      }
    }
    return map;
  }
  for (const key of Object.keys(raw)) {
    if (FORBIDDEN_KEYS.has(key)) continue;
    const item = raw[key];
    if (item && typeof item === 'object') {
      map[key.trim().toLowerCase()] = item;
    }
  }
  return map;
}

function readAmbientSearch() {
  try {
    if (typeof window !== 'undefined' && window?.location && typeof window.location.search === 'string') {
      return window.location.search;
    }
  } catch {
    // Ignore restricted location reads in sandboxed environments.
  }
  try {
    if (typeof location !== 'undefined' && location && typeof location.search === 'string') {
      return location.search;
    }
  } catch {
    // Ignore restricted location reads in sandboxed environments.
  }
  return '';
}

function formatMacColon(raw = '', fallbackIdx = 0) {
  const clean = String(raw || '').replace(/[^0-9a-fA-F]/g, '').toUpperCase();
  if (clean.length === 12) {
    return clean.match(/.{1,2}/g).join(':');
  }
  const tail = (0x0b + fallbackIdx).toString(16).toUpperCase().padStart(2, '0');
  return raw ? String(raw) : `00:15:5D:01:2A:${tail}`;
}

function formatMacCompact(raw = '', fallbackIdx = 0) {
  const clean = String(raw || '').replace(/[^0-9a-fA-F]/g, '').toUpperCase();
  if (clean.length === 12) return clean;
  const tail = (0x0b + fallbackIdx).toString(16).toUpperCase().padStart(2, '0');
  return `00155D012A${tail}`;
}

function basenameOfPath(filePath) {
  const s = String(filePath || '').trim();
  if (!s) return '';
  const parts = s.split(/[\\/]/).filter(Boolean);
  return parts.length > 0 ? parts[parts.length - 1] : s;
}

function resolveOsImage(osType, fallbackImage = '/ui-design/os/Windows.svg') {
  const raw = String(osType || '').trim();
  if (!raw) return fallbackImage;
  const safe = raw.replace(/[^a-zA-Z0-9_-]/g, '');
  if (!safe) return fallbackImage;
  return `/ui-design/os/${safe}.svg`;
}

function normalizeStateLabel(canonicalState) {
  return hasOwn.call(STATE_LABEL_MAP, canonicalState)
    ? STATE_LABEL_MAP[canonicalState]
    : tk('未知');
}

function normalizeHost(rawHost) {
  const h = rawHost && typeof rawHost === 'object' ? rawHost : {};
  const rawArch = String(pickOwn(h, 'architecture', 'Architecture', 'arch', 'Arch') ?? '').trim();
  const archLower = rawArch.toLowerCase();
  const explicitArm64 = pickOwn(h, 'isArm64', 'IsArm64');
  const isArm64 = typeof explicitArm64 === 'boolean'
    ? explicitArm64
    : archLower.includes('arm');
  const explicitIntel = pickOwn(h, 'isIntel', 'IsIntel');
  const isIntel = typeof explicitIntel === 'boolean'
    ? explicitIntel
    : false;
  const architecture = rawArch || (isArm64 ? 'ARM64' : 'X64');
  const logicalCores = toFiniteNumber(
    pickOwn(h, 'logicalProcessorCount', 'LogicalProcessorCount', 'logicalCores', 'LogicalCores', 'threads', 'Threads'),
    null
  );
  const cpuModel = String(pickOwn(h, 'cpuModel', 'CpuModel', 'cpu', 'Cpu') ?? '').trim();
  const memoryMiB = toFiniteNumber(pickOwn(h, 'memoryMiB', 'MemoryMiB', 'memoryMb', 'MemoryMb'), null);
  const rawSwitches = pickOwn(h, 'switches', 'Switches');
  const switches = Array.isArray(rawSwitches) ? rawSwitches.map((s) => String(s ?? '').trim()).filter(Boolean) : [];
  return {
    name: String(pickOwn(h, 'name', 'Name') ?? 'ExHyperV-Host').trim() || 'ExHyperV-Host',
    architecture,
    isIntel,
    isArm64,
    hardwareIsolationSupported: Boolean(pickOwn(h, 'hardwareIsolationSupported', 'HardwareIsolationSupported') ?? false),
    ...(logicalCores !== null ? { logicalCores, logicalProcessorCount: logicalCores } : {}),
    ...(cpuModel ? { cpuModel } : {}),
    ...(memoryMiB !== null ? { memoryMiB } : {}),
    ...(switches.length > 0 ? { switches } : {})
  };
}

function normalizeResolutionType(rawType) {
  if (rawType === null || rawType === undefined || rawType === '') return null;
  if (typeof rawType === 'number') return Number.isFinite(rawType) ? rawType : null;
  const trimmed = String(rawType).trim();
  if (!trimmed) return null;
  if (/^\d+$/.test(trimmed)) return Number(trimmed);
  const lower = trimmed.toLowerCase();
  if (lower === 'maximum' || lower === 'max') return 2;
  if (lower === 'single' || lower === 'fixed') return 3;
  if (lower === 'default' || lower === 'auto') return 4;
  if (lower === 'unknown' || lower === 'none') return 0;
  return null;
}

function normalizeVhdType(rawType, pathStr = '', parentPath = '') {
  const s = String(rawType || '').trim();
  const lower = s.toLowerCase();
  if (
    lower === 'differencing' ||
    lower.includes('differencing') ||
    s.includes('差异') ||
    s.includes('差分') ||
    Boolean(parentPath) ||
    /\.(avhdx|avhd)$/i.test(pathStr)
  ) {
    return { vhdType: 'Differencing', label: tk('差异'), shortLabel: tk('差异') };
  }
  if (lower === 'fixed' || lower.includes('fixed') || s.includes('固定')) {
    return { vhdType: 'Fixed', label: tk('固定大小'), shortLabel: tk('固定') };
  }
  return { vhdType: 'Dynamic', label: tk('动态扩展'), shortLabel: tk('动态') };
}

function formatFixtureSizeText(rawItem, fieldKind) {
  if (fieldKind === 'capacity') {
    const txt = pickOwn(rawItem, 'capacityText', 'CapacityText');
    if (txt) return normalizeBinaryStorageUnitText(String(txt));
    const capGib = toFiniteNumber(pickOwn(rawItem, 'capacityGiB', 'CapacityGiB', 'sizeGiB', 'SizeGiB', 'maxSizeGiB', 'MaxSizeGiB'));
    if (capGib !== null && capGib > 0) return formatBinaryFromGiB(capGib, Number.isInteger(capGib) && capGib < 1024 ? 0 : 1);
    const capBytes = toFiniteNumber(pickOwn(rawItem, 'capacityBytes', 'CapacityBytes', 'sizeBytes', 'SizeBytes'));
    if (capBytes !== null && capBytes > 0) return formatBinaryBytes(capBytes, 1);
    return '';
  }
  const txt = pickOwn(rawItem, 'sizeText', 'SizeText', 'fileSizeText', 'FileSizeText');
  if (txt) return normalizeBinaryStorageUnitText(String(txt));
  const fileGib = toFiniteNumber(pickOwn(rawItem, 'fileSizeGiB', 'FileSizeGiB', 'usedSizeGiB', 'UsedSizeGiB', 'sizeGiB', 'SizeGiB'));
  if (fileGib !== null && fileGib > 0) return formatBinaryFromGiB(fileGib, Number.isInteger(fileGib) && fileGib < 1024 ? 0 : 1);
  const fileBytes = toFiniteNumber(pickOwn(rawItem, 'fileSizeBytes', 'FileSizeBytes', 'sizeBytes', 'SizeBytes'));
  if (fileBytes !== null && fileBytes > 0) return formatBinaryBytes(fileBytes, 1);
  return '';
}

function normalizeFixtureStorageItems(rawStorage, generation, templateStorage = []) {
  const list = Array.isArray(rawStorage) ? rawStorage : [];
  if (list.length === 0) {
    return Array.isArray(templateStorage) && templateStorage.length > 0 ? cloneSafe(templateStorage) : [];
  }
  const tplList = Array.isArray(templateStorage) ? templateStorage : [];
  const defaultCtrl = generation === 1 ? 'IDE' : 'SCSI';

  return list.map((raw, idx) => {
    const ctrlType = String(pickOwn(raw, 'controllerType', 'ControllerType') || defaultCtrl).toUpperCase();
    const ctrlNum = toFiniteNumber(pickOwn(raw, 'controllerNumber', 'ControllerNumber'), 0);
    const ctrlLoc = toFiniteNumber(pickOwn(raw, 'controllerLocation', 'ControllerLocation'), idx);
    const rawPath = String(pickOwn(raw, 'path', 'Path') ?? '').trim();
    const parentPath = String(pickOwn(raw, 'parentPath', 'ParentPath') ?? '').trim();
    const rawDriveType = String(pickOwn(raw, 'driveType', 'DriveType') || 'HardDisk').trim();
    const isDvd = rawDriveType.toLowerCase().includes('dvd') || rawDriveType.toLowerCase().includes('optical');
    const isPhysical = Boolean(pickOwn(raw, 'isPhysical', 'IsPhysical')) ||
      String(pickOwn(raw, 'diskType', 'DiskType') || '').toLowerCase() === 'physical';
    const hasIsoMedia = isDvd
      ? Boolean(pickOwn(raw, 'hasIsoMedia', 'HasIsoMedia') ?? rawPath.length > 0)
      : false;

    const matchedTpl = tplList.find((it) => {
      if (!it) return false;
      if (rawPath && it.path && String(it.path).toLowerCase() === rawPath.toLowerCase()) return true;
      return (
        String(it.controllerType || '').toUpperCase() === ctrlType &&
        Number(it.controllerNumber ?? -1) === ctrlNum &&
        Number(it.controllerLocation ?? -1) === ctrlLoc
      );
    });

    const vhdMeta = normalizeVhdType(pickOwn(raw, 'vhdType', 'VhdType', 'vhdFormat', 'VhdFormat'), rawPath, parentPath);
    const diskType = isPhysical
      ? 'Physical'
      : isDvd
        ? (hasIsoMedia ? 'Virtual' : 'Empty')
        : 'Virtual';
    const rawDisplayName = String(pickOwn(raw, 'displayName', 'DisplayName', 'name', 'Name') ?? '').trim();
    const displayName = rawDisplayName ||
      basenameOfPath(rawPath) ||
      matchedTpl?.displayName ||
      (isDvd ? tk('光驱') : tk('虚拟磁盘.vhdx'));
    const capacityText = formatFixtureSizeText(raw, 'capacity') || matchedTpl?.capacityText || '';
    const sizeText = formatFixtureSizeText(raw, 'file') || matchedTpl?.sizeText || capacityText;
    const diskNumber = toFiniteNumber(pickOwn(raw, 'diskNumber', 'DiskNumber'), matchedTpl?.diskNumber);
    const serialNumber = String(pickOwn(raw, 'serialNumber', 'SerialNumber') ?? matchedTpl?.serialNumber ?? '').trim();
    const diffDepth = toFiniteNumber(
      pickOwn(raw, 'diffDepth', 'DiffDepth'),
      matchedTpl?.diffDepth ?? (vhdMeta.vhdType === 'Differencing' ? 1 : 0)
    );

    return {
      ...(matchedTpl ? cloneSafe(matchedTpl) : {}),
      id: String(pickOwn(raw, 'id', 'Id') || matchedTpl?.id || `st-${ctrlType.toLowerCase()}-${ctrlNum}-${ctrlLoc}`),
      driveType: isDvd ? 'DvdDrive' : 'HardDisk',
      diskType,
      vhdType: isDvd ? 'ISO' : isPhysical ? 'Physical' : vhdMeta.vhdType,
      vhdFormat: isDvd || isPhysical ? (matchedTpl?.vhdFormat || '') : vhdMeta.label,
      displayName,
      sizeText: isDvd && !hasIsoMedia ? '' : sizeText,
      capacityText: isDvd && !hasIsoMedia ? '' : capacityText,
      controllerType: ctrlType,
      controllerNumber: ctrlNum,
      controllerLocation: ctrlLoc,
      path: rawPath,
      parentPath,
      basePath: String(pickOwn(raw, 'basePath', 'BasePath') ?? matchedTpl?.basePath ?? '').trim(),
      diffDepth,
      ...(diskNumber !== null && diskNumber !== undefined ? { diskNumber } : {}),
      ...(serialNumber ? { serialNumber } : {}),
      hasIsoMedia,
      isPassthroughStale: Boolean(pickOwn(raw, 'isPassthroughStale', 'IsPassthroughStale') ?? matchedTpl?.isPassthroughStale ?? false),
      expanded: false
    };
  });
}

function buildDisksFromStorageItems(storageItems = [], prevDisks = []) {
  return (Array.isArray(storageItems) ? storageItems : []).map((item, idx) => {
    const prev = (Array.isArray(prevDisks) ? prevDisks : []).find(
      (d) => d && (d.key === item.id || (item.path && d.path === item.path))
    ) || prevDisks?.[idx] || {};
    const isDvd = item.driveType === 'DvdDrive';
    const isPhysical = item.diskType === 'Physical';
    const vhdMeta = normalizeVhdType(item.vhdType || item.vhdFormat, item.path, item.parentPath);
    const slotLoc = `${item.controllerType || 'SCSI'} ${item.controllerNumber ?? 0}:${item.controllerLocation ?? idx}`;
    const extLabel = /\.vhd$/i.test(item.path || '') ? 'VHD' : 'VHDX';
    return {
      ...prev,
      key: item.id || prev.key || `disk-${idx}`,
      title: item.displayName || (isDvd ? tk('光驱') : tk('虚拟磁盘.vhdx')),
      subtitle: isDvd
        ? (item.hasIsoMedia ? tk('ISO 映像') : tk('空光驱'))
        : isPhysical
          ? tk('物理直通')
          : tf('{0}磁盘', t(vhdMeta.label)),
      driveType: item.driveType || 'HardDisk',
      diskType: item.diskType || 'Virtual',
      vhdType: isDvd ? 'ISO' : isPhysical ? 'Physical' : vhdMeta.vhdType,
      controllerType: item.controllerType || 'SCSI',
      controllerNumber: item.controllerNumber ?? 0,
      controllerLocation: item.controllerLocation ?? idx,
      controllerLoc: slotLoc,
      vhdFormat: isDvd || isPhysical
        ? (prev.vhdFormat || '')
        : `${t(vhdMeta.shortLabel)} ${extLabel}`,
      glyph: isDvd ? '\uE958' : '\uEC59',
      fileSizeText: item.sizeText || prev.fileSizeText || '',
      capacityText: item.capacityText || item.sizeText || prev.capacityText || '',
      ratio: prev.ratio ?? 0.28,
      readRate: prev.readRate || '0 B/s',
      writeRate: prev.writeRate || '0 B/s',
      readIops: prev.readIops ?? 0,
      writeIops: prev.writeIops ?? 0,
      queueLength: prev.queueLength ?? 0,
      ...(item.diskNumber !== undefined ? { diskNumber: item.diskNumber } : {}),
      ...(item.serialNumber ? { serialNumber: item.serialNumber } : {}),
      parentPath: item.parentPath || '',
      basePath: item.basePath || '',
      diffDepth: item.diffDepth ?? 0,
      hasIsoMedia: Boolean(item.hasIsoMedia),
      isPassthroughStale: Boolean(item.isPassthroughStale),
      path: item.path || ''
    };
  });
}

function normalizeFixtureNetworkAdapters(rawNetwork, templateAdapters = []) {
  const list = Array.isArray(rawNetwork) ? rawNetwork : [];
  const tplList = Array.isArray(templateAdapters) ? templateAdapters : [];
  if (list.length === 0) {
    if (tplList.length > 0) return cloneSafe(tplList);
    return [];
  }
  return list.map((raw, idx) => {
    const devId = String(pickOwn(raw, 'deviceId', 'DeviceId', 'id', 'Id', 'key', 'Key') || `net-${idx}`).trim();
    const matchedTpl = tplList.find(
      (a) => a && (a.deviceId === devId || a.id === devId || a.key === devId)
    ) || tplList[idx] || {};
    const isLegacy = Boolean(pickOwn(raw, 'isLegacy', 'IsLegacy') ?? matchedTpl.isLegacy ?? false);
    const switchNameRaw = String(pickOwn(raw, 'switchName', 'SwitchName') ?? '').trim();
    const explicitConnected = pickOwn(raw, 'isConnected', 'IsConnected');
    const isConnected = typeof explicitConnected === 'boolean'
      ? explicitConnected
      : Boolean(switchNameRaw);
    const switchName = isConnected ? (switchNameRaw || matchedTpl.switchName || matchedTpl.subtitle || 'Default Switch') : '';
    const rawMac = pickOwn(raw, 'macAddress', 'MacAddress', 'mac', 'Mac') ?? matchedTpl.macAddress ?? matchedTpl.mac ?? '';
    const macAddress = formatMacColon(rawMac, idx);
    const mac = formatMacCompact(rawMac, idx);
    const rawName = String(pickOwn(raw, 'name', 'Name', 'title', 'Title') ?? '').trim();
    const defaultName = isLegacy
      ? tk('旧版网卡')
      : (idx === 0 ? tk('网络适配器') : tf('网络适配器 {0}', idx + 1));
    const name = rawName || matchedTpl.name || matchedTpl.title || defaultName;
    const rawIpv4 = pickOwn(raw, 'ipv4', 'Ipv4', 'ipAddresses', 'IpAddresses');
    const ipv4 = Array.isArray(rawIpv4)
      ? rawIpv4.map((x) => String(x)).filter(Boolean)
      : rawIpv4
        ? [String(rawIpv4)]
        : (Array.isArray(matchedTpl.ipv4) ? [...matchedTpl.ipv4] : [`172.24.118.${94 + idx}`]);
    const rawIpv6 = pickOwn(raw, 'ipv6', 'Ipv6');
    const ipv6 = Array.isArray(rawIpv6)
      ? rawIpv6.map((x) => String(x)).filter(Boolean)
      : rawIpv6
        ? [String(rawIpv6)]
        : (Array.isArray(matchedTpl.ipv6) ? [...matchedTpl.ipv6] : ['fe80::215:5dff:fe01:2a0b']);

    return {
      ...cloneSafe(matchedTpl),
      key: matchedTpl.key || devId,
      id: devId,
      deviceId: devId,
      name,
      title: name,
      isLegacy,
      isConnected,
      switchName,
      subtitle: isConnected ? (switchName || tk('虚拟交换机')) : tk('未连接'),
      mac,
      macAddress,
      isStaticMac: Boolean(pickOwn(raw, 'isStaticMac', 'IsStaticMac') ?? matchedTpl.isStaticMac ?? false),
      vlanMode: String(pickOwn(raw, 'vlanMode', 'VlanMode') || matchedTpl.vlanMode || 'Off'),
      accessVlanId: toFiniteNumber(pickOwn(raw, 'accessVlanId', 'AccessVlanId'), matchedTpl.accessVlanId ?? 20),
      nativeVlanId: toFiniteNumber(pickOwn(raw, 'nativeVlanId', 'NativeVlanId'), matchedTpl.nativeVlanId ?? 1),
      trunkAllowedVlans: String(pickOwn(raw, 'trunkAllowedVlans', 'TrunkAllowedVlans') ?? matchedTpl.trunkAllowedVlans ?? '10, 20, 30-40'),
      pvlanMode: String(pickOwn(raw, 'pvlanMode', 'PvlanMode') || matchedTpl.pvlanMode || 'Isolated'),
      pvlanPrimaryId: toFiniteNumber(pickOwn(raw, 'pvlanPrimaryId', 'PvlanPrimaryId'), matchedTpl.pvlanPrimaryId ?? 100),
      pvlanSecondaryId: toFiniteNumber(pickOwn(raw, 'pvlanSecondaryId', 'PvlanSecondaryId'), matchedTpl.pvlanSecondaryId ?? 101),
      bandwidthLimitMbps: toFiniteNumber(pickOwn(raw, 'bandwidthLimitMbps', 'BandwidthLimitMbps'), matchedTpl.bandwidthLimitMbps ?? 0),
      stormLimit: toFiniteNumber(pickOwn(raw, 'stormLimit', 'StormLimit'), matchedTpl.stormLimit ?? 0),
      macSpoofing: Boolean(pickOwn(raw, 'macSpoofing', 'MacSpoofing') ?? matchedTpl.macSpoofing ?? false),
      dhcpGuard: Boolean(pickOwn(raw, 'dhcpGuard', 'DhcpGuard') ?? matchedTpl.dhcpGuard ?? false),
      routerGuard: Boolean(pickOwn(raw, 'routerGuard', 'RouterGuard') ?? matchedTpl.routerGuard ?? false),
      teamingAllowed: Boolean(pickOwn(raw, 'teamingAllowed', 'TeamingAllowed') ?? matchedTpl.teamingAllowed ?? false),
      monitorMode: String(pickOwn(raw, 'monitorMode', 'MonitorMode') || matchedTpl.monitorMode || 'None'),
      vmqEnabled: Boolean(pickOwn(raw, 'vmqEnabled', 'VmqEnabled') ?? matchedTpl.vmqEnabled ?? !isLegacy),
      sriovEnabled: Boolean(pickOwn(raw, 'sriovEnabled', 'SriovEnabled') ?? matchedTpl.sriovEnabled ?? false),
      ipsecOffloadEnabled: Boolean(pickOwn(raw, 'ipsecOffloadEnabled', 'IpsecOffloadEnabled') ?? matchedTpl.ipsecOffloadEnabled ?? !isLegacy),
      ipv4,
      ipv6,
      expanded: idx === 0,
      activeSubTab: 'connection',
      advDrawerOpen: false
    };
  });
}

function normalizeFixtureCheckpoints(rawCheckpoints, vmName = 'VM', firstDiskName = '') {
  const cp = rawCheckpoints && typeof rawCheckpoints === 'object' ? rawCheckpoints : {};
  const enabled = pickOwn(cp, 'enabled', 'Enabled');
  const available = pickOwn(cp, 'available', 'Available');
  const rawNodes = pickOwn(cp, 'nodes', 'Nodes');
  const arr = Array.isArray(rawNodes) ? rawNodes : [];
  const baseDisk = firstDiskName || `${vmName || 'VM'}.vhdx`;
  const themes = ['clean', 'desktop', 'terminal', 'gpu', 'live'];

  const nodes = arr.map((node, idx) => {
    const isCurrent = Boolean(pickOwn(node, 'isCurrent', 'IsCurrent') ?? false);
    const parentId = pickOwn(node, 'parentId', 'ParentId') ?? null;
    const explicitType = pickOwn(node, 'type', 'Type', 'nodeType', 'NodeType');
    const rawType = explicitType
      ? String(explicitType).trim()
      : isCurrent
        ? 'Current'
        : parentId === null && idx === 0
          ? 'Origin'
          : 'Snapshot';
    const normalizedType = rawType === 'Origin' || rawType === 'Current' ? rawType : 'Snapshot';
    const rawDate = String(
      pickOwn(node, 'date', 'Date', 'createdAtUtc', 'CreatedAtUtc', 'createdDate', 'CreatedDate', 'createdTime', 'CreatedTime') ?? ''
    ).trim();
    const isoMatch = rawDate.match(/^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}:\d{2})/);
    const date = isoMatch
      ? `${isoMatch[1]} ${isoMatch[2]}`
      : (rawDate ? rawDate.slice(0, 19).replace('T', ' ') : `2026-11-${String(10 + idx).padStart(2, '0')} 12:00:00`);
    const vhdPath = String(pickOwn(node, 'vhdPath', 'VhdPath', 'path', 'Path') ?? '').trim();
    const diskName = String(pickOwn(node, 'diskName', 'DiskName') ?? '').trim() || basenameOfPath(vhdPath) || baseDisk;
    const isHistMounted = Boolean(
      pickOwn(node, 'historicalDisk', 'HistoricalDisk', 'isHistoricalDiskMounted', 'IsHistoricalDiskMounted') ?? false
    );
    const modeRaw = String(
      pickOwn(node, 'mode', 'Mode', 'snapshotType', 'SnapshotType', 'checkpointType', 'CheckpointType') ?? ''
    ).trim().toLowerCase();
    const mode = modeRaw === 'production' || modeRaw === 'productiononly' ? 'production' : 'standard';
    return {
      id: String(pickOwn(node, 'id', 'Id') || `cp-node-${idx}`),
      parentId,
      name: String(pickOwn(node, 'name', 'Name') || tk('快照')),
      date,
      type: normalizedType,
      mode,
      isCurrent: isCurrent || normalizedType === 'Current',
      historicalDisk: isHistMounted,
      isHistoricalDiskMounted: isHistMounted,
      historicalDiskPort: String(pickOwn(node, 'historicalDiskPort', 'HistoricalDiskPort') || 'SCSI 0:1'),
      diskName,
      diskSizeGb: toFiniteNumber(pickOwn(node, 'diskSizeGb', 'DiskSizeGb', 'diskSizeGiB', 'DiskSizeGiB'), idx === 0 ? 32.0 : 4.2),
      vhdPath,
      thumbTheme: String(pickOwn(node, 'thumbTheme', 'ThumbTheme') || (normalizedType === 'Current' ? 'live' : themes[idx % themes.length])),
      note: String(pickOwn(node, 'note', 'Note') ?? vhdPath ?? '')
    };
  });

  return {
    enabled: enabled !== false,
    available: available !== false,
    hasExplicitNodes: Array.isArray(rawNodes),
    nodes
  };
}

function buildSummaryConfigText(cores, memoryGb, disks) {
  const safeCores = Math.max(0, Number(cores) || 0);
  const memNum = Number(memoryGb) || 0;
  const memText = memNum >= 1
    ? `${Number.isInteger(memNum) ? memNum : memNum.toFixed(1)} GB`
    : memNum > 0
      ? `${Math.max(1, Math.round(memNum * 1024))} MB`
      : '0 GB';
  const diskSpecs = (Array.isArray(disks) ? disks : [])
    .filter((d) => d && d.driveType !== 'DvdDrive')
    .map((d) => {
      const cap = String(d.capacityText || d.fileSizeText || '').trim();
      return cap && cap !== '--' ? normalizeBinaryStorageUnitText(cap) : '';
    })
    .filter(Boolean)
    .slice(0, 3);
  const parts = [tf('{0} 核', safeCores), memText];
  if (diskSpecs.length > 0) parts.push(diskSpecs.join(' + '));
  return parts.join(' / ');
}

function buildBootEntries(vmId, generation, disks = [], adapters = [], rawBootOrder = null) {
  if (Array.isArray(rawBootOrder) && rawBootOrder.length > 0) {
    return rawBootOrder.map((entry, idx) => {
      const typeStr = String(pickOwn(entry, 'type', 'Type') || '').toLowerCase();
      const glyph = typeStr.includes('file')
        ? '\uE74C'
        : typeStr.includes('net')
          ? '\uE774'
          : typeStr.includes('dvd') || typeStr.includes('optical')
            ? '\uE958'
            : '\uEDA2';
      return {
        id: String(pickOwn(entry, 'id', 'Id') || `boot-${vmId}-${idx}`),
        name: String(pickOwn(entry, 'displayName', 'DisplayName', 'name', 'Name') || tk('硬盘驱动器')),
        description: String(pickOwn(entry, 'description', 'Description') || ''),
        glyph
      };
    });
  }
  const entries = [];
  if (generation !== 1) {
    entries.push({
      id: `boot-${vmId}-efi`,
      name: tk('固件文件'),
      description: '\\EFI\\Microsoft\\Boot\\bootmgfw.efi',
      glyph: '\uE74C'
    });
  }
  (Array.isArray(disks) ? disks : []).forEach((d, idx) => {
    if (d.driveType === 'DvdDrive') {
      entries.push({
        id: `boot-${vmId}-dvd-${idx}`,
        name: tk('DVD 驱动器'),
        description: d.title || tk('光驱'),
        glyph: '\uE958'
      });
    } else {
      entries.push({
        id: `boot-${vmId}-disk-${idx}`,
        name: tk('硬盘驱动器'),
        description: d.title || tk('虚拟磁盘.vhdx'),
        glyph: '\uEDA2'
      });
    }
  });
  (Array.isArray(adapters) ? adapters : []).forEach((a, idx) => {
    entries.push({
      id: `boot-${vmId}-net-${idx}`,
      name: a.title || a.name || tk('网络适配器'),
      description: a.isConnected === false ? tk('未连接') : (a.switchName || a.subtitle || 'Default Switch'),
      glyph: '\uE774'
    });
  });
  return entries;
}

function scaleWmiPercent(value, defaultPct) {
  const num = toFiniteNumber(value, defaultPct);
  if (num <= 0) return 0;
  return num > 100 ? Math.round(num) : Math.round(num * 1000);
}

function buildProcRaw(rawProc, fallbackCores) {
  const src = rawProc && typeof rawProc === 'object' ? rawProc : {};
  const out = {};
  for (const key of Object.keys(src)) {
    if (FORBIDDEN_KEYS.has(key)) continue;
    const lower = key.toLowerCase();
    if (lower === 'supportedprops') continue;
    out[toPascalKey(key)] = src[key];
  }
  out.Count = Math.max(1, Math.round(toFiniteNumber(pickOwn(src, 'count', 'Count'), fallbackCores || 4)));
  out.Reservation = scaleWmiPercent(pickOwn(src, 'reservation', 'Reservation'), 0);
  out.Limit = scaleWmiPercent(pickOwn(src, 'limit', 'Limit'), 100);
  out.RelativeWeight = Math.max(1, Math.round(toFiniteNumber(pickOwn(src, 'relativeWeight', 'RelativeWeight'), 100)));
  if (out.SmtMode === undefined) {
    out.SmtMode = String(pickOwn(src, 'smtMode', 'SmtMode') || 'Inherit');
  }
  return out;
}

function buildMemRaw(rawMem, fallbackStartupMiB) {
  const src = rawMem && typeof rawMem === 'object' ? rawMem : {};
  const out = {};
  for (const key of Object.keys(src)) {
    if (FORBIDDEN_KEYS.has(key)) continue;
    const lower = key.toLowerCase();
    if (lower === 'supportedprops') continue;
    out[toPascalKey(key)] = src[key];
  }
  const startup = Math.max(32, Math.round(toFiniteNumber(pickOwn(src, 'startup', 'Startup'), fallbackStartupMiB || 2048)));
  out.Startup = startup;
  out.DynamicMemoryEnabled = Boolean(pickOwn(src, 'dynamicMemoryEnabled', 'DynamicMemoryEnabled') ?? false);
  out.Minimum = Math.max(32, Math.round(toFiniteNumber(pickOwn(src, 'minimum', 'Minimum'), Math.min(512, startup))));
  out.Maximum = Math.max(startup, Math.round(toFiniteNumber(pickOwn(src, 'maximum', 'Maximum'), Math.max(16384, startup))));
  out.Buffer = Math.max(5, Math.round(toFiniteNumber(pickOwn(src, 'buffer', 'Buffer'), 20)));
  out.Weight = Math.max(0, Math.round(toFiniteNumber(pickOwn(src, 'weight', 'Weight'), 5000)));
  out.SgxEnabled = Boolean(pickOwn(src, 'sgxEnabled', 'SgxEnabled') ?? false);
  return out;
}

function normalizeErrorSample(raw, key) {
  if (!raw || typeof raw !== 'object') return null;
  const summary = String(pickOwn(raw, 'summary', 'Summary', 'error', 'Error', 'message', 'Message') ?? '').trim();
  const detail = String(pickOwn(raw, 'detail', 'Detail', 'errorDetail', 'ErrorDetail') ?? summary).trim();
  const summaryEn = String(pickOwn(raw, 'summaryEn', 'SummaryEn') ?? '').trim();
  const detailEn = String(pickOwn(raw, 'detailEn', 'DetailEn') ?? '').trim();
  const title = String(pickOwn(raw, 'title', 'Title') ?? '').trim();
  const diagnosticCode = String(pickOwn(raw, 'diagnosticCode', 'DiagnosticCode') ?? '').trim();
  const errorKind = String(pickOwn(raw, 'errorKind', 'ErrorKind') ?? '').trim();
  const code = pickOwn(raw, 'code', 'Code') ?? null;
  const errorSource = String(pickOwn(raw, 'errorSource', 'ErrorSource') ?? '').trim();
  return {
    key,
    id: String(pickOwn(raw, 'id', 'Id') || key),
    ...(title ? { title } : {}),
    summary,
    detail,
    ...(summaryEn ? { summaryEn } : {}),
    ...(detailEn ? { detailEn } : {}),
    diagnosticCode,
    errorKind,
    ...(code !== null ? { code } : {}),
    ...(errorSource ? { errorSource } : {})
  };
}

function matchTemplate(rawVm, templates) {
  if (!Array.isArray(templates) || templates.length === 0) return null;
  const id = String(pickOwn(rawVm, 'id', 'Id') ?? '').trim();
  const guid = String(pickOwn(rawVm, 'guid', 'Guid') ?? '').trim().toLowerCase();
  const name = String(pickOwn(rawVm, 'name', 'Name') ?? '').trim().toLowerCase();
  return (
    templates.find((tpl) => tpl && id && String(tpl.id || '').trim() === id) ||
    templates.find((tpl) => tpl && guid && String(tpl.guid || '').trim().toLowerCase() === guid) ||
    templates.find((tpl) => tpl && name && String(tpl.name || '').trim().toLowerCase() === name) ||
    null
  );
}

/**
 * Returns the raw C#-exported workspace fixtures JSON bundle.
 */
export function getWorkspaceFixturesBundle() {
  return workspaceFixturesBundle;
}

/**
 * Resolves the active fixture preset ID from a URL query string (`?fixture=<name>`),
 * full URL, direct preset name, or ambient `window.location.search`.
 * Falls back to `'default'` when absent or unrecognized.
 */
export function resolveFixturePresetName(searchOrPreset) {
  const presetsMap = getRawPresetsMap();
  const rawInput =
    searchOrPreset === undefined || searchOrPreset === null
      ? readAmbientSearch()
      : String(searchOrPreset);
  const trimmed = rawInput.trim();
  if (!trimmed) return 'default';

  let candidate = '';
  if (/^https?:\/\//i.test(trimmed)) {
    try {
      candidate = new URL(trimmed).searchParams.get('fixture') || '';
    } catch {
      candidate = '';
    }
  } else if (trimmed.startsWith('?') || trimmed.includes('=') || trimmed.includes('&')) {
    try {
      const query = trimmed.startsWith('?') ? trimmed : `?${trimmed}`;
      candidate = new URLSearchParams(query).get('fixture') || '';
    } catch {
      candidate = '';
    }
  } else {
    candidate = trimmed;
  }

  const normalized = candidate.trim().toLowerCase();
  if (!normalized || FORBIDDEN_KEYS.has(normalized)) return 'default';
  if (hasOwn.call(presetsMap, normalized)) return normalized;
  return 'default';
}

/**
 * Returns normalized metadata, host capabilities, and authoritative VM list for a preset.
 */
export function getActiveFixturePreset(searchOrPreset) {
  const presetId = resolveFixturePresetName(searchOrPreset);
  const presetsMap = getRawPresetsMap();
  const raw = presetsMap[presetId] || presetsMap.default || {};
  const rawVms = pickOwn(raw, 'vms', 'Vms');
  const vms = Array.isArray(rawVms) ? rawVms : [];
  const defaultVmId =
    String(pickOwn(raw, 'defaultVmId', 'DefaultVmId') ?? '').trim() ||
    String(pickOwn(vms[0], 'id', 'Id') ?? '').trim() ||
    'vm-test';
  return {
    id: String(pickOwn(raw, 'id', 'Id') || presetId).trim().toLowerCase() || presetId,
    title: String(pickOwn(raw, 'title', 'Title') ?? presetId).trim(),
    description: String(pickOwn(raw, 'description', 'Description') ?? '').trim(),
    defaultVmId,
    host: normalizeHost(pickOwn(raw, 'host', 'Host')),
    vms
  };
}

/**
 * Returns normalized error sample payloads keyed by sample identifier.
 */
export function getFixtureErrorSamples() {
  const rawSamples = pickOwn(workspaceFixturesBundle, 'errorSamples', 'ErrorSamples');
  const out = {};
  if (!rawSamples || typeof rawSamples !== 'object') return out;
  for (const key of Object.keys(rawSamples)) {
    if (FORBIDDEN_KEYS.has(key)) continue;
    const normalized = normalizeErrorSample(rawSamples[key], key);
    if (normalized) out[key] = normalized;
  }
  return out;
}

/**
 * Creates a read-only fixture transport bound to the resolved preset.
 */
export function createFixtureTransport(presetNameOrSearch) {
  const presetId = resolveFixturePresetName(presetNameOrSearch);
  const preset = getActiveFixturePreset(presetId);
  const host = preset.host;
  const defaultVmId = preset.defaultVmId;
  const errorSamples = getFixtureErrorSamples();

  function findRawVm(vmId) {
    const needle = String(vmId ?? '').trim();
    if (!needle) return null;
    const lower = needle.toLowerCase();
    return (
      preset.vms.find((v) => String(pickOwn(v, 'id', 'Id') ?? '').trim() === needle) ||
      preset.vms.find((v) => String(pickOwn(v, 'guid', 'Guid') ?? '').trim().toLowerCase() === lower) ||
      preset.vms.find((v) => String(pickOwn(v, 'name', 'Name') ?? '').trim().toLowerCase() === lower) ||
      null
    );
  }

  function listVms(baseDemoTemplates = []) {
    return preset.vms.map((rawVm, idx) => {
      const tpl = matchTemplate(rawVm, baseDemoTemplates);
      const base = tpl ? cloneSafe(tpl) : {};
      const id = String(pickOwn(rawVm, 'id', 'Id') || base.id || `vm-fixture-${idx}`).trim();
      const guid = String(pickOwn(rawVm, 'guid', 'Guid') || base.guid || id).trim();
      const name = String(pickOwn(rawVm, 'name', 'Name') || base.name || id).trim();
      const groupName = String(pickOwn(rawVm, 'groupName', 'GroupName') ?? base.groupName ?? '').trim();
      const rawOsType = String(pickOwn(rawVm, 'osType', 'OsType') || '').trim();
      const osDisplayName = String(pickOwn(rawVm, 'osDisplayName', 'OsDisplayName') || '').trim();
      const osText = osDisplayName ||
        base.osText ||
        (rawOsType ? rawOsType.charAt(0).toUpperCase() + rawOsType.slice(1) : 'Windows');
      const osType = rawOsType || osText.toLowerCase();
      const rawState = String(pickOwn(rawVm, 'state', 'State') ?? 'PoweredOff').trim();
      const state = normalizeVmState(rawState);
      const running = state === 'Running' || isVmRunningState(state);
      const saved = state === 'Saved' || state === 'FastSaved' || state === 'Hibernated';
      const paused = state === 'Suspended';
      const genNum = Number(pickOwn(rawVm, 'generation', 'Generation') ?? base.generation ?? base.gen ?? 2) === 1 ? 1 : 2;
      const version = String(
        pickOwn(rawVm, 'configurationVersion', 'ConfigurationVersion', 'version', 'Version') ||
        base.version ||
        (genNum === 1 ? '9.0' : '12.0')
      ).trim();

      const rawProc = pickOwn(rawVm, 'processor', 'Processor') || {};
      const rawMem = pickOwn(rawVm, 'memory', 'Memory') || {};
      const cores = Math.max(1, Math.round(toFiniteNumber(pickOwn(rawProc, 'count', 'Count'), base.cores || 4)));
      const memoryMiB = Math.max(32, Math.round(toFiniteNumber(pickOwn(rawMem, 'startup', 'Startup'), Math.round((Number(base.memoryGb) || 4) * 1024))));
      const memoryGb = Number((memoryMiB / 1024).toFixed(2));
      const usedPct = toFiniteNumber(pickOwn(rawMem, 'usedPercent', 'UsedPercent'), null);
      const usedMemoryGb = running
        ? (usedPct !== null && usedPct > 0
            ? Number(((memoryGb * Math.min(100, usedPct)) / 100).toFixed(2))
            : Number(base.usedMemoryGb) > 0 && Number(base.usedMemoryGb) <= memoryGb
              ? Number(base.usedMemoryGb)
              : Number((memoryGb * 0.65).toFixed(2)))
        : 0;

      const rawConditions = pickOwn(rawVm, 'conditions', 'Conditions');
      const normalizedConditions = normalizeWorkspaceConditions(rawConditions);
      const vmRevision = String(
        normalizedConditions?.vmRevision ||
        pickOwn(rawVm, 'vmRevision', 'VmRevision') ||
        ''
      ).trim();

      const storageItems = normalizeFixtureStorageItems(
        pickOwn(rawVm, 'storage', 'Storage'),
        genNum,
        base.storageItems
      );
      const disks = buildDisksFromStorageItems(storageItems, base.disks);
      const adapters = normalizeFixtureNetworkAdapters(
        pickOwn(rawVm, 'network', 'Network'),
        base.adapters
      );
      const firstDiskName = disks.find((d) => d.driveType !== 'DvdDrive')?.title || '';
      const cp = normalizeFixtureCheckpoints(
        pickOwn(rawVm, 'checkpoints', 'Checkpoints'),
        name,
        firstDiskName
      );
      const gpus = Array.isArray(base.gpus) ? base.gpus : [];
      const osImage = base.osImage || resolveOsImage(osText);
      const osIcon = `${osText.replace(/[^a-zA-Z0-9_-]/g, '') || 'Windows'}.svg`;
      const rawUptime = String(pickOwn(rawVm, 'uptime', 'Uptime') ?? '').trim();
      const liveUptime = (rawUptime && rawUptime !== '00:00:00') ? rawUptime : (base.liveUptime || '00:18:42');

      return {
        ...base,
        id,
        guid,
        name,
        groupName,
        osType,
        osDisplayName: osText,
        osText,
        osImage,
        osIcon,
        state,
        stateRaw: rawState || state,
        stateText: normalizeStateLabel(state),
        running,
        saved,
        paused,
        uptime: running ? liveUptime : '00:00:00',
        liveUptime,
        generation: genNum,
        gen: genNum,
        generationText: genNum === 1 ? tk('第 1 代') : '',
        version,
        configurationVersion: version,
        versionText: tf('版本 {0}', version),
        cores,
        memoryMiB,
        memoryGb,
        usedMemoryGb,
        demandMemoryGb: running ? usedMemoryGb : undefined,
        vmRevision,
        hostCapabilities: cloneSafe(host),
        fixturePresetId: presetId,
        fixtureConditions: normalizedConditions,
        gpus,
        gpuText: base.gpuText || gpus[0]?.title || tk('Microsoft 基本显示适配器'),
        ipWhenRunning: base.ipWhenRunning || adapters[0]?.ipv4?.[0] || '172.24.118.94',
        ipv6WhenRunning: base.ipv6WhenRunning || adapters[0]?.ipv6?.[0] || 'fe80::215:5dff:fe01:2a0b',
        storageItems,
        disks,
        adapters,
        checkpointsEnabled: cp.enabled,
        checkpointsAvailable: cp.available,
        checkpointNodes: cp.nodes,
        configText: buildSummaryConfigText(cores, memoryGb, disks)
      };
    });
  }

  function getVmDetail(vmId, options = {}) {
    const rawVm = findRawVm(vmId);
    if (!rawVm) return null;

    const base = options?.baseTemplate && typeof options.baseTemplate === 'object' ? options.baseTemplate : {};
    const id = String(pickOwn(rawVm, 'id', 'Id') || vmId).trim();
    const guid = String(pickOwn(rawVm, 'guid', 'Guid') || id).trim();
    const name = String(pickOwn(rawVm, 'name', 'Name') || id).trim();
    const rawState = String(pickOwn(rawVm, 'state', 'State') ?? 'PoweredOff').trim();
    const state = normalizeVmState(rawState);
    const generation = Number(pickOwn(rawVm, 'generation', 'Generation') ?? base.generation ?? base.gen ?? 2) === 1 ? 1 : 2;
    const configurationVersion = String(
      pickOwn(rawVm, 'configurationVersion', 'ConfigurationVersion', 'version', 'Version') ||
      (generation === 1 ? '9.0' : '12.0')
    ).trim();

    const conditions = normalizeWorkspaceConditions(pickOwn(rawVm, 'conditions', 'Conditions'));
    const vmRevision = String(conditions?.vmRevision || pickOwn(rawVm, 'vmRevision', 'VmRevision') || '').trim();

    const rawProc = pickOwn(rawVm, 'processor', 'Processor') || {};
    const procRaw = buildProcRaw(rawProc, base.cores || 4);
    const procSupportedProps = pickOwn(rawProc, 'supportedProps', 'SupportedProps');
    const processor = {
      count: procRaw.Count,
      reservation: Math.round(procRaw.Reservation / 1000),
      limit: Math.min(100, Math.round(procRaw.Limit / 1000)),
      relativeWeight: procRaw.RelativeWeight,
      smtMode: String(procRaw.SmtMode || 'Inherit'),
      ...(Array.isArray(procSupportedProps) ? { supportedProps: [...procSupportedProps] } : {})
    };

    const rawMem = pickOwn(rawVm, 'memory', 'Memory') || {};
    const memRaw = buildMemRaw(rawMem, Math.round((Number(base.memoryGb) || 4) * 1024));
    const memSupportedProps = pickOwn(rawMem, 'supportedProps', 'SupportedProps');
    const memory = {
      startup: memRaw.Startup,
      dynamicMemoryEnabled: memRaw.DynamicMemoryEnabled,
      minimum: memRaw.Minimum,
      maximum: memRaw.Maximum,
      buffer: memRaw.Buffer,
      weight: memRaw.Weight,
      sgxEnabled: memRaw.SgxEnabled,
      ...(Array.isArray(memSupportedProps) ? { supportedProps: [...memSupportedProps] } : {})
    };

    const rawMmio = pickOwn(rawVm, 'mmio', 'Mmio') || null;
    const rawPower = pickOwn(rawVm, 'power', 'Power') || {};
    const hibAvail = pickOwn(rawPower, 'hibernationAvailable', 'HibernationAvailable') !== false;
    const turnOffAvail = pickOwn(rawPower, 'turnOffOnGuestRestartAvailable', 'TurnOffOnGuestRestartAvailable') !== false;
    const batteryAvail = pickOwn(rawPower, 'batteryAvailable', 'BatteryAvailable') !== false;
    const power = {
      enableHibernation: Boolean(
        pickOwn(rawPower, 'enableHibernation', 'EnableHibernation', 'hibernationEnabled', 'HibernationEnabled') ?? false
      ),
      hibernationAvailable: hibAvail,
      turnOffOnGuestRestart: Boolean(pickOwn(rawPower, 'turnOffOnGuestRestart', 'TurnOffOnGuestRestart') ?? false),
      turnOffOnGuestRestartAvailable: turnOffAvail,
      batteryEnabled: Boolean(pickOwn(rawPower, 'batteryEnabled', 'BatteryEnabled') ?? false),
      batteryAvailable: batteryAvail
    };
    const battery = {
      Enabled: power.batteryEnabled,
      Available: power.batteryAvailable,
      enabled: power.batteryEnabled,
      available: power.batteryAvailable
    };

    const rawConsole = pickOwn(rawVm, 'console', 'Console') || {};
    const consoleAvail = pickOwn(rawConsole, 'consoleAvailable', 'ConsoleAvailable', 'available', 'Available') !== false;
    const lockAvail = pickOwn(rawConsole, 'lockOnDisconnectAvailable', 'LockOnDisconnectAvailable') !== false;
    const resAvail = pickOwn(rawConsole, 'resolutionAvailable', 'ResolutionAvailable') !== false;
    const resKnownRaw = pickOwn(rawConsole, 'resolutionKnown', 'ResolutionKnown');
    const resType = normalizeResolutionType(pickOwn(rawConsole, 'resolutionType', 'ResolutionType') ?? 4);
    const resWidth = toFiniteNumber(pickOwn(rawConsole, 'width', 'Width'), 0) ?? 0;
    const resHeight = toFiniteNumber(pickOwn(rawConsole, 'height', 'Height'), 0) ?? 0;
    const resKnown = typeof resKnownRaw === 'boolean'
      ? resKnownRaw
      : (resAvail && (resType === 2 || resType === 3 || resType === 4));
    const resKind = resType === 2 ? 'maximum' : resType === 3 ? 'single' : resType === 4 ? 'default' : 'unknown';
    const consoleObj = {
      basicEnabled: Boolean(pickOwn(rawConsole, 'basicEnabled', 'BasicEnabled') ?? (generation !== 1)),
      consoleAvailable: consoleAvail,
      lockOnDisconnect: Boolean(pickOwn(rawConsole, 'lockOnDisconnect', 'LockOnDisconnect') ?? false),
      lockOnDisconnectAvailable: lockAvail,
      resolutionType: resType,
      width: resWidth,
      height: resHeight,
      resolutionAvailable: resAvail,
      resolutionKnown: resKnown,
      enhancedClipboard: pickOwn(rawConsole, 'enhancedClipboard', 'EnhancedClipboard') !== false,
      enhancedClipboardAvailable: pickOwn(rawConsole, 'enhancedClipboardAvailable', 'EnhancedClipboardAvailable') !== false,
      enhancedAudioOutput: pickOwn(rawConsole, 'enhancedAudioOutput', 'EnhancedAudioOutput') !== false,
      enhancedAudioInput: pickOwn(rawConsole, 'enhancedAudioInput', 'EnhancedAudioInput') !== false
    };
    const displayResolution = resAvail
      ? {
          ResolutionType: resType,
          Width: resWidth,
          Height: resHeight,
          resolutionType: resType,
          width: resWidth,
          height: resHeight,
          kind: resKind,
          isKnownResolution: resKnown
        }
      : null;

    const rawCompat = pickOwn(rawVm, 'compat', 'Compat') || {};
    const rawPcie = pickOwn(rawVm, 'pcie', 'Pcie') || {};
    const bootPcieAvail = pickOwn(rawCompat, 'bootPciExpressAvailable', 'BootPciExpressAvailable') !== false && generation !== 1;
    const fullScsiAvail = pickOwn(rawCompat, 'fullScsiAvailable', 'FullScsiAvailable') !== false;
    const numLockAvail = pickOwn(rawCompat, 'numLockAvailable', 'NumLockAvailable') !== false;
    const compat = {
      bootPciExpress: Boolean(pickOwn(rawCompat, 'bootPciExpress', 'BootPciExpress') ?? false),
      bootPciExpressAvailable: bootPcieAvail,
      allowFullScsiCommandSet: Boolean(
        pickOwn(rawCompat, 'allowFullScsiCommandSet', 'AllowFullScsiCommandSet', 'fullScsiEnabled', 'FullScsiEnabled') ?? false
      ),
      fullScsiAvailable: fullScsiAvail,
      numLock: Boolean(pickOwn(rawCompat, 'numLock', 'NumLock', 'numLockEnabled', 'NumLockEnabled') ?? false),
      numLockAvailable: numLockAvail
    };
    const pcieEmuEnabled = Boolean(pickOwn(rawPcie, 'emulationEnabled', 'EmulationEnabled') ?? true);
    const pcie = {
      EmulationEnabled: pcieEmuEnabled,
      Topology: '0',
      BootPciExpress: compat.bootPciExpress,
      BootPciExpressAvailable: compat.bootPciExpressAvailable,
      emulationEnabled: pcieEmuEnabled,
      emulationAvailable: pickOwn(rawPcie, 'emulationAvailable', 'EmulationAvailable') !== false,
      topologyAvailable: pickOwn(rawPcie, 'topologyAvailable', 'TopologyAvailable') !== false,
      deviceAvailable: Boolean(pickOwn(rawPcie, 'deviceAvailable', 'DeviceAvailable') ?? false),
      topology: '0',
      bootPciExpress: compat.bootPciExpress,
      bootPciExpressAvailable: compat.bootPciExpressAvailable
    };

    const rawSec = pickOwn(rawVm, 'security', 'Security') || {};
    const secAvail = pickOwn(rawSec, 'available', 'Available') !== false && generation !== 1;
    const sbEnabled = Boolean(pickOwn(rawSec, 'secureBootEnabled', 'SecureBootEnabled') ?? false);
    const sbTemplateId = String(
      pickOwn(rawSec, 'secureBootTemplateId', 'SecureBootTemplateId') ||
      '1734c6e8-3154-4dda-ba5f-a874cc483422'
    ).trim();
    const tpmEnabled = Boolean(pickOwn(rawSec, 'tpmEnabled', 'TpmEnabled') ?? false);
    const encryptEnabled = Boolean(pickOwn(rawSec, 'encryptEnabled', 'EncryptEnabled') ?? false);
    const shielded = Boolean(pickOwn(rawSec, 'shielded', 'Shielded') ?? false);
    const bindAvail = pickOwn(rawSec, 'bindToHostTpmAvailable', 'BindToHostTpmAvailable') !== false;
    const vbsAvail = pickOwn(rawSec, 'vbsOptOutAvailable', 'VbsOptOutAvailable') !== false;
    const migAvail = pickOwn(rawSec, 'migratableAvailable', 'MigratableAvailable') !== false;
    const bindToHostTpm = bindAvail ? toNullableBool(pickOwn(rawSec, 'bindToHostTpm', 'BindToHostTpm') ?? false) : null;
    const vbsOptOut = vbsAvail
      ? toNullableBool(pickOwn(rawSec, 'virtualizationBasedSecurityOptOut', 'VirtualizationBasedSecurityOptOut') ?? false)
      : null;
    const migrationDisabled = migAvail ? toNullableBool(pickOwn(rawSec, 'migrationDisabled', 'MigrationDisabled') ?? false) : null;

    const sec = secAvail
      ? {
          SecureBootEnabled: sbEnabled,
          SecureBootTemplateId: sbTemplateId,
          TpmEnabled: tpmEnabled,
          EncryptEnabled: encryptEnabled,
          Shielded: shielded,
          secureBootEnabled: sbEnabled,
          secureBootTemplateId: sbTemplateId,
          tpmEnabled,
          encryptEnabled,
          shielded
        }
      : null;

    const guardianName = host.name || 'ExHyperV-Host';
    const localThumbprint = '839EAFC9E638F592D603684F60CC3514A2288CF5';
    const defaultAuthHosts = tpmEnabled || encryptEnabled || shielded
      ? [{ Name: guardianName, SigningThumbprint: localThumbprint, IsLocal: true, IsOwner: true, name: guardianName, signingThumbprint: localThumbprint, isLocal: true, isOwner: true }]
      : [];
    const vmgsPath = tpmEnabled || encryptEnabled || shielded
      ? `C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\${name}\\Virtual Machines\\${guid.toUpperCase()}.vmgs`
      : '';
    const vtpm = secAvail
      ? {
          TpmEnabled: tpmEnabled,
          EncryptEnabled: encryptEnabled,
          Shielded: shielded,
          BindToHostTpm: bindToHostTpm,
          VirtualizationBasedSecurityOptOut: vbsOptOut,
          MigrationDisabled: migrationDisabled,
          KeyProtectorConfigured: tpmEnabled || encryptEnabled || shielded,
          HasPreviousKey: false,
          LocalGuardianName: tpmEnabled || encryptEnabled || shielded ? guardianName : '',
          LocalSigningThumbprint: tpmEnabled || encryptEnabled || shielded ? localThumbprint : '',
          AuthorizedHosts: defaultAuthHosts,
          GuestStateFile: vmgsPath,
          GuestStateDescription: vmgsPath,
          KeyReadError: '',
          tpmEnabled,
          encryptEnabled,
          shielded,
          bindToHostTpm,
          virtualizationBasedSecurityOptOut: vbsOptOut,
          migrationDisabled,
          keyProtectorConfigured: tpmEnabled || encryptEnabled || shielded,
          hasPreviousKey: false,
          localGuardianName: tpmEnabled || encryptEnabled || shielded ? guardianName : '',
          localSigningThumbprint: tpmEnabled || encryptEnabled || shielded ? localThumbprint : '',
          authorizedHosts: defaultAuthHosts,
          guestStateFile: vmgsPath,
          guestStateDescription: vmgsPath,
          keyReadError: ''
        }
      : null;

    const storageItems = normalizeFixtureStorageItems(
      pickOwn(rawVm, 'storage', 'Storage'),
      generation,
      base.storageItems
    );
    const disks = buildDisksFromStorageItems(storageItems, base.disks);
    const networkAdapters = normalizeFixtureNetworkAdapters(
      pickOwn(rawVm, 'network', 'Network'),
      base.adapters
    );
    const firstDiskName = disks.find((d) => d.driveType !== 'DvdDrive')?.title || '';
    const checkpoints = normalizeFixtureCheckpoints(
      pickOwn(rawVm, 'checkpoints', 'Checkpoints'),
      name,
      firstDiskName
    );
    const bootEntries = buildBootEntries(
      id,
      generation,
      disks,
      networkAdapters,
      pickOwn(rawVm, 'bootOrder', 'BootOrder')
    );
    const serialPorts = [
      { portNumber: 1, name: 'COM 1', pipePath: `\\\\.\\pipe\\${id}-com1`, debuggerMode: false },
      { portNumber: 2, name: 'COM 2', pipePath: '', debuggerMode: false }
    ];
    const consoleFeatures = {
      clipboard: consoleObj.enhancedClipboard,
      audioOutput: consoleObj.enhancedAudioOutput,
      audioInput: consoleObj.enhancedAudioInput,
      Clipboard: consoleObj.enhancedClipboard,
      AudioOutput: consoleObj.enhancedAudioOutput,
      AudioInput: consoleObj.enhancedAudioInput
    };

    return {
      vmId: id,
      guid,
      name,
      state,
      isFixture: true,
      fixturePresetId: presetId,
      generation,
      configurationVersion,
      vmVersion: configurationVersion,
      host: cloneSafe(host),
      hostArch: host.architecture,
      isArm64Host: host.isArm64,
      isIntelHost: host.isIntel,
      conditions,
      vmRevision,
      processor,
      procRaw,
      ...(Array.isArray(procSupportedProps) ? { processorSupportedProps: [...procSupportedProps] } : {}),
      memory,
      memRaw,
      ...(Array.isArray(memSupportedProps) ? { memorySupportedProps: [...memSupportedProps] } : {}),
      dynamicMemoryEnabled: memory.dynamicMemoryEnabled,
      sgxEnabled: memory.sgxEnabled,
      mmio: rawMmio ? cloneSafe(rawMmio) : null,
      mmioRaw: rawMmio ? cloneSafe(rawMmio) : null,
      power,
      enableHibernation: power.hibernationAvailable ? power.enableHibernation : null,
      hibernationAvailable: power.hibernationAvailable,
      turnOffOnGuestRestart: power.turnOffOnGuestRestartAvailable ? power.turnOffOnGuestRestart : null,
      turnOffOnGuestRestartAvailable: power.turnOffOnGuestRestartAvailable,
      battery,
      batteryAvailable: power.batteryAvailable,
      console: consoleObj,
      consoleSupportEnabled: consoleObj.consoleAvailable ? consoleObj.basicEnabled : null,
      consoleSupportAvailable: consoleObj.consoleAvailable,
      consoleEnabled: consoleObj.basicEnabled,
      lockOnDisconnect: consoleObj.lockOnDisconnectAvailable ? consoleObj.lockOnDisconnect : null,
      lockOnDisconnectAvailable: consoleObj.lockOnDisconnectAvailable,
      consoleFeatures,
      displayResolution,
      resolutionKnown: consoleObj.resolutionKnown,
      compat,
      pcie,
      bootPciExpressAvailable: compat.bootPciExpressAvailable,
      pcieDevices: [],
      allowFullScsiCommandSet: compat.fullScsiAvailable ? compat.allowFullScsiCommandSet : null,
      fullScsiAvailable: compat.fullScsiAvailable,
      fullScsiEnabled: compat.allowFullScsiCommandSet,
      numLock: compat.numLockAvailable ? compat.numLock : null,
      numLockAvailable: compat.numLockAvailable,
      sec,
      secAvailable: secAvail,
      shielded,
      vtpm,
      tpmEnabled,
      bindToHostTpm,
      vbsOptOut,
      migratableDisabled: migrationDisabled,
      storage: storageItems,
      storageItems,
      disks,
      network: networkAdapters,
      networkAdapters,
      checkpoints: {
        enabled: checkpoints.enabled,
        available: checkpoints.available,
        hasExplicitNodes: checkpoints.hasExplicitNodes,
        nodes: checkpoints.nodes
      },
      checkpointsEnabled: checkpoints.enabled,
      checkpointNodes: checkpoints.nodes,
      hasMountedHistoricalDisk: checkpoints.nodes.some((n) => n.historicalDisk === true),
      bootEntries,
      serialPorts,
      gpus: Array.isArray(base.gpus) ? cloneSafe(base.gpus) : [],
      secureBootTemplates: cloneSafe(DEFAULT_SECURE_BOOT_TEMPLATES)
    };
  }

  function getErrorSample(key) {
    const k = String(key ?? '').trim();
    if (!k || FORBIDDEN_KEYS.has(k) || !hasOwn.call(errorSamples, k)) return null;
    return cloneSafe(errorSamples[k]);
  }

  return {
    presetId,
    preset,
    host,
    defaultVmId,
    listVms,
    getVmDetail,
    getErrorSample
  };
}
