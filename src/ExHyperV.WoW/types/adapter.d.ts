
import type { AdapterHooks, AdapterStatus, FieldCase, NetworkSeries, VmStorageAttachment } from './contracts.js'

type ServerClient = ReturnType<typeof import('../scripts/server-client.js').createServerClient>
type Clock = ReturnType<typeof setTimeout>

export type VmModel = ReturnType<ReturnType<typeof import('../scripts/adapter/vm-mappers.js').createVmMappers>['mapVmInstance']> & {
  configPath?: string
  guestStatePath?: string
  runtimeStatePath?: string
  vmRevision?: string
}
type Member<Factory extends (...args: never[]) => object, Name extends keyof ReturnType<Factory>> = ReturnType<Factory>[Name]
type StorageMappers = typeof import('../scripts/adapter/storage-mappers.js').createStorageMappers
type NetworkMappers = typeof import('../scripts/adapter/network-mappers.js').createNetworkMappers
type StoragePair = ReturnType<Member<StorageMappers, 'mapStorageAttachmentPair'>> | ReturnType<Member<StorageMappers, 'mapFallbackDiskPair'>>

export interface CheckpointViewNode {
  id: string
  parentId: string | null
  name: string
  date: string
  type: string
  isCurrent: boolean
  historicalDisk: boolean
  isHistoricalDiskMounted: boolean
  diskName?: string
  vhdPath?: string
  note: string
  $handle?: string
  _raw?: unknown
}

export interface VmDetails {
  vmId: string
  vmRevision: string
  storageRaw: FieldCase<VmStorageAttachment>[]
  disks: StoragePair['diskView'][]
  storageItems: StoragePair['storageItem'][]
  gpus: ReturnType<Member<typeof import('../scripts/adapter/vm-mappers.js').createVmMappers, 'mapVmGpuAssignments'>>
  networkAdapters: ReturnType<Member<NetworkMappers, 'mapVmAdapters'>>
  checkpointNodes: CheckpointViewNode[]
  pendingWrite: unknown
  hasPendingWrites: boolean
  procRaw: Record<string, unknown>
  memRaw: Record<string, unknown>
  mmioRaw: Record<string, unknown>
  configurationFilePath: string
  guestStateFilePath: string
  runtimeStateFilePath: string
  [field: string]: unknown
}

export interface HostDiskView {
  id: string
  number: number
  name: string
  volumePaths: string[]
  sizeBytes: number
  hasIoSample: boolean
  pct: number | null
  readBytesPerSec: number | null
  writeBytesPerSec: number | null
  readRate: string
  writeRate: string
  readPts: number[]
  writePts: number[]
}

export interface HostGpuView {
  id: string
  instanceId: string
  deviceKind: string
  isUma: boolean
  name: string
  driver: string
  driverVersion: string
  vramBytes: number | null
  vramGb: number | null
  vramUsedGb: number | null
  sharedVramBytes: number | null
  sharedVramUsedGb: number | null
  dedicatedUsedGb: number | null
  sharedUsedGb: number | null
  dedicatedMemoryUsedBytes: number | null
  sharedMemoryUsedBytes: number | null
  localMemoryUsedBytes: number | null
  committedMemoryBytes: number | null
  engines: Record<string, number | null>
  pct: number | null
  pts3d: number[]
  ptsCopy: number[]
  ptsEnc: number[]
  ptsDec: number[]
  ptsCompute: number[]
}

type HostInterface = ReturnType<typeof import('../scripts/adapter/network-mappers.js').mapHostInterface>
export interface HostSwitchView extends NetworkSeries {
  id: string
  mode: string
  expanded?: boolean
  hostPorts: HostInterface[]
}

export interface PcieDeviceView {
  id: string
  name: string
  instanceId: string
  path: string
  classType: string
  displayClassType: string
  vendor: string
  ownerKind: string
  ownerVmId: string
  companions?: PcieDeviceView[]
  _raw?: unknown
}

