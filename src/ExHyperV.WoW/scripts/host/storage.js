import { t, tf } from '../i18n.js';
import { normalizeBinaryStorageUnitText } from '../vm-conditions.js';
import {
  HOST_LED_OTHER_COLOR,
  HOST_SYS,
  arrangeHostConsumers,
  esc,
  getHostColor,
  getHostColorOrderMode,
  getHostVmPaletteColor,
  getMockVmName,
  hostState,
  readNullableFloat,
  toSelectionSet
} from './state.js';

// ============================================================================
// Host Storage Overview (3 Clean Bar Candidates: Capacity + Live IO + Tooltips)
// ============================================================================
export const STORAGE_STYLE_CANDIDATES = ['cap-plus-io', 'side-by-side', 'capacity-hero'];

export const STORAGE_SPEED_MODES = ['off', 'header-pill', 'footer-row', 'dual-bar'];

export const STORAGE_SPEED_IDLE_MODES = ['hide-idle', 'always'];

function parseStorageRateMb(rateStr) {
  const m = String(rateStr || '0 KB/s').trim().match(/^([\d.]+)\s*(KB\/s|MB\/s|GB\/s)$/i);
  if (!m) return 0;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'GB/S') return val * 1024;
  if (unit === 'KB/S') return val / 1024;
  return val;
}

function parseStorageSizeGb(sizeStr) {
  const cleaned = String(sizeStr || '0 GB').replaceAll(',', '').trim();
  const m = cleaned.match(/^([\d.]+)\s*(TiB|TB|GiB|GB|MiB|MB)$/i);
  if (!m) return 100;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'TB' || unit === 'TIB') return val * 1024;
  if (unit === 'MB' || unit === 'MIB') return val / 1024;
  return val || 100;
}

export function formatStorageSizeGb(gb) {
  const val = Math.max(0, Number(gb) || 0);
  if (val <= 0) return '0.0 GB';
  if (val >= 1000) return `${(val / 1024).toFixed(2)} TB`;
  if (val >= 1) return `${val.toFixed(1)} GB`;
  const mb = val * 1024;
  if (mb >= 1) return `${mb >= 10 ? Math.round(mb) : mb.toFixed(1)} MB`;
  const kb = mb * 1024;
  if (kb >= 1) return `${Math.round(kb)} KB`;
  return `${Math.max(1, Math.round(kb * 1024))} B`;
}

function formatStorageRateMb(mb) {
  const val = Math.max(0, Number(mb) || 0);
  if (val <= 0) return '0 KB/s';
  if (val >= 1024) return `${(val / 1024).toFixed(2)} GB/s`;
  if (val >= 1) return `${val.toFixed(1)} MB/s`;
  const kb = val * 1024;
  if (kb >= 1) return `${kb >= 10 ? Math.round(kb) : kb.toFixed(1)} KB/s`;
  return `${Math.max(1, Math.round(kb * 1024))} B/s`;
}

export function formatStoragePairReading(usedGb, totalGb) {
  const totalText = formatStorageSizeGb(totalGb);
  const ti = totalText.lastIndexOf(' ');
  const totalUnit = ti > 0 ? totalText.slice(ti + 1) : '';
  const uVal = Math.max(0, Number(usedGb) || 0);
  if (uVal <= 0 && totalUnit) {
    return `${totalUnit === 'TB' ? '0.00' : '0.0'} / ${totalText}`;
  }
  const usedText = formatStorageSizeGb(uVal);
  const ui = usedText.lastIndexOf(' ');
  const usedUnit = ui > 0 ? usedText.slice(ui + 1) : '';
  return usedUnit && usedUnit === totalUnit ? `${usedText.slice(0, ui)} / ${totalText}` : `${usedText} / ${totalText}`;
}

