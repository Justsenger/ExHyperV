
export type FieldCase<T> = T | { [K in keyof T as K extends string ? Capitalize<K> : K]: T[K] }
export type Json = null | boolean | number | string | Json[] | { [key: string]: Json }
export type CoreArguments = Record<string, unknown>

export interface CoreFailure {
  error?: string | null
  errorKind?: string | null
  errorDetail?: string | null
  diagnosticCode?: string | null
  diagnosticArgs?: string[]
  code?: number | string
  errorSource?: string | null
}

export interface CoreApiReply<T> extends CoreFailure {
  success: boolean
  result: T
  operationId?: string
}

export interface CoreResponse<T> extends CoreFailure {
  success?: boolean
  hasData?: boolean
  data?: T
}

export interface OperationEvent {
  sequence: number
  time: string
  name: string
  arguments: Json[]
  requestId: string | null
}

export interface OperationStatus extends CoreFailure {
  operationId: string
  state: string
  createdAt: string
  result?: Json
  completedAt: string | null
  cancellationRequested: boolean
  events?: { events: OperationEvent[], dropped: number, remaining: number, resourceLimitReached: boolean }
  pendingCallbacks?: { requestId: string; name: string; arguments: Json[]; returnType: string }[]
}

export interface ServerHealth {
  status: string
  version: string
  authRequired: boolean
}

export interface ServerInfo {
  version: string
  isAdministrator: boolean
  authenticationMode: string
  readOnly: boolean
  toolsets: string[]
  url: string
  contractFingerprint: string
  contractReviewed: boolean
  osArchitecture: string
  processId: number
  consoleProtocolVersions: number[]
  consoleBackends: string[]
  consoleCapabilities: {
    scopedTickets: boolean
    viewOnly: boolean
    dirtyRegions: boolean
    moveRegions: boolean
    independentCursor: boolean
    displayModes: boolean
  }
  supportedConsoleEncodings: string[]
  h264VideoProcessorStatus: string
  h264VideoProcessorAvailable: boolean
  h264HardwareAvailable: boolean
}

export interface HostFsEntry {
  name: string
  fullPath: string
  isDirectory: boolean
  kind: 'drive' | 'directory' | 'file'
  driveType?: string
  sizeBytes: number | null
  freeBytes: number | null
  lastWriteTimeUtc: string | null
}

export interface HostFsResult {
  currentPath: string
  parentPath: string
  truncated: boolean
  entries: HostFsEntry[]
}

export type ConsoleMode = 'basic' | 'enhanced' | 'external'
export type ConnectionState = 'stopped' | 'disabled' | 'connecting' | 'connected' | 'error' | 'closing' | 'disconnected'

export interface ConsoleDisplayMode {
  id: string
  width: number
  height: number
  refreshNumerator?: number
  refreshDenominator?: number
}

export interface ConsoleExtension {
  host?: { rawCode: number }
  authorization?: { rawCode: number }
  guest?: { rawCode: number }
  transport?: { rawCode: number }
  version?: number
  diagnosticId?: string
  reason?: string
}

export interface ConsoleBackendDirectory {
  vmId: string
  backends: { backendId: string; rights: string[]; extension: ConsoleExtension | null; modes: ConsoleDisplayMode[] }[]
}

export interface ConsoleTicketScope {
  vmId?: string
  backendId?: string
  channel?: 'console'
  requestedRights?: string[]
  viewerContextId?: string
}

export interface ConsoleTicket {
  ticket: string | null
  serverUrl: string
  expiresAt?: string
}

export interface ConsoleConnection extends ConsoleTicket {
  mode: 'live'
  backendId?: string
  protocol?: 1 | 2
  rights?: string[]
  extension?: ConsoleExtension | null
  supportedEncodings?: string[]
  serverInfo?: ServerInfo
}

export interface ServerConnectOptions {
  url?: string
  password?: string
  rootToken?: string
  rememberSession?: boolean
  useStoredSession?: boolean
}

export interface PerformanceSample {
  state: string | number
  observedAtUtc?: string | null
  isValid?: boolean
}

