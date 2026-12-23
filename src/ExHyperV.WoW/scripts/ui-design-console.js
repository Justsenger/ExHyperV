import { createAudioMic } from './console/audio-mic.js';
import { bindConsoleEvents } from './console/bind-console-events.js';
import { createDisplayScale } from './console/display-scale.js';
import { collectConsoleElements } from './console/elements.js';
import { createFlyoutMenus } from './console/flyout-menus.js';
import { createInputClipboard } from './console/input-clipboard.js';
import { createPowerActions } from './console/power-actions.js';
import { createSessionTabs } from './console/session-tabs.js';
import { createSocketStream } from './console/socket-stream.js';
import { createViewRender } from './console/view-render.js';
import { applyStaticI18n, t } from './i18n.js';

export { isSessionLiveMode, canReceiveGuestClipboard, hasSessionFrame, isSessionDisplayReady, resetSessionStreamState } from './console/session-helpers.js';

/** @param {import('../types/contracts.js').ConsoleControllerOptions} options */
export function createConsoleController(options) {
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

  /** @type {Map<string, import('../types/console.js').ConsoleSession>} */
  const sessions = new Map();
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

  const context = /** @type {import("../types/console.js").ConsoleContext} */ ({
    sessions,
    FS_BAR_ITEMS,
    consoleState,
    options,
    elements: collectConsoleElements(win),
    runtime: {
      renderer: null,
      pendingPointerMove: null,
      toastTimer: null,
      micWorkletBlobUrl: null,
      webCodecsH264Supported: typeof VideoDecoder !== 'undefined' && typeof EncodedVideoChunk !== 'undefined',
      pointerMoveRafId: 0
    },
  });

  context.viewRender = createViewRender(context);
  context.socketStream = createSocketStream(context);
  context.displayScale = createDisplayScale(context);
  context.powerActions = createPowerActions(context);
  context.flyoutMenus = createFlyoutMenus(context);
  context.inputClipboard = createInputClipboard(context);
  context.sessionTabs = createSessionTabs(context);
  context.audioMic = createAudioMic(context);

  bindConsoleEvents(context);

  return {
    open: context.sessionTabs.open,
    openTab: context.sessionTabs.openTab,
    hasOpenVm: (id) => sessions.has(id),
    setQuality: (id, quality) => {
      const session = sessions.get(id);
      if (session?.mode === 'enhanced' && session.connState === 'connected') {
        return context.socketStream.sendSocketJson(session, { type: 'setQuality', quality });
      }
      return false;
    },
    close: context.sessionTabs.close,
    setFullscreen: context.viewRender.setFullscreen,
    getActiveEncoding: () => context.sessionTabs.activeSession()?.activeEncoding || '',
    syncTheme: context.viewRender.syncTheme,
    syncLanguage: () => {
      applyStaticI18n(win);
      if (consoleState.isOpen) context.viewRender.render();
    },
    syncVmState: () => {
      if (consoleState.isOpen) context.viewRender.render();
    }
  };
}
