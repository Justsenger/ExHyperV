import { normalizeServerUrl } from './server-client.js';
import { applyStaticI18n, getUiLang, onLanguageChange, t, tf, tk } from './i18n.js';
import {
  parseConsoleBinaryPacket,
  createConsoleRenderer,
  mapKeyEventToScanCode,
  resolveRemoteCursorStyle,
  isValidCursorPng,
  resolveEnhancedDesktopScale,
  selectInitialConsoleEncoding,
  selectNegotiatedConsoleEncoding,
  computeAutoViewportResolution,
  computeExactSurfaceCssDimensions,
  computeScaledSurfaceCssDimensions,
  computeNormalizedCursorMetrics,
  isH264WebCodecsSupported,
  encodeClipboardTextMessage,
  decodeClipboardTextMessage,
  encodeConsoleAudioInputPacket,
  CTRL_ALT_DEL_SEQUENCE
} from './console-wire.js';

export function isSessionLiveMode(session) {
  return Boolean(session && (session.liveMode || session.vm?.serverMode === 'live'));
}

export function canReceiveGuestClipboard(session) {
  if (session.watchOnly || session.mode === 'basic' || session.adv?.consoleClipboard === false ||
      session.vm?.clipboardEnabled === false || session.capabilities?.clipboardAvailable !== true) return false;
  return session.protocol !== 2 || (Array.isArray(session.rights) && session.rights.includes('Clipboard'));
}

export function hasSessionFrame(session) {
  return !isSessionLiveMode(session) || Boolean(session && session.frameWidth > 0 && session.frameHeight > 0);
}

export function isSessionDisplayReady(session) {
  return Boolean(
    session &&
    session.connState === 'connected' &&
    session.liveStreamActive &&
    hasSessionFrame(session)
  );
}

export function resetSessionStreamState(session) {
  if (!session) return;
  if (session._autoResizeTimer) {
    clearTimeout(session._autoResizeTimer);
    session._autoResizeTimer = null;
  }
  if (session._takeoverTimer) {
    clearTimeout(session._takeoverTimer);
    session._takeoverTimer = null;
  }
  session._takeoverInFlight = false;
  session._pendingTakeoverActions = [];
  session._pendingTakeoverButton = null;
  session._pendingTakeoverKeys = null;
  session.liveStreamActive = false;
  session.frameWidth = 0;
  session.frameHeight = 0;
  session.currentFps = null;
  session.activeDisplayModeId = '';
  session.cursorStyle = 'default';
  session.cursorReceived = false;
  session._cursorAppliedKey = '';
  session.cursorToken = (session.cursorToken || 0) + 1;
}