export interface NetworkReading {
  sample: FieldCase<PerformanceSample>
  throughput: FieldCase<{ bytesSentPerSec: number; bytesReceivedPerSec: number }> | null
}

export interface HostInterfaceDto {
  connectionId: string
  deviceId: string
  name: string
  description: string
  mediaKind: string | number
  linkUp: boolean
  canBridge: boolean
  linkSpeed: number | null
  interfaceIndex: number
  interfaceMetric: number | null
  hasDefaultRoute: boolean | null
  effectiveRouteMetric: number | null
  defaultRouteNextHop: string
  isPrimaryExit: boolean
  isManagementPort: boolean
  hasApipa: boolean
  ipv4Addresses: string[]
  ipv6Addresses: string[]
  macAddress: string
  connectionProfileName: string
  internetAccessKnown: boolean
  hasInternetAccess: boolean
}

export interface NetworkSeries {
  sample: PerformanceSample | null
  sendPts: (number | null)[]
  recvPts: (number | null)[]
  sendRate: string
  recvRate: string
}

export interface VmQueryResult {
  virtualMachines: FieldCase<VmQueryRow>[]
  missingVmIds: string[]
  startedAtUtc: string
  completedAtUtc: string
  timings: unknown[]
}

export interface VmQueryValue extends PerformanceSample {
  hasValue: boolean
  untypedValue?: unknown
  value?: unknown
  error?: string | null
}

export interface VmQueryRow {
  key: string
  values: Record<string, FieldCase<VmQueryValue>>
  collections: Record<string, PerformanceSample & { rows: VmQueryRow[] }>
}

export interface VmTelemetryValue extends PerformanceSample {
  value: unknown
  issue?: string | null
}

export interface VmTelemetryRow {
  key: string
  values: Record<string, VmTelemetryValue>
  collections: Record<string, PerformanceSample & { rows: VmTelemetryRow[] }>
  observedIPv4?: string | null
  arpIssue?: string | null
}

export interface TelemetryIssue {
  state: 'Unavailable'
  issue: string
  values?: never
  collections?: never
  observedIPv4?: never
  availableMiB?: never
  totalMiB?: never
  threads?: never
}

type HostDeviceReading = { issue?: string } & Record<string, unknown>
interface HostNetworkReading {
  connectionId?: string
  reading?: FieldCase<NetworkReading>
}

export interface VmTelemetryPacket {
  cpu?: VmTelemetryRow | TelemetryIssue
  memory?: VmTelemetryRow | TelemetryIssue
  disk?: VmTelemetryRow | TelemetryIssue
  network?: VmTelemetryRow | TelemetryIssue
  gpu?: VmTelemetryRow | TelemetryIssue
}

export interface TelemetryPacket {
  type: 'telemetry'
  timestamp: string
  host: {
    cpu?: { coreId: number; usage: number | null; sample: PerformanceSample }[] | TelemetryIssue
    memory?: { availableMiB: number; totalMiB: number } | TelemetryIssue
    hostThreads?: { threads?: object[] } | TelemetryIssue
    disk?: Record<string, HostDeviceReading> & { issue?: string }
    gpu?: Record<string, HostDeviceReading> & { issue?: string }
    network?: Record<string, HostNetworkReading> & { switches?: Record<string, HostNetworkReading> }
  } | null
  vms: Record<string, VmTelemetryPacket>
}

export interface VmProcessorSettings {
  count: number
  reservation: number
  limit: number
  relativeWeight: number
  supportedCapabilities: (number | string)[]
}

export interface VmMemorySettings {
  startup: number
  minimum: number
  maximum: number
  buffer: number
  weight: number
  dynamicMemoryEnabled: boolean
}

export interface VmStorageAttachment {
  driveType: string
  controllerType: string
  controllerNumber: number
  controllerLocation: number
  pathOrDiskNumber: string
  diskNumber: number
  diskType: string
  diskModel: string
  diskSizeGiB: number
  selectionToken: string
  hasIsoMedia: boolean
  isPassthroughStale: boolean
}

