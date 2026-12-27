import { createExtensions } from './app/extensions.js';
import { createAppSettings } from './app/app-settings.js';
import { externalSessionReason } from './adapter/console-ops.js';
import { APP_VM_ROOT, VM_PATH_PRESETS, resolveVmRoot } from './vm-storage-defaults.js';
import { createShellSync } from './app/shell-sync.js';
import { createVmAddRunner } from './app/vm-add-runner.js';
import { createVmAddView } from './app/vm-add-view.js';
import { createVmDataSync } from './app/vm-data-sync.js';
import { createVmList } from './app/vm-list.js';
import { createVmOverview } from './app/vm-overview.js';
import { createVmSettingsCore } from './app/vm-settings-core.js';
import { createVmSettingsProcessor } from './app/vm-settings-processor.js';
import { createVmSettingsTabs } from './app/vm-settings-tabs.js';
import { createVmSummary } from './app/vm-summary.js';
import { createWorkbenchState } from './app/workbench-state.js';
import { createFixtureTransport, resolveFixturePresetName } from './fixture-transport.js';
import { applyStaticI18n, getLangPreference, isEnglish, onLanguageChange, t, tf, tk } from './i18n.js';
import {
  bindNoticeDetailsModal,
  closeNoticeDetailsModal,
  formatNoticePayload,
  noticeSeverity,
  scheduleNoticeDismiss,
  openNoticeDetailsModal,
  setLastNoticeFullText
} from './notice-modal.js';
import { renderRemotePage } from './remote-page.js';
import {
  MEMORY_SECTIONS,
  MERGED_SUBNAV_GROUPS,
  PAGE_TABS,
  PROCESSOR_SECTIONS,
  VM_ITEMS,
  createDemoVmsForFixture
} from './ui-design-data.js';
import { isVmPoweredOff } from './vm-state.js';

export { closeNoticeDetailsModal, openNoticeDetailsModal };

export async function handleConsolePowerMessage(message, { activeVms, appCtx, serverAdapter, executePowerCommand, updateDemoVmPower, renderActiveWorkspace }) {
  const { from, payload } = message;
  if (from !== 'host' || !payload || typeof payload !== 'object') return;

  const reply = (result) => {
    if (payload.requestId) {
      appCtx.emitHostAppEvent('exhyperv:console-power-reply', {
        cid: payload.cid,
        requestId: payload.requestId,
        ...result
      });
    }
  };

  const targetVm = payload.id && activeVms.find((vm) => vm.id === payload.id);
  if (!targetVm || targetVm._empty) {
    reply({ ok: false, errorKind: 'NotFound', error: t('找不到目标虚拟机') });
    return;
  }

  if (serverAdapter.isLive && payload.action) {
    try {
      await executePowerCommand(targetVm, payload.action, {
        rethrow: true,
        skipTurnOffConfirm: true,
        skipAutoOpenConsole: true
      });
      reply({ ok: true, running: Boolean(targetVm.running) });
    } catch (err) {
      reply({
        ok: false,
        error: err?.message || t('虚拟机电源操作失败'),
        errorKind: err?.errorKind ?? err?.ErrorKind ?? null,
        diagnosticCode: err?.diagnosticCode ?? err?.DiagnosticCode ?? null,
        canEscalate: typeof err?.canEscalate === 'boolean' ? err.canEscalate : undefined
      });
    }
    return;
  }

  reply({ ok: true, mode: 'demo' });
  if (typeof payload.running === 'boolean') {
    if (typeof updateDemoVmPower === 'function') {
      updateDemoVmPower(targetVm, payload.running ? 'Start' : 'Stop');
    } else {
      targetVm.running = payload.running;
      targetVm.saved = false;
      targetVm.paused = false;
      targetVm.state = payload.running ? 'Running' : 'PoweredOff';
      targetVm.stateRaw = targetVm.state;
      targetVm.stateText = payload.running ? tk('运行中') : tk('已关机');
      appCtx.syncDemoVmDetailConditions?.(targetVm);
      appCtx.notifyParentHostState();
      appCtx.renderVmList();
      appCtx.renderDashboardSummary();
      renderActiveWorkspace();
    }
  }
}

