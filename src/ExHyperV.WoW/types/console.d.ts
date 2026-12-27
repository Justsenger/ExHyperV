
import type { ConsoleAdvancedSettings, ConsoleControllerOptions, ConsoleDisplayMode, ConsoleExtension, ConsoleMode, ConsoleVm, ConnectionState } from './contracts.js'

type Renderer = ReturnType<typeof import('../scripts/console-wire.js').createConsoleRenderer>
type Timer = ReturnType<typeof setTimeout>

export interface ConsoleCapabilities {
  clipboardAvailable?: boolean
  supportsResize?: boolean
  requiresLocalDesktopScale?: boolean
  enhancedAvailable?: boolean
  canDynamicDisplay?: boolean
  audioAvailable?: boolean
  audioOutputAvailable?: boolean
  audioInputAvailable?: boolean
  modes?: ConsoleDisplayMode[]
  audioInputFormat?: { sampleRate: number; channels: number; sampleFormat: string }
}

export interface ConsoleSession {
  id: string
  vm: ConsoleVm
  adv: ConsoleAdvancedSettings
  mode: ConsoleMode
  connState: ConnectionState
  scaleMode: string
  desktopScale: number
  resolution: string
  activeDisplayModeId: string
  muted: boolean
  inputCaptured: boolean
  busyPower: boolean
  busyEnableConsole?: boolean
  activePowerAction: string | null
  activePowerFromState?: string | null
  powerGeneration: number
  connectTimer: Timer | null
  connectToken: number
  ws: WebSocket | null
  liveMode: boolean
  liveStreamActive: boolean
  liveError: string
  capabilities: ConsoleCapabilities | null
  encodingPref: string
  activeEncoding: string
  serverUrl: string
  h264RuntimeFailed: boolean
  h264Hardware: boolean
  frameWidth: number
  frameHeight: number
  currentFps: number | null
  cursorStyle: string
  cursorReceived: boolean
  cursorToken: number
  watchOnly?: boolean
  ceiling?: string[]
  protocol?: number
  rights?: string[]
  control?: { hasControl: boolean; generation: number; controller?: string }
  inputSequence?: number
  extension?: ConsoleExtension | null
  guestTools?: { available: boolean; mounted: boolean; canChange: boolean } | null
  guestToolsBusy?: boolean
  closing?: boolean
  remotePosition?: { x: number; y: number; visible: boolean; composited?: boolean; coordinateSpace?: string }
  remoteShape?: { visible: boolean; png: string; width: number; height: number; hotX: number; hotY: number }
  _cursorAppliedKey: string
  _lastSentDesktopScale: number
  _localScaleApplied?: boolean
  _autoResizeTimer: Timer | null
  _takeoverTimer: Timer | null
  _takeoverInFlight: boolean
  _pendingTakeoverActions: { replay: () => void; onReject?: () => void; captureInput?: boolean }[]
  _pendingTakeoverButton: { downX: number; downY: number; button: string; stillDown: boolean; upX: number; upY: number } | null
  _pendingTakeoverKeys: { scanCode: number; extended: boolean; stillDown: boolean }[] | null
  _micStream?: MediaStream
  _micContext?: AudioContext
  _micSource?: MediaStreamAudioSourceNode
  _micGain?: GainNode
  _micWorklet?: AudioWorkletNode
  _micProcessor?: ScriptProcessorNode
  micEnabled: boolean
  micStarting: boolean
  lastGuestClipboardText: string
  _lastSyncedHostClipboardText: string
}

export interface ConsoleWindowState {
  isOpen: boolean
  isMinimized: boolean
  isFullscreen: boolean
  fsPinned: boolean
  fsBarRevealed: boolean
  showFps: boolean
  fsItems: Record<string, boolean>
  activeVmId: string | null
}

export interface ConsoleContext {
  options: ConsoleControllerOptions
  elements: ReturnType<typeof import('../scripts/console/elements.js').collectConsoleElements>
  sessions: Map<string, ConsoleSession>
  FS_BAR_ITEMS: { key: string; label: string; def: boolean }[]
  consoleState: ConsoleWindowState
  runtime: {
    renderer: Renderer | null
    pendingPointerMove: { session: ConsoleSession; clientX: number; clientY: number } | null
    toastTimer: Timer | null
    micWorkletBlobUrl: string | null
    webCodecsH264Supported: boolean
    pointerMoveRafId: number | Timer
  }
  viewRender: ReturnType<typeof import('../scripts/console/view-render.js').createViewRender>
  socketStream: ReturnType<typeof import('../scripts/console/socket-stream.js').createSocketStream>
  displayScale: ReturnType<typeof import('../scripts/console/display-scale.js').createDisplayScale>
  powerActions: ReturnType<typeof import('../scripts/console/power-actions.js').createPowerActions>
  flyoutMenus: ReturnType<typeof import('../scripts/console/flyout-menus.js').createFlyoutMenus>
  inputClipboard: ReturnType<typeof import('../scripts/console/input-clipboard.js').createInputClipboard>
  sessionTabs: ReturnType<typeof import('../scripts/console/session-tabs.js').createSessionTabs>
  audioMic: ReturnType<typeof import('../scripts/console/audio-mic.js').createAudioMic>
}
