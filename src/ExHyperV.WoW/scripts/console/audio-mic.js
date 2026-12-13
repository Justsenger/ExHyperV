import { encodeConsoleAudioInputPacket } from '../console-wire.js';
import { t, tf } from '../i18n.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createAudioMic(context) {
  const { runtime } = context;
  const { consoleState, sessions } = context;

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
    if (!runtime.micWorkletBlobUrl) {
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
      runtime.micWorkletBlobUrl = URL.createObjectURL(new Blob([code], { type: 'application/javascript' }));
    }
    if (!audioCtx._exhvMicWorkletLoaded) {
      await audioCtx.audioWorklet.addModule(runtime.micWorkletBlobUrl);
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
    const features = context.sessionTabs.resolveSessionConsoleFeatures(session);
    if (
      session.connState !== 'connected' ||
      session.mode === 'basic' ||
      !features.audioInput ||
      !canControlMicrophone(session)
    ) {
      context.viewRender.showToast(t('当前会话尚未就绪或未在宿主启用麦克风输入'));
      return;
    }
    session.micEnabled = true;
    if (!session.liveMode) {
      context.viewRender.render();
      return;
    }
    const format = session.capabilities?.audioInputFormat;
    if (!session.capabilities?.audioInputAvailable || !format) {
      context.viewRender.render();
      return;
    }
    if (!navigator.mediaDevices?.getUserMedia) {
      session.micEnabled = false;
      context.viewRender.render();
      context.viewRender.showToast(t('当前浏览器环境不支持麦克风采集（需 localhost 或 HTTPS 上下文）'));
      return;
    }
    const ws = session.ws;
    const token = session.connectToken;
    session.micStarting = true;
    context.viewRender.render();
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
        context.viewRender.render();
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
        context.viewRender.render();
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
        context.viewRender.render();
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
          context.viewRender.render();
          context.viewRender.showToast(t('麦克风设备已断开'));
        }
      });

      session._micStream = stream;
      session._micContext = audioCtx;
      session._micSource = source;
      session._micGain = silentGain;
      session.micStarting = false;
      context.viewRender.render();
    } catch (err) {
      stopSessionMicrophone(session);
      context.viewRender.render();
      context.viewRender.showToast(err?.message ? tf('无法开启麦克风：{0}', err.message) : t('无法开启麦克风'), 'error');
    }
  }

  return { stopSessionMicrophone, stopSessionMicHardware, startSessionMicrophone, canControlMicrophone };
}
