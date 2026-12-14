import { createCheckpointOps } from './adapter/checkpoint-ops.js';
import { STORAGE_PREFS_KEY, STORAGE_PROFILES_KEY, createConnection, readLocalJson, writeLocalJson } from './adapter/connection.js';
import { createConsoleOps } from './adapter/console-ops.js';
import { createGpuPcieOps } from './adapter/gpu-pcie-ops.js';
import { createHandleStore } from './adapter/handle-store.js';
import { createHostOps } from './adapter/host-ops.js';
import { createInstallOps } from './adapter/install-ops.js';
import { createNetworkMappers } from './adapter/network-mappers.js';
import { createNetworkOps } from './adapter/network-ops.js';
import { createStorageMappers, resolveDiskNumberForPath } from './adapter/storage-mappers.js';
import { createStorageOps } from './adapter/storage-ops.js';
import { createTelemetryStream } from './adapter/telemetry-stream.js';
import { createVmLifecycleOps } from './adapter/vm-lifecycle-ops.js';
import { createVmMappers } from './adapter/vm-mappers.js';
import { createVmQuery } from './adapter/vm-query.js';
import { createVmSettingsOps } from './adapter/vm-settings-ops.js';
import { createVtpmOps } from './adapter/vtpm-ops.js';
import { createServerClient } from './server-client.js';

export { resolveOsDisplay } from './adapter/vm-mappers.js';
export { formatTimespanText, formatBytesCompact, formatBytesBinary, formatRateBytes, formatBitRate } from './adapter/formatters.js';
export { resolveDiskNumberForPath } from './adapter/storage-mappers.js';
export { mapHostInterface, applyNetworkReading } from './adapter/network-mappers.js';
export { requestConsoleConnection } from './adapter/console-ops.js';