export interface HostSnapshot {
  sys: {
    cpuPct: number
    cpuHistory: number[]
    coreHistories: number[][]
    threads: number
    memoryGb: number
    usedMemoryGb: number
    memPct: number
    memHistory: number[]
    runningVmCount: number
    totalVmCount: number
    vmAllocatedRamGb: number
    vmAllocatedVcpu: number
    cpu: string
  }
  policy: {
    iovState: 'Disabled' | 'NativeServer' | 'EnabledViaRegistry' | 'EnabledViaBcd' | 'Unsupported' | null
    iovError: string | null
    iovEnabled: boolean | null
  }
  saved: { defaultVmPath: string, defaultVhdPath: string, iovEnabled: boolean | null }
  nics: HostInterface[]
  switches: HostSwitchView[]
  gpus: HostGpuView[]
  disks: HostDiskView[]
  pcieDevices: PcieDeviceView[]
  vmGroups: { id: string, name: string, vms: string[] }[]
  liveVms: VmModel[]
  liveHostThreadReport?: { threads?: object[] }
}

export interface AdapterSyncContext {
  host?: boolean
  vmIds?: string[]
  navTarget?: string
  hostActiveTab?: string
  hostOverviewResource?: string
  selectedVmId?: string
  skipDetailPoll?: boolean
}

export interface AdapterState extends AdapterStatus {
  vmQueryHandle: string | null
  vmGpuHandle: string | null
  telemetrySocket: WebSocket | null
  telemetryKey: string
  telemetryRetryTimer: Clock | null
  liveHostSnapshot: HostSnapshot | null
  liveVms: VmModel[]
  vmDetailsByVm: Record<string, VmDetails>
  checkpointPendingWritesByVm: Record<string, unknown>
  secureBootTemplates: { id: string; name: string }[] | null
}

export interface AdapterContext {
  hooks: AdapterHooks
  client: ServerClient
  adapterState: AdapterState
  runtime: {
    inflightVmPoll: Promise<VmModel[]> | null
    lastSlowPollAt: number
    desiredTelemetryArgs: { host?: boolean; vmIds?: string[] } | null
    telemetryPausedByVisibility: boolean
    networkPollGeneration: number
    networkPoll: Promise<unknown> | undefined
  }
  vmQuery: ReturnType<typeof import('../scripts/adapter/vm-query.js').createVmQuery>
  handleStore: ReturnType<typeof import('../scripts/adapter/handle-store.js').createHandleStore>
  telemetryStream: ReturnType<typeof import('../scripts/adapter/telemetry-stream.js').createTelemetryStream>
  networkMappers: ReturnType<typeof import('../scripts/adapter/network-mappers.js').createNetworkMappers>
  connection: ReturnType<typeof import('../scripts/adapter/connection.js').createConnection>
  storageMappers: ReturnType<typeof import('../scripts/adapter/storage-mappers.js').createStorageMappers>
  vmMappers: ReturnType<typeof import('../scripts/adapter/vm-mappers.js').createVmMappers>
  hostOps: ReturnType<typeof import('../scripts/adapter/host-ops.js').createHostOps>
  vmLifecycleOps: ReturnType<typeof import('../scripts/adapter/vm-lifecycle-ops.js').createVmLifecycleOps>
  vmSettingsOps: ReturnType<typeof import('../scripts/adapter/vm-settings-ops.js').createVmSettingsOps>
  checkpointOps: ReturnType<typeof import('../scripts/adapter/checkpoint-ops.js').createCheckpointOps>
  gpuPcieOps: ReturnType<typeof import('../scripts/adapter/gpu-pcie-ops.js').createGpuPcieOps>
  consoleOps: ReturnType<typeof import('../scripts/adapter/console-ops.js').createConsoleOps>
  installOps: ReturnType<typeof import('../scripts/adapter/install-ops.js').createInstallOps>
  storageOps: ReturnType<typeof import('../scripts/adapter/storage-ops.js').createStorageOps>
  networkOps: ReturnType<typeof import('../scripts/adapter/network-ops.js').createNetworkOps>
  vtpmOps: ReturnType<typeof import('../scripts/adapter/vtpm-ops.js').createVtpmOps>
}
