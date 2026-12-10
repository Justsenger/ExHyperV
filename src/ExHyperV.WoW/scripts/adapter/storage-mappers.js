import {
  BYTES_PER_GIB,
  formatBytesBinary,
  formatBytesCompact,
  formatRateBytes,
  toNullableBool,
  toNullableNumber
} from './formatters.js';
import { sanitizeDiagnosticText } from './host-mappers.js';
import { t, tf, tk } from '../i18n.js';
import { pickField } from '../server-client.js';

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

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createStorageMappers(context) {
  const { adapterState } = context;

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

  return { mapStorageAttachmentPair, mapFallbackDiskPair, updateVmDiskOwnership };
}

export { normalizeDiskInspection, normalizeResizeSafety, normalizeDifferencingChain };
