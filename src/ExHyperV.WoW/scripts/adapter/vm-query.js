import { formatBytesCompact, toNullableBool, toNullableNumber } from './formatters.js';
import { cleanVendorName, extractPcieCardKey, sanitizeDiagnosticText } from './host-mappers.js';
import { t, tf } from '../i18n.js';
import { pickField } from '../server-client.js';
import { normalizeWorkspaceConditions } from '../vm-conditions.js';

/** @param {import("../../types/adapter.js").AdapterContext} context */
export function createVmQuery(context) {
  const { adapterState, client, hooks } = context;
  const { runtime } = context;

  /** @type {Map<string, Promise<import('../../types/adapter.js').VmDetails | null>>} */
  const inflightVmDetails = new Map();

  async function refreshVmList() {
    if (adapterState.mode !== 'live' || !client.isConnected) return [];
    if (!context.connection.hasToolset('vm')) return [];
    if (runtime.inflightVmPoll) return runtime.inflightVmPoll;
    const cache = adapterState.vmDetailsByVm;
    runtime.inflightVmPoll = (async () => {
      try {
        const rawResult = await context.handleStore.callWithVmQueryHandle('M:ExHyperV.Services.VmQueryService.GetVmListAsync', {});
        if (cache !== adapterState.vmDetailsByVm || adapterState.mode !== 'live' || !client.isConnected) return [];
        const list = Array.isArray(rawResult)
          ? rawResult
          : pickField(rawResult, 'VirtualMachines', 'virtualMachines');
        context.handleStore.replaceScopeHandles('vmList', list);
        const prevById = new Map(adapterState.liveVms.map((v) => [v.id, v]));
        const next = Array.isArray(list) ? list.map((raw) => context.vmMappers.mapVmInstance(raw, prevById.get(String(pickField(raw, 'Id', 'id') || '')))) : [];
        adapterState.liveVms = next;
        if (adapterState.liveHostSnapshot?.sys) {
          const snap = adapterState.liveHostSnapshot;
          snap.liveVms = next;
          context.networkMappers.updateSwitchEndpoints(snap.switches, next);
          context.vmMappers.updateHostGpuAssignments(snap.gpus, next);
          context.storageMappers.updateVmDiskOwnership(next, snap.disks);
          snap.sys.runningVmCount = next.filter((v) => v.running).length;
          snap.sys.totalVmCount = next.length;
          snap.sys.vmAllocatedRamGb = Number(next.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1));
          snap.sys.vmAllocatedVcpu = next.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0);
        }
        hooks.onVmsUpdated?.(next);
        return next;
      } catch (err) {
        if (cache !== adapterState.vmDetailsByVm) return [];
        if (err?.status === 401) {
          context.connection.handleUnauthorizedSession(err);
          return [];
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || t('刷新虚拟机列表失败');
          context.connection.emitStateChange();
        }
        return adapterState.liveVms;
      }
    })().finally(() => {
      if (cache === adapterState.vmDetailsByVm) runtime.inflightVmPoll = null;
    });
    return runtime.inflightVmPoll;
  }

  function mapDisks(vm, storageRaw) {
    const rawDiskStats = Array.isArray(pickField(vm?._raw, 'Disks', 'disks')) ? pickField(vm._raw, 'Disks', 'disks') : [];
    const prevDisks = Array.isArray(vm?.disks) ? vm.disks : [];
    return storageRaw.length > 0
        ? storageRaw.map((st, idx) => context.storageMappers.mapStorageAttachmentPair(st, idx, rawDiskStats, prevDisks[idx]))
        : rawDiskStats.map((stat, idx) => context.storageMappers.mapFallbackDiskPair(stat, idx, prevDisks[idx]));
  }

  async function loadVmDetails(vmId, force = false) {
    if (!vmId || adapterState.mode !== 'live' || !client.isConnected || !context.connection.hasToolset('vm')) return null;
    if (!force && adapterState.vmDetailsByVm[vmId]) {
      return adapterState.vmDetailsByVm[vmId];
    }
    if (!force && inflightVmDetails.has(vmId)) {
      return inflightVmDetails.get(vmId);
    }
    const cache = adapterState.vmDetailsByVm;
    while (inflightVmDetails.has(vmId)) {
      await inflightVmDetails.get(vmId).catch(() => {});
      if (cache !== adapterState.vmDetailsByVm) return null;
    }

    const isCurrent = () => adapterState.mode === 'live' && client.isConnected && cache === adapterState.vmDetailsByVm;
    const reqPromise = (async () => {
      const args = { vmId };
      // Share the first three requests with the complete snapshot. Only the
      // latter can hydrate settings or replace the cached configuration.
      const storage = context.hostOps.safeCall('M:ExHyperV.Services.VmStorageService.GetVmStorageItemsAsync(System.Guid)', args, []);
      const network = context.hostOps.safeCall('M:ExHyperV.Services.VmNetworkService.GetNetworkAdaptersAsync(System.Guid)', args, null);
      const gpu = context.connection.hasToolset('devices')
        ? context.handleStore.callWithVmGpuHandle(
            'M:ExHyperV.Services.VmGpuService.GetVmGpuAssignmentsAsync(System.Guid)',
            args
          ).catch(() => null)
        : Promise.resolve(null);
      if (!cache[vmId] && hooks.onVmOverviewUpdated) {
        void Promise.all([storage, network, gpu]).then(([items, ports, cards]) => {
          if (!isCurrent() || cache[vmId] || inflightVmDetails.get(vmId) !== reqPromise) return;
          const vm = adapterState.liveVms.find(v => v.id === vmId);
          if (!vm) return;
          if (Array.isArray(items) && items.length)
            vm.disks = mapDisks(vm, items).map(pair => pair.diskView);
          if (Array.isArray(ports)) vm.adapters = context.networkMappers.mapVmAdapters(ports, vm.adapters || []);
          if (Array.isArray(cards)) vm.gpus = context.vmMappers.mapVmGpuAssignments(cards, vm.gpus || []);
          hooks.onVmOverviewUpdated?.(vm);
        }).catch(() => { /* The complete request below owns error reporting. */ });
      }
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
        storage,
        context.hostOps.safeCall('M:ExHyperV.Services.VmBootService.GetBootOrderAsync(System.Guid)', args, []),
        context.hostOps.safeCall('M:ExHyperV.Services.VmBootService.GetBootNumLockAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointNodesAsync(System.Guid)', args, []),
        context.hostOps.safeCall('M:ExHyperV.Services.VmCheckpointService.GetCheckpointsEnabledAsync(System.Guid)', args, true),
        context.hostOps.safeCall('M:ExHyperV.Services.VmProcessorService.GetVmProcessorAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmMmioService.GetSettingsAsync(System.Guid)', args, null, { raw: true, retainResult: true }),
        context.hostOps.safeCall('M:ExHyperV.Services.CpuAffinityService.ReadStateAsync(System.Guid)', args, null),
        network,
        context.hostOps.safeCall('M:ExHyperV.Services.VmSecurityService.GetSecuritySettingsAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmSecurityService.GetVtpmStateAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmSerialPortService.GetSerialPortsAsync(System.Guid)', args, []),
        context.hostOps.safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetConsoleStateAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmConsoleSupportService.IsConsoleSupportEnabledAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmConsoleSupportService.GetEnhancedFeaturesAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmDisplaySettingsService.GetResolutionAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmPowerService.GetBatteryStateAsync(System.Guid)', args, null),
        context.hostOps.safeCall('M:ExHyperV.Services.VmPcieService.GetSettingsAsync(System.Guid)', args, null),
        gpu,
        adapterState.secureBootTemplates
          ? Promise.resolve(adapterState.secureBootTemplates)
          : context.hostOps.safeCall('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, []),
        context.handleStore.readVmQueryFieldValues(vmId),
        context.hostOps.safeCall('M:ExHyperV.Services.VmWorkspaceService.GetConditionsSnapshotAsync(System.Guid,System.Threading.CancellationToken)', args, null)
      ]);
      if (!isCurrent()) return null;
      const conditions = normalizeWorkspaceConditions(conditionsRes);
      const mmioRes = context.vmSettingsOps.unwrapMmioReply(mmioReply);
      const mmio = context.vmSettingsOps.normalizeMmioSettings(mmioRes);
      context.handleStore.replaceScopeHandles(`vmDetail:${vmId}`, { storageRes, bootRes, cpRes, netAdaptersRes, pcieRes, gpuAssignsRes, mmioReply, mmioRes });
      if (!adapterState.secureBootTemplates && Array.isArray(sbTemplates) && sbTemplates.length > 0) {
        adapterState.secureBootTemplates = sbTemplates;
      }

      const storageRaw = Array.isArray(storageRes) ? storageRes : [];
      const vm = adapterState.liveVms.find((v) => v.id === vmId);
      const pairs = mapDisks(vm, storageRaw);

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
          glyph: context.vmMappers.mapBootKindGlyph(kind),
          _raw: b
        };
      });

      const checkpointNodes = context.vmMappers.mapCheckpointNodes(cpRes);
      const hasMountedHistoricalDisk = checkpointNodes.some((n) => n.historicalDisk === true || n.isHistoricalDiskMounted === true);
      const pendingWrite = adapterState.checkpointPendingWritesByVm[vmId] || null;
      const procValues = pickField(procRes, 'Values', 'values') || procRes || null;
      const memValues = pickField(memRes, 'Values', 'values') || memRes || null;
      const procStates = pickField(procRes, 'States', 'states') || null;
      const memStates = pickField(memRes, 'States', 'states') || null;
      const networkAdapters = context.networkMappers.mapVmAdapters(netAdaptersRes, vm?.adapters || []);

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
        ? context.vmMappers.mapVmGpuAssignments(gpuAssignsRes, prevDetailGpus || vm?.gpus || [])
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
        context.storageMappers.updateVmDiskOwnership([vm], adapterState.liveHostSnapshot?.disks);
        if (Array.isArray(gpuAssignsRes)) {
          vm.gpus = gpus;
          vm.gpuText = gpus[0]?.title || '';
          context.vmMappers.updateHostGpuAssignments(adapterState.liveHostSnapshot?.gpus, adapterState.liveVms);
        }
        if (Array.isArray(netAdaptersRes)) {
          vm.adapters = networkAdapters;
          context.networkMappers.updateSwitchEndpoints(adapterState.liveHostSnapshot?.switches, adapterState.liveVms);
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
        if (!isCurrent()) return null;
        if (err?.status === 401) {
          context.connection.handleUnauthorizedSession(err);
          return null;
        }
        if (adapterState.mode === 'live') {
          adapterState.lastError = err?.message || t('读取虚拟机详情失败');
          context.connection.emitStateChange();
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

  return { refreshVmList, loadVmDetails, inflightVmDetails };
}
