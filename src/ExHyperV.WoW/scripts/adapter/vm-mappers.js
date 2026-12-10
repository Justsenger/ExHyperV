import { BYTES_PER_GIB, formatBytesCompact, formatTimespanText, toNullableBool, toNullableNumber } from './formatters.js';
import { UMA_DEDICATED_THRESHOLD_BYTES, cleanVendorName, normalizeGpuDeviceId } from './host-mappers.js';
import { t, tf } from '../i18n.js';
import { pickField } from '../server-client.js';
import { OS_TYPES } from '../ui-design-data.js';
import { RUNNING_STATES, isVmRunningState, normalizeVmState } from '../vm-state.js';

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

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createVmMappers(context) {
  const { adapterState } = context;

  /** @param {import('../../types/contracts.js').FieldCase<Partial<import('../../types/contracts.js').VmInventoryItem>>} rawVm */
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
        ? effectiveStorage.map((st, idx) => context.storageMappers.mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
        : rawDiskStats.map((stat, idx) => context.storageMappers.mapFallbackDiskPair(stat, idx, prevDisks[idx]));
    const disks = pairs.map((p) => p.diskView);
    const storageItems = pairs.map((p) => p.storageItem);

    const rawNets = pickField(rawVm, 'NetworkAdapters');
    const adapters = context.networkMappers.mapVmAdapters(rawNets, existingVm?.adapters || cachedDetail?.networkAdapters || []);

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
      // NPU reports shared system memory only.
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

  /** @returns {import("../../types/adapter.js").CheckpointViewNode[]} */
  function mapCheckpointNodes(rawList) {
    const arr = Array.isArray(rawList) ? rawList : [];
    /** @type {import("../../types/adapter.js").CheckpointViewNode[]} */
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

  return { mapVmInstance, updateHostGpuAssignments, mapBootKindGlyph, mapCheckpointNodes, mapVmGpuAssignments };
}
