/** @param {HTMLElement} win */
export function collectConsoleElements(win) {
  const titleBar = document.getElementById('consoleTitleBar');
  const dragSpacer = document.getElementById('consoleDragSpacer');

  const switcherBtn = document.getElementById('consoleSwitcherBtn');
  const switcherOsIcon = /** @type {HTMLImageElement | null} */ (document.getElementById('consoleSwitcherOsIcon'));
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
  const remotePointer = /** @type {HTMLElement | null} */ (document.getElementById('consoleRemotePointer'));
  const modeBtn = document.getElementById('consoleModeBtn');
  const modeLabel = document.getElementById('consoleModeLabel');
  const modeFlyout = document.getElementById('consoleModeFlyout');
  const guestToolsSep = document.getElementById('consoleGuestToolsSep');
  const guestToolsBtn = document.getElementById('consoleGuestToolsBtn');
  const guestToolsLabel = document.getElementById('consoleGuestToolsLabel');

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
  const liveCanvas = /** @type {HTMLCanvasElement | null} */ (document.getElementById('consoleLiveCanvas'));
  const guestDesktop = document.getElementById('consoleGuestDesktop');
  const guestSessionTag = document.getElementById('consoleGuestSessionTag');
  const guestHostname = document.getElementById('consoleGuestHostname');
  const guestResLabel = document.getElementById('consoleGuestResLabel');

  const emptyState = document.getElementById('consoleEmptyState');
  const emptyCard = emptyState?.querySelector('.console-empty-card');
  const emptySpinner = document.getElementById('consoleEmptySpinner');
  const emptyOs = /** @type {HTMLImageElement | null} */ (document.getElementById('consoleEmptyOs'));
  const emptyTitle = document.getElementById('consoleEmptyTitle');
  const emptyDesc = document.getElementById('consoleEmptyDesc');
  const primaryActionBtn = document.getElementById('consolePrimaryActionBtn');
  const primaryActionIcon = document.getElementById('consolePrimaryActionIcon');
  const primaryActionText = document.getElementById('consolePrimaryActionText');
  const emptyActions = primaryActionBtn?.parentElement;

  return {
    win,
    titleBar,
    dragSpacer,
    switcherBtn,
    switcherOsIcon,
    switcherName,
    switcherFlyout,
    switcherList,
    minBtn,
    maxBtn,
    maxIcon,
    closeBtn,
    powerSplit,
    powerMainBtn,
    powerMainIcon,
    powerDropBtn,
    powerFlyout,
    resAnchor,
    resBtn,
    resLabel,
    resFlyout,
    scaleBtn,
    scaleLabel,
    scaleFlyout,
    remotePointer,
    modeBtn,
    modeLabel,
    modeFlyout,
    guestToolsSep,
    guestToolsBtn,
    guestToolsLabel,
    cadBtn,
    fpsBtn,
    fpsBadge,
    shotBtn,
    audioBtn,
    audioIcon,
    micBtn,
    micIcon,
    fullscreenBtn,
    fullscreenIcon,
    fsBar,
    fsPinBtn,
    fsSwitcherBtn,
    fsVmName,
    fsSep,
    fsPowerBtn,
    fsPowerIcon,
    fsResBtn,
    fsResLabel,
    fsZoomBtn,
    fsZoomLabel,
    fsCadBtn,
    fsFpsBtn,
    fsAudioBtn,
    fsAudioIcon,
    fsMicBtn,
    fsMicIcon,
    fsShotBtn,
    fsModeBtn,
    fsModeLabel,
    fsExitBtn,
    fsCustomizeMenu,
    turnOffModal,
    turnOffTitle,
    turnOffBody,
    turnOffDesc,
    turnOffOkBtn,
    turnOffCancelBtn,
    viewport,
    toastEl,
    toastTextEl,
    screenSurface,
    liveCanvas,
    guestDesktop,
    guestSessionTag,
    guestHostname,
    guestResLabel,
    emptyState,
    emptyCard,
    emptySpinner,
    emptyOs,
    emptyTitle,
    emptyDesc,
    primaryActionBtn,
    primaryActionIcon,
    primaryActionText,
    emptyActions
  };
}
