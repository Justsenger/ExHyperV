import { BYTES_PER_GIB, formatBytesBinary, formatBytesCompact, toNullableBool, toNullableNumber } from './formatters.js';
import {
  UMA_DEDICATED_THRESHOLD_BYTES,
  cleanVendorName,
  extractPcieCardKey,
  mapSchedulerType,
  normalizeGpuDeviceId,
  resolveHyperVDiagnostics,
  sanitizeDiagnosticText
} from './host-mappers.js';
import { t, tf } from '../i18n.js';
import { pickField } from '../server-client.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createHostOps(context) {
  const { client, adapterState, hooks } = context;
  const { runtime } = context;

  async function safeCall(apiId, args = {}, fallback = null, opts = {}) {
    try {
      return await client.call(apiId, args, opts);
    } catch {
      return fallback;
    }
  }

  function captureConnection() {
    const { connectionGeneration, baseUrl } = client;
    return () => adapterState.mode === 'live' && client.isConnected &&
      client.connectionGeneration === connectionGeneration && client.baseUrl === baseUrl;
  }

  function invalidateNetworkPoll() {
    runtime.networkPollGeneration++;
    runtime.networkPoll = null;
  }

  async function readNetworkInventory() {
    try {
      const value = await client.call('M:ExHyperV.Services.HyperVSwitchService.GetNetworkInfoAsync');
      return { value };
    } catch (error) {
      return { value: null, issue: error?.message || t('宿主网络清单读取失败') };
    }
  }
  function pollNetworkInventory() {
    const snapshot = adapterState.liveHostSnapshot;
    if (!snapshot || runtime.networkPoll || !context.connection.hasToolset('host')) return;
    const gen = runtime.networkPollGeneration;
    runtime.networkPoll = readNetworkInventory().then(raw => {
      if (gen !== runtime.networkPollGeneration || adapterState.mode !== 'live' || snapshot !== adapterState.liveHostSnapshot) return;
      context.handleStore.replaceScopeHandles('hostNetwork', raw?.value);
      Object.assign(snapshot, context.networkMappers.mapNetworkInventory(raw));
      hooks.onHostTelemetryTick?.(snapshot);
    }).catch(() => {}).finally(() => {
      if (gen === runtime.networkPollGeneration) runtime.networkPoll = null;
    });
  }

  async function refreshHostSnapshot() {
    const isCurrent = captureConnection();
    if (!isCurrent()) return null;
    if (!context.connection.hasToolset('host')) return null;

    const readIov = async () => {
      try {
        const raw = await client.call('M:ExHyperV.Services.HostProductTypeService.GetIovState', {});
        const states = ['Unsupported', 'NativeServer', 'EnabledViaRegistry', 'EnabledViaBcd', 'Disabled'];
        const value = pickField(raw, 'Data', 'data') ?? raw;
        const state = typeof value === 'number' ? states[value] : value;
        if (!states.includes(state) || pickField(raw, 'Success', 'success') === false)
          throw new Error(pickField(raw, 'Error', 'error') || t('无法读取 IOV 配置'));
        return { state, error: null };
      } catch (err) {
        return { state: null, error: sanitizeDiagnosticText(err?.message) || t('无法读取 IOV 配置') };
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
      iov,
      nativeNvmeSupportedRaw,
      nativeNvmeRaw,
      openHcl,
      pciePolicyRelaxed,
      multiPlaneOverlayRaw,
      hardwareGpuSchedulingSupportedRaw,
      hardwareGpuSchedulingRaw,
      memSpec
    ] = await Promise.all([
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetSystemInfoAsync'),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.TryReadHostMemoryMiB'),
      safeCall('M:ExHyperV.Services.HyperVHostService.GetHyperVDiagnosticsAsync'),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsVirtualizationEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HyperVHostService.IsIommuEnabled', {}, null),
      context.connection.hasToolset('devices')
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
      readIov(),
      safeCall('M:ExHyperV.Services.HostNvmeService.IsNativeNvmeSupported(System.Nullable{System.Int32})', { buildNumber: null }, null),
      safeCall('M:ExHyperV.Services.HostNvmeService.IsNativeNvmeEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HostOpenHclService.IsFirmwareLoadFromFileEnabled', {}, null),
      context.connection.hasToolset('devices')
        ? safeCall('M:ExHyperV.Services.HostGpuService.GetAssignmentRestrictionsRelaxed', {}, null)
        : Promise.resolve(null),
      safeCall('M:ExHyperV.Services.HostGpuService.IsMultiPlaneOverlayEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HostGpuService.IsHardwareGpuSchedulingSupported(System.Nullable{System.Int32})', { buildNumber: null }, null),
      safeCall('M:ExHyperV.Services.HostGpuService.IsHardwareGpuSchedulingEnabled', {}, null),
      safeCall('M:ExHyperV.Services.HostSystemInfoService.GetMemoryDisplaySpecAsync', {}, '')
    ]);

    if (!isCurrent()) return null;
    const runningScheduler = mapSchedulerType(schedRunningRaw);
    const configuredScheduler = mapSchedulerType(schedConfiguredRaw);
    const schedulerType = configuredScheduler ?? runningScheduler;
    const nativeNvmeSupported = toNullableBool(nativeNvmeSupportedRaw);
    const nativeNvme = nativeNvmeSupported === false ? null : toNullableBool(nativeNvmeRaw);
    const multiPlaneOverlay = toNullableBool(multiPlaneOverlayRaw);
    const hardwareGpuSchedulingSupported = toNullableBool(hardwareGpuSchedulingSupportedRaw);
    const hardwareGpuScheduling = hardwareGpuSchedulingSupported === false ? null : toNullableBool(hardwareGpuSchedulingRaw);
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
      // NPU uses shared memory. UMA GPU uses shared system memory when available.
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

    const resolvePcieHardwareRestrictionText = (restrictions) => {
      if (!Array.isArray(restrictions) || restrictions.length === 0) return '';
      const mapReason = (raw) => {
        const key = String(raw ?? '').trim();
        switch (key) {
          case '1':
          case 'NoNativePciExpressControl':
            return t('主板 BIOS 未向操作系统移交 PCIe 原生控制权。请在 BIOS 中开启 PCI Express Native Power Management 或 Native PCIe Enable。若 BIOS 中无相关选项，则该设备不支持直通。');
          case '2':
          case 'RequiresReservedMemoryRegion':
            return t('该设备依赖主板固件划定的保留内存（RMRR），无法与宿主机安全隔离。');
          case '3':
          case 'NotPciExpress':
            return t('该设备未提供标准 PCIe 能力接口');
          case '4':
          case 'NoMessageSignaledInterrupt':
            return t('该设备不支持消息中断（MSI / MSI-X）');
          case '5':
          case 'HostIovUnsupported':
            return t('宿主机未开启 IOMMU（Intel VT-d / AMD-Vi），请在 BIOS 中开启后重试。');
          case '6':
          case 'PcipDriverMissing':
            return t('系统缺少直通驱动 pcip.sys，请修复或重新启用 Hyper-V 平台功能。');
          case '7':
          case 'NotDisableable':
            return t('此设备不能从宿主机卸下');
          default:
            return t('当前不可作为直通设备');
        }
      };
      return [...new Set(restrictions.map(mapReason).filter(Boolean))].join('\n');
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
      const restrictions = pickField(pd, 'HardwareRestrictions', 'hardwareRestrictions');
      const restrictionReason = resolvePcieHardwareRestrictionText(restrictions);
      const rawCanPassthrough = Boolean(pickField(pd, 'CanPassthrough', 'canPassthrough') ?? true);
      const canPassthrough = rawCanPassthrough && !restrictionReason;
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
        canPassthrough,
        unavailabilityReason: restrictionReason || (canPassthrough ? '' : String(pickField(pd, 'UnavailabilityReason', 'unavailabilityReason') || '')),
        onPostPath: Boolean(pickField(pd, 'OnPostPath', 'onPostPath')),
        resetQuirk: (() => {
          const rq = String(pickField(pd, 'ResetQuirk', 'resetQuirk') ?? '').trim();
          if (rq === '1' || rq === 'AmdResetBug') return 'AmdResetBug';
          if (rq === '2' || rq === 'BrokenReset') return 'BrokenReset';
          return 'None';
        })(),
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
      macMin: context.networkMappers.formatDashedMac(pickField(hostSettings, 'MinimumMacAddress', 'minimumMacAddress')) || '',
      macMax: context.networkMappers.formatDashedMac(pickField(hostSettings, 'MaximumMacAddress', 'maximumMacAddress')) || '',
      pciePolicyUnlocked: toNullableBool(pciePolicyRelaxed),
      iovEnabled: iov.state == null ? null : !['Disabled', 'Unsupported'].includes(iov.state),
      nativeNvme,
      nativeNvmeSupported,
      openHclFirmware: toNullableBool(openHcl),
      multiPlaneOverlay,
      hardwareGpuScheduling,
      hardwareGpuSchedulingSupported,
      iovState: iov.state,
      iovError: iov.error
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
      runningScheduler,
      configuredScheduler,
      nativeNvmeSupported,
      hardwareGpuSchedulingSupported,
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
        iovEnabled: policy.iovEnabled,
        nativeNvme: policy.nativeNvme,
        nativeNvmeSupported: policy.nativeNvmeSupported,
        openHclFirmware: policy.openHclFirmware,
        multiPlaneOverlay: policy.multiPlaneOverlay,
        hardwareGpuScheduling: policy.hardwareGpuScheduling,
        hardwareGpuSchedulingSupported: policy.hardwareGpuSchedulingSupported,
      },
      ...context.networkMappers.mapNetworkInventory(netInfoTuple),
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
          a.switchType = context.networkMappers.mapSwitchTypeLabel(a.switchMode);
        }
      });
    });
    context.storageMappers.updateVmDiskOwnership(adapterState.liveVms, mappedDisks);

    if (!isCurrent()) return null;
    invalidateNetworkPoll();
    context.handleStore.replaceScopeHandles('hostSnapshot', {
      gpusRaw,
      disksRaw,
      netValue: netInfoTuple?.value,
      pcieInfoRes,
    });
    context.handleStore.replaceScopeHandles('hostNetwork', null);
    adapterState.liveHostSnapshot = snapshot;
    hooks.onHostUpdated?.(snapshot);
    return snapshot;
  }

  async function executeHostAction(action, payload = {}) {
    const isCurrent = captureConnection();
    if (!isCurrent()) return false;
    switch (action) {
      case 'scheduler':
        await client.call('M:ExHyperV.Services.HyperVSchedulerService.SetSchedulerTypeAsync(ExHyperV.Models.HyperVSchedulerType)', {
          type: payload.type
        });
        break;
      case 'defaultUnifiedVmPath':
        await client.call('M:ExHyperV.Services.HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(System.String)', {
          path: payload.path
        });
        if (!isCurrent()) return false;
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
      case 'multiPlaneOverlay':
        await client.call('M:ExHyperV.Services.HostGpuService.SetMultiPlaneOverlayEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'hardwareGpuScheduling':
        await client.call('M:ExHyperV.Services.HostGpuService.SetHardwareGpuSchedulingEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
      case 'iovEnabled':
        await client.call('M:ExHyperV.Services.HostProductTypeService.SetIovEnabled(System.Boolean)', {
          enabled: Boolean(payload.enabled)
        });
        break;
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
        const upstreamArg = context.handleStore.rawArg(nicObj) || null;
        await context.handleStore.withPinnedHandles(upstreamArg, () =>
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
        if (!isCurrent()) return false;
        if (payload.configChanged) {
          const modeMap = { Bridge: 'Bridge', External: 'Bridge', NAT: 'NAT', Internal: 'NAT', Isolated: 'Isolated', Private: 'Isolated' };
          const nicObj = payload.upstream || adapterState.liveHostSnapshot?.nics?.find((n) => n.id === payload.upstreamId);
          const upstreamArg = context.handleStore.rawArg(nicObj) || null;
          await context.handleStore.withPinnedHandles(upstreamArg, () =>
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
    if (!isCurrent()) return false;
    invalidateNetworkPoll();
    await refreshHostSnapshot();
    return isCurrent();
  }

  return { pollNetworkInventory, refreshHostSnapshot, safeCall, executeHostAction };
}