/** @param {import('../types/contracts.js').AdapterHooks} [hooks] */
export function createServerAdapter(hooks = {}) {
  const client = createServerClient({
    onUnauthorized: (err) => context.connection.handleUnauthorizedSession(err)
  });

  const savedPrefs = readLocalJson(STORAGE_PREFS_KEY, {});
  const savedProfiles = readLocalJson(STORAGE_PROFILES_KEY, []);

  /** @type {import('../types/adapter.js').AdapterState} */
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

  const context = /** @type {import("../types/adapter.js").AdapterContext} */ ({
    hooks,
    client,
    adapterState,
    runtime: {
      inflightVmPoll: null,
      lastSlowPollAt: 0,
      desiredTelemetryArgs: null,
      telemetryPausedByVisibility: false,
      networkPollGeneration: 0,
      networkPoll: undefined
    },
  });

  context.vmQuery = createVmQuery(context);
  context.handleStore = createHandleStore(context);
  context.telemetryStream = createTelemetryStream(context);
  context.networkMappers = createNetworkMappers(context);
  context.connection = createConnection(context);
  context.storageMappers = createStorageMappers(context);
  context.vmMappers = createVmMappers(context);
  context.hostOps = createHostOps(context);
  context.vmLifecycleOps = createVmLifecycleOps(context);
  context.vmSettingsOps = createVmSettingsOps(context);
  context.checkpointOps = createCheckpointOps(context);
  context.gpuPcieOps = createGpuPcieOps(context);
  context.consoleOps = createConsoleOps(context);
  context.installOps = createInstallOps(context);
  context.storageOps = createStorageOps(context);
  context.networkOps = createNetworkOps(context);
  context.vtpmOps = createVtpmOps(context);

  return {
    client,
    get state() {
      return adapterState;
    },
    get isLive() {
      return adapterState.mode === 'live' && client.isConnected;
    },
    probeServer: context.connection.probeServer,
    connectToServer: context.connection.connectToServer,
    switchToDemoMode: context.connection.switchToDemoMode,
    refreshVmList: context.vmQuery.refreshVmList,
    refreshHostSnapshot: context.hostOps.refreshHostSnapshot,
    syncTelemetrySubscription: context.telemetryStream.syncTelemetrySubscription,
    syncActiveContext: context.telemetryStream.syncActiveContext,
    executeVmPower: context.vmLifecycleOps.executeVmPower,
    setVmOsType: context.vmLifecycleOps.setVmOsType,
    executeHostAction: context.hostOps.executeHostAction,
    saveProcessorSettings: context.vmSettingsOps.saveProcessorSettings,
    saveProcessorCount: context.vmSettingsOps.saveProcessorCount,
    saveCpuAffinity: context.vmSettingsOps.saveCpuAffinity,
    saveMemorySettings: context.vmSettingsOps.saveMemorySettings,
    saveMmioSetting: context.vmSettingsOps.saveMmioSetting,
    checkVmMmioSpace: context.vmSettingsOps.checkVmMmioSpace,
    updateVmMmioSpace: context.vmSettingsOps.updateVmMmioSpace,
    checkVmForGpu: context.vmSettingsOps.checkVmForGpu,
    saveSecuritySetting: context.vmSettingsOps.saveSecuritySetting,
    savePowerSetting: context.vmSettingsOps.savePowerSetting,
    saveConsoleSetting: context.vmSettingsOps.saveConsoleSetting,
    saveCompatSetting: context.vmSettingsOps.saveCompatSetting,
    saveSerialPort: context.vmSettingsOps.saveSerialPort,
    executeCheckpointAction: context.checkpointOps.executeCheckpointAction,
    clearCheckpointPendingWrite: context.checkpointOps.clearCheckpointPendingWrite,
    removeVmGpu: context.gpuPcieOps.removeVmGpu,
    loadVmDetails: context.vmQuery.loadVmDetails,
    saveVmBootOrder: context.vmSettingsOps.saveVmBootOrder,
    setVmBootNumLock: context.vmSettingsOps.setVmBootNumLock,
    issueConsoleTicket: context.consoleOps.issueConsoleTicket,
    captureVmScreenshot: context.consoleOps.captureVmScreenshot,
    renameVm: context.vmLifecycleOps.renameVm,
    previewVmPurge: context.vmLifecycleOps.previewVmPurge,
    deleteVm: context.vmLifecycleOps.deleteVm,
    getVmCreationOptions: context.vmLifecycleOps.getVmCreationOptions,
    validateVmCreation: context.vmLifecycleOps.validateVmCreation,
    createVm: context.vmLifecycleOps.createVm,
    probeInstallMedia: context.installOps.probeInstallMedia,
    isValidUnattendedAdminName: context.installOps.isValidUnattendedAdminName,
    startUnattendedInstall: context.installOps.startUnattendedInstall,
    getUnattendedInstallStatus: context.installOps.getUnattendedInstallStatus,
    attachUnattendedInstall: context.installOps.attachUnattendedInstall,
    exitUnattendedInstall: context.installOps.exitUnattendedInstall,
    dismissFailedUnattendedInstall: context.installOps.dismissFailedUnattendedInstall,
    retryUnattendedCleanup: context.installOps.retryUnattendedCleanup,
    createVmGroup: context.vmLifecycleOps.createVmGroup,
    renameVmGroup: context.vmLifecycleOps.renameVmGroup,
    deleteVmGroup: context.vmLifecycleOps.deleteVmGroup,
    moveVmGroup: context.vmLifecycleOps.moveVmGroup,
    addStorageDrive: context.storageOps.addStorageDrive,
    removeStorageDrive: context.storageOps.removeStorageDrive,
    modifyDvdMedia: context.storageOps.modifyDvdMedia,
    modifyHardDrivePath: context.storageOps.modifyHardDrivePath,
    modifyDriveSlot: context.storageOps.modifyDriveSlot,
    inspectDisk: context.storageOps.inspectDisk,
    inspectResizeSafety: context.storageOps.inspectResizeSafety,
    resizeVirtualDisk: context.storageOps.resizeVirtualDisk,
    convertVirtualDiskType: context.storageOps.convertVirtualDiskType,
    compactDisk: context.storageOps.compactDisk,
    upgradeVhdToVhdx: context.storageOps.upgradeVhdToVhdx,
    inspectDifferencingChain: context.storageOps.inspectDifferencingChain,
    getStoragePassthroughCandidates: context.storageOps.getStoragePassthroughCandidates,
    resolveDiskNumberForPath,
    reconnectParentDisk: context.storageOps.reconnectParentDisk,
    exportDifferencingDisk: context.storageOps.exportDifferencingDisk,
    mergeDifferencingDisk: context.storageOps.mergeDifferencingDisk,
    deleteAttachedMediaFile: context.storageOps.deleteAttachedMediaFile,
    findStalePassthroughDisks: context.storageOps.findStalePassthroughDisks,
    buildUdfIso: context.storageOps.buildUdfIso,
    dismountVhdx: context.storageOps.dismountVhdx,
    setHostDiskOffline: context.storageOps.setHostDiskOffline,
    addNetworkAdapter: context.networkOps.addNetworkAdapter,
    removeNetworkAdapter: context.networkOps.removeNetworkAdapter,
    updateNetworkConnection: context.networkOps.updateNetworkConnection,
    setAdapterMacAddress: context.networkOps.setAdapterMacAddress,
    applyAdapterPolicy: context.networkOps.applyAdapterPolicy,
    refreshAdapterIps: context.networkOps.refreshAdapterIps,
    getSwitchIovCapacities: context.networkOps.getSwitchIovCapacities,
    startGpuDeploymentSession: context.gpuPcieOps.startGpuDeploymentSession,
    startGpuQuotaSession: context.gpuPcieOps.startGpuQuotaSession,
    applyVmGpuQuota: context.gpuPcieOps.applyVmGpuQuota,
    removeVmGpuQuota: context.gpuPcieOps.removeVmGpuQuota,
    scanVmGpuPartitions: context.gpuPcieOps.scanVmGpuPartitions,
    inspectLinuxGpuPvBundle: context.gpuPcieOps.inspectLinuxGpuPvBundle,
    findStaleGpuPartitions: context.gpuPcieOps.findStaleGpuPartitions,
    repairStaleGpuPartitions: context.gpuPcieOps.repairStaleGpuPartitions,
    createPcieAssignmentSession: context.gpuPcieOps.createPcieAssignmentSession,
    setVmPcieDeviceMode: context.gpuPcieOps.setVmPcieDeviceMode,
    setVmPcieSystemSettings: context.gpuPcieOps.setVmPcieSystemSettings,
    getHostPcieControllerDisks: context.gpuPcieOps.getHostPcieControllerDisks,
    reissueVtpmKey: context.vtpmOps.reissueVtpmKey,
    restoreVtpmKey: context.vtpmOps.restoreVtpmKey,
    setVtpmPolicy: context.vtpmOps.setVtpmPolicy,
    exportVtpmGuardianCert: context.vtpmOps.exportVtpmGuardianCert,
    grantVtpmHost: context.vtpmOps.grantVtpmHost,
    revokeVtpmHost: context.vtpmOps.revokeVtpmHost,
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
    hasToolset: context.connection.hasToolset,
    releaseHandle: (handle) => client.releaseObject(handle)
  };
}
