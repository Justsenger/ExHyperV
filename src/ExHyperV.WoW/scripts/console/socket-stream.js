import {
  decodeClipboardMessage,
  isValidCursorPng,
  parseConsoleBinaryPacket,
  selectInitialConsoleEncoding,
  selectNegotiatedConsoleEncoding
} from '../console-wire.js';
import { canReceiveGuestClipboard, resetSessionStreamState } from './session-helpers.js';
import { getUiLang, t, tf } from '../i18n.js';
import { normalizeServerUrl } from '../server-client.js';

/** @param {import("../../types/console.js").ConsoleContext} context */
export function createSocketStream(context) {
  const { getServerConnection } = context.options;
  const { consoleState, sessions } = context;
  const { runtime } = context;

  const serverSupportedEncodingsCache = new Map();

  function closeSessionSocket(session) {
    if (!session) return;
    context.audioMic.stopSessionMicrophone(session);
    context.inputClipboard.clearPendingPointerMove();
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
        session.closing = new Promise(resolve => {
          const finish = () => {
            clearTimeout(timer);
            ws.removeEventListener?.('close', finish);
            resolve(undefined);
          };
          const timer = setTimeout(finish, 3000);
          ws.addEventListener('close', finish, { once: true });
        });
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
    if (ws.bufferedAmount > 65536 && payload.type === 'pointer' && !payload.button && !payload.wheel && !payload.horizontalWheel) return false;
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

  /** @returns {Promise<import("../../types/contracts.js").ConsoleConnection | null>} */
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

  function startSessionConnecting(session, targetMode) {
    closeSessionSocket(session);
    resetSessionStreamState(session);
    session.mode = targetMode;
    session.connState = 'connecting';
    session.inputCaptured = false;
    session.liveError = '';
    session.capabilities = null;
    session._localScaleApplied = false;
    session.lastGuestClipboardText = '';
    session.remotePosition = null; session.remoteShape = null; session.control = null; session.extension = null;
    const token = session.connectToken;
    context.viewRender.render();

    Promise.resolve(session.closing)
      .then(() => token === session.connectToken ? resolveLiveConnection(session) : null)
      .then((conn) => {
        if (
          token !== session.connectToken ||
          !consoleState.isOpen ||
          !sessions.has(session.id) ||
          consoleState.activeVmId !== session.id
        ) return;
        const consoleOff = context.sessionTabs.isConsoleDisabled(session.vm, session.adv);
        if (!session.vm.running) {
          session.connState = 'stopped';
          context.viewRender.render();
          return;
        }
        if (consoleOff) {
          session.connState = 'disabled';
          context.viewRender.render();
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
            context.viewRender.render();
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
          hasWebCodecs: runtime.webCodecsH264Supported && !session.h264RuntimeFailed,
          hasDecompressionStream: typeof DecompressionStream !== 'undefined'
        });
        session.activeEncoding = initialEncoding;
        const { width, height } = context.displayScale.resolveTargetResolution(session);
        const scale = targetMode === 'enhanced'
          ? context.displayScale.effectiveSessionScale(session, width)
          : 100;
        session._lastSentDesktopScale = scale;
        session.rights = conn.rights;
        const features = context.sessionTabs.resolveSessionConsoleFeatures(session);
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
              const expectedCursorKey = `${context.displayScale.getCurrentDpr()}:${context.displayScale.cursorGuestScale(session)}`;
              if (session._cursorAppliedKey !== expectedCursorKey) {
                context.displayScale.refreshSessionCursorStyle(session, session.remoteShape);
              }
            }
            if (session.connState === 'connecting') {
              session.connState = 'connected';
              session.liveStreamActive = true;
              context.displayScale.syncScaleMode(session);
              context.viewRender.render();
            } else if (sizeChanged && session.id === consoleState.activeVmId) {
              context.viewRender.render();
            }
            if (session.id === consoleState.activeVmId) {
              context.viewRender.ensureRenderer()?.enqueueVideo(packet);
            }
          } else if (packet.kind === 'audio') {
            if (session.id === consoleState.activeVmId) {
              context.viewRender.ensureRenderer()?.playAudio(packet, Boolean(session.muted));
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
                context.displayScale.syncScaleMode(session, msg.state === 'LoginCompleted');
                if (session.id === consoleState.activeVmId) {
                  context.viewRender.ensureRenderer()?.reset();
                }
                context.viewRender.render();
              } else if (msg.state === 'Connecting') {
                session.connState = 'connecting';
                context.viewRender.render();
              } else if (msg.state === 'Disconnected') {
                session.liveError = msg.error || (msg.errorCode ? tf('连接中断（错误码 {0}）', msg.errorCode) : '');
                context.audioMic.stopSessionMicrophone(session);
                closeSessionSocket(session);
                if (session.id === consoleState.activeVmId) {
                  runtime.renderer?.reset();
                }
                session.connState = session.vm.running ? 'disconnected' : 'stopped';
                session.inputCaptured = false;
                context.viewRender.render();
              }
            } else if (msg.type === 'control') {
              session.control = msg;
              if (msg.hasControl) {
                context.inputClipboard.flushTakeoverQueue(session);
                context.displayScale.syncScaleMode(session);
              } else {
                if (session._takeoverInFlight && !msg.canTake) {
                  context.inputClipboard.clearTakeoverQueue(session, true);
                }
                context.audioMic.stopSessionMicrophone(session);
                session.inputCaptured = false;
              }
              context.viewRender.render();
            } else if (msg.type === 'transport') {
              session.extension = { ...session.extension, transportKind: msg.transportKind === 'GpuShared' ? 2 : 1, surfaceEpoch: msg.surfaceEpoch };
              context.viewRender.render();
            } else if (msg.type === 'cursorState') {
              session.remotePosition = msg.state;
              context.viewRender.render();
            } else if (msg.type === 'displayMode') {
              if (msg.result?.accepted === false) {
                context.viewRender.showToast(t('虚拟机未应用新的分辨率'), 'error');
              } else if (msg.result?.activeMode) {
                if (msg.result.activeMode.id) session.activeDisplayModeId = String(msg.result.activeMode.id);
                const mw = Number(msg.result.activeMode.width) || 0;
                const mh = Number(msg.result.activeMode.height) || 0;
                if (mw > 0 && mh > 0 && !context.displayScale.supportsDynamicExternalDisplay(session)) {
                  session.resolution = `${mw}x${mh}`;
                }
                context.viewRender.render();
              }
            } else if (msg.type === 'capabilities') {
              session.capabilities = msg;
              context.displayScale.syncScaleMode(session);
              const capFeatures = context.sessionTabs.resolveSessionConsoleFeatures(session);
              if (!msg.audioInputAvailable || !msg.audioInputFormat) {
                if (session._micStream || session.micStarting) {
                  context.audioMic.stopSessionMicHardware(session);
                }
              } else if (
                session.micEnabled &&
                !session._micStream &&
                !session.micStarting &&
                session.connState === 'connected' &&
                capFeatures.audioInput &&
                session.control?.hasControl !== false
              ) {
                void context.audioMic.startSessionMicrophone(session);
              }
              if (msg.supportsResize !== false && session.resolution === 'auto' && context.displayScale.usesGuestDesktopScale(session)) {
                context.displayScale.scheduleAutoGuestResize(session);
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
                hasWebCodecs: runtime.webCodecsH264Supported && !session.h264RuntimeFailed,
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
              context.viewRender.render();
            } else if (msg.type === 'encodingChanged') {
              if (typeof msg.encoding === 'string') {
                session.activeEncoding = msg.encoding;
                context.viewRender.render();
              }
            } else if (msg.type === 'cursor') {
              if (msg.visible && !isValidCursorPng(msg.png)) return;
              session.remoteShape = msg.visible ? msg : null;
              context.viewRender.render();
              if (session.remotePosition) return;
              context.displayScale.refreshSessionCursorStyle(session, msg);
            } else if (msg.type === 'clipboard') {
              if (!canReceiveGuestClipboard(session)) return;
              const { text, html, png } = decodeClipboardMessage(msg);
              if (text !== null || html || png) {
                session.lastGuestClipboardText = text ?? '';
                if (session === context.sessionTabs.activeSession() && typeof document !== 'undefined' && document.hasFocus?.() && navigator.clipboard) {
                  const fallback = () => {
                    if (text !== null && session === context.sessionTabs.activeSession() && document.hasFocus?.()) {
                      void navigator.clipboard.writeText?.(text).catch(() => {});
                    }
                  };
                  if ((html || png) && navigator.clipboard.write && typeof ClipboardItem !== 'undefined') {
                    const data = {};
                    if (png) data['image/png'] = new Blob([png], { type: 'image/png' });
                    if (html) data['text/html'] = new Blob([html], { type: 'text/html' });
                    if (text !== null) data['text/plain'] = new Blob([text], { type: 'text/plain' });
                    try { void navigator.clipboard.write([new ClipboardItem(data)]).catch(fallback); }
                    catch { fallback(); }
                  } else fallback();
                }
                context.viewRender.render();
              }
              } else if (msg.type === 'resizeRejected') {
              context.viewRender.showToast(t('虚拟机未应用新的分辨率'), 'error');
            } else if (msg.type === 'error') {
              if (session._takeoverInFlight && !session.control?.hasControl) {
                context.inputClipboard.clearTakeoverQueue(session, true);
              }
              const errMsg = msg.error || t('控制台会话发生错误');
              context.viewRender.showToast(errMsg, 'error');
              if (session.connState === 'connecting') {
                session.liveError = errMsg;
                closeSessionSocket(session);
                if (session.id === consoleState.activeVmId) {
                  runtime.renderer?.reset();
                }
                session.connState = session.vm.running ? 'disconnected' : 'stopped';
                context.viewRender.render();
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
          context.audioMic.stopSessionMicrophone(session);
          if (runtime.pendingPointerMove?.session === session) {
            context.inputClipboard.clearPendingPointerMove();
          }
          resetSessionStreamState(session);
          session.inputCaptured = false;
          if (session.id === consoleState.activeVmId) {
            runtime.renderer?.reset();
          }
          if (session.connState === 'connecting' || session.connState === 'connected') {
            session.connState = session.vm.running ? 'disconnected' : 'stopped';
            if (!session.liveError && ev?.reason) {
              session.liveError = ev.reason;
            }
            context.viewRender.render();
          }
        };
      })
      .catch((err) => {
        if (token !== session.connectToken || !consoleState.isOpen || !sessions.has(session.id)) return;
        session.liveMode = true;
        session.liveStreamActive = false;
        session.connState = session.vm.running ? 'disconnected' : 'stopped';
        session.liveError = err?.message || t('无法获取控制台连接票据');
        context.viewRender.render();
        context.viewRender.showToast(session.liveError, 'error');
      });
  }

  return { sendSocketJson, closeSessionSocket, startSessionConnecting };
}