export const HOST_STORAGE_PRESETS = {
  default: {
    defaultVmCount: '4',
    disks: null
  },
  'idle-silent': {
    defaultVmCount: '4',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 SDBPTPZ-1T00-1024',
        sizeText: '867.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s',
        hostGb: 168.4,
        assignments: [
          { vmIdx: 0, actualGb: 32.0 },
          { vmIdx: 1, actualGb: 24.0 }
        ]
      },
      {
        number: 1,
        name: 'WD Blue SN580 NVMe 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s',
        hostGb: 24.0,
        assignments: [
          { vmIdx: 2, actualGb: 51.0 }
        ]
      },
      {
        number: 2,
        name: 'Crucial P3 Plus NVMe 4TB',
        sizeText: '3,726.0 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  },
  'single-nvme': {
    defaultVmCount: '3',
    disks: [
      {
        number: 0,
        name: 'Micron 2450 NVMe 1TB',
        sizeText: '953.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 18,
        readRate: '62.4 MB/s',
        writeRate: '28.5 MB/s',
        hostGb: 148.0,
        assignments: [
          { vmIdx: 0, actualGb: 64.0 },
          { vmIdx: 1, actualGb: 48.0 },
          { vmIdx: 2, actualGb: 32.0 }
        ]
      }
    ]
  },
  'high-usage': {
    defaultVmCount: '4',
    disks: [
      {
        number: 0,
        name: 'Samsung PM9A1 NVMe 512GB',
        sizeText: '476.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 68,
        readRate: '112.6 MB/s',
        writeRate: '76.4 MB/s',
        hostGb: 148.0,
        assignments: [
          { vmIdx: 0, actualGb: 112.0 },
          { vmIdx: 1, actualGb: 98.0 },
          { vmIdx: 3, actualGb: 86.0 }
        ]
      },
      {
        number: 1,
        name: 'WDC WD_BLACK SN850X 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 24,
        readRate: '45.0 MB/s',
        writeRate: '30.2 MB/s',
        hostGb: 64.0,
        assignments: [
          { vmIdx: 2, actualGb: 280.0 }
        ]
      }
    ]
  },
  'passthrough-mix': {
    defaultVmCount: '2',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 1TB',
        sizeText: '953.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 6,
        readRate: '18.2 MB/s',
        writeRate: '7.4 MB/s',
        hostGb: 164.0,
        assignments: [
          { vmIdx: 0, actualGb: 56.0 }
        ]
      },
      {
        number: 1,
        name: 'Samsung SSD 990 PRO 2TB',
        sizeText: '1,863.0 GB',
        offline: true,
        canPassthrough: false,
        pct: 42,
        readRate: '148.5 MB/s',
        writeRate: '68.0 MB/s',
        passthroughVmIdx: 1
      },
      {
        number: 2,
        name: 'WD Ultrastar DC HC310 4TB',
        sizeText: '3,726.0 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  },
  'multi-vm': {
    defaultVmCount: '8',
    disks: [
      {
        number: 0,
        name: 'Solidigm P44 Pro 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 22,
        readRate: '64.0 MB/s',
        writeRate: '32.0 MB/s',
        hostGb: 150.0,
        assignments: [
          { vmIdx: 0, actualGb: 142.0 },
          { vmIdx: 1, actualGb: 210.0 },
          { vmIdx: 3, actualGb: 118.0 },
          { vmIdx: 4, actualGb: 164.0 },
          { vmIdx: 6, actualGb: 96.0 }
        ]
      },
      {
        number: 1,
        name: 'Samsung 980 PRO 1TB',
        sizeText: '931.5 GB',
        offline: false,
        canPassthrough: false,
        pct: 18,
        readRate: '49.4 MB/s',
        writeRate: '22.8 MB/s',
        hostGb: 88.0,
        assignments: [
          { vmIdx: 2, actualGb: 240.0 },
          { vmIdx: 5, actualGb: 175.0 },
          { vmIdx: 7, actualGb: 148.0 }
        ]
      }
    ]
  },
  'host-only': {
    defaultVmCount: '0',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 SDBPTPZ-1T00-1024',
        sizeText: '867.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 4,
        readRate: '12.0 MB/s',
        writeRate: '4.8 MB/s',
        hostGb: 214.0,
        assignments: []
      },
      {
        number: 1,
        name: 'WDC WD_BLACK SN850X 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 1,
        readRate: '2.4 MB/s',
        writeRate: '0.8 MB/s',
        hostGb: 412.0,
        assignments: []
      }
    ]
  },
  'enterprise-6disk': {
    defaultVmCount: '8',
    disks: [
      {
        number: 0,
        name: 'Micron 7450 PRO 480GB NVMe System Boot',
        sizeText: '447.1 GB',
        offline: false,
        canPassthrough: false,
        pct: 64,
        readRate: '96.4 MB/s',
        writeRate: '58.2 MB/s',
        hostGb: 142.0,
        assignments: [
          { vmIdx: 0, actualGb: 152.0 },
          { vmIdx: 1, actualGb: 122.0 }
        ]
      },
      {
        number: 1,
        name: 'Intel Optane SSD P5800X 800GB High Endurance Cache',
        sizeText: '745.2 GB',
        offline: false,
        canPassthrough: false,
        pct: 38,
        readRate: '185.0 MB/s',
        writeRate: '124.0 MB/s',
        hostGb: 48.0,
        assignments: [
          { vmIdx: 2, actualGb: 118.0 },
          { vmIdx: 3, actualGb: 102.0 },
          { vmIdx: 4, actualGb: 90.0 }
        ]
      },
      {
        number: 2,
        name: 'Samsung PM9A3 U.2 Enterprise 1.92TB',
        sizeText: '1,788.1 GB',
        offline: false,
        canPassthrough: false,
        pct: 22,
        readRate: '74.2 MB/s',
        writeRate: '42.6 MB/s',
        hostGb: 64.0,
        assignments: [
          { vmIdx: 5, actualGb: 180.0 },
          { vmIdx: 6, actualGb: 145.0 },
          { vmIdx: 7, actualGb: 112.0 }
        ]
      },
      {
        number: 3,
        name: 'KIOXIA CM6-R Enterprise NVMe 3.84TB',
        sizeText: '3,576.2 GB',
        offline: true,
        canPassthrough: false,
        pct: 49,
        readRate: '320.4 MB/s',
        writeRate: '140.0 MB/s',
        passthroughVmIdx: 0
      },
      {
        number: 4,
        name: 'Solidigm D5-P5316 QLC Enterprise 7.68TB',
        sizeText: '7,152.5 GB',
        offline: false,
        canPassthrough: false,
        pct: 9,
        readRate: '54.0 MB/s',
        writeRate: '19.5 MB/s',
        hostGb: 120.0,
        assignments: [
          { vmIdx: 2, actualGb: 2400.0 },
          { vmIdx: 4, actualGb: 640.0 }
        ]
      },
      {
        number: 5,
        name: 'Micron 7450 MAX 1.6TB Standby Pool',
        sizeText: '1,490.2 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  }
};

export function buildHostStorageBreakdown() {
  const activePresetKey = HOST_STORAGE_PRESETS[hostState.mockStoragePreset] ? hostState.mockStoragePreset : 'default';
  const activePreset = HOST_STORAGE_PRESETS[activePresetKey];
  const diskList = !hostState.isLive && Array.isArray(activePreset?.disks)
    ? activePreset.disks
    : (hostState.disks || []);
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  if (hostState.isLive) {
    const allLiveVms = [...(hostState.liveVms || [])];
    const normalizeVolumeRoot = (raw) => {
      const trimmed = String(raw || '').trim();
      if (!trimmed) return '';
      const stripped = trimmed.startsWith('\\\\?\\') ? trimmed.slice(4) : trimmed;
      if (/^[A-Za-z]:?$/.test(stripped)) {
        return `${stripped[0].toUpperCase()}:\\`;
      }
      const normSep = stripped.replace(/\//g, '\\');
      return normSep.endsWith('\\') ? normSep : `${normSep}\\`;
    };
    const getLiveDiskVolumeRoots = (disk) => {
      const rawList = [
        ...(Array.isArray(disk?.volumePaths) ? disk.volumePaths : []),
        ...(Array.isArray(disk?.VolumePaths) ? disk.VolumePaths : []),
        ...(Array.isArray(disk?._raw?.VolumePaths) ? disk._raw.VolumePaths : []),
        ...(Array.isArray(disk?._raw?.volumePaths) ? disk._raw.volumePaths : []),
        ...(Array.isArray(disk?.mountPoints) ? disk.mountPoints : []),
        ...(Array.isArray(disk?.driveLetters) ? disk.driveLetters : []),
        ...(Array.isArray(disk?._raw?.DriveLetters) ? disk._raw.DriveLetters : []),
        ...(Array.isArray(disk?._raw?.driveLetters) ? disk._raw.driveLetters : [])
      ];
      const seen = new Set();
      const roots = [];
      rawList.forEach((item) => {
        const norm = normalizeVolumeRoot(item);
        if (!norm) return;
        const key = norm.toLowerCase();
        if (seen.has(key)) return;
        seen.add(key);
        roots.push(norm);
      });
      return roots;
    };
    const diskVolumeEntries = diskList.map((disk) => ({
      number: Number(disk.number),
      offline: Boolean(disk.offline || disk.isOffline === true),
      roots: getLiveDiskVolumeRoots(disk)
    }));
    const resolveLiveDiskNumberForPath = (filePath) => {
      const raw = String(filePath || '').trim();
      if (!raw) return null;
      const physMatch = raw.match(/PhysicalDrive(\d+)/i);
      if (physMatch) return Number(physMatch[1]);
      const stripped = raw.startsWith('\\\\?\\') ? raw.slice(4) : raw;
      const lowPath = stripped.replace(/\//g, '\\').toLowerCase();
      let bestDisk = null;
      let bestLen = -1;
      for (const entry of diskVolumeEntries) {
        if (entry.offline || entry.roots.length === 0) continue;
        for (const root of entry.roots) {
          if (lowPath.startsWith(root.toLowerCase()) && root.length > bestLen) {
            bestLen = root.length;
            bestDisk = entry.number;
          }
        }
      }
      return bestDisk !== null && Number.isFinite(bestDisk) ? bestDisk : null;
    };
    const normAttachmentPath = (p) =>
      String(p || '').trim().replace(/^\\\\\?\\/, '').replace(/\//g, '\\').toLowerCase();
    const readAttachmentActualBytes = (d) =>
      readNullableFloat(
        d?.actualSizeBytes ??
        d?.ActualSizeBytes ??
        d?.currentSizeBytes ??
        d?.CurrentSizeBytes ??
        d?.fileSizeBytes ??
        d?.FileSizeBytes ??
        d?._raw?.FileSizeBytes ??
        d?._raw?.fileSizeBytes ??
        d?._raw?.CurrentSize ??
        d?._raw?.currentSize
      );
    const getVmHardDiskAttachments = (vm) => {
      const primary = Array.isArray(vm?.disks) ? vm.disks : [];
      const secondary = Array.isArray(vm?.storageItems) ? vm.storageItems : [];
      const findMatchIn = (list, target) => {
        const tkKey = String(target?.key ?? target?.id ?? '').trim();
        const tp = normAttachmentPath(target?.path ?? target?.Path);
        const tCtrl = (target?.controllerType != null && target?.controllerNumber != null && target?.controllerLocation != null)
          ? `${String(target.controllerType).toLowerCase()}:${target.controllerNumber}:${target.controllerLocation}`
          : '';
        return list.find((item) => {
          const ik = String(item?.id ?? item?.key ?? '').trim();
          if (tkKey && ik && tkKey === ik) return true;
          const ip = normAttachmentPath(item?.path ?? item?.Path);
          if (tp && ip && tp === ip) return true;
          if (tCtrl && item?.controllerType != null && item?.controllerNumber != null && item?.controllerLocation != null) {
            const iCtrl = `${String(item.controllerType).toLowerCase()}:${item.controllerNumber}:${item.controllerLocation}`;
            if (tCtrl === iCtrl) return true;
          }
          return false;
        }) || null;
      };
      const matchedSecondary = new Set();
      const combined = primary.map((d) => {
        if (!d || typeof d !== 'object') return d;
        const si = secondary.length > 0 ? findMatchIn(secondary, d) : null;
        if (!si) return d;
        matchedSecondary.add(si);
        const primaryBytes = readAttachmentActualBytes(d);
        const primaryHostNum = readNullableFloat(d.hostDiskNumber ?? d.HostDiskNumber);
        const primaryPath = String(d.path ?? d.Path ?? '').trim();
        if (primaryBytes !== null && primaryHostNum !== null && primaryPath) return d;
        return {
          ...d,
          path: primaryPath || si.path || si.Path || '',
          hostDiskNumber: primaryHostNum !== null ? primaryHostNum : (si.hostDiskNumber ?? si.HostDiskNumber),
          fileSizeBytes: primaryBytes !== null ? primaryBytes : readAttachmentActualBytes(si)
        };
      });
      secondary.forEach((si) => {
        if (si && !matchedSecondary.has(si)) combined.push(si);
      });
      return combined.filter((vd) => {
        if (!vd || typeof vd !== 'object') return false;
        const driveType = String(vd.driveType ?? vd.DriveType ?? '').trim().toLowerCase();
        if (driveType && driveType !== 'harddisk') return false;
        const diskType = String(vd.diskType ?? vd.DiskType ?? '').trim().toLowerCase();
        if (diskType === 'iso' || diskType === 'dvd') return false;
        const vhdType = String(vd.vhdType ?? vd.VhdType ?? '').trim().toLowerCase();
        if (vhdType === 'iso') return false;
        const p = String(vd.path ?? vd.Path ?? '').trim();
        if (/\.iso$/i.test(p)) return false;
        return true;
      });
    };
    const isAttachmentPhysical = (vd) => {
      if (vd.isPhysical === true || vd.IsPhysical === true) return true;
      const dt = String(vd.diskType ?? vd.DiskType ?? '').trim().toLowerCase();
      if (dt === 'physical') return true;
      return /PhysicalDrive\d+/i.test(String(vd.path ?? vd.Path ?? '').trim());
    };
    const resolveAttachmentDiskNumber = (vd) => {
      const explicitHostNum = readNullableFloat(vd.hostDiskNumber ?? vd.HostDiskNumber);
      if (explicitHostNum !== null) return explicitHostNum;
      const isPhys = isAttachmentPhysical(vd);
      const isVirt = String(vd.diskType ?? vd.DiskType ?? '').trim().toLowerCase() === 'virtual';
      if (isPhys) {
        const physNum = readNullableFloat(
          vd.physicalInfo?.diskNumber ?? vd.diskNumber ?? vd.DiskNumber ?? vd.physicalDiskNumber
        );
        if (physNum !== null) return physNum;
      }
      const byPath = resolveLiveDiskNumberForPath(vd.path ?? vd.Path);
      if (byPath !== null) return byPath;
      if (!isVirt) {
        const fallbackNum = readNullableFloat(
          vd.diskNumber ?? vd.DiskNumber ?? vd.physicalDiskNumber ?? vd.physicalInfo?.diskNumber
        );
        if (fallbackNum !== null) return fallbackNum;
      }
      return null;
    };

    const diskMetaList = diskList.map((disk) => {
      const rawSizeBytes = readNullableFloat(disk.sizeBytes ?? disk._raw?.SizeBytes ?? disk._raw?.sizeBytes);
      const rawSizeGiB = readNullableFloat(disk.sizeGiB ?? disk._raw?.SizeGiB ?? disk._raw?.sizeGiB);
      const sizeGb = rawSizeBytes !== null && rawSizeBytes > 0
        ? rawSizeBytes / 1073741824
        : (rawSizeGiB !== null && rawSizeGiB > 0 ? rawSizeGiB : Math.max(0, parseStorageSizeGb(disk.sizeText || '0 GB')));
      return { disk, number: Number(disk.number), sizeGb, perVm: new Map(), vmVirtualActualGb: 0 };
    });
    const diskMetaByNumber = new Map(diskMetaList.map((m) => [m.number, m]));
    const vmAggregateTotals = new Map();

    allLiveVms.forEach((vm) => {
      if (!vm || typeof vm !== 'object') return;
      const vmId = String(vm.id ?? vm.guid ?? '').trim();
      const vmName = String(vm.name || vmId || 'VM').trim();
      const vmKey = vmId ? `vm:${vmId}` : `vm:${vmName}`;
      const isRunning = Boolean(vm.running);
      const attachments = getVmHardDiskAttachments(vm);
      attachments.forEach((d) => {
        const targetDiskNum = resolveAttachmentDiskNumber(d);
        if (targetDiskNum === null) return;
        const dMeta = diskMetaByNumber.get(targetDiskNum);
        if (!dMeta) return;
        const isPhys = isAttachmentPhysical(d);
        const actualBytes = readAttachmentActualBytes(d);
        const gb = isPhys
          ? (actualBytes !== null && actualBytes > 0 ? actualBytes / 1073741824 : dMeta.sizeGb)
          : (actualBytes !== null && actualBytes > 0 ? actualBytes / 1073741824 : 0);
        if (!isPhys) dMeta.vmVirtualActualGb += gb;
        const readMb = isRunning ? Math.max(0, (readNullableFloat(d.readBytesPerSec ?? d.ReadBytesPerSecond) ?? 0) / 1048576) : 0;
        const writeMb = isRunning ? Math.max(0, (readNullableFloat(d.writeBytesPerSec ?? d.WriteBytesPerSecond) ?? 0) / 1048576) : 0;
        const cur = dMeta.perVm.get(vmKey) || { key: vmKey, name: vmName, actualGb: 0, readMb: 0, writeMb: 0, passthrough: false };
        cur.actualGb += gb;
        cur.readMb += readMb;
        cur.writeMb += writeMb;
        cur.passthrough = cur.passthrough || isPhys;
        dMeta.perVm.set(vmKey, cur);

        const agg = vmAggregateTotals.get(vmKey) || { key: vmKey, name: vmName, actualGb: 0, readMb: 0, writeMb: 0 };
        agg.actualGb += gb;
        agg.readMb += readMb;
        agg.writeMb += writeMb;
        vmAggregateTotals.set(vmKey, agg);
      });
    });

    const rankedVmKeys = Array.from(vmAggregateTotals.values())
      .sort((a, b) => (b.actualGb - a.actualGb) || a.name.localeCompare(b.name))
      .map((item) => item.key);
    const vmSlotByKey = new Map(rankedVmKeys.map((key, idx) => [key, idx]));

    const totalsByKey = new Map();
    const addSummary = (key, meta, actualGb, readMb = 0, writeMb = 0) => {
      const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, readMb: 0, writeMb: 0, totalMb: 0 };
      prev.actualGb += actualGb;
      prev.readMb += readMb;
      prev.writeMb += writeMb;
      prev.totalMb = prev.readMb + prev.writeMb;
      totalsByKey.set(key, prev);
    };
    addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, 0, 0, 0);

    const cards = diskMetaList.map((dMeta) => {
      const { disk, sizeGb, perVm, vmVirtualActualGb } = dMeta;
      const isOffline = Boolean(disk.offline || disk.isOffline === true);
      const rawDiskReadBps = readNullableFloat(disk.readBytesPerSec ?? disk.ReadBytesPerSecond);
      const rawDiskWriteBps = readNullableFloat(disk.writeBytesPerSec ?? disk.WriteBytesPerSecond);
      const diskReadMb = rawDiskReadBps !== null && rawDiskReadBps >= 0 ? rawDiskReadBps / 1048576 : parseStorageRateMb(disk.readRate);
      const diskWriteMb = rawDiskWriteBps !== null && rawDiskWriteBps >= 0 ? rawDiskWriteBps / 1048576 : parseStorageRateMb(disk.writeRate);
      const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

      const vmCapConsumers = [];
      const vmIoConsumers = [];
      let vmUsedGb = 0;
      let vmReadSum = 0;
      let vmWriteSum = 0;
      Array.from(perVm.values())
        .sort((a, b) => (b.actualGb - a.actualGb) || ((vmSlotByKey.get(a.key) ?? 0) - (vmSlotByKey.get(b.key) ?? 0)))
        .forEach((entry) => {
          const slotIdx = vmSlotByKey.get(entry.key) ?? 0;
          const color = getHostVmPaletteColor(slotIdx);
          const ioSum = entry.readMb + entry.writeMb;
          vmUsedGb += entry.actualGb;
          vmReadSum += entry.readMb;
          vmWriteSum += entry.writeMb;
          vmCapConsumers.push({
            key: entry.key,
            name: entry.name,
            slotIdx,
            kind: 'vm',
            color,
            actualGb: entry.actualGb,
            passthrough: entry.passthrough
          });
          if (ioSum > 0) {
            vmIoConsumers.push({
              key: entry.key,
              name: entry.name,
              slotIdx,
              kind: 'vm',
              color,
              readMb: entry.readMb,
              writeMb: entry.writeMb,
              totalMb: ioSum,
              iops: 0,
              queue: 0
            });
          }
          addSummary(entry.key, { key: entry.key, name: entry.name, slotIdx, kind: 'vm', color }, entry.actualGb, entry.readMb, entry.writeMb);
        });

      const totalRead = Math.max(diskReadMb, vmReadSum);
      const totalWrite = Math.max(diskWriteMb, vmWriteSum);
      const totalIo = totalRead + totalWrite;

      if (isOffline && vmCapConsumers.length === 0) {
        return {
          disk,
          sizeGb,
          usedGb: 0,
          actualUsedGb: 0,
          freeGb: sizeGb,
          activePct: 0,
          totalRead: 0,
          totalWrite: 0,
          totalIo: 0,
          capConsumers: [],
          capBarItems: sizeGb > 0 ? [{ key: '__free__', name: t('空闲'), kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.32)' }] : [],
          ioConsumers: []
        };
      }

      const rawUsedBytes = readNullableFloat(disk.usedBytes ?? disk._raw?.UsedBytes ?? disk._raw?.usedBytes);
      const hasUsedBytes = rawUsedBytes !== null && rawUsedBytes >= 0;
      const reportedUsedGb = hasUsedBytes ? rawUsedBytes / 1073741824 : vmUsedGb;
      const hostGb = (isOffline && !hasUsedBytes)
        ? 0
        : Math.max(0, reportedUsedGb - vmVirtualActualGb);
      const actualUsedGb = Math.min(sizeGb, hostGb + vmUsedGb);
      const freeGb = Math.max(0, sizeGb - actualUsedGb);

      const hostRead = Math.max(0, totalRead - vmReadSum);
      const hostWrite = Math.max(0, totalWrite - vmWriteSum);
      const hostIo = hostRead + hostWrite;
      addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, hostGb, hostRead, hostWrite);

      const hostCap = hostGb > 0.01 ? { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, actualGb: hostGb } : null;
      const capConsumers = arrangeHostConsumers({
        hostItem: hostCap,
        vmItems: vmCapConsumers,
        valueKey: 'actualGb',
        colorOrder
      });
      const capBarItems = freeGb > 0.01
        ? [...capConsumers, { key: '__free__', name: t('空闲'), kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
        : capConsumers;
      const ioConsumers = arrangeHostConsumers({
        hostItem: { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIo, iops: 0, queue: 0 },
        vmItems: vmIoConsumers,
        valueKey: 'totalMb',
        colorOrder
      }).filter((c) => c.totalMb > 0);

      return {
        disk,
        sizeGb,
        usedGb: actualUsedGb,
        actualUsedGb,
        freeGb,
        activePct,
        totalRead,
        totalWrite,
        totalIo: Math.max(totalIo, ioConsumers.reduce((s, c) => s + c.totalMb, 0)),
        capConsumers,
        capBarItems,
        ioConsumers
      };
    });

    const hostItem = totalsByKey.get('__host__');
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: rankedVmKeys.map((key) => totalsByKey.get(key)).filter(Boolean),
      valueKey: 'actualGb',
      colorOrder
    });
    return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const rawVmCount = hostState.mockVmCount;
  const parsedVmCount = rawVmCount === '' || rawVmCount === null || rawVmCount === undefined
    ? (HOST_SYS.runningVmCount || 2)
    : Number(rawVmCount);
  const vmCount = Math.max(0, Number.isFinite(parsedVmCount) ? Math.round(parsedVmCount) : 2);

  if (activePresetKey !== 'default') {
    const totalsByKey = new Map();
    const addSummary = (key, meta, actualGb, ioMb) => {
      const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, totalMb: 0 };
      prev.actualGb = Number((prev.actualGb + actualGb).toFixed(1));
      prev.totalMb = Number((prev.totalMb + ioMb).toFixed(2));
      totalsByKey.set(key, prev);
    };
    addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, 0, 0);

    const onlineNonPtIndexes = diskList
      .map((d, idx) => (!d.offline && d.passthroughVmIdx === undefined ? idx : -1))
      .filter((idx) => idx >= 0);

    const presetBaseCount = Math.max(0, Number(activePreset?.defaultVmCount) || 0);
    const extraCount = Math.max(0, vmCount - presetBaseCount);
    const extraPerDisk = new Map();
    for (let e = 0; e < extraCount && onlineNonPtIndexes.length > 0; e++) {
      const vmIdx = presetBaseCount + e;
      const targetDiskIdx = onlineNonPtIndexes[e % onlineNonPtIndexes.length];
      if (!extraPerDisk.has(targetDiskIdx)) extraPerDisk.set(targetDiskIdx, []);
      extraPerDisk.get(targetDiskIdx).push({
        vmIdx,
        actualGb: 36 + ((vmIdx * 7) % 44)
      });
    }

    const cards = diskList.map((disk, diskIdx) => {
      const sizeGb = Math.max(10, parseStorageSizeGb(disk.sizeText));
      const totalRead = parseStorageRateMb(disk.readRate);
      const totalWrite = parseStorageRateMb(disk.writeRate);
      const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

      if (disk.offline && disk.passthroughVmIdx !== undefined && vmCount > 0) {
        const vmIdx = disk.passthroughVmIdx;
        const name = getMockVmName(vmIdx);
        const key = `vm:${name}`;
        const color = getHostVmPaletteColor(vmIdx);
        const ptConsumer = {
          key,
          name,
          slotIdx: vmIdx,
          kind: 'vm',
          color,
          actualGb: Number(sizeGb.toFixed(1)),
          passthrough: true
        };
        const ptIo = Number((totalRead + totalWrite).toFixed(1));
        addSummary(key, { key, name, slotIdx: vmIdx, kind: 'vm', color }, ptConsumer.actualGb, ptIo);
        return {
          disk,
          sizeGb,
          usedGb: sizeGb,
          actualUsedGb: sizeGb,
          freeGb: 0,
          activePct,
          totalRead,
          totalWrite,
          totalIo: ptIo,
          capConsumers: [ptConsumer],
          capBarItems: [ptConsumer],
          ioConsumers: ptIo > 0 ? [{ key, name, slotIdx: vmIdx, kind: 'vm', color, readMb: totalRead, writeMb: totalWrite, totalMb: ptIo, iops: 420, queue: 2 }] : []
        };
      }

      if (disk.offline) {
        return {
          disk,
          sizeGb,
          usedGb: 0,
          actualUsedGb: 0,
          freeGb: sizeGb,
          activePct: 0,
          totalRead: 0,
          totalWrite: 0,
          totalIo: 0,
          capConsumers: [],
          capBarItems: [{ key: '__free__', name: t('未分配空闲'), kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.25)' }],
          ioConsumers: []
        };
      }

      const hostGb = Number((typeof disk.hostGb === 'number' ? disk.hostGb : 48.0).toFixed(1));
      const baseAssign = Array.isArray(disk.assignments) ? disk.assignments : [];
      const activeAssign = vmCount === 0
        ? []
        : [...baseAssign.filter((a) => a.vmIdx < vmCount || vmCount >= presetBaseCount), ...(extraPerDisk.get(diskIdx) || [])];

      const rawVmSum = activeAssign.reduce((s, a) => s + Math.max(0.1, Number(a.actualGb) || 0), 0);
      const maxVmRoom = Math.max(0, sizeGb * 0.94 - hostGb);
      const scaleFactor = rawVmSum > maxVmRoom && rawVmSum > 0 ? maxVmRoom / rawVmSum : 1;

      const vmCapConsumers = activeAssign.map((a) => {
        const name = getMockVmName(a.vmIdx);
        const key = `vm:${name}`;
        const actualGb = Number(Math.max(0.1, (Number(a.actualGb) || 0) * scaleFactor).toFixed(1));
        return {
          key,
          name,
          slotIdx: a.vmIdx,
          kind: 'vm',
          color: getHostVmPaletteColor(a.vmIdx),
          actualGb
        };
      });

      const vmUsedGb = Number(vmCapConsumers.reduce((s, c) => s + c.actualGb, 0).toFixed(1));
      const actualUsedGb = Number(Math.min(sizeGb, hostGb + vmUsedGb).toFixed(1));
      const freeGb = Number(Math.max(0, sizeGb - actualUsedGb).toFixed(1));

      const hostRead = Number((totalRead * (vmCapConsumers.length === 0 ? 1 : disk.number === 0 ? 0.45 : 0.14)).toFixed(1));
      const hostWrite = Number((totalWrite * (vmCapConsumers.length === 0 ? 1 : disk.number === 0 ? 0.42 : 0.12)).toFixed(1));
      const hostIoTotal = Number((hostRead + hostWrite).toFixed(1));
      const vmIoConsumers = [];
      let remR = Number(Math.max(0, totalRead - hostRead).toFixed(1));
      let remW = Number(Math.max(0, totalWrite - hostWrite).toFixed(1));
      vmCapConsumers.forEach((vc, idx) => {
        const isLast = idx === vmCapConsumers.length - 1;
        const share = isLast ? 1 : 1 / Math.max(1, vmCapConsumers.length - idx);
        const r = Number((remR * share).toFixed(1));
        const w = Number((remW * share).toFixed(1));
        remR = Math.max(0, Number((remR - r).toFixed(1)));
        remW = Math.max(0, Number((remW - w).toFixed(1)));
        const sum = Number((r + w).toFixed(1));
        if (sum > 0) {
          vmIoConsumers.push({
            key: vc.key,
            name: vc.name,
            slotIdx: vc.slotIdx,
            kind: 'vm',
            color: vc.color,
            readMb: r,
            writeMb: w,
            totalMb: sum,
            iops: Math.max(24, Math.round(sum * 32)),
            queue: sum >= 8 ? 2 : 1
          });
        }
      });

      const ioMap = new Map(vmIoConsumers.map((c) => [c.key, c.totalMb]));
      vmCapConsumers.forEach((c) => addSummary(c.key, c, c.actualGb, ioMap.get(c.key) || 0));
      addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, hostGb, hostIoTotal);

      const hostCap = hostGb > 0.01 ? { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, actualGb: hostGb } : null;
      const capConsumers = arrangeHostConsumers({
        hostItem: hostCap,
        vmItems: vmCapConsumers,
        valueKey: 'actualGb',
        colorOrder
      });
      const capBarItems = freeGb > 0.05
        ? [...capConsumers, { key: '__free__', name: t('空闲'), kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
        : capConsumers;
      const ioConsumers = arrangeHostConsumers({
        hostItem: { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIoTotal, iops: 120, queue: 1 },
        vmItems: vmIoConsumers,
        valueKey: 'totalMb',
        colorOrder
      }).filter((c) => c.totalMb > 0);

      return {
        disk,
        sizeGb,
        usedGb: actualUsedGb,
        actualUsedGb,
        freeGb,
        activePct,
        totalRead,
        totalWrite,
        totalIo: Number(ioConsumers.reduce((s, c) => s + c.totalMb, 0).toFixed(1)),
        capConsumers,
        capBarItems,
        ioConsumers
      };
    });

    const hostItem = totalsByKey.get('__host__');
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: Array.from(totalsByKey.values()).filter((it) => it.kind === 'vm'),
      valueKey: 'actualGb',
      colorOrder
    });
    return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const vms = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    return {
      idx: i,
      slotIdx: i,
      key: `vm:${name}`,
      name,
      color: getHostVmPaletteColor(i),
      actualGb: Math.max(16, 56 - ((i * 5) % 34))
    };
  });

  const totalsByKey = new Map();
  const addSummary = (key, meta, actualGb, ioMb) => {
    const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, totalMb: 0 };
    prev.actualGb = Number((prev.actualGb + actualGb).toFixed(1));
    prev.totalMb = Number((prev.totalMb + ioMb).toFixed(2));
    totalsByKey.set(key, prev);
  };
  addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, 0, 0);
  vms.forEach((vm) => addSummary(vm.key, { ...vm, kind: 'vm' }, 0, 0));

  const onlineDisks = diskList.filter((d) => !d.offline);
  const hasSecondaryOnline = onlineDisks.length > 1;

  const cards = diskList.map((disk) => {
    const sizeGb = Math.max(10, parseStorageSizeGb(disk.sizeText));
    const totalRead = parseStorageRateMb(disk.readRate);
    const totalWrite = parseStorageRateMb(disk.writeRate);
    const totalIo = Number((totalRead + totalWrite).toFixed(2));
    const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

    if (disk.offline) {
      return {
        disk,
        sizeGb,
        usedGb: 0,
        actualUsedGb: 0,
        freeGb: sizeGb,
        activePct: 0,
        totalRead: 0,
        totalWrite: 0,
        totalIo: 0,
        capConsumers: [],
        capBarItems: [{ key: '__free__', name: t('未分配空闲'), kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.25)' }],
        ioConsumers: []
      };
    }

    const hostGb = disk.number === 0 ? 168.4 : 24.0;
    const diskVms = hasSecondaryOnline
      ? vms.filter((v) => (disk.number === 0 ? v.idx === 0 || v.idx % 4 === 0 : v.idx !== 0 && v.idx % 4 !== 0))
      : vms;

    const maxVmCap = Math.max(0, sizeGb * 0.86 - hostGb);
    const rawVmSum = diskVms.reduce((s, v) => s + v.actualGb, 0) || 1;
    const capScale = rawVmSum > maxVmCap ? maxVmCap / rawVmSum : 1;

    const vmCapConsumers = diskVms.map((v) => {
      const gb = Number((v.actualGb * capScale).toFixed(1));
      return {
        key: v.key,
        name: v.name,
        slotIdx: v.slotIdx,
        kind: 'vm',
        color: v.color,
        actualGb: gb
      };
    });

    const vmUsedGb = Number(vmCapConsumers.reduce((s, c) => s + c.actualGb, 0).toFixed(1));
    const actualUsedGb = Number(Math.min(sizeGb, hostGb + vmUsedGb).toFixed(1));
    const freeGb = Number(Math.max(0, sizeGb - actualUsedGb).toFixed(1));

    const hostRead = Number((totalRead * (disk.number === 0 ? 0.45 : 0.12)).toFixed(1));
    const hostWrite = Number((totalWrite * (disk.number === 0 ? 0.42 : 0.10)).toFixed(1));
    const hostIoTotal = Number((hostRead + hostWrite).toFixed(1));
    const vmIoConsumers = [];
    const activeIoVms = diskVms.slice(0, Math.min(diskVms.length, 6));
    let remR = Number(Math.max(0, totalRead - hostRead).toFixed(1));
    let remW = Number(Math.max(0, totalWrite - hostWrite).toFixed(1));

    activeIoVms.forEach((vm, idx) => {
      const isLast = idx === activeIoVms.length - 1;
      const ratio = idx === 0 ? 0.48 : Math.max(0.12, 0.52 / Math.max(1, activeIoVms.length - 1));
      const r = isLast ? Number(remR.toFixed(1)) : Number((remR * ratio).toFixed(1));
      const w = isLast ? Number(remW.toFixed(1)) : Number((remW * ratio).toFixed(1));
      if (!isLast) {
        remR = Math.max(0, Number((remR - r).toFixed(1)));
        remW = Math.max(0, Number((remW - w).toFixed(1)));
      }
      const sum = Number((r + w).toFixed(1));
      if (sum > 0) {
        vmIoConsumers.push({
          key: vm.key,
          name: vm.name,
          slotIdx: vm.slotIdx,
          kind: 'vm',
          color: vm.color,
          readMb: r,
          writeMb: w,
          totalMb: sum,
          iops: Math.max(24, Math.round(sum * 32)),
          queue: sum >= 8 ? 2 : sum >= 3 ? 1 : 0
        });
      }
    });

    const ioMap = new Map(vmIoConsumers.map((c) => [c.key, c.totalMb]));
    vmCapConsumers.forEach((c) => addSummary(c.key, c, c.actualGb, ioMap.get(c.key) || 0));
    addSummary('__host__', { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor }, hostGb, hostIoTotal);

    const hostCap = { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, actualGb: hostGb };
    const capConsumers = arrangeHostConsumers({
      hostItem: hostCap,
      vmItems: vmCapConsumers,
      valueKey: 'actualGb',
      colorOrder
    });
    const capBarItems = freeGb > 0.05
      ? [...capConsumers, { key: '__free__', name: t('空闲'), kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
      : capConsumers;
    const ioConsumers = arrangeHostConsumers({
      hostItem: { key: '__host__', name: t('宿主机'), kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIoTotal, iops: disk.number === 0 ? 310 : 95, queue: 1 },
      vmItems: vmIoConsumers,
      valueKey: 'totalMb',
      colorOrder
    }).filter((c) => c.totalMb > 0);

    return {
      disk,
      sizeGb,
      usedGb: actualUsedGb,
      actualUsedGb,
      freeGb,
      activePct,
      totalRead,
      totalWrite,
      totalIo: Number(ioConsumers.reduce((s, c) => s + c.totalMb, 0).toFixed(1)),
      capConsumers,
      capBarItems,
      ioConsumers
    };
  });

  const hostItem = totalsByKey.get('__host__');
  const vmItems = arrangeHostConsumers({
    hostItem: null,
    vmItems: vms.map((v) => totalsByKey.get(v.key)).filter(Boolean),
    valueKey: 'actualGb',
    colorOrder
  });
  return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
}

function renderHostStorageLegendSidebar(storageData, hoveredKey) {
  const selectedSet = new Set(hostState.selectedStorageKeys || []);
  const makeChip = (it) => {
    const chipReading = formatStorageSizeGb(it.actualGb);
    const chipTitle = tf('{0}，实占 {1}，速率 {2} / {3}', it.name, chipReading, formatStorageRateMb(it.readMb || 0), formatStorageRateMb(it.writeMb || 0));
    return `
      <button type="button"
        class="host-led-chip ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-storage-key="${esc(it.key)}"
        title="${esc(chipTitle)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  const hasVms = (storageData.vmItems || []).length > 0;
  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host ${hasVms ? '' : 'is-no-individual'}">
        ${makeChip(storageData.hostItem)}
      </div>
      <div class="host-led-legend host-led-vm-scroll">${storageData.vmItems.map((v) => makeChip(v)).join('')}</div>
    </div>
  `;
}

function buildStorageBarSegmentsHtml({ diskNumber, kind, tipJson, items, totalValue, focusSet, barCls, isIoBar = false }) {
  const safeTotal = Math.max(0.01, totalValue);
  let renderItems = items;
  if (isIoBar && !focusSet && items.length > 6) {
    const kept = [];
    let otherMb = 0;
    items.forEach((it) => {
      const pct = (it.totalMb / safeTotal) * 100;
      if (it.kind === 'host' || kept.length < 5 || pct >= 4) {
        kept.push(it);
      } else {
        otherMb += it.totalMb;
      }
    });
    if (otherMb > 0) {
      kept.push({ key: '__other__', name: t('其他低负载虚拟机'), kind: 'other', color: HOST_LED_OTHER_COLOR, totalMb: otherMb });
    }
    renderItems = kept;
  }

  const segsHtml = renderItems
    .map((item) => {
      const isFree = item.kind === 'free';
      const isOther = item.kind === 'other';
      const isSelectable = !isFree && !isOther;
      const isFocused = isSelectable && Boolean(focusSet && focusSet.has(item.key));
      const isDimmed = Boolean(focusSet) && !isFocused;
      const segId = `${kind}:${diskNumber}:${item.key}`;
      const keyAttr = isSelectable ? ` data-storage-key="${esc(item.key)}"` : '';
      const val = isIoBar ? item.totalMb : item.actualGb;
      if (val <= (hostState.isLive && !isIoBar ? 0.01 : 0)) return '';
      const rawPct = (val / safeTotal) * 100;
      const cls = [
        'host-share-seg',
        isFree ? 'is-free' : '',
        isFocused ? 'is-focused' : '',
        isDimmed ? 'is-dimmed' : ''
      ].filter(Boolean).join(' ');
      const bgStyle = isFree ? '' : `background:${item.color};`;
      return `<div class="${cls}"${keyAttr} data-storage-seg="${esc(segId)}" data-storage-tip="${esc(tipJson)}" style="width:${Math.max(0.5, rawPct).toFixed(2)}%;${bgStyle}"></div>`;
    })
    .filter(Boolean)
    .join('');

  return `<div class="host-share-bar ${barCls}">${segsHtml}</div>`;
}

function getStorageDiskMeta(card, focusSet, orderedItems) {
  const {
    disk,
    sizeGb,
    actualUsedGb,
    freeGb,
    capConsumers,
    capBarItems,
    ioConsumers,
    totalRead,
    totalWrite,
    activePct
  } = card;
  const matchedCap = focusSet ? capBarItems.filter((c) => c.kind !== 'free' && focusSet.has(c.key)) : [];
  const matchedIo = focusSet ? ioConsumers.filter((c) => focusSet.has(c.key)) : [];
  const focusedActualGb = matchedCap.reduce((s, c) => s + (c.actualGb || 0), 0);
  const focusedRead = matchedIo.reduce((s, c) => s + (c.readMb || 0), 0);
  const focusedWrite = matchedIo.reduce((s, c) => s + (c.writeMb || 0), 0);

  const isOfflineEmpty = Boolean(disk.offline) && capConsumers.length === 0;
  const hasFocusMatch = !focusSet || (isOfflineEmpty ? focusSet.has('__host__') : (matchedCap.length > 0 || matchedIo.length > 0));
  const headCapReading = focusSet
    ? formatStorageSizeGb(focusedActualGb)
    : formatStoragePairReading(actualUsedGb, sizeGb);
  const headIoReading = focusSet
    ? `${formatStorageRateMb(focusedRead)} / ${formatStorageRateMb(focusedWrite)}`
    : `${formatStorageRateMb(totalRead)} / ${formatStorageRateMb(totalWrite)}`;

  const singleItem = focusSet && focusSet.size === 1 ? orderedItems.find((it) => focusSet.has(it.key)) : null;
  const headSubText = isOfflineEmpty
    ? t('已脱机（可直通独占）')
    : focusSet
      ? tf('{0}  读 {1}  写 {2}', singleItem ? singleItem.name : tf('已选 {0} 项', focusSet.size), formatStorageRateMb(focusedRead), formatStorageRateMb(focusedWrite))
      : disk.offline
        ? tf('直通独占  读 {0}  写 {1}', formatStorageRateMb(totalRead), formatStorageRateMb(totalWrite))
        : tf('空闲 {0}  读 {1}  写 {2}', formatStorageSizeGb(freeGb), formatStorageRateMb(totalRead), formatStorageRateMb(totalWrite));

  const capTipSlices = capConsumers
    .filter((c) => !hostState.isLive || c.actualGb > 0.01)
    .map((c) => ({
      key: c.key,
      name: c.name,
      value: formatStorageSizeGb(c.actualGb),
      color: c.color
    }));
  capTipSlices.push({
    key: '__free__',
    name: t('空闲'),
    value: formatStorageSizeGb(freeGb),
    color: 'rgba(128, 136, 148, 0.55)',
    divider: true
  });

  const capTipJson = JSON.stringify({
    kind: 'pool',
    title: tf('磁盘 {0}', disk.number),
    sub: formatStoragePairReading(actualUsedGb, sizeGb),
    slices: capTipSlices
  });

  const ioTipJson = JSON.stringify({
    kind: 'pool',
    title: tf('磁盘 {0}', disk.number),
    sub: tf('实时 IO ({0} / 活动 {1}%)', formatStorageRateMb(card.totalIo), activePct),
    slices: ioConsumers.map((c) => ({
      key: c.key,
      name: c.name,
      value: tf('读 {0} / 写 {1}', formatStorageRateMb(c.readMb), formatStorageRateMb(c.writeMb)),
      color: c.color
    })),
    emptyText: t('当前磁盘无读写吞吐')
  });

  const roleBadge = disk.number === 0
    ? t('系统盘')
    : disk.offline && !isOfflineEmpty
      ? t('直通独占盘')
      : disk.canPassthrough
        ? t('可直通独占')
        : t('数据盘');
  const vmCountOnDisk = Math.max(0, card.capConsumers.filter((c) => c.kind === 'vm').length);
  const shareBadge = isOfflineEmpty
    ? t('已脱机')
    : disk.offline
      ? t('VM 直通独占')
      : vmCountOnDisk > 0
        ? tf('宿主 + {0} 台 VM', vmCountOnDisk)
        : t('仅宿主使用');

  return {
    hasFocusMatch,
    isOfflineEmpty,
    headCapReading,
    headIoReading,
    headSubText,
    focusedGb: focusedActualGb,
    focusedRead,
    focusedWrite,
    capTipJson,
    ioTipJson,
    roleBadge,
    shareBadge
  };
}

export function renderHostStorageOverview(storageData, focusKeys, hoveredKey) {
  const focusSet = toSelectionSet(focusKeys);
  const styleMode = STORAGE_STYLE_CANDIDATES.includes(hostState.storageStyle) ? hostState.storageStyle : 'capacity-hero';
  const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;

  if (styleMode === 'capacity-hero') {
    const onlineCount = storageData.cards.filter((c) => !(c.disk.offline && c.capConsumers.length === 0)).length;
    const stageCount = onlineCount > 0 ? onlineCount : storageData.cards.length;
    const countCls = stageCount <= 4 ? `is-mem-count-${stageCount}` : 'is-mem-count-many';
    const speedMode = STORAGE_SPEED_MODES.includes(hostState.storageSpeed) ? hostState.storageSpeed : 'off';
    const idleMode = STORAGE_SPEED_IDLE_MODES.includes(hostState.storageSpeedIdle) ? hostState.storageSpeedIdle : 'hide-idle';
    const cardsHtml = storageData.cards.length === 0
      ? `<div class="host-share-card host-mem-node-card is-empty"><div style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${esc(t('宿主机未上报物理磁盘设备'))}</div></div>`
      : storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        if (meta.isOfflineEmpty) {
          return `
            <div class="host-share-card host-mem-node-card host-storage-hero-card is-offline-disk ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
              <div class="host-share-card-head">
                <div class="host-share-card-title-wrap">
                  <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                  <div class="host-share-title-line">
                    <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                    <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  </div>
                </div>
                <div class="host-share-reading-col">
                  <span class="host-share-reading-sub">${t('已脱机')}</span>
                  <span class="host-share-reading">${esc(formatStorageSizeGb(card.sizeGb))}</span>
                </div>
              </div>
            </div>
          `;
        }
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-hero'
        });
        const heroReading = meta.headCapReading;
        const readMb = focusSet ? meta.focusedRead : card.totalRead;
        const writeMb = focusSet ? meta.focusedWrite : card.totalWrite;
        const isRateActive = readMb + writeMb >= 0.1;
        const showRate = speedMode !== 'off' && (idleMode === 'always' || isRateActive);
        const rateText = tf('读 {0} / 写 {1}', formatStorageRateMb(readMb), formatStorageRateMb(writeMb));
        const headerPillHtml = speedMode === 'header-pill' && showRate
          ? `<span class="host-storage-rate-pill ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
          : '';
        let extraSpeedHtml = '';
        if (speedMode === 'footer-row') {
          const rightRateHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : '';
          extraSpeedHtml = `
            <div class="host-storage-hero-foot">
              <span>${tf('空闲 {0}', esc(formatStorageSizeGb(card.freeGb)))}</span>
              ${rightRateHtml}
            </div>
          `;
        } else if (speedMode === 'dual-bar') {
          const ioBarHtml = buildStorageBarSegmentsHtml({
            diskNumber: card.disk.number,
            kind: 'io',
            tipJson: meta.ioTipJson,
            items: card.ioConsumers,
            totalValue: Math.max(0.1, card.totalIo),
            focusSet,
            barCls: 'is-hero-io',
            isIoBar: true
          });
          const ioRightHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : `<span class="host-storage-hero-rate is-quiet">${t('静默')}</span>`;
          extraSpeedHtml = `
            <div class="host-storage-hero-io">
              <div class="host-storage-hero-io-head">
                <span>${t('实时读写分摊')}</span>
                ${ioRightHtml}
              </div>
              ${ioBarHtml}
            </div>
          `;
        }
        return `
          <div class="host-share-card host-mem-node-card host-storage-hero-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-share-card-head">
              <div class="host-share-card-title-wrap">
                <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                <div class="host-share-title-line">
                  <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  ${headerPillHtml}
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(heroReading)}</span>
              </div>
            </div>
            ${capBarHtml}
            ${extraSpeedHtml}
          </div>
        `;
      })
      .join('');
    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-mem-stage ${countCls}">${cardsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  if (styleMode === 'side-by-side') {
    const sectionsHtml = storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-storage-side'
        });
        const ioBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'io',
          tipJson: meta.ioTipJson,
          items: card.ioConsumers,
          totalValue: Math.max(0.1, card.totalIo),
          focusSet,
          barCls: 'is-storage-side',
          isIoBar: true
        });
        const capFootLeft = focusSet
          ? tf('所选实占 {0} / 总容量 {1}', formatStorageSizeGb(meta.focusedGb), formatStorageSizeGb(card.sizeGb))
          : tf('已用 {0}% / 总容量 {1}', Math.round((card.actualUsedGb / card.sizeGb) * 100), formatStorageSizeGb(card.sizeGb));
        const capFootRight = tf('空闲 {0}', formatStorageSizeGb(card.freeGb));

        const pairHtml = meta.isOfflineEmpty
          ? `
            <div class="host-storage-offline-bar">
              <span class="fi">&#xEDA2;</span>
              <span>${tf('当前物理盘已脱机（{0}）', card.disk.canPassthrough ? t('支持直通给单台虚拟机独占访问，不参与宿主文件系统共享') : t('当前未联机分配'))}</span>
            </div>
          `
          : `
            <div class="host-storage-pair-grid">
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">${t('空间分配')}</span>
                  <span class="host-led-pct">${esc(meta.headCapReading)}</span>
                </div>
                ${capBarHtml}
                <div class="host-storage-foot">
                  <span>${esc(capFootLeft)}</span>
                  <span>${esc(capFootRight)}</span>
                </div>
              </div>
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">${t('实时吞吐（读 / 写）')}</span>
                  <span class="host-led-pct">${esc(meta.headIoReading)}</span>
                </div>
                ${ioBarHtml}
                <div class="host-storage-foot">
                  <span>${tf('活动时间 {0}%', card.activePct)}</span>
                  <span>${tf('总吞吐 {0}', formatStorageRateMb(card.totalIo))}</span>
                </div>
              </div>
            </div>
          `;

        return `
          <section class="host-cpu-section ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-cpu-head">
              <div class="host-gpu-head-left">
                <div class="host-gpu-head-icon"><span class="fi">&#xEDA2;</span></div>
                <div class="host-gpu-head-title-row">
                  <span class="host-gpu-head-idx">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-gpu-head-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(meta.isOfflineEmpty ? t('已脱机') : meta.headCapReading)}</span>
              </div>
            </div>
            ${pairHtml}
          </section>
        `;
      })
      .join('');

    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-cpu-stage">${sectionsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  // Candidate 3 ('cap-plus-io'): Per-disk card with Hero Capacity Bar + Sleek Live IO Bar
  const cardsHtml = storageData.cards
    .map((card) => {
      const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
      const capBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'cap',
        tipJson: meta.capTipJson,
        items: card.capBarItems,
        totalValue: card.sizeGb,
        focusSet,
        barCls: 'is-storage-cap'
      });
      const ioBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'io',
        tipJson: meta.ioTipJson,
        items: card.ioConsumers,
        totalValue: Math.max(0.1, card.totalIo),
        focusSet,
        barCls: 'is-storage-io',
        isIoBar: true
      });
      const capRightLabel = tf('已用 {0} / 空闲 {1}', formatStorageSizeGb(card.actualUsedGb), formatStorageSizeGb(card.freeGb));

      const bodyBarsHtml = meta.isOfflineEmpty
        ? `
          <div class="host-storage-offline-bar">
            <span class="fi">&#xEDA2;</span>
            <span>${card.disk.canPassthrough ? t('当前磁盘已脱机并处于可直通状态，尚未挂载到任何虚拟机。挂载后将由单台虚拟机独占访问。') : t('当前物理盘处于脱机状态。')}</span>
          </div>
        `
        : `
          <div class="host-share-bar-section">
            <div class="host-share-bar-label">
              <span>${t('空间分配')}</span>
              <span>${esc(capRightLabel)}</span>
            </div>
            ${capBarHtml}
          </div>
          <div class="host-share-bar-section is-io-row">
            <div class="host-share-bar-label">
              <span>${t('实时读写 IO 分摊')}</span>
              <span>${tf('读 {0} / 写 {1} / 活动 {2}%', formatStorageRateMb(focusSet ? meta.focusedRead : card.totalRead), formatStorageRateMb(focusSet ? meta.focusedWrite : card.totalWrite), card.activePct)}</span>
            </div>
            ${ioBarHtml}
          </div>
        `;

      return `
        <div class="host-share-card host-storage-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
          <div class="host-share-card-head">
            <div class="host-share-card-title-wrap">
              <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
              <div class="host-share-title-col">
                <div class="host-share-title-line">
                  <span class="host-share-title">${tf('磁盘 {0}', card.disk.number)}</span>
                  <span class="host-share-model">${esc(card.disk.name)}</span>
                </div>
                <div class="host-share-badges">
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(normalizeBinaryStorageUnitText(card.disk.sizeText))}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                </div>
              </div>
            </div>
            <div class="host-share-reading-col">
              <span class="host-share-reading">${esc(meta.isOfflineEmpty ? t('已脱机') : meta.headCapReading)}</span>
            </div>
          </div>
          ${bodyBarsHtml}
        </div>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-share-stage">${cardsHtml}</div>
      ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
    </div>
  `;
}