export interface VmNetworkAdapter {
  deviceId: string
  name: string
  switchId: string | null
  switchName: string
  isConnected: boolean
  isStaticMac: boolean
  macAddress: string
  ipAddresses: string[]
}

export interface VmInventoryItem {
  id: string
  name: string
  state: string | number
  isRunning: boolean
  generation: number
  cpuCount: number
  memoryGiB: number
  assignedMemoryGiB: number
  osType: string
  storageItems: FieldCase<VmStorageAttachment>[]
  networkAdapters: FieldCase<VmNetworkAdapter>[]
  processor: FieldCase<VmProcessorSettings>
  memorySettings: FieldCase<VmMemorySettings>
}

export interface AdapterStatus {
  mode: 'demo' | 'live'
  status: 'demo' | 'connecting' | 'connected' | 'error'
  serverUrl: string
  serverInfo: ServerInfo | null
  lastError: string
  lastProbeResult: { ok: boolean; version?: string; authRequired?: boolean; error?: string } | null
  lastConnectedAt: string
  rememberSession: boolean
  profiles: string[]
  authExpired?: boolean
}

export interface AdapterHooks {
  onStatusChange?: (status: AdapterStatus) => void
  onModeSwitched?: (mode: AdapterStatus['mode'], detail?: { reason: string; error: string }) => void
  onVmsUpdated?: (vms: import('./adapter.js').VmModel[]) => void
  onVmOverviewUpdated?: (vm: import('./adapter.js').VmModel) => void
  onHostUpdated?: (snapshot: import('./adapter.js').HostSnapshot) => void
  onVmDetailsUpdated?: (vmId: string, detail: import('./adapter.js').VmDetails) => void
  onHostTelemetryTick?: (snapshot: import('./adapter.js').HostSnapshot) => void
  onVmTelemetryTick?: (vms: import('./adapter.js').VmModel[]) => void
  getSyncContext?: () => import('./adapter.js').AdapterSyncContext
}

export interface ConsoleVm {
  id?: string
  name?: string
  running?: boolean
  serverMode?: string
  clipboardEnabled?: boolean
  mode?: string
  [key: string]: unknown
}

export interface ConsoleControllerOptions {
  getVm?: () => ConsoleVm
  getAllVms?: () => ConsoleVm[]
  getAdvSettings?: (vm?: ConsoleVm) => ConsoleAdvancedSettings
  getTheme?: () => string
  getAccentHex?: () => string
  getShowExtensionEntries?: () => boolean
  getExtensionReason?: () => string
  isExternalExtensionAvailable?: () => boolean
  getConsoleGuestTools?: (vmId: string) => Promise<{ available: boolean; mounted: boolean; canChange: boolean }>
  toggleConsoleGuestTools?: (vmId: string, mounted: boolean) => Promise<{ available: boolean; mounted: boolean; canChange: boolean }>
  getOpenVmIds?: () => Set<string>
  getDefaultPowerAction?: () => string
  getServerConnection?: (vm: ConsoleVm, mode: ConsoleMode, watchOnly?: boolean, ceiling?: string[]) => Promise<ConsoleConnection | null>
  getHostEnhancedSessionEnabled?: () => boolean | null
  checkExternalSession?: (vmId: string) => Promise<string>
  executeVmPowerAction?: (vm: ConsoleVm, action: string) => Promise<unknown>
  enableConsoleSupport?: (vmId?: string) => Promise<{ vm?: ConsoleVm; adv?: ConsoleAdvancedSettings } | null | void>
  isHostedInWinOnWeb?: boolean
  onVmPowerChanged?: (vm: ConsoleVm) => void
  onActiveVmChanged?: (id: string, vm: ConsoleVm) => void
  onFullscreenChange?: (fullscreen: boolean) => void
  onFocusExistingWindow?: (vmId: string) => void
  onOpenNewWindow?: (vm: ConsoleVm, settings?: ConsoleAdvancedSettings) => void
  onDragSpacerRect?: (rect: { left: number; width: number } | null) => void
  onRequestClose?: () => void
}

export interface ConsoleAdvancedSettings {
  consoleClipboard?: boolean
  consoleLockOnDisconnect?: boolean
  [key: string]: unknown
}