export function initUiDesignWorkbench() {
  const winEl = document.getElementById('winuiWindow');

  if (!winEl || winEl.dataset.bound === 'true') return;

  winEl.dataset.bound = 'true';

  const fixtureSearch =
    typeof window !== 'undefined' && window?.location && typeof window.location.search === 'string'
      ? window.location.search
      : '';
  const activeFixturePresetId = resolveFixturePresetName(fixtureSearch);
  const fixtureTransport = createFixtureTransport(activeFixturePresetId);
  if (typeof window !== 'undefined') {
    window.__exhypervFixturePreset = activeFixturePresetId;
  }
  const initialDemoVms =
    activeFixturePresetId === 'default'
      ? structuredClone(VM_ITEMS)
      : createDemoVmsForFixture(activeFixturePresetId);
  const initialSelectedVmId =
    (fixtureTransport.defaultVmId && initialDemoVms.some((v) => v.id === fixtureTransport.defaultVmId)
      ? fixtureTransport.defaultVmId
      : '') ||
    initialDemoVms[0]?.id ||
    'vm-test';

  const DEFAULT_HOST_OVERVIEW_CANDIDATE = {
    cardStyle: 'compact-2row',
    cardContent: 'ops-summary',
    cpuDetailStyle: 'art-ring',
    highlightStyle: 'elevated-card',
    legendPlacement: 'right',
    topoLayout: 'host-center',
    netStressPreset: 'default',
    mockNetDirectCount: '3',
    mockNetBridgeCount: '1',
    mockNetNatCount: '1',
    mockNetIsoCount: '1',
    mockNetVmCount: '3',
    topoCardStyle: 'fluent-unified',
    topoEdgeMode: 'switch-mode',
    topoChrome: 'subtle-frame',
    cpuLayoutMode: 'bars',
    cpuProfile: '1p-1n-12t',
    mockThreads: '12',
    mockGpuCount: '4',
    mockSocketCount: '1',
    mockNumaCount: '1',
    mockVmCount: '4',
    mockStoragePreset: 'default',
    storageStyle: 'capacity-hero',
    storageSpeed: 'off',
    storageSpeedIdle: 'hide-idle',
    colorScheme: 'fluent-distinct',
    colorOrder: 'host-first-desc',
    overviewResource: 'env',
    switchScenario: 'standard',
    uiTheme: 'dark'
  };

  let computeMod = null;

  let computeModPromise = null;

  let devicesMod = null;

  let devicesModPromise = null;

  let hostMod = null;

  let hostModPromise = null;

  let checkpointMod = null;

  let checkpointModPromise = null;

  let consoleCtrl = null;

  let consoleCtrlPromise = null;

  let settingsRenderToken = 0;

  const DEFAULT_CONSOLE_FEATURES = Object.freeze({
    consoleClipboard: true,
    consoleAudioOutput: true,
    consoleAudioInput: true
  });

  function readCachedVmConsoleFeatures(vmId) {
    const prevAdv = vmId ? state.advSettingsByVm[vmId] : null;
    if (!prevAdv || typeof prevAdv !== 'object') return { ...DEFAULT_CONSOLE_FEATURES };
    return {
      consoleClipboard: prevAdv.consoleClipboard !== false,
      consoleAudioOutput: prevAdv.consoleAudioOutput !== false,
      consoleAudioInput: prevAdv.consoleAudioInput !== false
    };
  }

  function emitConsoleSync(vmId, adv) {
    if (!vmId || !adv) return;
    window.__WOW_APP_CLIENT__?.emitAppEvent?.('exhyperv:console-sync', {
      id: vmId,
      consoleSupport: Boolean(adv.consoleSupport),
      shielding: Boolean(adv.shielding),
      consoleClipboard: adv.consoleClipboard !== false,
      consoleAudioOutput: adv.consoleAudioOutput !== false,
      consoleAudioInput: adv.consoleAudioInput !== false,
      defaultPowerAction: state.defaultPowerAction || 'Shutdown'
    });
  }

  function getVmAutoOpenConsole(vmItem) {
    const id = vmItem?.id ? String(vmItem.id) : '';
    const pref = id ? state.vmConsolePrefs?.[id] : null;
    if (pref && typeof pref.autoOpenConsole === 'boolean') return pref.autoOpenConsole;
    return Boolean(state.autoOpenConsole);
  }

  function getVmDefaultConsoleMode(vmItem) {
    const id = vmItem?.id ? String(vmItem.id) : '';
    const pref = id ? state.vmConsolePrefs?.[id] : null;
    const raw = pref?.defaultConsoleMode || state.defaultConsoleMode || 'RdpBasic';
    if (raw === 'External' && !appCtx.extensions.available()) return 'RdpBasic';
    return raw === 'External' || raw === 'RdpEnhanced' ? raw : 'RdpBasic';
  }

  function getVmEnhancedQuality(vmItem) {
    const id = vmItem?.id ? String(vmItem.id) : '';
    const pref = id ? state.vmConsolePrefs?.[id] : null;
    const raw = pref?.enhancedQuality || state.enhancedQuality || 'FrameRate';
    return raw === 'Balanced' || raw === 'Quality' ? 'Quality' : 'FrameRate';
  }

  function persistVmConsolePrefs() {
    appCtx.extensions.persist();
  }

  function setVmAutoOpenConsole(vmId, enabled) {
    if (!vmId) {
      state.autoOpenConsole = Boolean(enabled);
      return;
    }
    const id = String(vmId);
    state.vmConsolePrefs = { ...(state.vmConsolePrefs || {}), [id]: { ...(state.vmConsolePrefs?.[id] || {}), autoOpenConsole: Boolean(enabled) } };
    persistVmConsolePrefs();
  }

  function setVmDefaultConsoleMode(vmId, mode) {
    const safeMode = mode === 'External' || mode === 'RdpEnhanced' ? mode : 'RdpBasic';
    if (!vmId) {
      state.defaultConsoleMode = safeMode;
      persistVmConsolePrefs();
      return;
    }
    const id = String(vmId);
    state.vmConsolePrefs = { ...(state.vmConsolePrefs || {}), [id]: { ...(state.vmConsolePrefs?.[id] || {}), defaultConsoleMode: safeMode } };
    persistVmConsolePrefs();
  }

  function setVmEnhancedQuality(vmId, quality) {
    const safeQuality = quality === 'Balanced' || quality === 'Quality' ? 'Quality' : 'FrameRate';
    if (!vmId) {
      state.enhancedQuality = safeQuality;
      persistVmConsolePrefs();
      return;
    }
    const id = String(vmId);
    state.vmConsolePrefs = { ...(state.vmConsolePrefs || {}), [id]: { ...(state.vmConsolePrefs?.[id] || {}), enhancedQuality: safeQuality } };
    persistVmConsolePrefs();
  }

  function hasActiveEnhancedConsole(vmId) {
    return Boolean(vmId && consoleCtrl?.hasActiveEnhancedVm?.(String(vmId)));
  }

  function preferredConsoleMode(vmItem = appCtx.getVm()) {
    const mode = getVmDefaultConsoleMode(vmItem);
    return mode === 'External' ? 'external' : mode === 'RdpEnhanced' ? 'enhanced' : 'basic';
  }

  function loadConsoleCtrl() {
    if (consoleCtrl) return Promise.resolve(consoleCtrl);
    if (!consoleCtrlPromise) {
      consoleCtrlPromise = import('./ui-design-console.js').then((mod) => {
        consoleCtrl = mod.createConsoleController({
          getVm: () => ({ ...appCtx.getVm(), mode: preferredConsoleMode() }),
          getAllVms: () => activeVms,
          getAdvSettings: (vmItem) => {
            const id = vmItem?.id;
            if (!id || id === state.selectedVmId) return state.advSettings;
            return state.advSettingsByVm[id] || {
              consoleSupport: true,
              shielding: false,
              ...DEFAULT_CONSOLE_FEATURES
            };
          },
          getTheme: () => winEl.getAttribute('data-theme') || 'dark',
          getAccentHex: () => state.accentHex,
          getShowExtensionEntries: () => appCtx.extensions.visible(),
          getDefaultPowerAction: () => state.defaultPowerAction || 'Shutdown',
          getServerConnection: (vm, mode, watchOnly, ceiling) => (serverAdapter.isLive ? serverAdapter.issueConsoleTicket(vm.id, mode, watchOnly, ceiling) : Promise.resolve(null)),
          getHostEnhancedSessionEnabled: () => (serverAdapter.isLive
            ? (serverAdapter.state?.liveHostSnapshot?.saved?.enhancedSession ?? serverAdapter.state?.liveHostSnapshot?.policy?.enhancedSession ?? null)
            : true),
          isExternalExtensionAvailable: () => appCtx.extensions.available(),
          getExtensionReason: () => appCtx.extensions.reason(),
          getConsoleGuestTools: async (vmId) => {
            if (!vmId || !appCtx.extensions.available()) return { available: false, mounted: false, canChange: false };
            if (!serverAdapter.isLive) {
              state.demoGuestToolsByVm ??= new Map();
              const mounted = Boolean(state.demoGuestToolsByVm.get(vmId));
              return { available: true, mounted, canChange: true };
            }
            try {
              return await serverAdapter.client.consoleGuestTools(vmId);
            } catch {
              return { available: false, mounted: false, canChange: false };
            }
          },
          toggleConsoleGuestTools: async (vmId, mounted) => {
            if (!serverAdapter.isLive) {
              state.demoGuestToolsByVm ??= new Map();
              const nextMounted = !mounted;
              state.demoGuestToolsByVm.set(vmId, nextMounted);
              return { available: true, mounted: nextMounted, canChange: true };
            }
            return mounted
              ? await serverAdapter.client.ejectConsoleGuestTools(vmId)
              : await serverAdapter.client.mountConsoleGuestTools(vmId);
          },
          executeVmPowerAction: async (vmId, action) => {
            if (!serverAdapter.isLive) return false;
            await serverAdapter.executeVmPower(vmId, action);
            return true;
          },
          enableConsoleSupport: async (vmId) => {
            if (serverAdapter.isLive) {
              await serverAdapter.saveConsoleSetting(vmId, 'consoleSupport', true);
              await serverAdapter.refreshVmList();
              await serverAdapter.loadVmDetails(vmId, true);
              const freshVm = activeVms.find((item) => item.id === vmId) || appCtx.getVm();
              const freshAdv = vmId === state.selectedVmId ? state.advSettings : (state.advSettingsByVm[vmId] || {});
              return { vm: freshVm, adv: freshAdv };
            }
            const nextAdv = { ...(state.advSettingsByVm[vmId] || state.advSettings), consoleSupport: true };
            state.advSettingsByVm[vmId] = nextAdv;
            if (vmId === state.selectedVmId) state.advSettings = nextAdv;
            renderActiveWorkspace();
            const curVm = activeVms.find((item) => item.id === vmId) || appCtx.getVm();
            return { vm: curVm, adv: nextAdv };
          },
          onVmPowerChanged: () => {
            appCtx.notifyParentHostState();
            appCtx.renderVmList();
            appCtx.renderDashboardSummary();
            renderActiveWorkspace();
          }
        });
        return consoleCtrl;
      });
    }
    return consoleCtrlPromise;
  }

  function loadComputeMod() {
    if (computeMod) return Promise.resolve(computeMod);
    if (!computeModPromise) {
      computeModPromise = import('./ui-design-compute.js')
        .then((mod) => {
          computeMod = mod;
          return mod;
        })
        .catch((err) => {
          computeModPromise = null;
          throw err;
        });
    }
    return computeModPromise;
  }

  function loadDevicesMod() {
    if (devicesMod) return Promise.resolve(devicesMod);
    if (!devicesModPromise) {
      devicesModPromise = import('./ui-design-devices.js')
        .then((mod) => {
          devicesMod = mod;
          return mod;
        })
        .catch((err) => {
          devicesModPromise = null;
          throw err;
        });
    }
    return devicesModPromise;
  }

  function loadHostMod() {
    if (hostMod) return Promise.resolve(hostMod);
    if (!hostModPromise) {
      hostModPromise = import('./ui-design-host.js')
        .then((mod) => {
          hostMod = mod;
          mod.initHostPage({
            onRender: () => {
              appCtx.layoutDynamicGrids();
              appCtx.notifyParentHostState();
            }
          });
          return mod;
        })
        .catch((err) => {
          hostModPromise = null;
          throw err;
        });
    }
    return hostModPromise;
  }

  function loadCheckpointMod() {
    if (checkpointMod) return Promise.resolve(checkpointMod);
    if (!checkpointModPromise) {
      checkpointModPromise = import('./ui-checkpoint-designs.js')
        .then((mod) => {
          checkpointMod = mod;
          return mod;
        })
        .catch((err) => {
          checkpointModPromise = null;
          throw err;
        });
    }
    return checkpointModPromise;
  }

  let serverAdapter = null;

  async function checkExternalSession(vmId) {
    if (!serverAdapter.isLive) return '';
    const client = serverAdapter.client;
    const origin = client.baseUrl;
    const info = client.serverInfo;
    if (info.authenticationMode === 'loopback' || !info.consoleProtocolVersions?.includes(2)) return t('极致会话暂时不可用');
    const directory = await client.consoleBackends(vmId);
    if (!serverAdapter.isLive || origin !== client.baseUrl) return t('极致会话暂时不可用');
    return externalSessionReason(directory.backends.find(item => item.backendId === (info.extensionBackends?.[0] || 'External')));
  }

  const UNIFIED_VM_PATH_KEY = 'exhyperv.unifiedVmPath';

  function resolveAppDefaultVmPath() {
    if (serverAdapter?.isLive) {
      const paths = state.vmAddLiveOptions?.defaultVmPath ? state.vmAddLiveOptions : serverAdapter.state?.liveHostSnapshot?.saved;
      return paths ? resolveVmRoot(paths) : '';
    }
    const fromHost = hostMod?.getHostDefaultVmPath?.();
    if (fromHost) return fromHost;
    try {
      const saved = typeof localStorage !== 'undefined' ? localStorage.getItem(UNIFIED_VM_PATH_KEY) : '';
      if (saved && saved.trim()) return saved.trim();
    } catch {
      // Ignore storage access failures in restricted environments.
    }
    return APP_VM_ROOT;
  }

  function getRecommendedSecureBootTemplate(osName) {
    return String(osName || 'Windows') === 'Windows' ? 'MicrosoftWindows' : 'MicrosoftUEFICertificateAuthority';
  }

  const state = createWorkbenchState({ initialSelectedVmId, fixtureTransport, resolveAppDefaultVmPath, activeFixturePresetId });

  const EMPTY_LIVE_VM = {
    id: '',
    guid: '',
    name: tk('暂无虚拟机'),
    osImage: '/ui-design/os/Windows.svg',
    osIcon: 'Windows.svg',
    osText: '--',
    running: false,
    state: 'Unknown',
    stateRaw: 'Unknown',
    stateText: tk('暂无虚拟机'),
    liveUptime: '00:00:00',
    cores: 0,
    memoryGb: 0,
    usedMemoryGb: 0,
    configText: tk('当前宿主机暂无已注册的 Hyper-V 虚拟机'),
    ipWhenRunning: '--',
    gpus: [],
    disks: [],
    adapters: [],
    _empty: true
  };

  let activeVms = initialDemoVms;

  const demoSnapshots = {
    gpuAssignmentsByVm: structuredClone(state.gpuAssignmentsByVm),
    storageItemsByVm: structuredClone(state.storageItemsByVm),
    networkAdaptersByVm: structuredClone(state.networkAdaptersByVm),
    computeByVm: structuredClone(state.computeByVm),
    isaByVm: structuredClone(state.isaByVm),
    bootEntries: structuredClone(state.bootEntries),
    serialPortsByVm: structuredClone(state.serialPortsByVm),
    vtpmByVm: structuredClone(state.vtpmByVm),
    pcieDevicesByVm: structuredClone(state.pcieDevicesByVm),
    pcieSettingsByVm: structuredClone(state.pcieSettingsByVm),
    checkpointNodes: structuredClone(state.checkpointNodes),
    checkpointSelectedId: state.checkpointSelectedId,
    checkpointEnabled: state.checkpointEnabled,
    advSettings: structuredClone(state.advSettings),
    processorFields: Object.fromEntries(
      PROCESSOR_SECTIONS.flatMap((s) => (s.fields || []).map((f) => [f.id, { value: f.value, savedValue: f.savedValue ?? f.value }]))
    ),
    memoryFields: Object.fromEntries(
      MEMORY_SECTIONS.flatMap((s) => (s.fields || []).map((f) => [f.id, { value: f.value, savedValue: f.savedValue ?? f.value }]))
    )
  };

  function hexToRgbTuple(hex) {
    const clean = hex.replace('#', '');
    const n = parseInt(clean, 16);
    return `${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}`;
  }

  function getContrastOnColor(hex) {
    const clean = String(hex || '').replace('#', '');
    if (!/^[0-9a-fA-F]{6}$/.test(clean)) return '#000000';
    const n = parseInt(clean, 16);
    const r = (n >> 16) & 255;
    const g = (n >> 8) & 255;
    const b = n & 255;
    const lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
    return lum > 0.58 ? '#000000' : '#FFFFFF';
  }

  function secondCoreRgb(r, g, b) {
    const hi = Math.max(r, g, b), lo = Math.min(r, g, b);
    if (hi - lo < 32) return Array(3).fill(hi + lo < 255 ? 190 : 90);

    // Match #4CC2FF to #5DD9A0 in OKLCH: rotate -74.34°, lift toward white and scale chroma.
    const linear = v => v <= 10 ? v / 3294.6 : ((v / 255 + 0.055) / 1.055) ** 2.4;
    const [red, green, blue] = [r, g, b].map(linear);
    const l = Math.cbrt(0.41222147 * red + 0.53633254 * green + 0.05144599 * blue);
    const m = Math.cbrt(0.21190350 * red + 0.68069955 * green + 0.10739696 * blue);
    const s = Math.cbrt(0.08830246 * red + 0.28171884 * green + 0.62997870 * blue);
    const lightness = 0.21045426 * l + 0.79361779 * m - 0.00407205 * s;
    const light = lightness + (1 - lightness) * 0.11879613;
    const a = 1.97799850 * l - 2.42859221 * m + 0.45059371 * s;
    const bAxis = 0.02590404 * l + 0.78277177 * m - 0.80867577 * s;
    const x = 0.26986496 * a + 0.96289818 * bAxis;
    const y = 0.26986496 * bAxis - 0.96289818 * a;
    // Reduce chroma if the rotated color is outside sRGB.
    for (let scale = 1.02287986; scale > 0.001; scale *= 0.9) {
      const ll = (light + scale * (0.39633778 * x + 0.21580376 * y)) ** 3;
      const mm = (light - scale * (0.10556135 * x + 0.06385417 * y)) ** 3;
      const ss = (light - scale * (0.08948418 * x + 1.29148555 * y)) ** 3;
      const rgb = [
        4.07674166 * ll - 3.30771159 * mm + 0.23096993 * ss,
        -1.26843800 * ll + 2.60975740 * mm - 0.34131940 * ss,
        -0.00419609 * ll - 0.70341861 * mm + 1.70761470 * ss
      ];
      if (rgb.every(v => v >= 0 && v <= 1)) {
        return rgb.map(v => Math.round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055)));
      }
    }
    return [r, g, b];
  }

  function applySchedulerColors(header) {
    const n = parseInt(header.slice(1), 16);
    const r = n >> 16, g = (n >> 8) & 255, b = n & 255;
    const rgb = secondCoreRgb(r, g, b);
    const [red, green, blue] = rgb.map(v => v <= 10 ? v / 3294.6 : ((v / 255 + 0.055) / 1.055) ** 2.4);
    const luminance = 0.2126 * red + 0.7152 * green + 0.0722 * blue;
    winEl.style.setProperty('--scheduler-second-bg', 'rgb(' + rgb.join(', ') + ')');
    const darkText = (luminance + 0.05) ** 2 >= 0.0525;
    winEl.style.setProperty('--scheduler-second-fg', darkText ? '#000' : '#fff');
    const headerDarkText = winEl.style.getPropertyValue('--VmHeaderForegroundBrush') === '#000000';
    winEl.style.setProperty('--scheduler-flow-end', darkText === headerDarkText
      ? 'var(--scheduler-second-bg)'
      : 'color-mix(in srgb, var(--VmHeaderCheckedBrush) 70%, ' + (headerDarkText ? 'white' : 'black') + ')');
  }

  function applyAccentVariables() {
    const isLight = winEl.getAttribute('data-theme') === 'light';
    const effectiveAccent = state.useThemeAccentForHeader ? state.accentHex : (isLight ? '#5A5A5A' : '#BEBEBE');
    const rgb = hexToRgbTuple(effectiveAccent);
    winEl.style.setProperty('--VmAccentColor', effectiveAccent);
    winEl.style.setProperty('--VmAccentRgb', rgb);
    winEl.style.setProperty('--VmAccentBrush', effectiveAccent);
    if (state.useThemeAccentForHeader) {
      winEl.style.setProperty('--VmHeaderCheckedBrush', state.accentHex);
      const headerForeground = getContrastOnColor(state.accentHex);
      winEl.style.setProperty('--VmHeaderForegroundBrush', headerForeground);
      winEl.style.setProperty('--selected-spark-stroke', headerForeground === '#000000'
        ? 'color-mix(in srgb, var(--VmHeaderCheckedBrush) 40%, black)'
        : headerForeground);
    } else {
      winEl.style.setProperty('--VmHeaderCheckedBrush', isLight ? '#E9E9E9' : '#393939');
      winEl.style.setProperty('--VmHeaderForegroundBrush', isLight ? '#000000' : '#FFFFFF');
    }
    applySchedulerColors(winEl.style.getPropertyValue('--VmHeaderCheckedBrush'));
    winEl.style.setProperty('--VmChartFillBrush', `rgba(${rgb}, 0.25)`);
    winEl.style.setProperty('--VmGpuChartFillBrush', `rgba(${rgb}, 0.40)`);
    const colorText = document.getElementById('settingsColorValueText');
    if (colorText) {
      colorText.textContent = state.useThemeAccentForHeader ? state.accentHex : t('中性灰');
    }
    const colorDot = document.getElementById('settingsAccentChipDot');
    if (colorDot) {
      colorDot.style.background = state.useThemeAccentForHeader ? state.accentHex : 'var(--TextFillColorSecondaryBrush)';
    }
    const grayBtn = document.getElementById('settingsGraySwatchBtn');
    if (grayBtn) {
      grayBtn.classList.toggle('is-selected', !state.useThemeAccentForHeader);
      grayBtn.style.background = isLight ? '#5A5A5A' : '#BEBEBE';
      /** @type {HTMLElement | null} */
      const grayChk = grayBtn.querySelector('.swatch-check');
      if (grayChk) {
        grayChk.style.color = isLight ? '#fff' : '#000';
        grayChk.style.visibility = !state.useThemeAccentForHeader ? 'visible' : 'hidden';
      }
    }
    document.querySelectorAll('[data-swatch-hex]').forEach((btn) => {
      const hex = btn.getAttribute('data-swatch-hex') || '';
      const active = state.useThemeAccentForHeader && hex.toUpperCase() === state.accentHex.toUpperCase();
      btn.classList.toggle('is-selected', active);
      /** @type {HTMLElement | null} */
      const chk = btn.querySelector('.swatch-check');
      if (chk) chk.style.visibility = active ? 'visible' : 'hidden';
    });
    consoleCtrl?.syncTheme();
  }

  let noticeTimer = null;

  function showNotice(message, severity = 'success', options = null) {
    const banner = document.getElementById('vmNoticeBanner');
    const bannerTxt = document.getElementById('vmNoticeBannerText');
    const bannerIcon = document.getElementById('vmNoticeBannerIcon');

    if (noticeTimer) {
      clearTimeout(noticeTimer);
      noticeTimer = null;
    }

    const fallbackText = options && typeof options === 'object' && options.fallback ? String(options.fallback) : t('操作失败');
    severity = noticeSeverity(message, severity);
    const formatted = formatNoticePayload(message, fallbackText);
    closeNoticeDetailsModal();
    if (!banner || !bannerTxt) return;
    banner.classList.remove('is-success', 'is-warning', 'is-info', 'is-error');
    banner.classList.add(`is-${severity}`);
    if (bannerIcon) {
      const icons = { warning: '\uF13C', info: '\uE946', success: '\uE73E', error: '\uE711' };
      bannerIcon.textContent = icons[severity] || '\uE711';
    }
    setLastNoticeFullText(formatted.detail || formatted.summary);
    const explicitOverflow = formatted.hasDetails;
    bannerTxt.textContent = formatted.summary;

    banner.hidden = false;
    noticeTimer = scheduleNoticeDismiss(banner, severity, explicitOverflow, () => {
      banner.hidden = true;
      noticeTimer = null;
    });
  }

  function escapeHtmlText(text = '') {
    return String(text ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  // Switch between OverviewScroll and SettingsArea, and sync bottom workbench bar
  function renderActiveWorkspace() {
    if (state.navTarget !== 'vm' || state.activeTabKey !== 'advanced' || state.advancedSubKey !== 'boot') {
      state.selectedBootId = null;
    }
    if ((state.activeTabKey !== 'checkpoints' || state.navTarget !== 'vm') && state.checkpointFullscreen) {
      appCtx.setShellImmersiveMode(false, 'cp');
    }
    appCtx.notifyParentHostState();
    appCtx.setPageTabsTrailingAction('', null);
    const overviewScroll = document.getElementById('vmOverviewScroll');
    const settingsArea = document.getElementById('vmSettingsArea');
    const isOverview = state.activeTabKey === 'overview';
    if (overviewScroll && settingsArea) {
      overviewScroll.hidden = !isOverview;
      settingsArea.hidden = isOverview;
    }
    if (isOverview) {
      appCtx.renderOverview();
    } else {
      appCtx.renderSettingsArea();
    }
    requestAnimationFrame(appCtx.layoutDynamicGrids);

    const tabObj = PAGE_TABS.find((t) => t.key === state.activeTabKey);
    const srcTag = document.getElementById('wbSourceFileTag');
    if (srcTag) {
      if (state.navTarget === 'host') srcTag.textContent = 'UI/Pages/HostPage.xaml';
      else if (state.navTarget === 'remote') srcTag.textContent = 'ExHyperV.WoW/RemoteConnection';
      else if (state.navTarget === 'settings') srcTag.textContent = 'UI/Pages/SettingsPage.xaml';
      else if (state.activeTabKey === 'devices' || state.activeTabKey === 'advanced') {
        const subKey = state.activeTabKey === 'devices' ? state.deviceSubKey : state.advancedSubKey;
        const subObj = (MERGED_SUBNAV_GROUPS[state.activeTabKey] || []).find((it) => it.key === subKey);
        srcTag.textContent = `UI/Pages/VirtualMachines/${subObj?.file || tabObj?.file || ''}`;
      } else if (tabObj) srcTag.textContent = `UI/Pages/VirtualMachines/${tabObj.file}`;
    }

    document.querySelectorAll('[data-wb-jump]').forEach((chip) => {
      const target = chip.getAttribute('data-wb-jump');
      const active =
        (state.navTarget === 'host' && target === 'nav:host') ||
        (state.navTarget === 'remote' && target === 'nav:remote') ||
        (state.navTarget === 'settings' && target === 'nav:settings') ||
        (state.navTarget === 'vm' && target === state.activeTabKey);
      chip.classList.toggle('active', active);
    });

    appCtx.notifyParentGpuState();
  }

  function switchNavigationTarget(target) {
    const enteringHost = target === 'host' && state.navTarget !== 'host';
    if (target !== 'settings') appCtx.extensions?.leave();
    if (target !== 'vm') state.selectedBootId = null;
    state.navTarget = target;
    document.querySelectorAll('[data-nav-target]').forEach((item) => {
      item.classList.toggle('selected', item.getAttribute('data-nav-target') === target);
    });
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (navView) navView.classList.remove('minimal-open', 'overlay-open');
    if (backdrop) backdrop.hidden = true;
    const pageVm = document.getElementById('pageVirtualMachines');
    const pageHost = document.getElementById('pageHost');
    const pageRemote = document.getElementById('pageRemote');
    const pageSettings = document.getElementById('pageSettings');
    if (pageVm) pageVm.style.display = target === 'vm' ? 'grid' : 'none';
    if (pageHost) {
      pageHost.hidden = target !== 'host';
      pageHost.style.display = target === 'host' ? 'grid' : 'none';
    }
    if (pageRemote) {
      pageRemote.hidden = target !== 'remote';
      if (target === 'remote') renderRemotePage(pageRemote, serverAdapter);
    }
    if (pageSettings) {
      pageSettings.hidden = target !== 'settings';
      if (target === 'settings') appCtx.renderAppSettingsPage();
    }
    if (target !== 'host') {
      appCtx.setShellImmersiveMode(false, 'host-topo');
    }
    if (target !== 'vm') {
      appCtx.setShellImmersiveMode(false, 'cp');
    }
    if (target === 'host') {
      if (hostMod) {
        hostMod.renderHostPage({ enteringHost });
      } else {
        loadHostMod().then((mod) => {
          if (state.navTarget === 'host') mod.renderHostPage();
        });
      }
    }
    appCtx.syncTelemetryTarget();
    renderActiveWorkspace();
    if (serverAdapter.isLive && (target === 'host' || target === 'vm')) {
      serverAdapter.syncActiveContext?.({ forceSlow: true });
    }
  }

  function confirmTurnOff(vm) {
    const modal = document.getElementById('vmTurnOffConfirmModal');
    const title = document.getElementById('vmTurnOffConfirmTitle');
    const confirmButton = document.getElementById('vmTurnOffConfirmOkBtn');
    const cancelButton = document.getElementById('vmTurnOffConfirmCancelBtn');
    if (!modal?.hidden || !title || !confirmButton || !cancelButton) return Promise.resolve(false);

    const previousFocus = document.activeElement;
    title.textContent = tf('强制关闭 {0}？', vm.name);
    return new Promise((resolve) => {
      const close = (confirmed) => {
        modal.hidden = true;
        confirmButton.removeEventListener('click', confirm);
        cancelButton.removeEventListener('click', cancel);
        modal.removeEventListener('click', onBackdropClick);
        document.removeEventListener('keydown', onKeyDown, true);
        if (typeof (/** @type {HTMLElement} */ (previousFocus))?.focus === 'function') (/** @type {HTMLElement} */ (previousFocus)).focus();
        resolve(confirmed);
      };
      const confirm = () => close(true);
      const cancel = () => close(false);
      const onBackdropClick = (event) => {
        if (event.target === modal) cancel();
      };
      const onKeyDown = (event) => {
        if (event.key !== 'Escape') return;
        event.preventDefault();
        event.stopImmediatePropagation();
        cancel();
      };
      confirmButton.addEventListener('click', confirm);
      cancelButton.addEventListener('click', cancel);
      modal.addEventListener('click', onBackdropClick);
      document.addEventListener('keydown', onKeyDown, true);
      modal.hidden = false;
      cancelButton.focus();
    });
  }

  async function executePowerCommand(vm, actionName, options = {}) {
    if (!vm || vm._empty || state.powerPendingByVm[vm.id]) return;
    if (actionName === 'TurnOff' && !options.skipTurnOffConfirm) {
      const wasLive = serverAdapter.isLive;
      if (!await confirmTurnOff(vm) || wasLive !== serverAdapter.isLive || state.powerPendingByVm[vm.id]) return;
    }
    const startFromOff = actionName === 'Start' && !options.skipAutoOpenConsole && isVmPoweredOff(vm);
    if (serverAdapter.isLive) {
      state.powerPendingByVm[vm.id] = true;
      appCtx.renderDashboardSummary();
      try {
        await serverAdapter.executeVmPower(vm.id, actionName);
      } catch (err) {
        if (options.rethrow) throw err;
        showNotice(err, 'error', { fallback: t('电源操作失败') });
        return;
      } finally {
        delete state.powerPendingByVm[vm.id];
        appCtx.renderDashboardSummary();
      }
    } else {
      updateDemoVmPower(vm, actionName);
    }

    if (!startFromOff) return;
    const currentVm = appCtx.getVm();
    if (currentVm?.id === vm.id && getVmAutoOpenConsole(currentVm)) {
      void openVmConsole(preferredConsoleMode(currentVm), currentVm, { autoOpen: true })
        .catch((err) => showNotice(err, 'error', { fallback: t('申请控制台访问票据失败') }));
    }
  }

  function updateDemoVmPower(vm, actionName) {
    if (actionName === 'Suspend') {
      vm.running = false;
      vm.saved = false;
      vm.paused = true;
      vm.state = 'Suspended';
      vm.stateRaw = 'Suspended';
      vm.stateText = tk('已暂停');
    } else if (actionName === 'Save') {
      vm.running = false;
      vm.saved = true;
      vm.paused = false;
      vm.state = 'Saved';
      vm.stateRaw = 'Saved';
      vm.stateText = tk('已保存');
    } else if (actionName === 'Stop' || actionName === 'TurnOff') {
      vm.running = false;
      vm.saved = false;
      vm.paused = false;
      vm.state = 'PoweredOff';
      vm.stateRaw = 'PoweredOff';
      vm.stateText = tk('已关机');
    } else {
      vm.running = true;
      vm.saved = false;
      vm.paused = false;
      vm.state = 'Running';
      vm.stateRaw = 'Running';
      vm.stateText = tk('运行中');
    }
    appCtx.syncDemoVmDetailConditions?.(vm);
    appCtx.notifyParentHostState();
    appCtx.renderVmList();
    appCtx.renderDashboardSummary();
    renderActiveWorkspace();
  }

  function toggleVmPower() {
    const vm = appCtx.getVm();
    if (!vm || vm._empty) return;
    const nextAction = !vm.running
      ? 'Start'
      : String(state.defaultPowerAction || 'Shutdown').toLowerCase() === 'save'
        ? 'Save'
        : 'Stop';
    void executePowerCommand(vm, nextAction);
  }

  async function openVmConsole(mode, vm = appCtx.getVm(), { autoOpen = false } = {}) {
    if (!vm || vm._empty) return;
    if (autoOpen && consoleCtrl?.hasOpenVm(vm.id)) return;
    const cache = serverAdapter.state.vmDetailsByVm;
    let liveConn = null;
    if (serverAdapter.isLive) {
      try {
        if (!state.advSettingsByVm[vm.id]) {
          await serverAdapter.loadVmDetails(vm.id);
          if (cache !== serverAdapter.state.vmDetailsByVm) return;
          appCtx.applyVmDetailToState(vm.id);
        }
        liveConn = { serverUrl: serverAdapter.client.baseUrl };
      } catch (err) {
        showNotice(err, 'error', { fallback: t('申请控制台访问票据失败') });
        return;
      }
    }
    if (autoOpen && appCtx.getVm()?.id !== vm.id) return;
    const wowClient = window.__WOW_APP_CLIENT__;
    if (wowClient?.isEmbedded && typeof wowClient.emitAppEvent === 'function') {
      wowClient.emitAppEvent('exhyperv:open-console', {
        id: vm.id,
        name: vm.name,
        running: Boolean(vm.running),
        osIcon: vm.osIcon || 'Windows.svg',
        generation: vm.generation ?? vm.gen ?? 2,
        consoleSupport: Boolean(state.advSettings.consoleSupport),
        shielding: Boolean(state.advSettings.shielding),
        consoleClipboard: state.advSettings.consoleClipboard !== false,
        consoleAudioOutput: state.advSettings.consoleAudioOutput !== false,
        consoleAudioInput: state.advSettings.consoleAudioInput !== false,
        accentHex: state.accentHex,
        defaultPowerAction: state.defaultPowerAction || 'Shutdown',
        serverMode: liveConn ? 'live' : 'demo',
        serverUrl: liveConn?.serverUrl || '',
        mode,
        autoOpen,
        wsTicket: '',
        availableVms: activeVms.map((item) => ({
          id: item.id,
          name: item.name,
          running: Boolean(item.running),
          stateLabel: item.stateText ? t(item.stateText) : (item.running ? t('运行中') : t('已关机')),
          mode: preferredConsoleMode(item),
          osIcon: item.osIcon || 'Windows.svg',
          generation: item.generation ?? item.gen ?? 2
        }))
      });
      return;
    }
    const ctrl = await loadConsoleCtrl();
    if (cache !== serverAdapter.state.vmDetailsByVm) return;
    if (autoOpen && (appCtx.getVm()?.id !== vm.id || ctrl.hasOpenVm(vm.id))) return;
    ctrl.openTab({ ...vm, mode, serverMode: serverAdapter.state.mode }, state.advSettingsByVm[vm.id] || state.advSettings);
  }

  const closeNoticeModal = () => {
    closeNoticeDetailsModal();
  };

  function syncParentStateAll() {
    appCtx.notifyParentGpuState();
    appCtx.notifyParentHostState();
  }

  function rerenderForLanguageChange() {
    state.language = getLangPreference();
    state.uiLang = isEnglish() ? 'en' : 'zh';
    applyStaticI18n(document.querySelector('.ui-workbench-page') || document);

    appCtx.updateRemoteNavIndicator(serverAdapter.state);
    appCtx.renderVmList();
    appCtx.renderDashboardSummary();
    appCtx.renderPageTabs();
    renderActiveWorkspace();
    if (state.navTarget === 'host' && hostMod) hostMod.renderHostPage();
    if (state.navTarget === 'remote') {
      const pageRemote = document.getElementById('pageRemote');
      if (pageRemote) renderRemotePage(pageRemote, serverAdapter);
    }
    if (state.navTarget === 'settings') appCtx.renderAppSettingsPage();
    consoleCtrl?.syncLanguage?.();
  }

  const appCtx = {};
  Object.assign(appCtx, {
    DEFAULT_HOST_OVERVIEW_CANDIDATE,
    EMPTY_LIVE_VM,
    UNIFIED_VM_PATH_FALLBACKS: VM_PATH_PRESETS,
    applyAccentVariables,
    demoSnapshots,
    emitConsoleSync,
    escapeHtmlText,
    fixtureTransport,
    getContrastOnColor,
    getRecommendedSecureBootTemplate,
    getVmAutoOpenConsole,
    getVmDefaultConsoleMode,
    getVmEnhancedQuality,
    loadCheckpointMod,
    loadComputeMod,
    loadDevicesMod,
    loadHostMod,
    closeNoticeDetailsModal,
    openNoticeDetailsModal,
    openVmConsole,
    persistVmConsolePrefs,
    preferredConsoleMode,
    readCachedVmConsoleFeatures,
    renderActiveWorkspace,
    rerenderForLanguageChange,
    resolveAppDefaultVmPath,
    setVmAutoOpenConsole,
    setVmDefaultConsoleMode,
    setVmEnhancedQuality,
    hasActiveEnhancedConsole,
    showNotice,
    state,
    switchNavigationTarget,
    toggleVmPower,
    winEl
  });

  Object.defineProperties(appCtx, {
    activeVms: { get: () => activeVms, set: (v) => { activeVms = v; }, enumerable: true },
    checkpointMod: { get: () => checkpointMod, set: (v) => { checkpointMod = v; }, enumerable: true },
    computeMod: { get: () => computeMod, set: (v) => { computeMod = v; }, enumerable: true },
    consoleCtrl: { get: () => consoleCtrl, set: (v) => { consoleCtrl = v; }, enumerable: true },
    devicesMod: { get: () => devicesMod, set: (v) => { devicesMod = v; }, enumerable: true },
    hostMod: { get: () => hostMod, set: (v) => { hostMod = v; }, enumerable: true },
    serverAdapter: { get: () => serverAdapter, set: (v) => { serverAdapter = v; }, enumerable: true },
    settingsRenderToken: { get: () => settingsRenderToken, set: (v) => { settingsRenderToken = v; }, enumerable: true }
  });

  const vmDataSync = createVmDataSync(appCtx);
  const vmList = createVmList(appCtx);
  createVmSummary(appCtx);
  createVmOverview(appCtx);
  const vmSettingsCore = createVmSettingsCore(appCtx);
  createVmSettingsProcessor(appCtx);
  createVmSettingsTabs(appCtx);
  createVmAddRunner(appCtx);
  const vmAddView = createVmAddView(appCtx);
  appCtx.extensions = createExtensions(appCtx);
  const appSettings = createAppSettings(appCtx);
  const shellSync = createShellSync(appCtx);

  vmDataSync.mount();
  appCtx.extensions.start();

  vmList.mount();

  vmSettingsCore.mount();

  // Bind Top-level UI Events
  document.getElementById('paneToggleBtn')?.addEventListener('click', () => {
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (!navView) return;
    if (navView.classList.contains('minimal')) {
      const open = navView.classList.toggle('minimal-open');
      if (backdrop) backdrop.hidden = !open;
    } else if (navView.classList.contains('compact-overlay')) {
      const open = navView.classList.toggle('overlay-open');
      if (backdrop) backdrop.hidden = !open;
    } else {
      navView.classList.toggle('compact');
      appCtx.layoutDynamicGrids();
      setTimeout(appCtx.layoutDynamicGrids, 180);
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) requestAnimationFrame(() => appCtx.ensureSelectedTabVisible(bar));
    }
  });

  document.getElementById('navDrawerBackdrop')?.addEventListener('click', () => {
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (navView) navView.classList.remove('minimal-open', 'overlay-open');
    if (backdrop) backdrop.hidden = true;
  });

  document.querySelectorAll('[data-nav-target]').forEach((item) => {
    item.addEventListener('click', () => {
      switchNavigationTarget(item.getAttribute('data-nav-target'));
    });
  });

  vmAddView.mount();

  document.getElementById('vmPowerDropBtn')?.addEventListener('click', (e) => {
    e.stopPropagation();
    const flyout = document.getElementById('vmPowerFlyout');
    if (flyout) flyout.hidden = !flyout.hidden;
  });

  document.querySelectorAll('[data-power-action]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const act = btn.getAttribute('data-power-action');
      const flyout = document.getElementById('vmPowerFlyout');
      if (flyout) flyout.hidden = true;
      const vm = appCtx.getVm();
      if (!vm || vm._empty) return;
      const mapAct = { restart: 'Restart', pause: 'Suspend', save: 'Save', turnoff: 'TurnOff', shutdown: 'Stop' };
      const resolved = mapAct[act];
      if (resolved) {
        void executePowerCommand(vm, resolved);
      }
    });
  });

  document.getElementById('metricCpuCard')?.addEventListener('click', () => {
    state.selectedResource = 'cpu';
    appCtx.renderOverview();
  });

  document.getElementById('metricMemCard')?.addEventListener('click', () => {
    state.selectedResource = 'mem';
    appCtx.renderOverview();
  });

  document.getElementById('vmNoticeCloseBtn')?.addEventListener('click', () => {
    const banner = document.getElementById('vmNoticeBanner');
    clearTimeout(noticeTimer);
    noticeTimer = null;
    if (banner) banner.hidden = true;
    closeNoticeModal();
  });

  document.getElementById('vmNoticeDetailsBtn')?.addEventListener('click', () => {
    openNoticeDetailsModal();
  });

  bindNoticeDetailsModal(document);

  appSettings.mount();

  shellSync.mount();

  window.addEventListener('exhyperv:wow-init', syncParentStateAll);

  if (window.__WOW_APP_READY__) {
    syncParentStateAll();
  }

  window.addEventListener('exhyperv:wow-message', (event) => {
    const msg = (/** @type {CustomEvent} */ (event)).detail;
    if (!msg || typeof msg !== 'object') return;
    if ((msg.channel === 'exhyperv:console-need-ticket' || msg.channel === 'exhyperv:console-check') && msg.from !== 'host') return;
    if (msg.channel === 'exhyperv:host-candidate') {
      appCtx.applyHostCandidatePayload(msg.payload);
    } else if (msg.channel === 'exhyperv:gpu-candidate') {
      appCtx.applyGpuCandidateData(msg.payload);
    } else if (msg.channel === 'exhyperv:console-power') {
      void handleConsolePowerMessage(msg, { activeVms, appCtx, serverAdapter, executePowerCommand, updateDemoVmPower, renderActiveWorkspace });
    } else if (msg.channel === 'exhyperv:console-check' && typeof msg.payload?.vmId === 'string') {
      const { cid, requestId, vmId } = msg.payload;
      const reply = reason => appCtx.emitHostAppEvent('exhyperv:console-check-reply', { cid, requestId, reason });
      if (!serverAdapter.isLive || !activeVms.some(vm => vm.id === vmId)) reply(t('极致会话暂时不可用'));
      else void checkExternalSession(vmId).then(reply, () => reply(t('极致会话暂时不可用')));
    } else if (msg.channel === 'exhyperv:console-need-ticket' && msg.payload && typeof msg.payload === 'object') {
      if (serverAdapter.isLive) {
        serverAdapter
          .issueConsoleTicket(msg.payload.vmId, msg.payload.mode, msg.payload.watchOnly === true, msg.payload.ceiling)
          .then((conn) => {
            appCtx.emitHostAppEvent('exhyperv:console-ticket-reply', {
              cid: msg.payload.cid,
              requestId: msg.payload.requestId,
              serverMode: 'live',
              serverUrl: conn?.serverUrl || '',
              protocol: conn?.protocol,
              rights: conn?.rights,
              backendId: conn?.backendId,
              extension: conn?.extension,
              supportedEncodings: conn?.supportedEncodings,
              wsTicket: conn?.ticket || ''
            });
          })
          .catch((err) => {
            appCtx.emitHostAppEvent('exhyperv:console-ticket-reply', {
              cid: msg.payload.cid,
              requestId: msg.payload.requestId,
              serverMode: 'error',
              error: err?.message || t('获取控制台连接票据失败')
            });
          });
      } else {
        appCtx.emitHostAppEvent('exhyperv:console-ticket-reply', {
          cid: msg.payload.cid,
          requestId: msg.payload.requestId,
          serverMode: 'demo',
          serverUrl: '',
          wsTicket: ''
        });
      }
    }
  });

  window.addEventListener('message', (event) => {
    if (event.origin !== window.location.origin) return;
    if (event.source !== window.parent) return;
    const raw = event.data;
    if (!raw || typeof raw !== 'object') return;
    if (
      (raw.protocol === 'win11-app/v1' && raw.type === 'w11:init') ||
      raw.type === 'exhyperv-gpu-request-sync'
    ) {
      syncParentStateAll();
      return;
    }

    if (
      raw.protocol === 'win11-app/v1' &&
      raw.type === 'w11:app-message' &&
      raw.channel === 'exhyperv:host-candidate'
    ) {
      appCtx.applyHostCandidatePayload(raw.payload);
      return;
    }

    if (
      raw.protocol === 'win11-app/v1' &&
      raw.type === 'w11:app-message' &&
      raw.channel === 'exhyperv:gpu-candidate'
    ) {
      appCtx.applyGpuCandidateData(raw.payload);
    } else if (raw.type === 'exhyperv-gpu-candidate') {
      appCtx.applyGpuCandidateData(raw);
    }
  });

  onLanguageChange(() => {
    const nextPref = getLangPreference();
    const nextShort = isEnglish() ? 'en' : 'zh';
    if (state.language === nextPref && state.uiLang === nextShort) return;
    rerenderForLanguageChange();
  });

  // Initial render
  applyStaticI18n(document.querySelector('.ui-workbench-page') || document);

  appCtx.hydrateDemoVms(activeVms);

  appCtx.activateDemoVm(state.selectedVmId);

  const initialActiveVm = appCtx.getVm();
  if (initialActiveVm && !initialActiveVm.fixtureConditions) {
    appCtx.ensureDemoMemoryRangeActive(initialActiveVm);
  }

  applyAccentVariables();

  appCtx.renderVmList();

  appCtx.renderDashboardSummary();

  appCtx.renderPageTabs();

  renderActiveWorkspace();

  try {
    const qp = new URLSearchParams(window.location.search);
    const previewPayload = {};
    const qStoragePreset = qp.get('storagePreset');
    const qStorageStyle = qp.get('storageStyle');
    const qMockVmCount = qp.get('mockVmCount');
    const qMockGpuCount = qp.get('mockGpuCount');
    if (qStoragePreset) previewPayload.mockStoragePreset = qStoragePreset;
    if (qStorageStyle) previewPayload.storageStyle = qStorageStyle;
    if (qMockVmCount) previewPayload.mockVmCount = qMockVmCount;
    if (qMockGpuCount) previewPayload.mockGpuCount = qMockGpuCount;
    if (Object.keys(previewPayload).length > 0) {
      appCtx.applyHostCandidatePayload(previewPayload);
    }
  } catch {}

  if (window.location?.hash === '#settings/extensions') {
    state.appSettingsSub = 'extensions';
    switchNavigationTarget('settings');
  }
}