export function createConsoleController({
  getVm,
  getAllVms,
  getAdvSettings,
  getTheme,
  getAccentHex,
  getShowExtensionEntries,
  getOpenVmIds,
  getDefaultPowerAction,
  getServerConnection,
  isExternalExtensionAvailable,
  executeVmPowerAction,
  isHostedInWinOnWeb = false,
  onVmPowerChanged,
  onActiveVmChanged,
  onFullscreenChange,
  onFocusExistingWindow,
  onOpenNewWindow,
  onDragSpacerRect,
  onRequestClose
}) {
  const win = document.getElementById('vmConsoleWindow');
  if (!win) {
    return {
      open: () => {},
      openTab: () => {},
      close: () => {},
      setFullscreen: () => {},
      getActiveEncoding: () => '',
      syncTheme: () => {},
      syncLanguage: () => {},
      syncVmState: () => {}
    };
  }

  const titleBar = document.getElementById('consoleTitleBar');
  const dragSpacer = document.getElementById('consoleDragSpacer');

  const switcherBtn = document.getElementById('consoleSwitcherBtn');
  const switcherOsIcon = document.getElementById('consoleSwitcherOsIcon');
  const switcherName = document.getElementById('consoleSwitcherName');
  const switcherFlyout = document.getElementById('consoleSwitcherFlyout');
  const switcherList = document.getElementById('consoleSwitcherList');

  const minBtn = document.getElementById('consoleMinimizeBtn');
  const maxBtn = document.getElementById('consoleMaximizeBtn');
  const maxIcon = document.getElementById('consoleMaximizeIcon');
  const closeBtn = document.getElementById('consoleCloseBtn');

  const powerSplit = document.getElementById('consolePowerSplit');
  const powerMainBtn = document.getElementById('consolePowerMainBtn');
  const powerMainIcon = document.getElementById('consolePowerMainIcon');
  const powerDropBtn = document.getElementById('consolePowerDropBtn');
  const powerFlyout = document.getElementById('consolePowerFlyout');

  const resAnchor = document.getElementById('consoleResAnchor');
  const resBtn = document.getElementById('consoleResBtn');
  const resLabel = document.getElementById('consoleResLabel');
  const resFlyout = document.getElementById('consoleResFlyout');

  const scaleBtn = document.getElementById('consoleScaleBtn');
  const scaleLabel = document.getElementById('consoleScaleLabel');
  const scaleFlyout = document.getElementById('consoleScaleFlyout');

  const modeNames = { get basic() { return t('基本会话'); }, get enhanced() { return t('增强会话'); }, get external() { return t('极致会话'); } };
  const remotePointer = document.getElementById('consoleRemotePointer');
  const modeBtn = document.getElementById('consoleModeBtn');
  const modeLabel = document.getElementById('consoleModeLabel');
  const modeFlyout = document.getElementById('consoleModeFlyout');

  const cadBtn = document.getElementById('consoleCadBtn');
  const fpsBtn = document.getElementById('consoleFpsBtn');
  const fpsBadge = document.getElementById('consoleFpsBadge');
  const shotBtn = document.getElementById('consoleShotBtn');
  const audioBtn = document.getElementById('consoleAudioBtn');
  const audioIcon = document.getElementById('consoleAudioIcon');
  const micBtn = document.getElementById('consoleMicBtn');
  const micIcon = document.getElementById('consoleMicIcon');
  const fullscreenBtn = document.getElementById('consoleFullscreenBtn');
  const fullscreenIcon = document.getElementById('consoleFullscreenIcon');

  const fsBar = document.getElementById('consoleFsBar');
  const fsPinBtn = document.getElementById('consoleFsPinBtn');
  const fsSwitcherBtn = document.getElementById('consoleFsSwitcherBtn');
  const fsVmName = document.getElementById('consoleFsVmName');
  const fsSep = document.getElementById('consoleFsSep');
  const fsPowerBtn = document.getElementById('consoleFsPowerBtn');
  const fsPowerIcon = document.getElementById('consoleFsPowerIcon');
  const fsResBtn = document.getElementById('consoleFsResBtn');
  const fsResLabel = document.getElementById('consoleFsResLabel');
  const fsZoomBtn = document.getElementById('consoleFsZoomBtn');
  const fsZoomLabel = document.getElementById('consoleFsZoomLabel');
  const fsCadBtn = document.getElementById('consoleFsCadBtn');
  const fsFpsBtn = document.getElementById('consoleFsFpsBtn');
  const fsAudioBtn = document.getElementById('consoleFsAudioBtn');
  const fsAudioIcon = document.getElementById('consoleFsAudioIcon');
  const fsMicBtn = document.getElementById('consoleFsMicBtn');
  const fsMicIcon = document.getElementById('consoleFsMicIcon');
  const fsShotBtn = document.getElementById('consoleFsShotBtn');
  const fsModeBtn = document.getElementById('consoleFsModeBtn');
  const fsModeLabel = document.getElementById('consoleFsModeLabel');
  const fsExitBtn = document.getElementById('consoleFsExitBtn');
  const fsCustomizeMenu = document.getElementById('consoleFsCustomizeMenu');
  const turnOffModal = document.getElementById('consoleTurnOffModal');
  const turnOffTitle = document.getElementById('consoleTurnOffTitle');
  const turnOffBody = document.getElementById('consoleTurnOffBody');
  const turnOffDesc = document.getElementById('consoleTurnOffDesc');
  const turnOffOkBtn = document.getElementById('consoleTurnOffOkBtn');
  const turnOffCancelBtn = document.getElementById('consoleTurnOffCancelBtn');

  const viewport = document.getElementById('consoleViewport');
  const toastEl = document.getElementById('consoleToast');
  const toastTextEl = document.getElementById('consoleToastText');
  const screenSurface = document.getElementById('consoleScreenSurface');
  const liveCanvas = document.getElementById('consoleLiveCanvas');
  const guestDesktop = document.getElementById('consoleGuestDesktop');
  const guestSessionTag = document.getElementById('consoleGuestSessionTag');
  const guestHostname = document.getElementById('consoleGuestHostname');
  const guestResLabel = document.getElementById('consoleGuestResLabel');

  const emptyState = document.getElementById('consoleEmptyState');
  const emptyCard = emptyState?.querySelector('.console-empty-card');
  const emptySpinner = document.getElementById('consoleEmptySpinner');
  const emptyOs = document.getElementById('consoleEmptyOs');
  const emptyTitle = document.getElementById('consoleEmptyTitle');
  const emptyDesc = document.getElementById('consoleEmptyDesc');
  const primaryActionBtn = document.getElementById('consolePrimaryActionBtn');
  const emptyActions = primaryActionBtn?.parentElement;

  const sessions = new Map();
  const serverSupportedEncodingsCache = new Map();
  const FS_BAR_ITEMS = [
    { key: 'vmName', get label() { return t('虚拟机名称'); }, def: true },
    { key: 'power', get label() { return t('电源'); }, def: false },
    { key: 'resolution', get label() { return t('分辨率'); }, def: false },
    { key: 'zoom', get label() { return t('缩放'); }, def: false },
    { key: 'mode', get label() { return t('会话模式'); }, def: false },
    { key: 'audio', get label() { return t('音量'); }, def: false },
    { key: 'mic', get label() { return t('麦克风'); }, def: false },
    { key: 'sas', label: 'Ctrl+Alt+Del', def: true },
    { key: 'fps', label: 'FPS', def: false },
    { key: 'screenshot', get label() { return t('截屏'); }, def: true }
  ];
  const loadFsBarItems = () => {
    const base = Object.fromEntries(FS_BAR_ITEMS.map((i) => [i.key, i.def]));
    try {
      const raw = localStorage.getItem('exhyperv.console.fsBarItems');
      if (raw) Object.assign(base, JSON.parse(raw));
    } catch {}
    return base;
  };
  const PRESET_RESOLUTIONS = ['3840x2160', '2560x1440', '1920x1080', '1600x900', '1280x720', '1024x768', '800x600'];
  const consoleState = {
    isOpen: false,
    isMinimized: false,
    isFullscreen: false,
    fsPinned: true,
    fsBarRevealed: false,
    showFps: false,
    fsItems: loadFsBarItems(),
    activeVmId: null
  };
  let pendingConfirmResolve = null;
  let activeFlyoutAnchor = null;

  let toastTimer = null;
  let fsHideTimer = null;
  let fpsIntervalId = null;
  let fpsFrameCount = 0;
  let fpsPrevCount = 0;
  let fpsPrevDt = 0;
  let fpsSampleTs = 0;
  let renderer = null;
  let pendingPointerMove = null;
  let pointerMoveRafId = 0;
  let webCodecsH264Supported = typeof VideoDecoder !== 'undefined' && typeof EncodedVideoChunk !== 'undefined';
  const showExtensionEntriesEnabled = () => {
    if (typeof getShowExtensionEntries === 'function') return Boolean(getShowExtensionEntries());
    try { return localStorage.getItem('exhyperv.extensions.showEntries') !== '0'; } catch { return true; }
  };
  void isH264WebCodecsSupported().then((supported) => {
    webCodecsH264Supported = supported;
  });

  if (screenSurface && !screenSurface.hasAttribute('tabindex')) {
    screenSurface.setAttribute('tabindex', '-1');
  }

  function clearPendingPointerMove() {
    pendingPointerMove = null;
    if (pointerMoveRafId) {
      if (typeof cancelAnimationFrame === 'function') cancelAnimationFrame(pointerMoveRafId);
      else clearTimeout(pointerMoveRafId);
      pointerMoveRafId = 0;
    }
  }

  function flushPendingPointerMove() {
    pointerMoveRafId = 0;
    const move = pendingPointerMove;
    pendingPointerMove = null;
    if (!move) return;
    const { session, clientX, clientY } = move;
    if (!session || session !== activeSession() || !isSessionDisplayReady(session) || !session.inputCaptured) return;
    const coords = mapPointerCoords(session, clientX, clientY);
    if (coords) {
      sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button: 'None',
        down: false,
        wheel: 0
      });
    }
  }

  function ensureRenderer() {
    if (!renderer && liveCanvas) {
      renderer = createConsoleRenderer(liveCanvas, {
        onDisplayed(sequence) {
          if (fpsIntervalId !== null && consoleState.showFps) {
            fpsFrameCount += 1;
          }
          const session = activeSession();
          if (session?.protocol === 2 && Number.isSafeInteger(sequence)) sendSocketJson(session, { type: 'displayed', sequence });
        },
        onCodecError: (_codec, _err) => {
          const session = activeSession();
          if (!session || !session.ws || session.ws.readyState !== WebSocket.OPEN) return;
          if (session.activeEncoding === 'h264') {
            session.h264RuntimeFailed = true;
            const fallback = typeof DecompressionStream !== 'undefined' ? 'deflate' : 'png';
            session.activeEncoding = fallback;
            if (session.encodingPref === 'h264') session.encodingPref = 'auto';
            sendSocketJson(session, { type: 'setEncoding', encoding: fallback });
            render();
            showToast(t('视频硬解不可用，已自动切换至压缩流'), 'warning');
          }
        },
        onNeedKeyFrame: () => {
          const session = activeSession();
          if (session?.liveStreamActive) {
            sendSocketJson(session, { type: 'captureFrame' });
          }
        }
      });
    }
    return renderer;
  }

  function resolveSessionConsoleFeatures(session) {
    const adv = session?.adv || {};
    const external = session?.mode === 'external';
    const allowed = direction => session.liveMode ? session.rights?.includes(direction) === true : !session.watchOnly;
    return {
      clipboard: adv.consoleClipboard !== false,
      audioOutput: external ? allowed('AudioOutput') : adv.consoleAudioOutput !== false,
      audioInput: external ? allowed('AudioInput') : adv.consoleAudioInput !== false
    };
  }

  let micWorkletBlobUrl = null;

  function sendMicAudioFrames(session, ws, sampleRate, startTimeMs, channelArrays) {
    if (!session.micEnabled || session.ws !== ws || ws.readyState !== WebSocket.OPEN) return;
    const activeFormat = session.capabilities?.audioInputFormat;
    if (!session.capabilities?.audioInputAvailable || !activeFormat) return;
    const elapsedTicks = BigInt(Math.max(0, Math.round((performance.now() - startTimeMs) * 10000)));
    const packet = encodeConsoleAudioInputPacket(activeFormat, channelArrays, sampleRate, elapsedTicks);
    if (!packet || ws.bufferedAmount >= 65536 || ws.readyState !== WebSocket.OPEN) return;
    try {
      if (session.protocol === 2) {
        if (!session.control?.hasControl) return;
        const prefixed = new Uint8Array(packet.length + 16);
        const header = new DataView(prefixed.buffer);
        header.setBigInt64(0, BigInt(session.control.generation), true);
        header.setBigInt64(8, BigInt(++session.inputSequence), true);
        prefixed.set(packet, 16);
        ws.send(prefixed);
      } else {
        ws.send(packet);
      }
    } catch {}
  }

  async function attachAudioWorkletCapture(audioCtx, inputChannels, onChannels) {
    if (
      typeof audioCtx.audioWorklet?.addModule !== 'function' ||
      typeof AudioWorkletNode !== 'function' ||
      typeof Blob !== 'function' ||
      typeof URL?.createObjectURL !== 'function'
    ) {
      return null;
    }
    if (!micWorkletBlobUrl) {
      const code = [
        'class ExHyperVMicProcessor extends AudioWorkletProcessor {',
        '  constructor(opts) {',
        '    super();',
        '    const target = Number(opts?.processorOptions?.targetFrames) || 960;',
        '    const chCount = Math.max(1, Number(opts?.processorOptions?.channelCount) || 1);',
        '    this._target = target;',
        '    this._ch = chCount;',
        '    this._bufs = Array.from({ length: chCount }, () => new Float32Array(target));',
        '    this._offset = 0;',
        '    this._stopped = false;',
        '    this.port.onmessage = (ev) => { if (ev.data === "stop") this._stopped = true; };',
        '  }',
        '  process(inputs) {',
        '    if (this._stopped) return false;',
        '    const input = inputs[0];',
        '    if (!input || !input.length) return true;',
        '    const frames = input[0]?.length || 0;',
        '    let idx = 0;',
        '    while (idx < frames) {',
        '      const take = Math.min(frames - idx, this._target - this._offset);',
        '      for (let c = 0; c < this._ch; c++) {',
        '        const src = input[Math.min(c, input.length - 1)];',
        '        if (src) this._bufs[c].set(src.subarray(idx, idx + take), this._offset);',
        '      }',
        '      this._offset += take;',
        '      idx += take;',
        '      if (this._offset >= this._target) {',
        '        const payload = this._bufs;',
        '        this._bufs = Array.from({ length: this._ch }, () => new Float32Array(this._target));',
        '        this._offset = 0;',
        '        this.port.postMessage(payload, payload.map((a) => a.buffer));',
        '      }',
        '    }',
        '    return true;',
        '  }',
        '}',
        'registerProcessor("exhyperv-mic-processor", ExHyperVMicProcessor);'
      ].join('\n');
      micWorkletBlobUrl = URL.createObjectURL(new Blob([code], { type: 'application/javascript' }));
    }
    if (!audioCtx._exhvMicWorkletLoaded) {
      await audioCtx.audioWorklet.addModule(micWorkletBlobUrl);
      audioCtx._exhvMicWorkletLoaded = true;
    }
    const node = new AudioWorkletNode(audioCtx, 'exhyperv-mic-processor', {
      numberOfInputs: 1,
      numberOfOutputs: 1,
      channelCount: inputChannels,
      processorOptions: {
        channelCount: inputChannels,
        targetFrames: Math.max(256, Math.min(2048, Math.round(audioCtx.sampleRate / 50)))
      }
    });
    node.port.onmessage = (ev) => {
      if (Array.isArray(ev.data)) onChannels(ev.data);
    };
    return node;
  }

  function stopSessionMicHardware(session) {
    if (!session) return;
    session.micStarting = false;
    if (session._micWorklet) {
      try {
        session._micWorklet.port.postMessage('stop');
        session._micWorklet.port.onmessage = null;
        session._micWorklet.disconnect();
      } catch {}
      session._micWorklet = null;
    }
    if (session._micProcessor) {
      try {
        session._micProcessor.onaudioprocess = null;
        session._micProcessor.disconnect();
      } catch {}
      session._micProcessor = null;
    }
    if (session._micGain) {
      try {
        session._micGain.disconnect();
      } catch {}
      session._micGain = null;
    }
    if (session._micSource) {
      try {
        session._micSource.disconnect();
      } catch {}
      session._micSource = null;
    }
    if (session._micStream) {
      try {
        session._micStream.getTracks().forEach((t) => t.stop());
      } catch {}
      session._micStream = null;
    }
    if (session._micContext) {
      try {
        void session._micContext.close();
      } catch {}
      session._micContext = null;
    }
  }

  function stopSessionMicrophone(session) {
    if (!session) return;
    session.micEnabled = false;
    stopSessionMicHardware(session);
  }

  function canControlMicrophone(session) {
    if (session.watchOnly) return false;
    if (session.mode === 'external' && session.liveMode) return session.control?.hasControl === true;
    return session.control?.hasControl !== false;
  }

  async function startSessionMicrophone(session) {
    if (!session || session.micStarting) return;
    const features = resolveSessionConsoleFeatures(session);
    if (
      session.connState !== 'connected' ||
      session.mode === 'basic' ||
      !features.audioInput ||
      !canControlMicrophone(session)
    ) {
      showToast(t('当前会话尚未就绪或未在宿主启用麦克风输入'), 'warning');
      return;
    }
    session.micEnabled = true;
    if (!session.liveMode) {
      render();
      return;
    }
    const format = session.capabilities?.audioInputFormat;
    if (!session.capabilities?.audioInputAvailable || !format) {
      render();
      return;
    }
    if (!navigator.mediaDevices?.getUserMedia) {
      session.micEnabled = false;
      render();
      showToast(t('当前浏览器环境不支持麦克风采集（需 localhost 或 HTTPS 上下文）'), 'error');
      return;
    }
    const ws = session.ws;
    const token = session.connectToken;
    session.micStarting = true;
    render();
    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        audio: {
          echoCancellation: true,
          noiseSuppression: true,
          autoGainControl: true
        }
      });
      if (
        !session.micEnabled ||
        session.ws !== ws ||
        session.connectToken !== token ||
        session.connState !== 'connected' ||
        !session.capabilities?.audioInputAvailable || !canControlMicrophone(session)
      ) {
        stream.getTracks().forEach((t) => t.stop());
        session.micStarting = false;
        render();
        return;
      }
      const AudioCtx = window.AudioContext || window.webkitAudioContext;
      if (!AudioCtx) {
        stream.getTracks().forEach((t) => t.stop());
        throw new Error(t('WebAudio 不可用'));
      }
      const audioCtx = new AudioCtx();
      session._micStream = stream;
      session._micContext = audioCtx;
      const isMicStillActive = () =>
        session.micEnabled &&
        session.ws === ws &&
        session.connectToken === token &&
        session.connState === 'connected' &&
        consoleState.isOpen &&
        sessions.has(session.id) &&
        session.capabilities?.audioInputAvailable &&
        canControlMicrophone(session);
      if (audioCtx.state === 'suspended') {
        await audioCtx.resume();
      }
      if (!isMicStillActive()) {
        stopSessionMicHardware(session);
        render();
        return;
      }
      const source = audioCtx.createMediaStreamSource(stream);
      const inputChannels = Math.max(1, Math.min(2, source.channelCount || 1));
      const silentGain = audioCtx.createGain();
      silentGain.gain.value = 0;
      const startTimeMs = performance.now();

      let workletNode = null;
      try {
        workletNode = await attachAudioWorkletCapture(audioCtx, inputChannels, (chData) => {
          sendMicAudioFrames(session, ws, audioCtx.sampleRate, startTimeMs, chData);
        });
      } catch {
        workletNode = null;
      }
      if (!isMicStillActive()) {
        if (workletNode) {
          try {
            workletNode.port.postMessage('stop');
            workletNode.port.onmessage = null;
            workletNode.disconnect();
          } catch {}
        }
        try { source.disconnect(); } catch {}
        try { silentGain.disconnect(); } catch {}
        stopSessionMicHardware(session);
        render();
        return;
      }

      if (workletNode) {
        source.connect(workletNode);
        workletNode.connect(silentGain);
        session._micWorklet = workletNode;
      } else {
        const processor = audioCtx.createScriptProcessor(1024, inputChannels, 1);
        processor.onaudioprocess = (ev) => {
          const chData = [];
          for (let ch = 0; ch < ev.inputBuffer.numberOfChannels; ch++) {
            chData.push(ev.inputBuffer.getChannelData(ch));
          }
          sendMicAudioFrames(session, ws, audioCtx.sampleRate, startTimeMs, chData);
        };
        source.connect(processor);
        processor.connect(silentGain);
        session._micProcessor = processor;
      }
      silentGain.connect(audioCtx.destination);
      stream.getAudioTracks()[0]?.addEventListener('ended', () => {
        if (session._micStream === stream) {
          stopSessionMicrophone(session);
          render();
          showToast(t('麦克风设备已断开'), 'warning');
        }
      });

      session._micStream = stream;
      session._micContext = audioCtx;
      session._micSource = source;
      session._micGain = silentGain;
      session.micStarting = false;
      render();
    } catch (err) {
      stopSessionMicrophone(session);
      render();
      showToast(err?.message ? tf('无法开启麦克风：{0}', err.message) : t('无法开启麦克风'), 'error');
    }
  }

  function closeSessionSocket(session) {
    if (!session) return;
    stopSessionMicrophone(session);
    clearPendingPointerMove();
    session.connectToken = (session.connectToken || 0) + 1;
    if (session.connectTimer) {
      clearTimeout(session.connectTimer);
      session.connectTimer = null;
    }
    const ws = session.ws;
    session.ws = null;
    resetSessionStreamState(session);
    if (ws) {
      if (ws.readyState !== WebSocket.CLOSED) {
        session.closing = new Promise(resolve => ws.addEventListener('close', resolve, { once: true }));
      }
      try {
        if (
          ws.readyState === WebSocket.OPEN &&
          session.connState === 'connected' &&
          (session.protocol !== 2 || session.control?.hasControl)
        ) {
          ws.send(JSON.stringify({ type: 'releaseAllInputs', generation: session.control?.generation, inputSequence: ++session.inputSequence }));
        }
        ws.close(1000, 'client closed');
      } catch {}
    }
    session.inputCaptured = false;
  }

  function sendSocketJson(session, payload) {
    const ws = session?.ws;
    if (!ws || ws.readyState !== WebSocket.OPEN) return false;
    if (ws.bufferedAmount > 65536 && payload.type === 'pointer' && !payload.button && !payload.wheel) return false;
    if (payload.type === 'clipboard' && ws.bufferedAmount > 65536) return false;
    try {
      if (session.protocol === 2) {
        const local = ['captureFrame', 'displayed', 'setEncoding', 'ping', 'takeControl'].includes(payload.type);
        if (!local && !session.control?.hasControl) return false;
        payload = { ...payload, generation: session.control?.generation || 0, inputSequence: ++session.inputSequence };
      }
      ws.send(JSON.stringify(payload));
      return true;
    } catch {
      return false;
    }
  }

  function isConsoleDisabled(vm, adv) {
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    return Boolean(adv?.shielding) || (!isGen1 && adv?.consoleSupport === false);
  }

  function normalizeSessionMode(mode) {
    return mode === 'enhanced' || mode === 'external' ? mode : 'basic';
  }

  function normalizeScaleMode(scale) {
    if (!scale || scale === 'auto' || scale === 'physical') return 'fit';
    if (scale === 'actual') return '100%';
    return String(scale);
  }

  function readDefaultPowerAction(session) {
    const fromGetter = getDefaultPowerAction?.();
    if (fromGetter) return String(fromGetter);
    if (session?.vm?.defaultPowerAction) return String(session.vm.defaultPowerAction);
    try {
      const saved = localStorage.getItem('exhyperv.defaultPowerAction');
      if (saved === 'Save' || saved === 'Shutdown') return saved;
    } catch {}
    return 'Shutdown';
  }

  function getDeduplicatedDisplayModes(session) {
    const raw = Array.isArray(session?.capabilities?.modes) ? session.capabilities.modes : [];
    const seen = new Set();
    const out = [];
    for (const mode of raw) {
      const w = Number(mode?.width) || 0;
      const h = Number(mode?.height) || 0;
      const id = mode?.id != null ? String(mode.id) : '';
      if (w <= 0 || h <= 0 || !id) continue;
      const key = `${w}x${h}`;
      if (seen.has(key)) continue;
      seen.add(key);
      out.push({ id, width: w, height: h, key });
    }
    return out;
  }

  function supportsDynamicExternalDisplay(session) {
    if (!session || session.mode !== 'external') return false;
    if (!isSessionLive(session)) return true;
    return session.capabilities?.canDynamicDisplay === true || session.capabilities?.supportsResize === true;
  }

  function usesGuestDesktopScale(session) {
    if (!session) return false;
    return session.mode === 'enhanced' || supportsDynamicExternalDisplay(session);
  }

  function canTakeControl(session) {
    return Boolean(session?.control && session.control.hasControl === false && session.control.canTake === true);
  }

  function canOperateControl(session) {
    return Boolean(session && (session.control?.hasControl !== false || session.control?.canTake === true));
  }

  function clearTakeoverQueue(session, notifyReject = false) {
    if (!session) return;
    if (session._takeoverTimer) {
      clearTimeout(session._takeoverTimer);
      session._takeoverTimer = null;
    }
    const queue = Array.isArray(session._pendingTakeoverActions) ? session._pendingTakeoverActions.splice(0) : [];
    session._takeoverInFlight = false;
    session._pendingTakeoverButton = null;
    session._pendingTakeoverKeys = null;
    if (notifyReject) {
      for (const entry of queue) {
        try { entry.onReject?.(); } catch {}
      }
    }
  }

  function requestImplicitTakeover(session, replayFn, { onReject, captureInput = false } = {}) {
    if (!session || !canTakeControl(session)) return false;
    if (!Array.isArray(session._pendingTakeoverActions)) session._pendingTakeoverActions = [];
    if (typeof replayFn === 'function' && session._pendingTakeoverActions.length < 24) {
      session._pendingTakeoverActions.push({ replay: replayFn, onReject, captureInput });
    }
    if (!session._takeoverInFlight) {
      session._takeoverInFlight = true;
      const sent = sendSocketJson(session, { type: 'takeControl' });
      if (!sent) {
        clearTakeoverQueue(session, true);
        return false;
      }
      session._takeoverTimer = setTimeout(() => {
        if (session._takeoverInFlight && !session.control?.hasControl) {
          clearTakeoverQueue(session, true);
        }
      }, 5000);
    }
    return true;
  }

  function flushTakeoverQueue(session) {
    if (!session) return;
    if (session._takeoverTimer) {
      clearTimeout(session._takeoverTimer);
      session._takeoverTimer = null;
    }
    session._takeoverInFlight = false;
    session._pendingTakeoverButton = null;
    session._pendingTakeoverKeys = null;
    const queue = Array.isArray(session._pendingTakeoverActions) ? session._pendingTakeoverActions.splice(0) : [];
    let shouldCapture = false;
    for (const entry of queue) {
      if (entry.captureInput) shouldCapture = true;
      try { entry.replay?.(); } catch {}
    }
    if (shouldCapture && session === activeSession() && session.connState === 'connected') {
      session.inputCaptured = true;
      screenSurface?.focus?.({ preventScroll: true });
    }
  }

  function canSendHostClipboard(session) {
    if (!session || !canReceiveGuestClipboard(session)) return false;
    if (session.connState !== 'connected' || !session.liveStreamActive) return false;
    return session.control?.hasControl !== false;
  }

  function sendHostClipboardTextSilent(session, text) {
    if (typeof text !== 'string' || !text || !canSendHostClipboard(session)) return;
    if (text === session._lastSyncedHostClipboardText || text === session.lastGuestClipboardText) return;
    const payload = encodeClipboardTextMessage(text);
    if (sendSocketJson(session, payload)) {
      session._lastSyncedHostClipboardText = text;
    }
  }

  function stopFpsTracking(session = null) {
    if (fpsIntervalId !== null) {
      clearInterval(fpsIntervalId);
      fpsIntervalId = null;
    }
    fpsFrameCount = 0;
    fpsPrevCount = 0;
    fpsPrevDt = 0;
    fpsSampleTs = 0;
    if (session) session.currentFps = null;
  }

  function updateFpsBadgeText(session, showLiveCanvas) {
    if (!fpsBadge) return;
    const connected = session?.connState === 'connected';
    const waitingFirstFrame = Boolean(connected && isSessionLive(session) && !hasSessionFrame(session));
    fpsBadge.hidden = !consoleState.showFps || !connected || waitingFirstFrame;
    if (fpsBadge.hidden) return;
    if (!isSessionLive(session)) {
      fpsBadge.textContent = '60 FPS';
      return;
    }
    if (showLiveCanvas && session.currentFps !== null && Number.isFinite(Number(session.currentFps))) {
      fpsBadge.textContent = `${Math.max(0, Math.round(Number(session.currentFps)))} FPS`;
    } else {
      fpsBadge.textContent = '-- FPS';
    }
  }

  function syncFpsTracking(session, showLiveCanvas) {
    const shouldTrack = Boolean(consoleState.isOpen && consoleState.showFps && showLiveCanvas && isSessionLive(session));
    if (shouldTrack) {
      if (fpsIntervalId === null) {
        fpsFrameCount = 0;
        fpsPrevCount = 0;
        fpsPrevDt = 0;
        fpsSampleTs = typeof performance !== 'undefined' ? performance.now() : Date.now();
        session.currentFps = null;
        fpsIntervalId = setInterval(() => {
          const cur = activeSession();
          const curLive = Boolean(cur && cur.connState === 'connected' && cur.liveStreamActive && hasSessionFrame(cur) && isSessionLive(cur));
          if (!consoleState.isOpen || !consoleState.showFps || !curLive) {
            stopFpsTracking(cur);
            updateFpsBadgeText(cur, false);
            return;
          }
          const now = typeof performance !== 'undefined' ? performance.now() : Date.now();
          const count = fpsFrameCount;
          fpsFrameCount = 0;
          const dt = (now - fpsSampleTs) / 1000;
          fpsSampleTs = now;
          if (dt > 0.05) {
            const totalDt = fpsPrevDt + dt;
            const totalFrames = fpsPrevCount + count;
            cur.currentFps = totalDt > 0 ? Math.max(0, Math.round(totalFrames / totalDt)) : 0;
            fpsPrevCount = count;
            fpsPrevDt = dt;
          }
          updateFpsBadgeText(cur, true);
        }, 500);
      }
    } else {
      stopFpsTracking(session);
    }
    updateFpsBadgeText(session, showLiveCanvas);
  }

  function getCurrentDpr() {
    const raw = typeof window !== 'undefined' ? Number(window.devicePixelRatio) : 1;
    return Number.isFinite(raw) && raw > 0 ? raw : 1;
  }

  function effectiveSessionScale(session, width) {
    if (!usesGuestDesktopScale(session)) return 100;
    return resolveEnhancedDesktopScale(
      session.desktopScale,
      width,
      getCurrentDpr()
    );
  }

  function parseResolutionTuple(resKey) {
    const [wStr, hStr] = String(resKey || '1280x720').split('x');
    return {
      width: Math.max(320, Number.parseInt(wStr, 10) || 1280),
      height: Math.max(240, Number.parseInt(hStr, 10) || 720)
    };
  }

  function resolveTargetResolution(session) {
    if (!session || session.mode === 'basic') {
      return { width: 1024, height: 768 };
    }
    if (session.resolution && session.resolution !== 'auto') {
      return parseResolutionTuple(session.resolution);
    }
    const rect = viewport?.getBoundingClientRect?.();
    const cssW = Number(rect?.width) || Number(viewport?.clientWidth) || 1280;
    const cssH = Number(rect?.height) || Number(viewport?.clientHeight) || 720;
    const aspect = session.frameWidth > 0 && session.frameHeight > 0
      ? { width: session.frameWidth, height: session.frameHeight }
      : { width: 1280, height: 720 };
    return computeAutoViewportResolution(cssW, cssH, getCurrentDpr(), aspect);
  }

  function refreshSessionCursorStyle(session, msg) {
    if (!session) return;
    const ws = session.ws;
    const token = session.connectToken;
    const cursorToken = (session.cursorToken = (session.cursorToken || 0) + 1);
    if (!msg?.visible) {
      session.cursorStyle = session.cursorReceived ? 'none' : 'default';
      session._cursorAppliedKey = '';
      if (session.id === consoleState.activeVmId && screenSurface) {
        screenSurface.style.cursor = session.liveStreamActive ? session.cursorStyle : '';
      }
      return;
    }
    session.cursorReceived = true;
    const dpr = getCurrentDpr();
    const guestScale = usesGuestDesktopScale(session)
      ? effectiveSessionScale(session, session.frameWidth || resolveTargetResolution(session).width)
      : 100;
    session._cursorAppliedKey = `${dpr}:${guestScale}`;
    const resolved = resolveRemoteCursorStyle(msg, { devicePixelRatio: dpr, guestScale });
    if (typeof resolved === 'string') {
      session.cursorStyle = resolved;
      if (session.id === consoleState.activeVmId && screenSurface) {
        screenSurface.style.cursor = session.liveStreamActive ? resolved : '';
      }
    } else if (resolved && typeof resolved.then === 'function') {
      void resolved.then((cssValue) => {
        if (token !== session.connectToken || session.ws !== ws || cursorToken !== session.cursorToken) return;
        session.cursorStyle = cssValue || 'default';
        if (session.id === consoleState.activeVmId && screenSurface) {
          screenSurface.style.cursor = session.liveStreamActive ? session.cursorStyle : '';
        }
      });
    }
  }

  function clearAutoGuestResizeTimer(session) {
    if (session?._autoResizeTimer) {
      clearTimeout(session._autoResizeTimer);
      session._autoResizeTimer = null;
    }
  }

  function scheduleAutoGuestResize(session) {
    if (!session || session !== activeSession() || !consoleState.isOpen) return;
    if (
      !usesGuestDesktopScale(session) ||
      session.resolution !== 'auto' ||
      !session.liveStreamActive ||
      session.connState !== 'connected' ||
      session.capabilities?.supportsResize === false ||
      session.control?.hasControl === false
    ) {
      return;
    }
    clearAutoGuestResizeTimer(session);
    session._autoResizeTimer = setTimeout(() => {
      session._autoResizeTimer = null;
      if (!consoleState.isOpen || session !== activeSession() || session.resolution !== 'auto') return;
      if (!session.liveStreamActive || session.connState !== 'connected') return;
      const { width, height } = resolveTargetResolution(session);
      const scale = effectiveSessionScale(session, width);
      if (
        width === session.frameWidth &&
        height === session.frameHeight &&
        scale === session._lastSentDesktopScale
      ) {
        return;
      }
      session._lastSentDesktopScale = scale;
      sendSocketJson(session, { type: 'resize', width, height, desktopScale: scale });
    }, 180);
  }

  async function resolveLiveConnection(session) {
    if (typeof getServerConnection === 'function') {
      return await getServerConnection(session?.vm, session.mode, Boolean(session.watchOnly), session.ceiling);
    }
    if (session?.vm?.serverMode === 'live' && session?.vm?.serverUrl) {
      return {
        mode: 'live',
        serverUrl: session.vm.serverUrl,
        ticket: session.vm.wsTicket || ''
      };
    }
    return null;
  }

  function isSessionLive(session) {
    return isSessionLiveMode(session);
  }

  function activeSession() {
    return consoleState.activeVmId ? sessions.get(consoleState.activeVmId) || null : null;
  }

  function showToast(text) {
    if (!toastEl || !toastTextEl || !text) return;
    toastEl.classList.remove('is-success', 'is-warning', 'is-error');
    toastTextEl.textContent = text;
    toastEl.hidden = false;
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      toastTimer = null;
      toastEl.hidden = true;
    }, 3000);
  }

  function formatResText(resKey) {
    if (!resKey || resKey === 'auto') return t('自动');
    return String(resKey).replace('x', ' × ');
  }

  function formatHeaderResText(resKey) {
    if (!resKey || resKey === 'auto') return t('自动');
    return String(resKey).replace(/\s*x\s*/i, '×');
  }

  function escapeHtml(text) {
    return String(text ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function hasOpenFsOverlayMenu() {
    return Boolean(
      (fsCustomizeMenu && !fsCustomizeMenu.hidden) ||
      (switcherFlyout && !switcherFlyout.hidden) ||
      (powerFlyout && !powerFlyout.hidden) ||
      (resFlyout && !resFlyout.hidden) ||
      (scaleFlyout && !scaleFlyout.hidden) ||
      (modeFlyout && !modeFlyout.hidden)
    );
  }

  function clearFsHideTimer() {
    if (fsHideTimer) {
      clearTimeout(fsHideTimer);
      fsHideTimer = null;
    }
  }

  function scheduleFsHideTimer() {
    clearFsHideTimer();
    if (!consoleState.isFullscreen || consoleState.fsPinned || hasOpenFsOverlayMenu()) return;
    fsHideTimer = setTimeout(() => {
      fsHideTimer = null;
      if (consoleState.isFullscreen && !consoleState.fsPinned && !hasOpenFsOverlayMenu() && fsBar) {
        consoleState.fsBarRevealed = false;
        fsBar.hidden = true;
      }
    }, 1200);
  }

  function closeAllFlyouts() {
    if (powerFlyout) powerFlyout.hidden = true;
    if (switcherFlyout) switcherFlyout.hidden = true;
    if (resFlyout) resFlyout.hidden = true;
    if (scaleFlyout) scaleFlyout.hidden = true;
    if (modeFlyout) modeFlyout.hidden = true;
    activeFlyoutAnchor = null;
    if (consoleState.isFullscreen && !consoleState.fsPinned) {
      scheduleFsHideTimer();
    }
  }

  function positionFlyoutAtAnchor(flyout, anchorEl) {
    if (!flyout) return;
    flyout.hidden = false;
    if (!anchorEl || typeof anchorEl.getBoundingClientRect !== 'function' || typeof win.getBoundingClientRect !== 'function') {
      return;
    }
    const winRect = win.getBoundingClientRect();
    const aRect = anchorEl.getBoundingClientRect();
    const anchorBottom = typeof aRect.bottom === 'number' ? aRect.bottom : (aRect.top + aRect.height);
    let left = aRect.left - winRect.left;
    let top = anchorBottom - winRect.top + 4;
    const fw = flyout.offsetWidth || 0;
    const fh = flyout.offsetHeight || 0;
    const maxW = winRect.width || window?.innerWidth || 1040;
    const maxH = winRect.height || window?.innerHeight || 680;
    if (fw > 0) {
      left = Math.max(4, Math.min(left, maxW - fw - 4));
    }
    if (fh > 0 && top + fh > maxH - 4) {
      top = Math.max(4, Math.min(top, maxH - fh - 4));
    }
    flyout.style.position = 'absolute';
    flyout.style.left = `${Math.round(left)}px`;
    flyout.style.top = `${Math.round(top)}px`;
    flyout.style.right = 'auto';
    flyout.style.bottom = 'auto';
  }

  function syncTheme() {
    const theme = getTheme ? getTheme() : 'dark';
    const accent = getAccentHex ? getAccentHex() : '#4CC2FF';
    win.setAttribute('data-theme', theme === 'light' ? 'light' : 'dark');
    win.style.setProperty('--VmHeaderCheckedBrush', accent);
  }

  function notifyDragSpacerRect() {
    if (!dragSpacer || typeof onDragSpacerRect !== 'function') return;
    requestAnimationFrame(() => {
      const r = dragSpacer.getBoundingClientRect();
      onDragSpacerRect({ left: Math.round(r.left), width: Math.max(0, Math.round(r.width)) });
    });
  }

  if (dragSpacer && typeof ResizeObserver !== 'undefined') {
    const ro = new ResizeObserver(() => notifyDragSpacerRect());
    ro.observe(dragSpacer);
  }

  function handleViewportMetricsChange() {
    const session = activeSession();
    if (!consoleState.isOpen || !session) return;
    scheduleAutoGuestResize(session);
    if (session.liveStreamActive && session.remoteShape && !session.remotePosition) {
      const dpr = getCurrentDpr();
      const guestScale = usesGuestDesktopScale(session)
        ? effectiveSessionScale(session, session.frameWidth || resolveTargetResolution(session).width)
        : 100;
      if (session._cursorAppliedKey !== `${dpr}:${guestScale}`) {
        refreshSessionCursorStyle(session, session.remoteShape);
      }
    }
    closeAllFlyouts();
    render();
  }

  if (viewport && typeof ResizeObserver !== 'undefined') {
    const viewportRo = new ResizeObserver(() => handleViewportMetricsChange());
    viewportRo.observe(viewport);
  }
  window?.addEventListener?.('resize', () => handleViewportMetricsChange());

  function startSessionConnecting(session, targetMode) {
    closeSessionSocket(session);
    resetSessionStreamState(session);
    session.mode = targetMode;
    session.connState = 'connecting';
    session.inputCaptured = false;
    session.liveError = '';
    session.capabilities = null;
    session.lastGuestClipboardText = '';
    session.remotePosition = null; session.remoteShape = null; session.control = null; session.extension = null;
    const token = session.connectToken;
    render();

    Promise.resolve(session.closing)
      .then(() => token === session.connectToken ? resolveLiveConnection(session) : null)
      .then((conn) => {
        if (
          token !== session.connectToken ||
          !consoleState.isOpen ||
          !sessions.has(session.id) ||
          consoleState.activeVmId !== session.id
        ) return;
        const consoleOff = isConsoleDisabled(session.vm, session.adv);
        if (!session.vm.running) {
          session.connState = 'stopped';
          render();
          return;
        }
        if (consoleOff) {
          session.connState = 'disabled';
          render();
          return;
        }

        const demoDisplay = !conn && session.vm.serverMode === 'demo' && !session.liveMode;
        if (((targetMode === 'external' && !demoDisplay) || session.watchOnly) && conn?.protocol !== 2)
          throw new Error(targetMode === 'external' ? t('宿主扩展不可达（EXT-001），请在宿主桌面端查看扩展状态') : t('此连接无法授权仅观看会话'));
        if (!conn || conn.mode !== 'live' || !conn.serverUrl) {
          session.liveMode = false;
          session.liveStreamActive = false;
          session.connectTimer = setTimeout(() => {
            if (token !== session.connectToken) return;
            session.connState = 'connected';
            render();
          }, 440);
          return;
        }

        session.liveMode = true;
        session.liveStreamActive = false;
        session.serverUrl = normalizeServerUrl(conn.serverUrl);
        const cachedSupported =
          conn.supportedEncodings ||
          conn.serverInfo?.supportedConsoleEncodings ||
          serverSupportedEncodingsCache.get(session.serverUrl) ||
          null;
        const initialEncoding = selectInitialConsoleEncoding({
          serverUrl: session.serverUrl,
          preference: session.encodingPref || 'auto',
          serverSupportedEncodings: cachedSupported,
          hasWebCodecs: webCodecsH264Supported && !session.h264RuntimeFailed,
          hasDecompressionStream: typeof DecompressionStream !== 'undefined'
        });
        session.activeEncoding = initialEncoding;
        const { width, height } = resolveTargetResolution(session);
        const scale = targetMode === 'enhanced'
          ? effectiveSessionScale(session, width)
          : 100;
        session._lastSentDesktopScale = scale;
        session.rights = conn.rights;
        const features = resolveSessionConsoleFeatures(session);
        session.protocol = conn.protocol === 2 ? 2 : 1;
        session.control = null;
        session.inputSequence = 0;
        session.extension = conn.extension;
        const wsUrl = new URL(`/ws/v${session.protocol}/console/${encodeURIComponent(session.vm.id)}`, session.serverUrl);
        wsUrl.protocol = wsUrl.protocol === 'https:' ? 'wss:' : 'ws:';
        wsUrl.searchParams.set('backend', conn.backendId || (targetMode === 'enhanced' ? 'RdpEnhanced' : 'RdpBasic'));
        wsUrl.searchParams.set('frameEncoding', initialEncoding);
        if (targetMode !== 'external') {
          wsUrl.searchParams.set('width', String(width));
          wsUrl.searchParams.set('height', String(height));
          wsUrl.searchParams.set('desktopScale', String(scale));
        }
        wsUrl.searchParams.set('hostCursor', 'true');
        wsUrl.searchParams.set('clipboard', features.clipboard ? 'true' : 'false');
        wsUrl.searchParams.set('audioOutput', features.audioOutput ? 'true' : 'false');
        wsUrl.searchParams.set('audioInput', features.audioInput ? 'true' : 'false');
        if (conn.ticket) {
          wsUrl.searchParams.set('ticket', conn.ticket);
        }
        wsUrl.searchParams.set('lang', getUiLang());

        const ws = new WebSocket(wsUrl.toString());
        ws.binaryType = 'arraybuffer';
        session.ws = ws;

        function handleBinaryBuffer(buffer) {
          if (!buffer || token !== session.connectToken || session.ws !== ws) return;
          const packet = parseConsoleBinaryPacket(buffer, session.protocol);
          if (!packet) { ws.close(1002, t('画面协议无效')); return; }
          if (packet.kind === 'video' || packet.kind === 'h264') {
            const sizeChanged = session.frameWidth !== packet.width || session.frameHeight !== packet.height;
            session.frameWidth = packet.width;
            session.frameHeight = packet.height;
            session.liveError = '';
            if (packet.kind === 'h264') {
              session.activeEncoding = 'h264';
              session.h264Hardware = Boolean(packet.isHardware);
            } else if (
              packet.encoding !== 'regions' &&
              !(session.activeEncoding === 'h264' && (packet.encoding === 'bgra' || packet.encoding === 'deflate'))
            ) {
              session.activeEncoding = packet.encoding;
            }
            if (sizeChanged && session.remoteShape && !session.remotePosition) {
              const expectedCursorKey = `${getCurrentDpr()}:${usesGuestDesktopScale(session) ? effectiveSessionScale(session, session.frameWidth) : 100}`;
              if (session._cursorAppliedKey !== expectedCursorKey) {
                refreshSessionCursorStyle(session, session.remoteShape);
              }
            }
            if (session.connState === 'connecting') {
              session.connState = 'connected';
              session.liveStreamActive = true;
              render();
            } else if (sizeChanged && session.id === consoleState.activeVmId) {
              render();
            }
            if (session.id === consoleState.activeVmId) {
              ensureRenderer()?.enqueueVideo(packet);
            }
          } else if (packet.kind === 'audio') {
            if (session.id === consoleState.activeVmId) {
              ensureRenderer()?.playAudio(packet, Boolean(session.muted));
            }
          }
        }

        ws.onmessage = (event) => {
          if (token !== session.connectToken || session.ws !== ws) return;
          if (typeof event.data === 'string') {
            let msg = null;
            try {
              msg = JSON.parse(event.data);
            } catch {
              return;
            }
            if (!msg || typeof msg !== 'object') return;
            if (msg.type === 'state') {
              if (msg.state === 'Connected' || msg.state === 'LoginCompleted') {
                session.connState = 'connected';
                session.liveStreamActive = true;
                session.liveError = '';
                if (session.id === consoleState.activeVmId) {
                  ensureRenderer()?.reset();
                }
                render();
              } else if (msg.state === 'Connecting') {
                session.connState = 'connecting';
                render();
              } else if (msg.state === 'Disconnected') {
                session.liveError = msg.error || (msg.errorCode ? tf('连接中断（错误码 {0}）', msg.errorCode) : '');
                stopSessionMicrophone(session);
                closeSessionSocket(session);
                if (session.id === consoleState.activeVmId) {
                  renderer?.reset();
                }
                session.connState = session.vm.running ? 'disconnected' : 'stopped';
                session.inputCaptured = false;
                render();
              }
            } else if (msg.type === 'control') {
              session.control = msg;
              if (msg.hasControl) {
                flushTakeoverQueue(session);
              } else {
                if (session._takeoverInFlight && !msg.canTake) {
                  clearTakeoverQueue(session, true);
                }
                stopSessionMicrophone(session);
                session.inputCaptured = false;
              }
              render();
            } else if (msg.type === 'transport') {
              session.extension = { ...session.extension, transportKind: msg.transportKind === 'GpuShared' ? 2 : 1, surfaceEpoch: msg.surfaceEpoch };
              render();
            } else if (msg.type === 'cursorState') {
              session.remotePosition = msg.state;
              render();
            } else if (msg.type === 'displayMode') {
              if (msg.result?.accepted === false) {
                showToast(t('虚拟机未接受分辨率调整'));
              } else if (msg.result?.activeMode) {
                if (msg.result.activeMode.id) session.activeDisplayModeId = String(msg.result.activeMode.id);
                const mw = Number(msg.result.activeMode.width) || 0;
                const mh = Number(msg.result.activeMode.height) || 0;
                if (mw > 0 && mh > 0 && !supportsDynamicExternalDisplay(session)) {
                  session.resolution = `${mw}x${mh}`;
                }
                render();
              }
            } else if (msg.type === 'capabilities') {
              session.capabilities = msg;
              const capFeatures = resolveSessionConsoleFeatures(session);
              if (!msg.audioInputAvailable || !msg.audioInputFormat) {
                if (session._micStream || session.micStarting) {
                  stopSessionMicHardware(session);
                }
              } else if (
                session.micEnabled &&
                !session._micStream &&
                !session.micStarting &&
                session.connState === 'connected' &&
                capFeatures.audioInput &&
                session.control?.hasControl !== false
              ) {
                void startSessionMicrophone(session);
              }
              if (msg.supportsResize !== false && session.resolution === 'auto' && usesGuestDesktopScale(session)) {
                scheduleAutoGuestResize(session);
              }
              if (Array.isArray(msg.supportedEncodings) && session.serverUrl) {
                serverSupportedEncodingsCache.set(session.serverUrl, msg.supportedEncodings);
              }
              if (typeof msg.activeEncoding === 'string') {
                session.activeEncoding = msg.activeEncoding;
              }
              const desiredEncoding = selectNegotiatedConsoleEncoding({
                serverUrl: session.serverUrl,
                preference: session.encodingPref || 'auto',
                capabilities: msg,
                hasWebCodecs: webCodecsH264Supported && !session.h264RuntimeFailed,
                hasDecompressionStream: typeof DecompressionStream !== 'undefined'
              });
              if (
                desiredEncoding !== session.activeEncoding &&
                Array.isArray(msg.supportedEncodings) &&
                msg.supportedEncodings.includes(desiredEncoding)
              ) {
                if (sendSocketJson(session, { type: 'setEncoding', encoding: desiredEncoding })) {
                  session.activeEncoding = desiredEncoding;
                }
              }
              render();
            } else if (msg.type === 'encodingChanged') {
              if (typeof msg.encoding === 'string') {
                session.activeEncoding = msg.encoding;
                render();
              }
            } else if (msg.type === 'cursor') {
              if (msg.visible && !isValidCursorPng(msg.png)) return;
              session.remoteShape = msg.visible ? msg : null;
              render();
              if (session.remotePosition) return;
              refreshSessionCursorStyle(session, msg);
            } else if (msg.type === 'clipboard') {
              if (!canReceiveGuestClipboard(session)) return;
              const text = decodeClipboardTextMessage(msg);
              if (text !== null) {
                session.lastGuestClipboardText = text;
                if (session === activeSession() && typeof document !== 'undefined' && document.hasFocus?.() && navigator.clipboard?.writeText) {
                  void navigator.clipboard.writeText(text).catch(() => {});
                }
                render();
              }
            } else if (msg.type === 'resizeRejected') {
              showToast(t('虚拟机未接受分辨率调整'));
            } else if (msg.type === 'error') {
              if (session._takeoverInFlight && !session.control?.hasControl) {
                clearTakeoverQueue(session, true);
              }
              const errMsg = msg.error || t('控制台会话发生错误');
              showToast(errMsg);
              if (session.connState === 'connecting') {
                session.liveError = errMsg;
                closeSessionSocket(session);
                if (session.id === consoleState.activeVmId) {
                  renderer?.reset();
                }
                session.connState = session.vm.running ? 'disconnected' : 'stopped';
                render();
              }
            }
            return;
          }

          if (event.data instanceof ArrayBuffer) {
            handleBinaryBuffer(event.data);
          } else if (event.data instanceof Blob) {
            void event.data.arrayBuffer().then(handleBinaryBuffer);
          }
        };

        ws.onerror = () => {
          if (token !== session.connectToken || session.ws !== ws) return;
          if (!session.liveError) {
            session.liveError = t('WebSocket 控制台通道连接失败，请检查服务端运行状态或网络可达性');
          }
        };

        ws.onclose = (ev) => {
          if (token !== session.connectToken || session.ws !== ws) return;
          session.ws = null;
          stopSessionMicrophone(session);
          if (pendingPointerMove?.session === session) {
            clearPendingPointerMove();
          }
          resetSessionStreamState(session);
          session.inputCaptured = false;
          if (session.id === consoleState.activeVmId) {
            renderer?.reset();
          }
          if (session.connState === 'connecting' || session.connState === 'connected') {
            session.connState = session.vm.running ? 'disconnected' : 'stopped';
            if (!session.liveError && ev?.reason) {
              session.liveError = ev.reason;
            }
            render();
          }
        };
      })
      .catch((err) => {
        if (token !== session.connectToken || !consoleState.isOpen || !sessions.has(session.id)) return;
        session.liveMode = true;
        session.liveStreamActive = false;
        session.connState = session.vm.running ? 'disconnected' : 'stopped';
        session.liveError = err?.message || t('无法获取控制台连接票据');
        render();
        showToast(session.liveError, 'error');
      });
  }

  function render() {
    const session = activeSession();
    if (!session) return;

    const vm = session.vm;
    const adv = session.adv;
    const isGen1 = vm.generation === 1 || vm.gen === 1;
    const consoleOff = isConsoleDisabled(vm, adv);
    const isRunning = Boolean(vm.running);

    if (!isRunning && session.connState !== 'connecting') {
      if (session.ws || session.liveStreamActive) renderer?.reset();
      closeSessionSocket(session);
      session.connState = 'stopped';
      session.inputCaptured = false;
    } else if (consoleOff && session.connState !== 'connecting') {
      if (session.ws || session.liveStreamActive) renderer?.reset();
      closeSessionSocket(session);
      session.connState = 'disabled';
      session.inputCaptured = false;
    }

    const vmName = vm.name || t('虚拟机');
    const osPath = vm.osIcon ? `/ui-design/os/${vm.osIcon}` : '/ui-design/os/Windows.svg';

    if (switcherOsIcon) switcherOsIcon.src = osPath;
    if (switcherName) switcherName.textContent = vmName;
    if (switcherBtn) switcherBtn.title = vmName;

    if (emptyOs) emptyOs.src = osPath;
    if (fsVmName) fsVmName.textContent = vmName;
    if (fsSwitcherBtn) fsSwitcherBtn.title = vmName;
    if (guestHostname) guestHostname.textContent = vmName.toUpperCase().replace(/[^A-Z0-9-]/g, '-');

    const external = session.mode === 'external';
    const isEnhanced = session.mode !== 'basic';
    const guestDesktopScale = usesGuestDesktopScale(session);
    const canOperate = canOperateControl(session);
    const displayModesList = getDeduplicatedDisplayModes(session);
    if (remotePointer) {
      const pos = session.remotePosition, shape = session.remoteShape;
      remotePointer.hidden = !(session.liveStreamActive && pos?.visible && !pos.composited && pos.coordinateSpace === 'DesktopPixels' && shape?.png && session.frameWidth);
      if (!remotePointer.hidden) {
        const guestScale = guestDesktopScale ? effectiveSessionScale(session, session.frameWidth) : 100;
        const metrics = computeNormalizedCursorMetrics(
          shape.width,
          shape.height,
          shape.hotX,
          shape.hotY,
          getCurrentDpr(),
          guestScale
        );
        remotePointer.src = 'data:image/png;base64,' + shape.png;
        remotePointer.style.left = `calc(${(pos.x * 100) / session.frameWidth}% - ${metrics.dipHotX}px)`;
        remotePointer.style.top = `calc(${(pos.y * 100) / session.frameHeight}% - ${metrics.dipHotY}px)`;
        remotePointer.style.width = `${metrics.dipWidth}px`;
        remotePointer.style.height = `${metrics.dipHeight}px`;
      }
    }
    const connected = session.connState === 'connected';
    const hasLiveFrame = hasSessionFrame(session);
    const waitingFirstFrame = Boolean(connected && isSessionLive(session) && !hasLiveFrame);
    const showLiveCanvas = Boolean(connected && session.liveStreamActive && hasLiveFrame);
    const hasDisplayModes = displayModesList.length > 0;
    const canChangeRes = isSessionLive(session)
      ? Boolean(
          isRunning &&
          connected &&
          canOperate &&
          (external
            ? (hasDisplayModes || session.capabilities?.supportsResize === true)
            : (isEnhanced && !isGen1 && (hasDisplayModes || !session.capabilities || session.capabilities.supportsResize !== false)))
        )
      : Boolean(isRunning && isEnhanced && !isGen1);
    const enhancedScaleVal = session.desktopScale >= 100 ? `${session.desktopScale}%` : 'fit';
    const normalizedScaleMode = normalizeScaleMode(session.scaleMode);
    if (session.scaleMode !== normalizedScaleMode) session.scaleMode = normalizedScaleMode;
    const zoomVal = guestDesktopScale ? enhancedScaleVal : normalizedScaleMode;
    const isMuted = Boolean(session.muted);

    const primaryPowerAction = readDefaultPowerAction(session);
    const isSavePrimary = primaryPowerAction.toLowerCase() === 'save';
    const busyPower = Boolean(session.busyPower);
    const turnOffPending = Boolean(busyPower && session.activePowerAction === 'turnoff');

    if (powerSplit) powerSplit.hidden = false;
    if (powerMainBtn) {
      powerMainBtn.disabled = busyPower;
      powerMainBtn.title = !isRunning ? t('启动') : (isSavePrimary ? t('保存状态') : t('关机'));
      const iconEl = powerMainIcon || powerMainBtn.querySelector('.fi');
      if (iconEl) {
        if (!isRunning) {
          iconEl.className = 'fi fi-fluent-filled';
          iconEl.innerHTML = '&#xF610;';
        } else {
          iconEl.className = 'fi fi-fluent';
          iconEl.innerHTML = isSavePrimary ? '&#xF680;' : '&#xF60F;';
        }
      }
    }
    if (fsPowerBtn) {
      fsPowerBtn.disabled = isRunning ? turnOffPending : busyPower;
      fsPowerBtn.title = !isRunning ? t('启动') : t('电源');
      if (fsPowerIcon) {
        fsPowerIcon.className = !isRunning ? 'fi fi-fluent-filled' : 'fi fi-fluent';
        fsPowerIcon.innerHTML = !isRunning ? '&#xF610;' : (isSavePrimary ? '&#xF680;' : '&#xF60F;');
      }
    }
    if (powerDropBtn) {
      powerDropBtn.disabled = !isRunning || turnOffPending;
      powerDropBtn.title = t('更多电源操作');
    }
    if (!isRunning && powerFlyout) powerFlyout.hidden = true;
    powerFlyout?.querySelectorAll('[data-console-power]').forEach((item) => {
      const act = item.getAttribute('data-console-power');
      if (act) item.disabled = !canRunPower(session, act);
    });

    if (resAnchor) resAnchor.hidden = false;
    let displayedRes = '';
    if (showLiveCanvas && session.frameWidth > 0 && session.frameHeight > 0) {
      displayedRes = `${session.frameWidth}x${session.frameHeight}`;
    } else if (isEnhanced) {
      if (session.resolution && session.resolution !== 'auto') {
        displayedRes = session.resolution;
      } else {
        const target = resolveTargetResolution(session);
        displayedRes = `${target.width}x${target.height}`;
      }
    } else if (connected && !isSessionLive(session)) {
      displayedRes = '1024x768';
    }
    const hasHeaderRes = Boolean(displayedRes);
    const headerResText = hasHeaderRes ? formatHeaderResText(displayedRes) : '';
    const resTip = session.mode !== 'basic' || !hasHeaderRes
      ? t('调整增强会话分辨率')
      : t('当前画面分辨率（基本会话不支持调整分辨率）');
    const readoutColor = !canChangeRes && hasHeaderRes ? 'rgba(255, 255, 255, 0.72)' : '';
    if (resBtn) {
      resBtn.disabled = !canChangeRes;
      resBtn.title = resTip;
    }
    if (resLabel) {
      resLabel.textContent = headerResText;
      resLabel.hidden = !hasHeaderRes;
      resLabel.style.color = readoutColor;
    }
    if (fsResBtn) {
      fsResBtn.disabled = !canChangeRes;
      fsResBtn.title = resTip;
    }
    if (fsResLabel) {
      fsResLabel.textContent = headerResText;
      fsResLabel.hidden = !hasHeaderRes;
      fsResLabel.style.color = readoutColor;
    }
    if (resFlyout && !resFlyout.hidden) {
      populateResFlyout(session);
    }

    if (scaleBtn) {
      scaleBtn.disabled = !connected || consoleOff;
      scaleBtn.title = guestDesktopScale ? t('调整增强会话桌面缩放') : t('画面缩放');
    }
    const zoomText = (zoomVal === 'fit' || zoomVal === 'auto') ? t('自动') : zoomVal;
    if (scaleLabel) scaleLabel.textContent = zoomText;
    if (fsZoomBtn) {
      fsZoomBtn.disabled = !connected || consoleOff;
      fsZoomBtn.title = scaleBtn?.title || t('画面缩放');
    }
    if (fsZoomLabel) fsZoomLabel.textContent = zoomText;
    scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
      const z = item.getAttribute('data-console-zoom');
      const scope = item.getAttribute('data-console-zoom-scope');
      if (scope === 'enhanced') item.hidden = !guestDesktopScale;
      else if (scope === 'basic') item.hidden = guestDesktopScale;
      item.classList.toggle('is-selected', z === zoomVal || (z === 'fit' && zoomVal === 'auto'));
    });

    if (modeBtn) {
      modeBtn.disabled = !isRunning || consoleOff;
      modeBtn.title = tf('切换会话模式 / {0}', modeNames[session.mode]);
    }
    if (modeLabel) modeLabel.textContent = modeNames[session.mode];
    const showExtEntry = showExtensionEntriesEnabled();
    const enhancedExplicitOff =
      session.adv?.enhancedAvailable === false ||
      session.vm?.enhancedAvailable === false ||
      session.capabilities?.enhancedAvailable === false;
    const canEnhanced = isRunning && !consoleOff && !enhancedExplicitOff;
    const canExternal = external || (typeof isExternalExtensionAvailable === 'function' ? Boolean(isExternalExtensionAvailable()) : true);
    modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
      const m = item.getAttribute('data-console-session');
      const row = m ? modeFlyout.querySelector(`[data-console-session-row="${m}"]`) : null;
      const badge = m ? modeFlyout.querySelector(`[data-console-session-info="${m}"]`) : null;
      item.classList.toggle('is-selected', m === session.mode);
      if (m === 'enhanced') {
        item.disabled = !canEnhanced;
        const reason = canEnhanced ? '' : t('当前不可用');
        item.title = '';
        if (badge) {
          badge.hidden = !reason;
          badge.title = reason;
        }
        row?.classList.toggle('has-info', Boolean(reason));
      }
      if (m === 'external') {
        const hideExternal = !showExtEntry && !external;
        if (row) row.hidden = hideExternal;
        else item.hidden = hideExternal;
        item.disabled = !canExternal;
        const reason = canExternal ? '' : t('需要先安装扩展');
        item.title = '';
        if (badge) {
          badge.hidden = !reason;
          badge.title = reason;
        }
        row?.classList.toggle('has-info', Boolean(reason));
      }
    });
    if (fsModeBtn) {
      fsModeBtn.classList.toggle('is-active', isEnhanced);
      fsModeBtn.disabled = !isRunning || consoleOff;
      fsModeBtn.title = tf('切换会话模式 / {0}', modeNames[session.mode]);
    }
    if (fsModeLabel) fsModeLabel.textContent = modeNames[session.mode];

    if (cadBtn) {
      cadBtn.hidden = false;
      cadBtn.disabled = !connected || !hasLiveFrame || !canOperate;
    }
    if (fsCadBtn) {
      fsCadBtn.disabled = !connected || !hasLiveFrame || !canOperate;
    }
    if (fpsBtn) {
      fpsBtn.disabled = !connected || consoleOff;
      fpsBtn.classList.toggle('is-active', consoleState.showFps && connected && !consoleOff);
    }
    if (fsFpsBtn) {
      fsFpsBtn.disabled = !connected || consoleOff;
      fsFpsBtn.classList.toggle('is-active', consoleState.showFps && connected && !consoleOff);
    }
    syncFpsTracking(session, showLiveCanvas);
    if (shotBtn) shotBtn.disabled = !connected || !hasLiveFrame;
    if (fsShotBtn) fsShotBtn.disabled = !connected || !hasLiveFrame;

    const features = resolveSessionConsoleFeatures(session);
    const audioOutBlocked = !connected || !isEnhanced || !features.audioOutput;
    const audioTip = !connected || !isEnhanced || (external && !features.audioOutput)
      ? t('当前会话无法播放虚拟机声音')
      : !features.audioOutput
        ? t('已在“高级 / 控制台”中关闭该虚拟机的声音输出')
        : isMuted
          ? t('开启虚拟机音频')
          : t('静音虚拟机音频');
    if (fsAudioBtn) {
      fsAudioBtn.disabled = audioOutBlocked;
      fsAudioBtn.classList.toggle('is-active', false);
      fsAudioBtn.title = audioTip;
    }
    if (fsAudioIcon) fsAudioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';
    if (audioBtn) {
      audioBtn.disabled = audioOutBlocked;
      audioBtn.classList.toggle('is-checked', false);
      audioBtn.title = audioTip;
    }
    if (audioIcon) audioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';

    const micReady = connected && canControlMicrophone(session) && isEnhanced && features.audioInput;
    const micActive = Boolean(session.micEnabled);
    const micLive = micReady && micActive;
    const micTip = !connected || !isEnhanced || (external && !features.audioInput)
      ? t('当前会话无法使用宿主机麦克风')
      : !features.audioInput
        ? t('已在“高级 / 控制台”中关闭该虚拟机的麦克风输入')
        : micLive
          ? t('关闭麦克风输入')
          : t('开启麦克风输入');
    if (micBtn) {
      micBtn.hidden = false;
      micBtn.disabled = !micReady;
      micBtn.classList.toggle('is-recording', micLive);
      micBtn.title = micTip;
    }
    if (micIcon) micIcon.innerHTML = micLive ? '&#xE720;' : '&#xF781;';
    if (fsMicBtn) {
      fsMicBtn.disabled = !micReady;
      fsMicBtn.classList.toggle('is-active', micLive);
      fsMicBtn.title = micTip;
    }
    if (fsMicIcon) fsMicIcon.innerHTML = micLive ? '&#xE720;' : '&#xF781;';

    const fsItems = consoleState.fsItems;
    if (fsSwitcherBtn) fsSwitcherBtn.hidden = !fsItems.vmName;
    if (fsSep) fsSep.hidden = !fsItems.vmName;
    if (fsPowerBtn) fsPowerBtn.hidden = !fsItems.power;
    if (fsResBtn) fsResBtn.hidden = !fsItems.resolution;
    if (fsZoomBtn) fsZoomBtn.hidden = !fsItems.zoom;
    if (fsModeBtn) fsModeBtn.hidden = !fsItems.mode;
    if (fsAudioBtn) fsAudioBtn.hidden = !fsItems.audio;
    if (fsMicBtn) fsMicBtn.hidden = !fsItems.mic;
    if (fsCadBtn) fsCadBtn.hidden = !fsItems.sas;
    if (fsFpsBtn) fsFpsBtn.hidden = !fsItems.fps;
    if (fsShotBtn) fsShotBtn.hidden = !fsItems.screenshot;

    if (fullscreenIcon) fullscreenIcon.innerHTML = consoleState.isFullscreen ? '&#xE688;' : '&#xE685;';
    if (fullscreenBtn) {
      fullscreenBtn.disabled = !consoleState.isFullscreen && (!connected || consoleOff);
      fullscreenBtn.title = consoleState.isFullscreen ? t('退出全屏') : t('全屏显示');
    }

    const displayRes = hasHeaderRes ? formatResText(displayedRes) : '1024 × 768';
    if (guestResLabel) guestResLabel.textContent = displayRes;
    if (guestSessionTag) guestSessionTag.textContent = modeNames[session.mode];

    const useViewportZoom = !guestDesktopScale && zoomVal !== 'fit';
    if (viewport) viewport.classList.toggle('is-actual-scale', useViewportZoom);
    if (liveCanvas) liveCanvas.hidden = !showLiveCanvas;
    if (guestDesktop) guestDesktop.hidden = showLiveCanvas;
    let crispCanvas = false;
    if (screenSurface) {
      screenSurface.classList.toggle('is-captured', connected && session.inputCaptured);
      screenSurface.style.cursor = showLiveCanvas ? (session.remotePosition ? 'none' : session.cursorStyle || 'default') : '';
      const dpr = getCurrentDpr();
      if (useViewportZoom) {
        const rw = showLiveCanvas && session.frameWidth ? session.frameWidth : (parseResolutionTuple(isEnhanced ? session.resolution : '1024x768').width);
        const rh = showLiveCanvas && session.frameHeight ? session.frameHeight : (parseResolutionTuple(isEnhanced ? session.resolution : '1024x768').height);
        const scaled = computeScaledSurfaceCssDimensions(rw, rh, zoomVal, dpr);
        screenSurface.style.width = `${scaled.width}px`;
        screenSurface.style.height = `${scaled.height}px`;
        crispCanvas = scaled.crisp;
      } else if (showLiveCanvas && liveCanvas?.width > 0 && liveCanvas?.height > 0 && viewport) {
        const vpRect = viewport.getBoundingClientRect?.();
        const exact = computeExactSurfaceCssDimensions(
          liveCanvas.width,
          liveCanvas.height,
          Number(vpRect?.width) || Number(viewport.clientWidth) || 0,
          Number(vpRect?.height) || Number(viewport.clientHeight) || 0,
          dpr
        );
        if (exact) {
          screenSurface.style.width = `${exact.width}px`;
          screenSurface.style.height = `${exact.height}px`;
          crispCanvas = Boolean(exact.crisp);
        } else {
          screenSurface.style.width = '';
          screenSurface.style.height = '';
        }
      } else {
        screenSurface.style.width = '';
        screenSurface.style.height = '';
      }
    }
    if (liveCanvas) liveCanvas.classList.toggle('is-crisp', crispCanvas);

    if (emptyState && emptySpinner && emptyOs && emptyTitle && emptyDesc && primaryActionBtn) {
      if (connected && !waitingFirstFrame) {
        emptyState.hidden = true;
      } else {
        emptyState.hidden = false;
        const isConnecting = session.connState === 'connecting' || waitingFirstFrame;
        emptyCard?.classList.toggle('is-minimal', isConnecting);
        if (isConnecting) {
          emptySpinner.hidden = false;
          emptyOs.hidden = true;
          emptyTitle.textContent = t('正在连接…');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = true;
        } else if (session.connState === 'disabled') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = t('控制台已被禁用');
          emptyDesc.hidden = false;
          emptyDesc.textContent = t('可在虚拟机高级设置中重新开启');
          primaryActionBtn.hidden = true;
        } else if (session.connState === 'disconnected') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = t('连接已断开');
          emptyDesc.hidden = !session.liveError;
          emptyDesc.textContent = session.liveError || '';
          primaryActionBtn.hidden = false;
          primaryActionBtn.textContent = t('重新连接');
        } else {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = t('虚拟机未运行');
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = false;
          primaryActionBtn.textContent = t('启动并连接');
          primaryActionBtn.disabled = busyPower;
        }
        if (session.connState === 'disconnected') primaryActionBtn.disabled = false;
        if (emptyActions) emptyActions.hidden = primaryActionBtn.hidden;
      }
    }

    win.classList.toggle('is-fullscreen', consoleState.isFullscreen);
    if (fsBar) fsBar.hidden = !consoleState.isFullscreen || (!consoleState.fsPinned && !consoleState.fsBarRevealed);
    if (fsPinBtn) fsPinBtn.classList.toggle('is-pinned', consoleState.fsPinned);

    notifyDragSpacerRect();
  }

  function buildSessionPayload(session) {
    return {
      id: session.vm.id,
      name: session.vm.name,
      running: Boolean(session.vm.running),
      osIcon: session.vm.osIcon || 'Windows.svg',
      generation: session.vm.generation ?? session.vm.gen ?? 2,
      consoleSupport: session.adv.consoleSupport !== false,
      shielding: Boolean(session.adv.shielding),
      consoleClipboard: typeof session.adv.consoleClipboard === 'boolean' ? session.adv.consoleClipboard : undefined,
      consoleAudioOutput: typeof session.adv.consoleAudioOutput === 'boolean' ? session.adv.consoleAudioOutput : undefined,
      consoleAudioInput: typeof session.adv.consoleAudioInput === 'boolean' ? session.adv.consoleAudioInput : undefined,
      mode: session.mode,
      scaleMode: session.scaleMode,
      desktopScale: session.desktopScale,
      resolution: session.resolution,
      serverMode: session.liveMode ? 'live' : (session.vm.serverMode || 'demo'),
      serverUrl: session.vm.serverUrl || '',
      accentHex: getAccentHex ? getAccentHex() : '#4CC2FF'
    };
  }

  function openTab(vmPayload, advPayload) {
    syncTheme();
    consoleState.isOpen = true;
    consoleState.isMinimized = false;
    win.hidden = false;

    const vmData = vmPayload || getVm?.() || { id: 'vm-1', name: 'Windows 11', running: true, osIcon: 'Windows.svg', generation: 2 };
    const advData = advPayload || getAdvSettings?.() || { consoleSupport: true, shielding: false };
    const id = vmData.id || `vm-${Date.now()}`;
    const wasDifferentTab = consoleState.activeVmId !== null && consoleState.activeVmId !== id;
    sessions.forEach((s) => {
      if (s.id !== id) {
        const hadPending = Boolean(s.ws || s.connectTimer || s.liveStreamActive || s.connState === 'connecting');
        closeSessionSocket(s);
        if (hadPending) {
          s.control = null;
          if (s.connState === 'connecting' || (s.liveMode && s.connState === 'connected')) {
            s.connState = s.vm.running ? 'disconnected' : 'stopped';
          }
        }
      }
    });
    if (wasDifferentTab) {
      stopFpsTracking();
      renderer?.reset();
    }

    let session = sessions.get(id);
    if (session) {
      const wasRunning = Boolean(session.vm.running);
      const wasLive = Boolean(session.liveMode);
      session.vm = { ...session.vm, ...vmData };
      session.adv = { ...session.adv, ...advData };
      if (vmData.scaleMode !== undefined) {
        session.scaleMode = normalizeScaleMode(vmData.scaleMode);
      }
      if (vmData.serverMode === 'demo' && wasLive) {
        session.liveMode = false;
        closeSessionSocket(session);
      } else if (vmData.serverMode === 'live') {
        session.liveMode = true;
      }
      consoleState.activeVmId = id;
      onActiveVmChanged?.(id, session.vm);
      const consoleOffTab = isConsoleDisabled(session.vm, session.adv);
      if (wasDifferentTab && session.id === id) {
        if (session.vm.running && !consoleOffTab && !session.ws && (session.liveMode || session.connState !== 'connected')) {
          startSessionConnecting(session, session.mode);
          return;
        }
        if (session.liveStreamActive && session.frameWidth > 0 && session.frameHeight > 0) {
          sendSocketJson(session, { type: 'captureFrame' });
        }
      }
      if (!wasRunning && session.vm.running && session.connState === 'stopped' && !session.ws) {
        startSessionConnecting(session, session.mode);
        return;
      }
      render();
      return;
    }

    session = {
      id,
      vm: { ...vmData },
      adv: { ...advData },
      mode: normalizeSessionMode(vmData.mode),
      connState: 'stopped',
      scaleMode: normalizeScaleMode(vmData.scaleMode),
      desktopScale: Number(vmData.desktopScale) >= 100 ? Math.min(500, Math.trunc(Number(vmData.desktopScale))) : 0,
      resolution: vmData.resolution || 'auto',
      activeDisplayModeId: '',
      muted: Boolean(vmData.muted),
      inputCaptured: false,
      busyPower: false,
      activePowerAction: null,
      powerGeneration: 0,
      connectTimer: null,
      connectToken: 0,
      ws: null,
      liveMode: vmData.serverMode === 'live',
      liveStreamActive: false,
      liveError: '',
      capabilities: null,
      encodingPref: vmData.encodingPref || 'auto',
      activeEncoding: '',
      serverUrl: vmData.serverUrl || '',
      h264RuntimeFailed: false,
      h264Hardware: false,
      frameWidth: 0,
      frameHeight: 0,
      currentFps: null,
      cursorStyle: 'default',
      cursorReceived: false,
      cursorToken: 0,
      _cursorAppliedKey: '',
      _lastSentDesktopScale: 0,
      _autoResizeTimer: null,
      _takeoverTimer: null,
      _takeoverInFlight: false,
      _pendingTakeoverActions: [],
      _pendingTakeoverButton: null,
      _pendingTakeoverKeys: null,
      micEnabled: false,
      micStarting: false,
      lastGuestClipboardText: '',
      _lastSyncedHostClipboardText: ''
    };
    sessions.set(id, session);
    consoleState.activeVmId = id;
    onActiveVmChanged?.(id, session.vm);

    const consoleOff = isConsoleDisabled(session.vm, session.adv);
    if (!session.vm.running) {
      session.connState = 'stopped';
      render();
    } else if (consoleOff) {
      session.connState = 'disabled';
      render();
    } else {
      startSessionConnecting(session, session.mode);
    }
  }

  function open() {
    const targetVm = getVm?.();
    openTab(targetVm, getAdvSettings?.(targetVm));
  }

  function closeTurnOffConfirm(confirmed) {
    if (turnOffModal) turnOffModal.hidden = true;
    const resolve = pendingConfirmResolve;
    pendingConfirmResolve = null;
    if (typeof resolve === 'function') resolve(Boolean(confirmed));
  }

  function openTurnOffConfirm({ title, paragraphs }) {
    if (!turnOffModal) return Promise.resolve(true);
    closeTurnOffConfirm(false);
    if (turnOffTitle) turnOffTitle.textContent = title;
    const lines = (Array.isArray(paragraphs) ? paragraphs : [paragraphs]).filter((p) => typeof p === 'string' && p.trim().length > 0);
    if (turnOffBody) {
      turnOffBody.innerHTML = lines
        .map((line, idx) => `<p${idx === 0 ? ' id="consoleTurnOffDesc"' : ''}>${escapeHtml(line)}</p>`)
        .join('');
    } else if (turnOffDesc && lines[0]) {
      turnOffDesc.textContent = lines[0];
    }
    turnOffModal.hidden = false;
    return new Promise((resolve) => {
      pendingConfirmResolve = resolve;
    });
  }

  function canRunPower(session, action) {
    if (!session) return false;
    if (!session.busyPower) return true;
    return (
      session.activePowerAction !== 'turnoff' &&
      action !== session.activePowerAction &&
      (action === 'turnoff' || action === 'restart')
    );
  }

  function canEscalateStopError(err) {
    if (!err || err.canEscalate === false) return false;
    const kind = String(err.errorKind || '').toLowerCase();
    if (kind === 'outcomeunknown' || kind === 'cancelled') return false;
    const code = String(err.diagnosticCode || err.code || '').toLowerCase();
    if (code === 'accessdenied' || code === 'notfound' || code === 'vmmsunavailableorshuttingdown') return false;
    return true;
  }

  function close() {
    closeTurnOffConfirm(false);
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    clearFsHideTimer();
    stopFpsTracking();
    if (toastTimer) {
      clearTimeout(toastTimer);
      toastTimer = null;
    }
    clearPendingPointerMove();
    sessions.forEach((s) => {
      closeSessionSocket(s);
    });
    sessions.clear();
    if (micWorkletBlobUrl && typeof URL?.revokeObjectURL === 'function') {
      try { URL.revokeObjectURL(micWorkletBlobUrl); } catch {}
      micWorkletBlobUrl = null;
    }
    if (renderer) {
      renderer.destroy();
      renderer = null;
    }
    consoleState.activeVmId = null;
    consoleState.isOpen = false;
    consoleState.isMinimized = false;
    consoleState.isFullscreen = false;
    consoleState.fsBarRevealed = false;
    win.classList.remove('is-maximized', 'is-fullscreen');
    if (isHostedInWinOnWeb && typeof onRequestClose === 'function') {
      onRequestClose();
      return;
    }
    win.hidden = true;
  }

  // Left-top VM Switcher menu (shared by titlebar and fullscreen #consoleFsBar)
  function openSwitcherFlyout(anchorEl, e) {
    e?.stopPropagation();
    const shouldOpen = switcherFlyout ? (switcherFlyout.hidden || activeFlyoutAnchor !== anchorEl) : false;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    if (!switcherFlyout || !switcherList || !shouldOpen) return;
    const allVms = [...(getAllVms ? getAllVms() : [])].sort((a, b) =>
      String(a?.name || '').localeCompare(String(b?.name || ''), undefined, { sensitivity: 'base' })
    );
    const openVmIds = getOpenVmIds ? getOpenVmIds() : new Set();
    const reservePopColumn = allVms.some((item) => item.id !== consoleState.activeVmId && !openVmIds.has(item.id));
    switcherList.innerHTML = allVms.length
      ? allVms
          .map((item) => {
            const isActive = item.id === consoleState.activeVmId;
            const isOpenElsewhere = !isActive && openVmIds.has(item.id);
            const cached = sessions.get(item.id);
            const running = cached ? cached.vm.running : item.running;
            const stateLabel = cached?.vm?.stateLabel || item.stateLabel;
            const osPath = item.osIcon ? `/ui-design/os/${escapeHtml(item.osIcon)}` : '/ui-design/os/Windows.svg';
            const statusText = isActive
              ? t('当前')
              : isOpenElsewhere
                ? t('已打开')
                : stateLabel
                  ? t(String(stateLabel))
                  : (running ? t('运行中') : t('已关机'));
            const popBtnHtml = !isActive && !isOpenElsewhere
              ? `<button type="button" class="console-switcher-pop" data-pop-vm-id="${escapeHtml(item.id)}" title="${escapeHtml(t('在新窗口打开'))}">
                   <span class="fi">&#xE8A7;</span>
                 </button>`
              : (reservePopColumn ? '<span class="console-switcher-pop-spacer" aria-hidden="true"></span>' : '');
            return `
              <div class="console-switcher-row">
                <button type="button" class="console-switcher-item ${isActive ? 'is-selected' : ''}" data-switch-vm-id="${escapeHtml(item.id)}" data-open-elsewhere="${isOpenElsewhere ? 'true' : 'false'}" title="${escapeHtml(item.name)}">
                  <img class="console-os-icon" src="${osPath}" alt="" draggable="false" />
                  <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(item.name)}</span>
                  <span style="font-size:11px;opacity:0.7;">${escapeHtml(statusText)}</span>
                </button>
                ${popBtnHtml}
              </div>
            `;
          })
          .join('')
      : `<div style="padding:8px 10px;font-size:12px;opacity:0.65;">${escapeHtml(t('暂无其他可用虚拟机'))}</div>`;

    switcherList.querySelectorAll('[data-switch-vm-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const vid = btn.getAttribute('data-switch-vm-id');
        const isElsewhere = btn.getAttribute('data-open-elsewhere') === 'true';
        const target = allVms.find((v) => v.id === vid);
        closeAllFlyouts();
        if (!target) return;
        if (isElsewhere) {
          onFocusExistingWindow?.(target.id);
          return;
        }
        openTab(target, getAdvSettings?.(target));
      });
    });

    switcherList.querySelectorAll('[data-pop-vm-id]').forEach((btn) => {
      btn.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const vid = btn.getAttribute('data-pop-vm-id');
        const target = allVms.find((v) => v.id === vid);
        closeAllFlyouts();
        if (!target) return;
        if (typeof onOpenNewWindow === 'function') {
          const cached = sessions.get(target.id);
          onOpenNewWindow(cached ? buildSessionPayload(cached) : { ...target, accentHex: getAccentHex?.() || '#4CC2FF' });
        } else {
          showToast(t('请在 WinOnWeb 桌面模式中打开独立窗口'));
        }
      });
    });

    activeFlyoutAnchor = anchorEl;
    clearFsHideTimer();
    positionFlyoutAtAnchor(switcherFlyout, anchorEl);
  }
  switcherBtn?.addEventListener('click', (e) => openSwitcherFlyout(switcherBtn, e));

  closeBtn?.addEventListener('click', close);
  minBtn?.addEventListener('click', () => {
    if (isHostedInWinOnWeb) return;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    clearPendingPointerMove();
    const session = activeSession();
    if (session?.inputCaptured) {
      if (session.liveStreamActive && session.connState === 'connected') {
        sendSocketJson(session, { type: 'releaseAllInputs' });
      }
      session.inputCaptured = false;
    }
    consoleState.isOpen = false;
    consoleState.isMinimized = true;
    stopFpsTracking();
    win.hidden = true;
  });
  maxBtn?.addEventListener('click', () => {
    if (consoleState.isFullscreen || isHostedInWinOnWeb) return;
    const isMax = win.classList.toggle('is-maximized');
    if (maxIcon) maxIcon.innerHTML = isMax ? '&#xE923;' : '&#xE922;';
  });

  function toggleFlyoutMenu(flyout, e, anchorEl = null) {
    e?.stopPropagation();
    const shouldOpen = flyout ? (flyout.hidden || (anchorEl && activeFlyoutAnchor !== anchorEl)) : false;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    if (flyout && shouldOpen) {
      activeFlyoutAnchor = anchorEl || e?.currentTarget || null;
      clearFsHideTimer();
      positionFlyoutAtAnchor(flyout, activeFlyoutAnchor);
    }
  }

  function applyResolutionSelection(session, nextRes, modeId = '') {
    if (!session) return;
    const isDiscreteMode = Boolean(modeId) && session.mode === 'external' && !supportsDynamicExternalDisplay(session);
    const sendChange = () => {
      if (isDiscreteMode) {
        session.activeDisplayModeId = modeId;
        session.resolution = nextRes;
        if (!sendSocketJson(session, { type: 'setMode', id: modeId })) {
          showToast(t('虚拟机未接受分辨率调整'));
        }
        render();
        return;
      }
      session.resolution = nextRes;
      clearAutoGuestResizeTimer(session);
      if (session.liveStreamActive) {
        const { width, height } = resolveTargetResolution(session);
        const scale = effectiveSessionScale(session, width);
        session._lastSentDesktopScale = scale;
        if (modeId && session.mode === 'external' && session.capabilities?.supportsResize !== true) {
          session.activeDisplayModeId = modeId;
          if (!sendSocketJson(session, { type: 'setMode', id: modeId })) {
            showToast(t('虚拟机未接受分辨率调整'));
          }
        } else if (!sendSocketJson(session, { type: 'resize', width, height, desktopScale: scale })) {
          showToast(t('虚拟机未接受分辨率调整'));
        }
      }
      render();
    };
    if (session.liveStreamActive && canTakeControl(session)) {
      requestImplicitTakeover(session, sendChange, {
        onReject: () => showToast(t('虚拟机未接受分辨率调整'))
      });
      return;
    }
    sendChange();
  }

  function bindResFlyoutItems() {
    resFlyout?.querySelectorAll('[data-console-res]').forEach((item) => {
      item.addEventListener('click', () => {
        const nextRes = item.getAttribute('data-console-res');
        const modeId = item.getAttribute('data-console-mode-id') || '';
        closeAllFlyouts();
        const session = activeSession();
        if (!session || !nextRes) return;
        applyResolutionSelection(session, nextRes, modeId);
      });
    });
  }

  function populateResFlyout(session) {
    if (!resFlyout || !session) return;
    const modes = getDeduplicatedDisplayModes(session);
    const isDynamic = session.mode !== 'external' || supportsDynamicExternalDisplay(session);
    const currentFrameKey = session.frameWidth > 0 && session.frameHeight > 0
      ? `${session.frameWidth}x${session.frameHeight}`
      : session.resolution;
    const entries = modes.length > 0
      ? modes.map((m) => ({ res: m.key, label: `${m.width} × ${m.height}`, modeId: m.id }))
      : PRESET_RESOLUTIONS.map((res) => ({ res, label: formatResText(res), modeId: '' }));
    const signature = `${isDynamic ? 'dyn' : 'static'}|${entries.map((e) => `${e.modeId}:${e.res}`).join(',')}`;
    if (resFlyout.dataset && resFlyout.dataset.modeSignature !== signature) {
      resFlyout.dataset.modeSignature = signature;
      const parts = [];
      if (isDynamic) {
        parts.push(`<button type="button" class="console-flyout-item" data-console-res="auto"><span>${escapeHtml(t('自动'))}</span></button>`);
        parts.push('<div class="console-flyout-sep"></div>');
      }
      for (const entry of entries) {
        const modeAttr = entry.modeId ? ` data-console-mode-id="${escapeHtml(entry.modeId)}"` : '';
        parts.push(`<button type="button" class="console-flyout-item" data-console-res="${escapeHtml(entry.res)}"${modeAttr}><span>${escapeHtml(entry.label)}</span></button>`);
      }
      resFlyout.innerHTML = parts.join('');
      bindResFlyoutItems();
    }
    resFlyout.querySelectorAll('[data-console-res]').forEach((item) => {
      const r = item.getAttribute('data-console-res');
      const mid = item.getAttribute('data-console-mode-id') || '';
      const selected = isDynamic
        ? r === session.resolution
        : (r === currentFrameKey || (mid && mid === session.activeDisplayModeId));
      item.classList.toggle('is-selected', Boolean(selected));
    });
  }
  bindResFlyoutItems();

  function openResFlyout(anchorEl, e) {
    const session = activeSession();
    if (!session) return;
    populateResFlyout(session);
    toggleFlyoutMenu(resFlyout, e, anchorEl);
  }
  resBtn?.addEventListener('click', (e) => {
    if (resBtn.disabled) return;
    openResFlyout(resBtn, e);
  });

  scaleBtn?.addEventListener('click', (e) => {
    if (scaleBtn.disabled) return;
    toggleFlyoutMenu(scaleFlyout, e, scaleBtn);
  });
  scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
    item.addEventListener('click', () => {
      const nextZoom = item.getAttribute('data-console-zoom');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !nextZoom) return;
      if (usesGuestDesktopScale(session)) {
        const applyScale = () => {
          session.desktopScale = nextZoom === 'fit' ? 0 : (Number.parseInt(nextZoom, 10) || 100);
          if (session.liveStreamActive) {
            const { width, height } = session.frameWidth > 0 && session.frameHeight > 0
              ? { width: session.frameWidth, height: session.frameHeight }
              : resolveTargetResolution(session);
            const scale = effectiveSessionScale(session, width);
            session._lastSentDesktopScale = scale;
            if (!sendSocketJson(session, { type: 'resize', width, height, desktopScale: scale })) {
              showToast(t('虚拟机未接受分辨率调整'));
            }
          }
          render();
        };
        if (session.liveStreamActive && canTakeControl(session)) {
          requestImplicitTakeover(session, applyScale, {
            onReject: () => showToast(t('虚拟机未接受分辨率调整'))
          });
          return;
        }
        applyScale();
        return;
      }
      session.scaleMode = normalizeScaleMode(nextZoom);
      render();
    });
  });

  function applySessionMode(nextMode) {
    const session = activeSession();
    if (!session || session.mode === nextMode) return;
    closeAllFlyouts();
    if (session.vm.running) {
      startSessionConnecting(session, nextMode);
    } else {
      session.mode = nextMode;
      render();
    }
  }

  modeBtn?.addEventListener('click', (e) => {
    if (modeBtn.disabled) return;
    toggleFlyoutMenu(modeFlyout, e, modeBtn);
  });
  modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
    item.addEventListener('click', () => {
      if (item.disabled) return;
      const targetMode = item.getAttribute('data-console-session');
      closeAllFlyouts();
      if (targetMode) {
        const session = activeSession();
        if (session) session.ceiling = null;
        applySessionMode(targetMode);
      }
    });
  });
  fsModeBtn?.addEventListener('click', (e) => {
    if (fsModeBtn.disabled) return;
    toggleFlyoutMenu(modeFlyout, e, fsModeBtn);
  });

  async function handlePowerAction(session, act) {
    if (!session || !act) return;
    if (act === 'connect-only') {
      startSessionConnecting(session, session.mode);
      return;
    }
    if (!canRunPower(session, act)) return;
    const gen = (session.powerGeneration = (session.powerGeneration || 0) + 1);
    const isCurrent = () => session.powerGeneration === gen && sessions.has(session.id);
    session.busyPower = true;
    session.activePowerAction = act;
    render();
    try {
      if (act === 'turnoff') {
        const confirmed = await openTurnOffConfirm({
          title: tf('强制关闭 {0}？', session.vm.name || t('虚拟机')),
          paragraphs: [t('强制断电会丢失虚拟机系统中未保存的数据')]
        });
        if (!confirmed || !isCurrent()) return;
      }

      if (act === 'start') {
        if (session.vm.running) {
          startSessionConnecting(session, session.mode);
          return;
        }
        closeSessionSocket(session);
        session.connState = 'connecting';
        session.liveError = '';
        render();
        if (typeof executeVmPowerAction === 'function') {
          try {
            await executeVmPowerAction(session.vm.id, 'start');
          } catch (err) {
            if (!isCurrent()) return;
            session.connState = 'stopped';
            session.liveError = err?.message || t('启动虚拟机失败');
            render();
            showToast(session.liveError);
            return;
          }
        }
        if (!isCurrent()) return;
        session.vm.running = true;
        onVmPowerChanged?.({ ...session.vm, action: 'start' });
        startSessionConnecting(session, session.mode);
        return;
      }

      if (act === 'restart') {
        closeSessionSocket(session);
        session.connState = 'connecting';
        session.liveError = '';
        render();
        if (typeof executeVmPowerAction === 'function') {
          try {
            await executeVmPowerAction(session.vm.id, 'restart');
          } catch (err) {
            if (!isCurrent()) return;
            session.connState = session.vm.running ? 'disconnected' : 'stopped';
            session.liveError = err?.message || t('重启虚拟机失败');
            render();
            showToast(session.liveError);
            return;
          }
        }
        if (!isCurrent()) return;
        startSessionConnecting(session, session.mode);
        return;
      }

      if (typeof executeVmPowerAction === 'function') {
        try {
          const handled = await executeVmPowerAction(session.vm.id, act);
          if (!isCurrent()) return;
          if (handled !== true) {
            session.vm.running = false;
            onVmPowerChanged?.(session.vm);
          }
        } catch (err) {
          if (!isCurrent()) return;
          if (act === 'shutdown' && session.vm.running && canEscalateStopError(err)) {
            const reason = err?.message || t('电源操作失败');
            const escalate = await openTurnOffConfirm({
              title: tf('无法正常关闭 {0}', session.vm.name || t('虚拟机')),
              paragraphs: [reason, t('是否强制关闭？这等于断电，虚拟机内未保存的数据将会丢失。')]
            });
            if (!escalate || !isCurrent()) return;
            session.activePowerAction = 'turnoff';
            render();
            try {
              const forcedHandled = await executeVmPowerAction(session.vm.id, 'turnoff');
              if (!isCurrent()) return;
              if (forcedHandled !== true) {
                session.vm.running = false;
                onVmPowerChanged?.(session.vm);
              }
            } catch (forceErr) {
              if (!isCurrent()) return;
              showToast(forceErr?.message || t('电源操作失败'));
              return;
            }
          } else {
            showToast(err?.message || t('电源操作失败'));
            return;
          }
        }
      }
      closeSessionSocket(session);
      session.vm.running = false;
      session.connState = 'stopped';
      session.inputCaptured = false;
      render();
    } finally {
      if (session.powerGeneration === gen) {
        session.busyPower = false;
        session.activePowerAction = null;
        if (sessions.has(session.id)) render();
      }
    }
  }

  function startActiveVm() {
    const session = activeSession();
    if (!session) return;
    if (session.vm.running && session.connState === 'disconnected') {
      void handlePowerAction(session, 'connect-only');
      return;
    }
    void handlePowerAction(session, 'start');
  }

  function openPowerFlyout(anchorEl, fromCapsule, e) {
    const session = activeSession();
    if (!session || !powerFlyout) return;
    const isSavePrimary = readDefaultPowerAction(session).toLowerCase() === 'save';
    const shutdownItem = powerFlyout.querySelector('[data-console-power="shutdown"]');
    const saveItem = powerFlyout.querySelector('[data-console-power="save"]');
    const restartItem = powerFlyout.querySelector('[data-console-power="restart"]');
    if (fromCapsule) {
      if (shutdownItem) shutdownItem.hidden = false;
      if (saveItem) saveItem.hidden = false;
      if (typeof powerFlyout.insertBefore === 'function' && restartItem && shutdownItem && saveItem) {
        if (isSavePrimary) {
          powerFlyout.insertBefore(shutdownItem, restartItem);
          powerFlyout.insertBefore(saveItem, restartItem);
        } else {
          powerFlyout.insertBefore(saveItem, restartItem);
          powerFlyout.insertBefore(shutdownItem, restartItem);
        }
      }
    } else {
      if (shutdownItem) shutdownItem.hidden = !isSavePrimary;
      if (saveItem) saveItem.hidden = isSavePrimary;
    }
    powerFlyout.querySelectorAll('[data-console-power]').forEach((item) => {
      const act = item.getAttribute('data-console-power');
      if (act) item.disabled = !canRunPower(session, act);
    });
    toggleFlyoutMenu(powerFlyout, e, anchorEl);
  }

  powerMainBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || powerMainBtn.disabled) return;
    closeAllFlyouts();
    if (!session.vm.running) {
      startActiveVm();
      return;
    }
    const isSavePrimary = readDefaultPowerAction(session).toLowerCase() === 'save';
    void handlePowerAction(session, isSavePrimary ? 'save' : 'shutdown');
  });

  powerDropBtn?.addEventListener('click', (e) => {
    if (powerDropBtn.disabled) return;
    openPowerFlyout(powerDropBtn, false, e);
  });

  powerFlyout?.querySelectorAll('[data-console-power]').forEach((item) => {
    item.addEventListener('click', () => {
      if (item.disabled) return;
      const act = item.getAttribute('data-console-power');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !act) return;
      void handlePowerAction(session, act);
    });
  });

  turnOffOkBtn?.addEventListener('click', () => closeTurnOffConfirm(true));
  turnOffCancelBtn?.addEventListener('click', () => closeTurnOffConfirm(false));

  const toggleFpsOverlay = () => {
    closeAllFlyouts();
    consoleState.showFps = !consoleState.showFps;
    render();
  };
  fpsBtn?.addEventListener('click', () => { if (!fpsBtn.disabled) toggleFpsOverlay(); });
  fsFpsBtn?.addEventListener('click', () => { if (!fsFpsBtn.disabled) toggleFpsOverlay(); });
  fsSwitcherBtn?.addEventListener('click', (e) => openSwitcherFlyout(fsSwitcherBtn, e));
  fsPowerBtn?.addEventListener('click', (e) => {
    const session = activeSession();
    if (!session || fsPowerBtn.disabled) return;
    if (!session.vm.running) {
      startActiveVm();
      return;
    }
    openPowerFlyout(fsPowerBtn, true, e);
  });
  fsResBtn?.addEventListener('click', (e) => {
    if (fsResBtn.disabled) return;
    openResFlyout(fsResBtn, e);
  });
  fsZoomBtn?.addEventListener('click', (e) => toggleFlyoutMenu(scaleFlyout, e, fsZoomBtn));
  fsMicBtn?.addEventListener('click', () => micBtn?.click());
  fsAudioBtn?.addEventListener('click', () => audioBtn?.click());
  fsShotBtn?.addEventListener('click', takeScreenshot);

  function closeFsCustomizeMenu() {
    if (!fsCustomizeMenu || fsCustomizeMenu.hidden) return;
    fsCustomizeMenu.hidden = true;
    scheduleFsHideTimer();
  }

  fsBar?.addEventListener('contextmenu', (e) => {
    if (!fsCustomizeMenu) return;
    e.preventDefault();
    e.stopPropagation();
    closeAllFlyouts();
    clearFsHideTimer();
    fsCustomizeMenu.innerHTML = FS_BAR_ITEMS.map((item) => {
      const on = Boolean(consoleState.fsItems[item.key]);
      return `<button type="button" class="console-flyout-item" data-fs-custom-key="${item.key}"><span class="fi" style="width:14px;font-size:11px;">${on ? '&#xE73E;' : ''}</span><span>${escapeHtml(item.label)}</span></button>`;
    }).join('');
    fsCustomizeMenu.querySelectorAll('[data-fs-custom-key]').forEach((btn) => {
      btn.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const key = btn.getAttribute('data-fs-custom-key');
        if (!key) return;
        consoleState.fsItems[key] = !consoleState.fsItems[key];
        try { localStorage.setItem('exhyperv.console.fsBarItems', JSON.stringify(consoleState.fsItems)); } catch {}
        closeFsCustomizeMenu();
        render();
      });
    });
    fsCustomizeMenu.hidden = false;
    const winRect = win.getBoundingClientRect();
    const mw = fsCustomizeMenu.offsetWidth || 164;
    const mh = fsCustomizeMenu.offsetHeight || 310;
    const viewW = window?.innerWidth || winRect.width || 1040;
    const viewH = window?.innerHeight || winRect.height || 680;
    const left = Math.max(4, Math.min(e.clientX, viewW - mw - 4));
    const top = Math.max(4, Math.min(e.clientY + 4, viewH - mh - 4));
    fsCustomizeMenu.style.left = `${Math.round(left)}px`;
    fsCustomizeMenu.style.top = `${Math.round(top)}px`;
  });
  document.addEventListener('click', () => {
    closeFsCustomizeMenu();
  });

  primaryActionBtn?.addEventListener('click', startActiveVm);

  function sendCad() {
    closeAllFlyouts();
    const session = activeSession();
    if (!session || !session.liveStreamActive) return;
    if (!isSessionDisplayReady(session)) {
      showToast(t('尚未收到画面'));
      return;
    }
    if (canTakeControl(session)) {
      requestImplicitTakeover(session, () => {
        if (!sendSocketJson(session, { type: 'keys', events: CTRL_ALT_DEL_SEQUENCE })) {
          showToast(t('虚拟机未接受输入'));
        }
      }, {
        onReject: () => showToast(t('虚拟机未接受输入'))
      });
      return;
    }
    sendSocketJson(session, { type: 'keys', events: CTRL_ALT_DEL_SEQUENCE });
  }
  cadBtn?.addEventListener('click', sendCad);
  fsCadBtn?.addEventListener('click', sendCad);

  function downloadScreenshotBlob(session, blob) {
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    const stamp = new Date().toISOString().replace(/[:.]/g, '-');
    link.href = url;
    link.download = `${session.vm.name || session.vm.id}-${stamp}.png`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
    showToast(t('已保存控制台截图'));
  }

  function takeScreenshot() {
    const session = activeSession();
    if (!session || session.connState !== 'connected') return;
    closeAllFlyouts();
    if (isSessionLive(session)) {
      if (!isSessionDisplayReady(session) || !liveCanvas || liveCanvas.width <= 0 || liveCanvas.height <= 0) {
        showToast(t('尚未收到画面'));
        return;
      }
      liveCanvas.toBlob((blob) => {
        if (!blob) {
          showToast(t('尚未收到画面'));
          return;
        }
        if (typeof ClipboardItem !== 'undefined' && typeof navigator?.clipboard?.write === 'function') {
          void navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })])
            .then(() => showToast(t('已复制到剪贴板')))
            .catch(() => downloadScreenshotBlob(session, blob));
          return;
        }
        downloadScreenshotBlob(session, blob);
      }, 'image/png');
      return;
    }
    showToast(t('已复制到剪贴板'));
  }
  shotBtn?.addEventListener('click', takeScreenshot);

  audioBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || audioBtn.disabled) return;
    closeAllFlyouts();
    session.muted = !session.muted;
    render();
  });

  micBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || micBtn.disabled) return;
    closeAllFlyouts();
    if (session.micEnabled || session.micStarting) {
      stopSessionMicrophone(session);
      render();
    } else {
      void startSessionMicrophone(session);
    }
  });

  // Automatic background host -> guest clipboard text sync (matching WinUI 3 ConsoleClipboardBridge)
  window?.addEventListener?.('focus', () => {
    const session = activeSession();
    if (!consoleState.isOpen || !canSendHostClipboard(session) || typeof navigator?.clipboard?.readText !== 'function') return;
    void navigator.clipboard.readText()
      .then((text) => {
        if (session === activeSession()) sendHostClipboardTextSilent(session, text);
      })
      .catch(() => {});
  });
  document.addEventListener('paste', (e) => {
    if (!consoleState.isOpen || isEditableKeyboardTarget(e.target)) return;
    const session = activeSession();
    if (!canSendHostClipboard(session)) return;
    const text = e.clipboardData?.getData?.('text/plain');
    if (text) sendHostClipboardTextSilent(session, text);
  });

  function setFullscreen(flag, { notifyHost = true } = {}) {
    const next = Boolean(flag);
    const changed = next !== consoleState.isFullscreen;
    consoleState.isFullscreen = next;
    consoleState.fsBarRevealed = next;
    closeAllFlyouts();
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
    clearFsHideTimer();
    render();
    if (next && !consoleState.fsPinned) {
      scheduleFsHideTimer();
    }
    if (changed && notifyHost && typeof onFullscreenChange === 'function') {
      onFullscreenChange(next);
    }
  }
  fullscreenBtn?.addEventListener('click', () => {
    if (fullscreenBtn.disabled) return;
    setFullscreen(true);
  });
  fsExitBtn?.addEventListener('click', () => setFullscreen(false));
  fsPinBtn?.addEventListener('click', () => {
    consoleState.fsPinned = !consoleState.fsPinned;
    if (consoleState.fsPinned) {
      consoleState.fsBarRevealed = true;
      clearFsHideTimer();
    } else {
      scheduleFsHideTimer();
    }
    render();
  });

  win.addEventListener('mousemove', (e) => {
    if (!consoleState.isFullscreen || consoleState.fsPinned || !fsBar) return;
    const rect = win.getBoundingClientRect();
    if (e.clientY - rect.top <= (fsBar.hidden ? 8 : 44)) {
      consoleState.fsBarRevealed = true;
      fsBar.hidden = false;
      clearFsHideTimer();
    } else if (!fsBar.hidden && !hasOpenFsOverlayMenu()) {
      scheduleFsHideTimer();
    }
  });

  function mapPointerCoords(session, clientX, clientY) {
    const el = liveCanvas && !liveCanvas.hidden ? liveCanvas : screenSurface;
    if (!el) return null;
    if (isSessionLive(session) && (!session.frameWidth || !session.frameHeight)) return null;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    const guestW = session.frameWidth || liveCanvas?.width || 1280;
    const guestH = session.frameHeight || liveCanvas?.height || 720;
    if (guestW <= 0 || guestH <= 0) return null;
    const scale = Math.min(rect.width / guestW, rect.height / guestH);
    const drawnW = guestW * scale;
    const drawnH = guestH * scale;
    const offsetX = rect.left + (rect.width - drawnW) / 2;
    const offsetY = rect.top + (rect.height - drawnH) / 2;
    const normX = Math.max(0, Math.min(1, (clientX - offsetX) / drawnW));
    const normY = Math.max(0, Math.min(1, (clientY - offsetY) / drawnH));
    return {
      x: Math.max(0, Math.min(guestW - 1, Math.round(normX * Math.max(1, guestW - 1)))),
      y: Math.max(0, Math.min(guestH - 1, Math.round(normY * Math.max(1, guestH - 1))))
    };
  }

  function mapPointerButton(buttonIdx) {
    if (buttonIdx === 0) return 'Left';
    if (buttonIdx === 2) return 'Right';
    if (buttonIdx === 1) return 'Middle';
    return 'None';
  }

  screenSurface?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || session.connState !== 'connected') return;
    if (isSessionLive(session) && !isSessionDisplayReady(session)) return;
    if (canTakeControl(session)) {
      requestImplicitTakeover(session, null, { captureInput: true });
      return;
    }
    if (session.control?.hasControl === false) return;
    session.inputCaptured = true;
    screenSurface.focus({ preventScroll: true });
    render();
  });

  screenSurface?.addEventListener('mousedown', (e) => {
    const session = activeSession();
    if (!session || session.connState !== 'connected') return;
    if (isSessionLive(session) && !isSessionDisplayReady(session)) return;
    clearPendingPointerMove();
    const button = mapPointerButton(e.button);
    if (canTakeControl(session)) {
      if (e.button === 2) e.preventDefault();
      screenSurface.focus({ preventScroll: true });
      const coords = isSessionDisplayReady(session) ? mapPointerCoords(session, e.clientX, e.clientY) : null;
      const pendingBtn = button !== 'None' && coords
        ? { downX: coords.x, downY: coords.y, button, stillDown: true, upX: coords.x, upY: coords.y }
        : null;
      if (pendingBtn) session._pendingTakeoverButton = pendingBtn;
      requestImplicitTakeover(session, () => {
        if (!pendingBtn) return;
        sendSocketJson(session, { type: 'pointer', x: pendingBtn.downX, y: pendingBtn.downY, button: pendingBtn.button, down: true, wheel: 0 });
        if (!pendingBtn.stillDown) {
          sendSocketJson(session, { type: 'pointer', x: pendingBtn.upX, y: pendingBtn.upY, button: pendingBtn.button, down: false, wheel: 0 });
        }
      }, { captureInput: true });
      return;
    }
    if (session.control?.hasControl === false) return;
    session.inputCaptured = true;
    screenSurface.focus({ preventScroll: true });
    if (button === 'None') return;
    if (isSessionDisplayReady(session)) {
      const coords = mapPointerCoords(session, e.clientX, e.clientY);
      if (coords) {
        sendSocketJson(session, {
          type: 'pointer',
          x: coords.x,
          y: coords.y,
          button,
          down: true,
          wheel: 0
        });
      }
      if (e.button === 2) e.preventDefault();
    }
  });

  screenSurface?.addEventListener('mouseup', (e) => {
    const session = activeSession();
    if (!isSessionDisplayReady(session)) return;
    clearPendingPointerMove();
    const button = mapPointerButton(e.button);
    if (button === 'None') return;
    const coords = mapPointerCoords(session, e.clientX, e.clientY);
    if (session._takeoverInFlight && session._pendingTakeoverButton && session._pendingTakeoverButton.button === button) {
      session._pendingTakeoverButton.stillDown = false;
      if (coords) {
        session._pendingTakeoverButton.upX = coords.x;
        session._pendingTakeoverButton.upY = coords.y;
      }
      return;
    }
    if (coords) {
      sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button,
        down: false,
        wheel: 0
      });
    }
  });

  screenSurface?.addEventListener('mousemove', (e) => {
    const session = activeSession();
    if (!isSessionDisplayReady(session) || !session.inputCaptured) return;
    pendingPointerMove = { session, clientX: e.clientX, clientY: e.clientY };
    if (!pointerMoveRafId) {
      pointerMoveRafId = typeof requestAnimationFrame === 'function'
        ? requestAnimationFrame(flushPendingPointerMove)
        : setTimeout(flushPendingPointerMove, 16);
    }
  });

  screenSurface?.addEventListener('contextmenu', (e) => {
    const session = activeSession();
    if (session?.liveStreamActive && session.connState === 'connected') {
      e.preventDefault();
    }
  });

  screenSurface?.addEventListener(
    'wheel',
    (e) => {
      const session = activeSession();
      if (!isSessionDisplayReady(session)) return;
      clearPendingPointerMove();
      e.preventDefault();
      if (e.deltaY === 0 || Math.abs(e.deltaX) > Math.abs(e.deltaY)) return;
      const coords = mapPointerCoords(session, e.clientX, e.clientY);
      if (!coords) return;
      const wheelDelta = Math.max(-120, Math.min(120, Math.round((e.deltaY < 0 ? 1 : -1) * 120)));
      if (canTakeControl(session)) {
        requestImplicitTakeover(session, () => {
          sendSocketJson(session, {
            type: 'pointer',
            x: coords.x,
            y: coords.y,
            button: 'None',
            down: false,
            wheel: wheelDelta
          });
        }, { captureInput: true });
        return;
      }
      sendSocketJson(session, {
        type: 'pointer',
        x: coords.x,
        y: coords.y,
        button: 'None',
        down: false,
        wheel: wheelDelta
      });
    },
    { passive: false }
  );

  function isEditableKeyboardTarget(target) {
    return Boolean(
      target &&
      (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)
    );
  }

  document.addEventListener('keydown', (e) => {
    if (!consoleState.isOpen) return;
    if (isEditableKeyboardTarget(e.target)) {
      if (e.key === 'Escape') closeAllFlyouts();
      return;
    }
    const session = activeSession();
    if (e.key === 'Escape') {
      if (turnOffModal && !turnOffModal.hidden) {
        closeTurnOffConfirm(false);
        return;
      }
      if (hasOpenFsOverlayMenu()) {
        closeAllFlyouts();
        closeFsCustomizeMenu();
        return;
      }
      if (session && session.inputCaptured) {
        clearPendingPointerMove();
        if (session.liveStreamActive && session.connState === 'connected') {
          sendSocketJson(session, { type: 'releaseAllInputs' });
        }
        session.inputCaptured = false;
        render();
        return;
      }
      if (consoleState.isFullscreen) {
        setFullscreen(false);
        return;
      }
    }
    if (session && isSessionDisplayReady(session) && canTakeControl(session) && (session.inputCaptured || session._takeoverInFlight || e.target === screenSurface || document.activeElement === screenSurface)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        if (!e.repeat) {
          requestImplicitTakeover(session, () => sendSocketJson(session, { type: 'pause' }), { captureInput: true });
        }
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        const keyEntry = { scanCode: scan.scanCode, extended: scan.extended, stillDown: true };
        if (!session._pendingTakeoverKeys) session._pendingTakeoverKeys = [];
        session._pendingTakeoverKeys.push(keyEntry);
        requestImplicitTakeover(session, () => {
          sendSocketJson(session, { type: 'key', scanCode: keyEntry.scanCode, extended: keyEntry.extended, down: true });
          if (!keyEntry.stillDown) {
            sendSocketJson(session, { type: 'key', scanCode: keyEntry.scanCode, extended: keyEntry.extended, down: false });
          }
        }, { captureInput: true });
      }
      return;
    }
    if (session && session.inputCaptured && isSessionDisplayReady(session)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        if (!e.repeat) {
          sendSocketJson(session, { type: 'pause' });
        }
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        sendSocketJson(session, {
          type: 'key',
          scanCode: scan.scanCode,
          extended: scan.extended,
          down: true
        });
      }
    }
  });

  document.addEventListener('keyup', (e) => {
    if (!consoleState.isOpen || isEditableKeyboardTarget(e.target)) return;
    const session = activeSession();
    if (session && session._takeoverInFlight && Array.isArray(session._pendingTakeoverKeys) && session._pendingTakeoverKeys.length) {
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        for (const k of session._pendingTakeoverKeys) {
          if (k.scanCode === scan.scanCode && k.extended === scan.extended && k.stillDown) {
            k.stillDown = false;
          }
        }
      }
      return;
    }
    if (session && session.inputCaptured && isSessionDisplayReady(session)) {
      if (e.code === 'Pause') {
        e.preventDefault();
        return;
      }
      const scan = mapKeyEventToScanCode(e);
      if (scan) {
        e.preventDefault();
        sendSocketJson(session, {
          type: 'key',
          scanCode: scan.scanCode,
          extended: scan.extended,
          down: false
        });
      }
    }
  });

  window.addEventListener('blur', () => {
    const session = activeSession();
    if (!consoleState.isOpen || !session || !session.inputCaptured) return;
    clearPendingPointerMove();
    if (session.liveStreamActive && session.connState === 'connected') {
      sendSocketJson(session, { type: 'releaseAllInputs' });
    }
    session.inputCaptured = false;
    render();
  });

  win.addEventListener('click', (e) => {
    if (
      !e.target?.closest?.('.console-anchor') &&
      !e.target?.closest?.('.console-flyout') &&
      !e.target?.closest?.('#consoleFsSwitcherBtn, #consoleFsPowerBtn, #consoleFsResBtn, #consoleFsZoomBtn, #consoleFsModeBtn')
    ) {
      closeAllFlyouts();
    }
  });

  // Fallback window dragging (when opened outside WinOnWeb desktop)
  if (!isHostedInWinOnWeb) {
    let dragging = false;
    let dragStartX = 0;
    let dragStartY = 0;
    let startLeft = 0;
    let startTop = 0;

    titleBar?.addEventListener('mousedown', (e) => {
      if (
        e.target.closest('.caption-buttons') ||
        e.target.closest('.console-anchor') ||
        e.target.closest('.console-icon-btn') ||
        e.target.closest('.console-hdr-btn') ||
        e.target.closest('.console-split-group') ||
        win.classList.contains('is-maximized') ||
        consoleState.isFullscreen
      ) {
        return;
      }
      dragging = true;
      const rect = win.getBoundingClientRect();
      win.style.left = `${rect.left}px`;
      win.style.top = `${rect.top}px`;
      win.style.transform = 'none';
      dragStartX = e.clientX;
      dragStartY = e.clientY;
      startLeft = rect.left;
      startTop = rect.top;
    });

    window.addEventListener('mousemove', (e) => {
      if (!dragging) return;
      const nextLeft = Math.max(8, Math.min(window.innerWidth - 180, startLeft + (e.clientX - dragStartX)));
      const nextTop = Math.max(8, Math.min(window.innerHeight - 80, startTop + (e.clientY - dragStartY)));
      win.style.left = `${nextLeft}px`;
      win.style.top = `${nextTop}px`;
    });

    window.addEventListener('mouseup', () => {
      dragging = false;
    });
  }

  applyStaticI18n(win);
  onLanguageChange(() => {
    applyStaticI18n(win);
    if (consoleState.isOpen) render();
  });

  return {
    open,
    openTab,
    hasOpenVm: (id) => sessions.has(id),
    close,
    setFullscreen,
    getActiveEncoding: () => activeSession()?.activeEncoding || '',
    syncTheme,
    syncLanguage: () => {
      applyStaticI18n(win);
      if (consoleState.isOpen) render();
    },
    syncVmState: () => {
      if (consoleState.isOpen) render();
    }
  };
}
