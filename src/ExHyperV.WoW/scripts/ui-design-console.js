import { normalizeServerUrl } from './server-client.js';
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
  session.liveStreamActive = false;
  session.frameWidth = 0;
  session.frameHeight = 0;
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
  executeVmPowerAction,
  isHostedInWinOnWeb = false,
  onVmPowerChanged,
  onActiveVmChanged,
  onFocusExistingWindow,
  onOpenNewWindow,
  onDragSpacerRect,
  onRequestClose
}) {
  const win = document.getElementById('vmConsoleWindow');
  if (!win) return { open: () => {}, openTab: () => {}, syncTheme: () => {}, syncVmState: () => {} };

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

  const modeNames = { basic: '基本会话', enhanced: '增强会话', external: '极致会话' };
  const accessStatus = document.getElementById('consoleAccessStatus');
  const takeControl = document.getElementById('consoleTakeControl');
  const displayModes = document.getElementById('consoleDisplayModes');
  const watchOnly = document.getElementById('consoleWatchOnly');
  const remotePointer = document.getElementById('consoleRemotePointer');
  const fallbackEnhanced = document.getElementById('consoleFallbackEnhanced');
  const modeBtn = document.getElementById('consoleModeBtn');
  const modeLabel = document.getElementById('consoleModeLabel');
  const modeFlyout = document.getElementById('consoleModeFlyout');

  const qualityAnchor = document.getElementById('consoleQualityAnchor');
  const qualityBtn = document.getElementById('consoleQualityBtn');
  const qualityLabel = document.getElementById('consoleQualityLabel');
  const qualityFlyout = document.getElementById('consoleQualityFlyout');

  const cadBtn = document.getElementById('consoleCadBtn');
  const fpsBtn = document.getElementById('consoleFpsBtn');
  const fpsBadge = document.getElementById('consoleFpsBadge');
  const shotBtn = document.getElementById('consoleShotBtn');
  const audioBtn = document.getElementById('consoleAudioBtn');
  const audioIcon = document.getElementById('consoleAudioIcon');
  const micBtn = document.getElementById('consoleMicBtn');
  const micIcon = document.getElementById('consoleMicIcon');
  const clipAnchor = document.getElementById('consoleClipAnchor');
  const clipBtn = document.getElementById('consoleClipBtn');
  const clipFlyout = document.getElementById('consoleClipFlyout');
  const clipSendBtn = document.getElementById('consoleClipSendBtn');
  const clipCopyBtn = document.getElementById('consoleClipCopyBtn');
  const clipCopyLabel = document.getElementById('consoleClipCopyLabel');
  const clipInput = document.getElementById('consoleClipInput');
  const clipManualSendBtn = document.getElementById('consoleClipManualSendBtn');
  const fullscreenBtn = document.getElementById('consoleFullscreenBtn');
  const fullscreenIcon = document.getElementById('consoleFullscreenIcon');

  const fsBar = document.getElementById('consoleFsBar');
  const fsPinBtn = document.getElementById('consoleFsPinBtn');
  const fsSwitcherBtn = document.getElementById('consoleFsSwitcherBtn');
  const fsOsIcon = document.getElementById('consoleFsOsIcon');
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
  const turnOffOkBtn = document.getElementById('consoleTurnOffOkBtn');
  const turnOffCancelBtn = document.getElementById('consoleTurnOffCancelBtn');

  const viewport = document.getElementById('consoleViewport');
  const toastEl = document.getElementById('consoleToast');
  const toastIconEl = document.getElementById('consoleToastIcon');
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
    { key: 'vmName', label: '虚拟机名称', def: true },
    { key: 'power', label: '电源', def: false },
    { key: 'resolution', label: '分辨率', def: false },
    { key: 'zoom', label: '缩放', def: false },
    { key: 'mode', label: '会话模式', def: false },
    { key: 'audio', label: '音量', def: false },
    { key: 'mic', label: '麦克风', def: false },
    { key: 'sas', label: 'Ctrl+Alt+Del', def: true },
    { key: 'fps', label: 'FPS', def: false },
    { key: 'screenshot', label: '截屏', def: true }
  ];
  const loadFsBarItems = () => {
    const base = Object.fromEntries(FS_BAR_ITEMS.map((i) => [i.key, i.def]));
    try {
      const raw = localStorage.getItem('exhyperv.console.fsBarItems');
      if (raw) Object.assign(base, JSON.parse(raw));
    } catch {}
    return base;
  };
  const consoleState = {
    isOpen: false,
    isFullscreen: false,
    fsPinned: true,
    showFps: false,
    fsItems: loadFsBarItems(),
    activeVmId: null
  };
  let pendingTurnOffSession = null;

  let toastTimer = null;
  let fsHideTimer = null;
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
            showToast('视频硬解不可用，已自动切换至压缩流', 'warning');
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
      showToast('当前会话尚未就绪或未在宿主启用麦克风输入', 'warning');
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
      showToast('宿主麦克风已开启，等待虚拟机打开录音通道');
      return;
    }
    if (!navigator.mediaDevices?.getUserMedia) {
      session.micEnabled = false;
      render();
      showToast('当前浏览器环境不支持麦克风采集（需 localhost 或 HTTPS 上下文）', 'error');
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
        throw new Error('WebAudio 不可用');
      }
      const audioCtx = new AudioCtx();
      if (audioCtx.state === 'suspended') {
        await audioCtx.resume();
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
          showToast('麦克风设备已断开', 'warning');
        }
      });

      session._micStream = stream;
      session._micContext = audioCtx;
      session._micSource = source;
      session._micGain = silentGain;
      session.micStarting = false;
      render();
      showToast('麦克风输入已开启');
    } catch (err) {
      stopSessionMicrophone(session);
      render();
      showToast(err?.message ? `无法开启麦克风：${err.message}` : '无法开启麦克风', 'error');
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

  function getCurrentDpr() {
    const raw = typeof window !== 'undefined' ? Number(window.devicePixelRatio) : 1;
    return Number.isFinite(raw) && raw > 0 ? raw : 1;
  }

  function effectiveSessionScale(session, width) {
    if (!session || session.mode !== 'enhanced') return 100;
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
    const guestScale = session.mode === 'enhanced'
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
      session.mode !== 'enhanced' ||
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

  function showToast(text, severity = 'success') {
    if (!toastEl || !toastTextEl) return;
    const tone = severity === 'error' || severity === 'warning' ? severity : 'success';
    toastEl.classList.remove('is-success', 'is-warning', 'is-error');
    toastEl.classList.add(`is-${tone}`);
    if (toastIconEl) {
      if (tone === 'error') {
        toastIconEl.className = 'fi console-toast-icon';
        toastIconEl.textContent = '\uE711';
      } else if (tone === 'warning') {
        toastIconEl.className = 'fi fi-fluent console-toast-icon';
        toastIconEl.textContent = '\uF13C';
      } else {
        toastIconEl.className = 'fi console-toast-icon';
        toastIconEl.textContent = '\uE73E';
      }
    }
    toastTextEl.textContent = text;
    toastEl.hidden = false;
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      toastEl.hidden = true;
    }, tone === 'error' ? 3200 : 2000);
  }

  function formatResText(resKey) {
    if (!resKey || resKey === 'auto') return '自动';
    return String(resKey).replace('x', ' × ');
  }

  function formatHeaderResText(resKey) {
    if (!resKey || resKey === 'auto') return '自动';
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

  function closeAllFlyouts() {
    if (powerFlyout) powerFlyout.hidden = true;
    if (switcherFlyout) switcherFlyout.hidden = true;
    if (resFlyout) resFlyout.hidden = true;
    if (scaleFlyout) scaleFlyout.hidden = true;
    if (modeFlyout) modeFlyout.hidden = true;
    if (qualityFlyout) qualityFlyout.hidden = true;
    if (clipFlyout) clipFlyout.hidden = true;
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
      const guestScale = session.mode === 'enhanced'
        ? effectiveSessionScale(session, session.frameWidth || resolveTargetResolution(session).width)
        : 100;
      if (session._cursorAppliedKey !== `${dpr}:${guestScale}`) {
        refreshSessionCursorStyle(session, session.remoteShape);
      }
    }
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
        if (token !== session.connectToken || !consoleState.isOpen || !sessions.has(session.id)) return;
        const isGen1 = session.vm.generation === 1 || session.vm.gen === 1;
        const consoleOff = !isGen1 && (Boolean(session.adv.shielding) || session.adv.consoleSupport === false);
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
          throw new Error(targetMode === 'external' ? '宿主扩展不可达（EXT-001），请在宿主桌面端查看扩展状态' : '此连接无法授权仅观看会话');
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

        const ws = new WebSocket(wsUrl.toString());
        ws.binaryType = 'arraybuffer';
        session.ws = ws;

        function handleBinaryBuffer(buffer) {
          if (!buffer || token !== session.connectToken || session.ws !== ws) return;
          const packet = parseConsoleBinaryPacket(buffer, session.protocol);
          if (!packet) { ws.close(1002, '画面协议无效'); return; }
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
              const expectedCursorKey = `${getCurrentDpr()}:${session.mode === 'enhanced' ? effectiveSessionScale(session, session.frameWidth) : 100}`;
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
                session.liveError = msg.error || (msg.errorCode ? `连接中断（错误码 ${msg.errorCode}）` : '');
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
              if (!msg.hasControl) { stopSessionMicrophone(session); session.inputCaptured = false; }
              render();
            } else if (msg.type === 'transport') {
              session.extension = { ...session.extension, transportKind: msg.transportKind === 'GpuShared' ? 2 : 1, surfaceEpoch: msg.surfaceEpoch };
              render();
            } else if (msg.type === 'cursorState') {
              session.remotePosition = msg.state;
              render();
            } else if (msg.type === 'displayMode') {
              if (msg.result?.activeMode?.id) displayModes.value = msg.result.activeMode.id;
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
              if (msg.supportsResize !== false && session.resolution === 'auto' && session.mode === 'enhanced') {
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
              showToast(
                msg.errorCode ? `虚拟机未接受当前分辨率变更（${msg.errorCode}）` : '当前会话暂不支持动态调整分辨率',
                'warning'
              );
            } else if (msg.type === 'error') {
              const errMsg = msg.error || '控制台会话发生错误';
              showToast(errMsg, 'error');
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
            session.liveError = 'WebSocket 控制台通道连接失败，请检查服务端运行状态或网络可达性';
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
        session.liveError = err?.message || '无法获取控制台连接票据';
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
    const consoleOff = !isGen1 && (Boolean(adv.shielding) || adv.consoleSupport === false);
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

    const vmName = vm.name || '虚拟机';
    const osPath = vm.osIcon ? `/ui-design/os/${vm.osIcon}` : '/ui-design/os/Windows.svg';

    if (switcherOsIcon) switcherOsIcon.src = osPath;
    if (switcherName) switcherName.textContent = vmName;
    if (switcherBtn) switcherBtn.title = vmName;

    if (emptyOs) emptyOs.src = osPath;
    if (fsOsIcon) fsOsIcon.src = osPath;
    if (fsVmName) fsVmName.textContent = vmName;
    if (fsSwitcherBtn) fsSwitcherBtn.title = vmName;
    if (guestHostname) guestHostname.textContent = vmName.toUpperCase().replace(/[^A-Z0-9-]/g, '-');

    const external = session.mode === 'external';
    const isEnhanced = session.mode !== 'basic';
    const control = session.control;
    const path = session.extension?.transportKind;
    const labels = [control && !control.hasControl ? (control.canTake ? '其他连接控制中' : '仅观看') : '', path === 1 ? 'CPU 共享' : path === 2 ? 'GPU 共享' : ''].filter(Boolean);
    if (accessStatus) { accessStatus.textContent = labels.join(' / '); accessStatus.hidden = !labels.length; }
    if (watchOnly) {
      watchOnly.hidden = !isSessionLive(session);
      watchOnly.setAttribute('aria-pressed', String(Boolean(session.watchOnly)));
    }
    if (takeControl) takeControl.hidden = !control?.canTake || control.hasControl;
    if (fallbackEnhanced) fallbackEnhanced.hidden = !external || !session.liveError;
    if (displayModes) {
      const modes = session.capabilities?.modes || [];
      displayModes.hidden = !modes.length;
      displayModes.disabled = !control?.hasControl;
      if (displayModes.dataset.modes !== JSON.stringify(modes)) {
        displayModes.dataset.modes = JSON.stringify(modes);
        displayModes.replaceChildren(...modes.map(m => new Option(m.width + ' × ' + m.height, m.id)));
      }
    }
    if (remotePointer) {
      const pos = session.remotePosition, shape = session.remoteShape;
      remotePointer.hidden = !(session.liveStreamActive && pos?.visible && !pos.composited && pos.coordinateSpace === 'DesktopPixels' && shape?.png && session.frameWidth);
      if (!remotePointer.hidden) {
        const guestScale = session.mode === 'enhanced' ? effectiveSessionScale(session, session.frameWidth) : 100;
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
    const canChangeRes =
      isRunning && !external && control?.hasControl !== false &&
      isEnhanced &&
      !isGen1 &&
      !(showLiveCanvas && session.capabilities && session.capabilities.supportsResize === false);
    const enhancedScaleVal = session.desktopScale >= 100 ? `${session.desktopScale}%` : 'fit';
    const zoomVal = isEnhanced
      ? enhancedScaleVal
      : (session.scaleMode === 'actual' ? '100%' : (session.scaleMode || 'fit'));
    const isMuted = Boolean(session.muted);

    const primaryPowerAction = String(getDefaultPowerAction?.() || session.vm.defaultPowerAction || 'Shutdown');
    const isSavePrimary = primaryPowerAction.toLowerCase() === 'save';

    if (powerSplit) powerSplit.hidden = false;
    if (powerMainBtn) {
      powerMainBtn.title = !isRunning ? '启动' : (isSavePrimary ? '保存状态' : '关机');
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
      fsPowerBtn.title = !isRunning ? '启动' : '电源';
      if (fsPowerIcon) {
        fsPowerIcon.className = !isRunning ? 'fi fi-fluent-filled' : 'fi fi-fluent';
        fsPowerIcon.innerHTML = !isRunning ? '&#xF610;' : (isSavePrimary ? '&#xF680;' : '&#xF60F;');
      }
    }
    if (powerDropBtn) {
      powerDropBtn.disabled = !isRunning;
      powerDropBtn.title = isRunning ? '更多电源操作' : '虚拟机未运行时无其他电源操作';
    }
    if (!isRunning && powerFlyout) powerFlyout.hidden = true;
    const powerShutdownItem = powerFlyout?.querySelector('[data-console-power="shutdown"]');
    const powerSaveItem = powerFlyout?.querySelector('[data-console-power="save"]');
    if (powerShutdownItem) powerShutdownItem.hidden = !isSavePrimary;
    if (powerSaveItem) powerSaveItem.hidden = isSavePrimary;

    if (resAnchor) resAnchor.hidden = false;
    if (resBtn) {
      resBtn.disabled = !canChangeRes;
      resBtn.title = session.mode !== 'basic' || !connected ? '调整分辨率' : '当前画面分辨率（基本会话不支持调整分辨率）';
    }
    const displayedRes = showLiveCanvas && session.frameWidth > 0 && session.frameHeight > 0
      ? `${session.frameWidth}x${session.frameHeight}`
      : (isEnhanced && !isGen1 ? session.resolution : (connected ? '1024x768' : ''));
    const hasHeaderRes = Boolean(displayedRes);
    const headerResText = hasHeaderRes ? formatHeaderResText(displayedRes) : '';
    if (resLabel) {
      resLabel.textContent = headerResText;
      resLabel.hidden = !hasHeaderRes;
    }
    if (fsResBtn) {
      fsResBtn.disabled = !canChangeRes;
      fsResBtn.title = resBtn?.title || '分辨率';
    }
    if (fsResLabel) {
      fsResLabel.textContent = headerResText || '自动';
      fsResLabel.hidden = !hasHeaderRes;
    }
    resFlyout?.querySelectorAll('[data-console-res]').forEach((item) => {
      item.classList.toggle('is-selected', item.getAttribute('data-console-res') === session.resolution);
    });

    if (scaleBtn) scaleBtn.title = isEnhanced ? '调整增强会话桌面缩放' : '画面缩放';
    const zoomText = zoomVal === 'physical' ? '1:1' : (zoomVal === 'fit' || zoomVal === 'auto') ? '自动' : zoomVal;
    if (scaleLabel) scaleLabel.textContent = zoomText;
    if (fsZoomBtn) fsZoomBtn.title = scaleBtn?.title || '画面缩放';
    if (fsZoomLabel) fsZoomLabel.textContent = zoomText;
    scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
      const z = item.getAttribute('data-console-zoom');
      const scope = item.getAttribute('data-console-zoom-scope');
      if (z === 'physical' && !isSessionLive(session)) item.hidden = true;
      else if (scope === 'enhanced') item.hidden = !isEnhanced;
      else if (scope === 'basic') item.hidden = isEnhanced;
      item.classList.toggle('is-selected', z === zoomVal || (z === 'fit' && zoomVal === 'auto'));
    });

    if (qualityAnchor) qualityAnchor.hidden = !isSessionLive(session);
    if (qualityBtn) {
      qualityBtn.disabled = !isRunning || consoleOff;
      const encNames = { bgra: '无损 BGRA', h264: session.h264Hardware ? 'H.264 硬解' : 'H.264', deflate: 'Deflate 压缩', png: 'PNG 兼容' };
      const curName = encNames[session.activeEncoding] || '自动';
      qualityBtn.title = `画面编码：${session.encodingPref === 'auto' ? `自动协商（当前 ${curName}）` : curName}`;
    }
    if (qualityLabel) {
      const shortNames = { auto: '自动', bgra: '无损', h264: 'H.264', deflate: '压缩', png: 'PNG' };
      qualityLabel.textContent = shortNames[session.encodingPref || 'auto'] || '自动';
    }
    qualityFlyout?.querySelectorAll('[data-console-quality]').forEach((item) => {
      const q = item.getAttribute('data-console-quality');
      item.classList.toggle('is-selected', q === (session.encodingPref || 'auto'));
      if (q === 'h264') {
        const serverSupportsH264 = !session.capabilities || !Array.isArray(session.capabilities.supportedEncodings) || session.capabilities.supportedEncodings.includes('h264');
        item.disabled = !webCodecsH264Supported || !serverSupportsH264;
      }
    });

    if (modeBtn) {
      modeBtn.disabled = !isRunning || consoleOff;
      modeBtn.title = `切换会话模式 / ${modeNames[session.mode]}`;
    }
    if (modeLabel) modeLabel.textContent = modeNames[session.mode];
    const showExtEntry = showExtensionEntriesEnabled();
    modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
      const m = item.getAttribute('data-console-session');
      item.classList.toggle('is-selected', m === session.mode);
      if (m === 'enhanced') item.disabled = !isRunning || consoleOff || isGen1;
      if (m === 'external') item.hidden = !showExtEntry && !external;
    });
    if (fsModeBtn) {
      fsModeBtn.classList.toggle('is-active', isEnhanced);
      fsModeBtn.disabled = !isRunning || consoleOff;
      fsModeBtn.title = `切换会话模式 / ${modeNames[session.mode]}`;
    }
    if (fsModeLabel) fsModeLabel.textContent = modeNames[session.mode];

    if (cadBtn) {
      cadBtn.hidden = false;
      cadBtn.disabled = !connected || !hasLiveFrame || control?.hasControl === false;
    }
    if (fsCadBtn) {
      fsCadBtn.disabled = !connected || !hasLiveFrame || control?.hasControl === false;
    }
    if (fpsBtn) fpsBtn.classList.toggle('is-active', consoleState.showFps);
    if (fsFpsBtn) fsFpsBtn.classList.toggle('is-active', consoleState.showFps);
    if (fpsBadge) {
      fpsBadge.hidden = !consoleState.showFps || !connected || waitingFirstFrame;
      if (!fpsBadge.hidden) {
        const curFps = Number(session.currentFps);
        fpsBadge.textContent = Number.isFinite(curFps) && curFps > 0 ? `${Math.round(curFps)} FPS` : (isSessionLive(session) ? '-- FPS' : '60 FPS');
      }
    }
    if (shotBtn) shotBtn.disabled = !connected || !hasLiveFrame;
    if (fsShotBtn) fsShotBtn.disabled = !connected || !hasLiveFrame;

    const features = resolveSessionConsoleFeatures(session);
    const caps = session.capabilities;
    const audioOutBlocked = !connected || !isEnhanced || !features.audioOutput;
    const audioTip = !connected || !isEnhanced || (external && !features.audioOutput)
      ? '当前会话无法播放虚拟机声音'
      : !features.audioOutput
        ? '已在“高级 / 控制台”中关闭该虚拟机的声音输出'
        : isMuted
          ? '开启虚拟机音频'
          : '静音虚拟机音频';
    if (fsAudioBtn) {
      fsAudioBtn.disabled = audioOutBlocked;
      fsAudioBtn.classList.toggle('is-active', !audioOutBlocked && !isMuted);
      fsAudioBtn.title = audioTip;
    }
    if (fsAudioIcon) fsAudioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';
    if (audioBtn) {
      audioBtn.disabled = audioOutBlocked;
      audioBtn.classList.toggle('is-checked', !audioOutBlocked && !isMuted);
      audioBtn.title = audioTip;
    }
    if (audioIcon) audioIcon.innerHTML = isMuted ? '&#xEB4B;' : '&#xEB43;';

    const micReady = connected && canControlMicrophone(session) && isEnhanced && features.audioInput;
    const micActive = Boolean(session.micEnabled);
    const micTip = !connected || !isEnhanced || (external && !features.audioInput)
      ? '当前会话无法使用宿主机麦克风'
      : !features.audioInput
        ? '已在“高级 / 控制台”中关闭该虚拟机的麦克风输入'
        : micActive
          ? '关闭麦克风输入'
          : '开启麦克风输入';
    if (micBtn) {
      micBtn.hidden = false;
      micBtn.disabled = !micReady;
      micBtn.classList.toggle('is-recording', micReady && micActive);
      micBtn.title = micTip;
    }
    if (micIcon) micIcon.innerHTML = micActive ? '&#xE720;' : '&#xF781;';
    if (fsMicBtn) {
      fsMicBtn.disabled = !micReady;
      fsMicBtn.classList.toggle('is-active', micReady && micActive);
      fsMicBtn.title = micTip;
    }
    if (fsMicIcon) fsMicIcon.innerHTML = micActive ? '&#xE720;' : '&#xF781;';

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

    const clipReady = connected && isEnhanced && features.clipboard && (!caps || caps.clipboardAvailable !== false);
    const guestClipText = typeof session.lastGuestClipboardText === 'string' ? session.lastGuestClipboardText : '';
    if (clipAnchor) clipAnchor.hidden = !isEnhanced || !isSessionLive(session);
    if (clipBtn) {
      clipBtn.disabled = !clipReady;
      clipBtn.title = !isEnhanced
        ? '仅增强会话支持剪贴板同步'
        : !features.clipboard
          ? '已在“高级 -> 控制台”关闭剪贴板共享'
          : !clipReady
            ? '等待连接或来宾剪贴板通道就绪'
            : '剪贴板文本同步（点击发送或复制）';
    }
    if (!clipReady && clipFlyout && !clipFlyout.hidden) {
      clipFlyout.hidden = true;
    }
    if (clipSendBtn) clipSendBtn.disabled = !clipReady || control?.hasControl === false;
    if (clipManualSendBtn) clipManualSendBtn.disabled = !clipReady || control?.hasControl === false;
    if (clipCopyBtn) clipCopyBtn.disabled = !clipReady || !guestClipText;
    if (clipCopyLabel) {
      if (guestClipText) {
        const preview = guestClipText.replace(/\s+/g, ' ').trim().slice(0, 18);
        clipCopyLabel.textContent = `复制来宾文本（${preview}${guestClipText.length > 18 ? '…' : ''}）`;
      } else {
        clipCopyLabel.textContent = '复制来自虚拟机的文本';
      }
    }

    if (fullscreenIcon) fullscreenIcon.innerHTML = consoleState.isFullscreen ? '&#xE688;' : '&#xE685;';
    if (fullscreenBtn) fullscreenBtn.title = consoleState.isFullscreen ? '退出全屏' : '全屏显示';

    const displayRes = isEnhanced ? formatResText(session.resolution) : '1024 × 768';
    if (guestResLabel) guestResLabel.textContent = displayRes;
    if (guestSessionTag) guestSessionTag.textContent = modeNames[session.mode];

    const useViewportZoom = !isEnhanced && zoomVal !== 'fit';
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
          emptyTitle.textContent = '正在连接…';
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = true;
        } else if (session.connState === 'disabled') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = '控制台已被禁用';
          emptyDesc.hidden = false;
          emptyDesc.textContent = '可在虚拟机高级设置中重新开启';
          primaryActionBtn.hidden = true;
        } else if (session.connState === 'disconnected') {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = '连接已断开';
          emptyDesc.hidden = !session.liveError;
          emptyDesc.textContent = session.liveError || '';
          primaryActionBtn.hidden = false;
          primaryActionBtn.textContent = '重新连接';
        } else {
          emptySpinner.hidden = true;
          emptyOs.hidden = false;
          emptyTitle.textContent = '虚拟机未运行';
          emptyDesc.hidden = true;
          emptyDesc.textContent = '';
          primaryActionBtn.hidden = false;
          primaryActionBtn.textContent = '启动并连接';
        }
        if (emptyActions) emptyActions.hidden = primaryActionBtn.hidden;
      }
    }

    win.classList.toggle('is-fullscreen', consoleState.isFullscreen);
    if (fsBar) fsBar.hidden = !consoleState.isFullscreen;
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
    win.hidden = false;

    const vmData = vmPayload || getVm?.() || { id: 'vm-1', name: 'Windows 11', running: true, osIcon: 'Windows.svg', generation: 2 };
    const advData = advPayload || getAdvSettings?.() || { consoleSupport: true, shielding: false };
    const id = vmData.id || `vm-${Date.now()}`;
    const wasDifferentTab = consoleState.activeVmId !== null && consoleState.activeVmId !== id;
    sessions.forEach((s) => {
      if (s.id !== id) {
        stopSessionMicrophone(s);
        if (s.ws || s.connectTimer || s.liveStreamActive) {
          closeSessionSocket(s);
          s.control = null;
          if (s.connState === 'connecting' || (s.liveMode && s.connState === 'connected')) {
            s.connState = s.vm.running ? 'disconnected' : 'stopped';
          }
        }
      }
    });
    if (wasDifferentTab) {
      renderer?.reset();
    }

    let session = sessions.get(id);
    if (session) {
      const wasRunning = Boolean(session.vm.running);
      const wasLive = Boolean(session.liveMode);
      session.vm = { ...session.vm, ...vmData };
      session.adv = { ...session.adv, ...advData };
      if (vmData.serverMode === 'demo' && wasLive) {
        session.liveMode = false;
        closeSessionSocket(session);
      } else if (vmData.serverMode === 'live') {
        session.liveMode = true;
      }
      consoleState.activeVmId = id;
      onActiveVmChanged?.(id);
      const isGen1Tab = session.vm.generation === 1 || session.vm.gen === 1;
      const consoleOffTab = !isGen1Tab && (Boolean(session.adv.shielding) || session.adv.consoleSupport === false);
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
      mode: vmData.mode || 'enhanced',
      connState: 'stopped',
      scaleMode: vmData.scaleMode || 'fit',
      desktopScale: Number(vmData.desktopScale) >= 100 ? Math.min(500, Math.trunc(Number(vmData.desktopScale))) : 0,
      resolution: vmData.resolution || 'auto',
      muted: Boolean(vmData.muted),
      inputCaptured: false,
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
      cursorStyle: 'default',
      cursorReceived: false,
      cursorToken: 0,
      _cursorAppliedKey: '',
      _lastSentDesktopScale: 0,
      _autoResizeTimer: null,
      micEnabled: false,
      micStarting: false,
      lastGuestClipboardText: ''
    };
    sessions.set(id, session);
    consoleState.activeVmId = id;
    onActiveVmChanged?.(id);

    const isGen1 = session.vm.generation === 1 || session.vm.gen === 1;
    const consoleOff = !isGen1 && (Boolean(session.adv.shielding) || session.adv.consoleSupport === false);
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

  function close() {
    closeAllFlyouts();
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
    consoleState.isFullscreen = false;
    win.classList.remove('is-maximized', 'is-fullscreen');
    if (isHostedInWinOnWeb && typeof onRequestClose === 'function') {
      onRequestClose();
      return;
    }
    win.hidden = true;
  }

  // Left-top VM Switcher menu (switch in-place or pop out a separate window)
  switcherBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    const next = switcherFlyout ? switcherFlyout.hidden : false;
    closeAllFlyouts();
    if (!switcherFlyout || !switcherList) return;
    if (!next) {
      switcherFlyout.hidden = true;
      return;
    }
    const allVms = [...(getAllVms ? getAllVms() : [])].sort((a, b) =>
      String(a?.name || '').localeCompare(String(b?.name || ''), undefined, { sensitivity: 'base' })
    );
    const openVmIds = getOpenVmIds ? getOpenVmIds() : new Set();
    switcherList.innerHTML = allVms.length
      ? allVms
          .map((item) => {
            const isActive = item.id === consoleState.activeVmId;
            const isOpenElsewhere = !isActive && openVmIds.has(item.id);
            const cached = sessions.get(item.id);
            const running = cached ? cached.vm.running : item.running;
            const osPath = item.osIcon ? `/ui-design/os/${escapeHtml(item.osIcon)}` : '/ui-design/os/Windows.svg';
            const statusText = isActive ? '当前' : isOpenElsewhere ? '已打开' : running ? '运行中' : '已关机';
            const popBtnHtml = !isActive && !isOpenElsewhere
              ? `<button type="button" class="console-switcher-pop" data-pop-vm-id="${escapeHtml(item.id)}" title="在新窗口打开">
                   <span class="fi">&#xE8A7;</span>
                 </button>`
              : '';
            return `
              <div class="console-switcher-row">
                <button type="button" class="console-switcher-item ${isActive ? 'is-selected' : ''}" data-switch-vm-id="${escapeHtml(item.id)}" data-open-elsewhere="${isOpenElsewhere ? 'true' : 'false'}" title="${escapeHtml(item.name)}">
                  <img class="console-os-icon" src="${osPath}" alt="" draggable="false" />
                  <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(item.name)}</span>
                  <span style="font-size:11px;opacity:0.6;">${statusText}</span>
                </button>
                ${popBtnHtml}
              </div>
            `;
          })
          .join('')
      : '<div style="padding:8px 10px;font-size:12px;opacity:0.65;">暂无其他可用虚拟机</div>';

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
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const vid = btn.getAttribute('data-pop-vm-id');
        const target = allVms.find((v) => v.id === vid);
        closeAllFlyouts();
        if (!target) return;
        if (typeof onOpenNewWindow === 'function') {
          const cached = sessions.get(target.id);
          onOpenNewWindow(cached ? buildSessionPayload(cached) : { ...target, accentHex: getAccentHex?.() || '#4CC2FF' });
        } else {
          showToast('请在 WinOnWeb 桌面模式中打开独立窗口', 'warning');
        }
      });
    });

    switcherFlyout.hidden = false;
  });

  closeBtn?.addEventListener('click', close);
  minBtn?.addEventListener('click', close);
  maxBtn?.addEventListener('click', () => {
    if (consoleState.isFullscreen || isHostedInWinOnWeb) return;
    const isMax = win.classList.toggle('is-maximized');
    if (maxIcon) maxIcon.innerHTML = isMax ? '&#xE923;' : '&#xE922;';
  });

  function toggleFlyoutMenu(flyout, e) {
    e?.stopPropagation();
    const open = flyout ? flyout.hidden : false;
    closeAllFlyouts();
    if (flyout) flyout.hidden = !open;
  }

  resBtn?.addEventListener('click', (e) => {
    if (resBtn.disabled) return;
    toggleFlyoutMenu(resFlyout, e);
  });
  resFlyout?.querySelectorAll('[data-console-res]').forEach((item) => {
    item.addEventListener('click', () => {
      const nextRes = item.getAttribute('data-console-res');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !nextRes) return;
      session.resolution = nextRes;
      clearAutoGuestResizeTimer(session);
      if (session.liveStreamActive) {
        const { width, height } = resolveTargetResolution(session);
        const scale = effectiveSessionScale(session, width);
        session._lastSentDesktopScale = scale;
        sendSocketJson(session, { type: 'resize', width, height, desktopScale: scale });
      }
      render();
      showToast(nextRes === 'auto' ? '已开启自动分辨率（1:1 HiDPI 跟随窗口）' : `已切换分辨率为 ${formatResText(nextRes)}`);
    });
  });

  scaleBtn?.addEventListener('click', (e) => toggleFlyoutMenu(scaleFlyout, e));
  scaleFlyout?.querySelectorAll('[data-console-zoom]').forEach((item) => {
    item.addEventListener('click', () => {
      const nextZoom = item.getAttribute('data-console-zoom');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !nextZoom) return;
      if (session.mode === 'enhanced') {
        session.desktopScale = nextZoom === 'fit' ? 0 : (Number.parseInt(nextZoom, 10) || 100);
        if (session.liveStreamActive) {
          const { width, height } = session.frameWidth > 0 && session.frameHeight > 0
            ? { width: session.frameWidth, height: session.frameHeight }
            : resolveTargetResolution(session);
          const scale = effectiveSessionScale(session, width);
          session._lastSentDesktopScale = scale;
          sendSocketJson(session, {
            type: 'resize',
            width,
            height,
            desktopScale: scale
          });
        }
        render();
        return;
      }
      session.scaleMode = nextZoom;
      render();
    });
  });

  function applySessionMode(nextMode) {
    const session = activeSession();
    if (!session || session.mode === nextMode) return;
    closeAllFlyouts();
    if (session.vm.running) {
      startSessionConnecting(session, nextMode);
      showToast('正在切换到' + modeNames[nextMode]);
    } else {
      session.mode = nextMode;
      render();
    }
  }

  takeControl?.addEventListener('click', () => sendSocketJson(activeSession(), { type: 'takeControl' }));
  displayModes?.addEventListener('change', () => sendSocketJson(activeSession(), { type: 'setMode', id: displayModes.value }));
  fallbackEnhanced?.addEventListener('click', () => {
    const session = activeSession();
    if (session) session.ceiling = session.rights ?? null;
    applySessionMode('enhanced');
  });
  document.getElementById('consoleWatchOnly')?.addEventListener('click', () => {
    const session = activeSession();
    if (!session) return;
    closeAllFlyouts();
    session.watchOnly = !session.watchOnly;
    startSessionConnecting(session, session.mode);
  });
  modeBtn?.addEventListener('click', (e) => {
    if (modeBtn.disabled) return;
    toggleFlyoutMenu(modeFlyout, e);
  });
  modeFlyout?.querySelectorAll('[data-console-session]').forEach((item) => {
    item.addEventListener('click', () => {
      const targetMode = item.getAttribute('data-console-session');
      closeAllFlyouts();
      if (targetMode) { const session = activeSession(); if (session) session.ceiling = null; applySessionMode(targetMode); }
    });
  });
  fsModeBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || fsModeBtn.disabled) return;
    const allowExternal = showExtensionEntriesEnabled() || session.mode === 'external';
    const next = allowExternal
      ? { basic: 'enhanced', enhanced: 'external', external: 'basic' }
      : { basic: 'enhanced', enhanced: 'basic', external: 'basic' };
    applySessionMode(next[session.mode]);
  });

  qualityBtn?.addEventListener('click', (e) => {
    if (qualityBtn.disabled) return;
    toggleFlyoutMenu(qualityFlyout, e);
  });
  qualityFlyout?.querySelectorAll('[data-console-quality]').forEach((item) => {
    item.addEventListener('click', () => {
      const pref = item.getAttribute('data-console-quality');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !pref) return;
      session.encodingPref = pref;
      session.h264RuntimeFailed = false;
      if (session.ws && session.ws.readyState === WebSocket.OPEN) {
        const hasModernCaps = Array.isArray(session.capabilities?.supportedEncodings);
        const target = selectNegotiatedConsoleEncoding({
          serverUrl: session.serverUrl,
          preference: pref,
          capabilities: session.capabilities,
          hasWebCodecs: webCodecsH264Supported,
          hasDecompressionStream: typeof DecompressionStream !== 'undefined'
        });
        if (hasModernCaps) {
          if (session.capabilities.supportedEncodings.includes(target)) {
            if (target !== session.activeEncoding && sendSocketJson(session, { type: 'setEncoding', encoding: target })) {
              session.activeEncoding = target;
            }
          } else {
            showToast('宿主机服务端不支持所选编码，保持当前传输格式', 'warning');
          }
        } else if (target !== session.activeEncoding) {
          startSessionConnecting(session, session.mode);
        }
      }
      render();
    });
  });

  async function handlePowerAction(session, act) {
    if (!session || !act) return;
    if (act === 'connect-only') {
      startSessionConnecting(session, session.mode);
      return;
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
          session.connState = 'stopped';
          session.liveError = err?.message || '启动虚拟机失败';
          render();
          showToast(session.liveError, 'error');
          return;
        }
      }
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
      showToast('正在重启虚拟机');
      if (typeof executeVmPowerAction === 'function') {
        try {
          await executeVmPowerAction(session.vm.id, 'restart');
        } catch (err) {
          session.connState = session.vm.running ? 'disconnected' : 'stopped';
          session.liveError = err?.message || '重启虚拟机失败';
          render();
          showToast(session.liveError, 'error');
          return;
        }
      }
      startSessionConnecting(session, session.mode);
      return;
    }

    const toastMap = {
      shutdown: '已发送关机指令',
      save: '正在保存虚拟机状态',
      pause: '已暂停虚拟机',
      turnoff: '已关闭虚拟机电源'
    };
    closeSessionSocket(session);
    showToast(toastMap[act] || '正在执行电源操作');
    if (typeof executeVmPowerAction === 'function') {
      try {
        const handled = await executeVmPowerAction(session.vm.id, act);
        if (handled !== true) {
          session.vm.running = false;
          onVmPowerChanged?.(session.vm);
        }
      } catch (err) {
        showToast(err?.message || '电源操作失败', 'error');
        return;
      }
    }
    session.vm.running = false;
    session.connState = 'stopped';
    session.inputCaptured = false;
    render();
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

  powerMainBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session) return;
    closeAllFlyouts();
    if (!session.vm.running) {
      startActiveVm();
      return;
    }
    const isSavePrimary = String(getDefaultPowerAction?.() || session?.vm?.defaultPowerAction || 'Shutdown').toLowerCase() === 'save';
    void handlePowerAction(session, isSavePrimary ? 'save' : 'shutdown');
  });

  powerDropBtn?.addEventListener('click', (e) => {
    if (powerDropBtn.disabled) return;
    toggleFlyoutMenu(powerFlyout, e);
  });

  powerFlyout?.querySelectorAll('[data-console-power]').forEach((item) => {
    item.addEventListener('click', () => {
      const act = item.getAttribute('data-console-power');
      closeAllFlyouts();
      const session = activeSession();
      if (!session || !act) return;
      if (act === 'turnoff' && turnOffModal) {
        pendingTurnOffSession = session;
        turnOffModal.hidden = false;
        return;
      }
      void handlePowerAction(session, act);
    });
  });

  turnOffOkBtn?.addEventListener('click', () => {
    const target = pendingTurnOffSession;
    pendingTurnOffSession = null;
    if (turnOffModal) turnOffModal.hidden = true;
    if (target) void handlePowerAction(target, 'turnoff');
  });
  turnOffCancelBtn?.addEventListener('click', () => {
    pendingTurnOffSession = null;
    if (turnOffModal) turnOffModal.hidden = true;
  });

  const toggleFpsOverlay = () => {
    closeAllFlyouts();
    consoleState.showFps = !consoleState.showFps;
    render();
  };
  fpsBtn?.addEventListener('click', toggleFpsOverlay);
  fsFpsBtn?.addEventListener('click', toggleFpsOverlay);
  fsSwitcherBtn?.addEventListener('click', (e) => switcherBtn?.click(e));
  fsPowerBtn?.addEventListener('click', (e) => {
    const session = activeSession();
    if (!session) return;
    if (!session.vm.running) {
      startActiveVm();
      return;
    }
    toggleFlyoutMenu(powerFlyout, e);
  });
  fsResBtn?.addEventListener('click', (e) => {
    if (fsResBtn.disabled) return;
    toggleFlyoutMenu(resFlyout, e);
  });
  fsZoomBtn?.addEventListener('click', (e) => toggleFlyoutMenu(scaleFlyout, e));
  fsMicBtn?.addEventListener('click', () => micBtn?.click());
  fsAudioBtn?.addEventListener('click', () => audioBtn?.click());
  fsShotBtn?.addEventListener('click', takeScreenshot);

  fsBar?.addEventListener('contextmenu', (e) => {
    if (!fsCustomizeMenu) return;
    e.preventDefault();
    e.stopPropagation();
    closeAllFlyouts();
    fsCustomizeMenu.innerHTML = FS_BAR_ITEMS.map((item) => {
      const on = Boolean(consoleState.fsItems[item.key]);
      return `<button type="button" class="console-flyout-item ${on ? 'is-selected' : ''}" data-fs-custom-key="${item.key}"><span class="fi" style="width:14px;font-size:11px;">${on ? '&#xE73E;' : ''}</span><span>${item.label}</span></button>`;
    }).join('');
    fsCustomizeMenu.querySelectorAll('[data-fs-custom-key]').forEach((btn) => {
      btn.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const key = btn.getAttribute('data-fs-custom-key');
        if (!key) return;
        consoleState.fsItems[key] = !consoleState.fsItems[key];
        try { localStorage.setItem('exhyperv.console.fsBarItems', JSON.stringify(consoleState.fsItems)); } catch {}
        fsCustomizeMenu.hidden = true;
        render();
      });
    });
    fsCustomizeMenu.style.left = `${Math.min(e.clientX, window.innerWidth - 180)}px`;
    fsCustomizeMenu.style.top = `${Math.min(e.clientY + 4, window.innerHeight - 320)}px`;
    fsCustomizeMenu.hidden = false;
  });
  document.addEventListener('click', () => {
    if (fsCustomizeMenu) fsCustomizeMenu.hidden = true;
  });

  primaryActionBtn?.addEventListener('click', startActiveVm);

  function sendCad() {
    closeAllFlyouts();
    const session = activeSession();
    if (session?.liveStreamActive) {
      if (!isSessionDisplayReady(session)) {
        showToast('正在等待虚拟机显示画面就绪，请稍后再试', 'warning');
        return;
      }
      sendSocketJson(session, { type: 'keys', events: CTRL_ALT_DEL_SEQUENCE });
    }
    showToast('已发送 Ctrl + Alt + Del');
  }
  cadBtn?.addEventListener('click', sendCad);
  fsCadBtn?.addEventListener('click', sendCad);

  function takeScreenshot() {
    const session = activeSession();
    if (!session || session.connState !== 'connected') return;
    if (isSessionLive(session) && !isSessionDisplayReady(session)) return;
    closeAllFlyouts();
    if (isSessionDisplayReady(session) && session.liveStreamActive && liveCanvas && liveCanvas.width > 0 && liveCanvas.height > 0) {
      liveCanvas.toBlob((blob) => {
        if (!blob) return;
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        const stamp = new Date().toISOString().replace(/[:.]/g, '-');
        link.href = url;
        link.download = `${session.vm.name || session.vm.id}-${stamp}.png`;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1500);
      }, 'image/png');
      showToast('已导出当前控制台截图');
      return;
    }
    showToast('已截取当前控制台画面');
  }
  shotBtn?.addEventListener('click', takeScreenshot);

  audioBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session) return;
    closeAllFlyouts();
    session.muted = !session.muted;
    render();
    showToast(session.muted ? '控制台音频已静音' : '控制台音频已开启');
  });

  micBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || micBtn.disabled) return;
    closeAllFlyouts();
    if (session.micEnabled || session.micStarting) {
      stopSessionMicrophone(session);
      render();
      showToast('宿主麦克风已静音');
    } else {
      void startSessionMicrophone(session);
    }
  });

  function sendTextToGuestClipboard(session, text) {
    if (!session || session.connState !== 'connected' || session.mode !== 'enhanced') {
      showToast('仅增强会话连接状态下可同步剪贴板', 'warning');
      return false;
    }
    const payload = encodeClipboardTextMessage(text);
    const sent = sendSocketJson(session, payload);
    if (!sent) {
      showToast('发送剪贴板文本失败，请确认增强会话已连接', 'error');
      return false;
    }
    return true;
  }

  clipBtn?.addEventListener('click', (e) => {
    if (clipBtn.disabled) return;
    toggleFlyoutMenu(clipFlyout, e);
  });

  clipSendBtn?.addEventListener('click', async () => {
    const session = activeSession();
    if (!session || clipSendBtn.disabled) return;
    if (!navigator.clipboard?.readText) {
      showToast('当前环境不支持直接读取本机剪贴板，请在下方输入框粘贴后发送', 'warning');
      clipInput?.focus();
      return;
    }
    try {
      const text = await navigator.clipboard.readText();
      if (!text) {
        showToast('本机剪贴板暂无纯文本，可在下方输入框直接输入后发送', 'warning');
        clipInput?.focus();
        return;
      }
      if (sendTextToGuestClipboard(session, text)) {
        closeAllFlyouts();
        showToast('已发送本机剪贴板文本到虚拟机');
      }
    } catch {
      showToast('未能自动读取本机剪贴板权限，请在下方输入框按 Ctrl + V 后发送', 'warning');
      clipInput?.focus();
    }
  });

  clipCopyBtn?.addEventListener('click', async () => {
    const session = activeSession();
    const text = session?.lastGuestClipboardText || '';
    if (!text) return;
    if (!navigator.clipboard?.writeText) {
      if (clipInput) {
        clipInput.value = text;
        clipInput.focus();
        clipInput.select();
      }
      showToast('请按 Ctrl + C 复制输入框中的虚拟机文本', 'warning');
      return;
    }
    try {
      await navigator.clipboard.writeText(text);
      closeAllFlyouts();
      showToast('已复制虚拟机剪贴板文本到本机');
    } catch {
      if (clipInput) {
        clipInput.value = text;
        clipInput.focus();
        clipInput.select();
      }
      showToast('浏览器阻止了写入剪贴板，请按 Ctrl + C 复制输入框文本', 'warning');
    }
  });

  clipManualSendBtn?.addEventListener('click', () => {
    const session = activeSession();
    if (!session || clipManualSendBtn.disabled) return;
    const text = clipInput?.value ?? '';
    if (!text) {
      showToast('请输入或粘贴要发送的文本', 'warning');
      clipInput?.focus();
      return;
    }
    if (sendTextToGuestClipboard(session, text)) {
      if (clipInput) clipInput.value = '';
      closeAllFlyouts();
      showToast('已发送文本到虚拟机剪贴板');
    }
  });

  clipInput?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      clipManualSendBtn?.click();
    }
  });

  function setFullscreen(flag) {
    consoleState.isFullscreen = Boolean(flag);
    closeAllFlyouts();
    render();
  }
  fullscreenBtn?.addEventListener('click', () => setFullscreen(true));
  fsExitBtn?.addEventListener('click', () => setFullscreen(false));
  fsAudioBtn?.addEventListener('click', () => audioBtn?.click());
  fsShotBtn?.addEventListener('click', () => shotBtn?.click());
  fsPinBtn?.addEventListener('click', () => {
    consoleState.fsPinned = !consoleState.fsPinned;
    render();
  });

  const VALID_FS_VARIANTS = new Set(['compact-dock', 'minimal-dock', 'floating-pill', 'split-islands', 'mstsc-wide']);
  window.addEventListener('exhyperv:console-fs-candidate', (event) => {
    const detail = event?.detail;
    if (!detail || typeof detail !== 'object') return;
    if (typeof detail.consoleFsVariant === 'string' && VALID_FS_VARIANTS.has(detail.consoleFsVariant)) {
      if (fsBar) fsBar.setAttribute('data-fs-variant', detail.consoleFsVariant);
      consoleState.fsPinned = true;
      setFullscreen(true);
    }
    if (detail.consoleFsPreview === 'enter') {
      consoleState.fsPinned = true;
      setFullscreen(true);
    } else if (detail.consoleFsPreview === 'toast') {
      if (!consoleState.isFullscreen) {
        consoleState.fsPinned = true;
        setFullscreen(true);
      }
      showToast('已应用', '&#xE73E;');
    }
  });

  win.addEventListener('mousemove', (e) => {
    if (!consoleState.isFullscreen || consoleState.fsPinned || !fsBar) return;
    const rect = win.getBoundingClientRect();
    if (e.clientY - rect.top <= (fsBar.hidden ? 8 : 44)) {
      fsBar.hidden = false;
      if (fsHideTimer) clearTimeout(fsHideTimer);
    } else if (!fsBar.hidden) {
      if (fsHideTimer) clearTimeout(fsHideTimer);
      fsHideTimer = setTimeout(() => {
        if (consoleState.isFullscreen && !consoleState.fsPinned) {
          fsBar.hidden = true;
        }
      }, 1200);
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
    if (session.control?.hasControl === false) return;
    if (isSessionLive(session) && !isSessionDisplayReady(session)) return;
    session.inputCaptured = true;
    screenSurface.focus({ preventScroll: true });
    render();
  });

  screenSurface?.addEventListener('mousedown', (e) => {
    const session = activeSession();
    if (!session || session.connState !== 'connected') return;
    if (session.control?.hasControl === false) return;
    if (isSessionLive(session) && !isSessionDisplayReady(session)) return;
    clearPendingPointerMove();
    const button = mapPointerButton(e.button);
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
    if (!e.target.closest('.console-anchor')) {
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

  return {
    open,
    openTab,
    close,
    syncTheme,
    syncVmState: () => {
      if (consoleState.isOpen) render();
    }
  };
}
