import {
  CHECKPOINT_NODES,
  HOST_GPUS,
  INITIAL_BOOT_ENTRIES,
  INITIAL_GPU_ASSIGNMENTS,
  INITIAL_GPU_PARTITIONS,
  INITIAL_PCIE_DEVICES,
  INITIAL_SERIAL_PORTS,
  INITIAL_STORAGE_ITEMS,
  INITIAL_VTPM_BY_VM,
  MEMORY_SECTIONS,
  MERGED_SUBNAV_GROUPS,
  PAGE_TABS,
  PROCESSOR_SECTIONS,
  VM_ITEMS,
  createDemoVmsForFixture
} from './ui-design-data.js';
import {
  createFixtureTransport,
  resolveFixturePresetName
} from './fixture-transport.js';
import {
  applyStaticI18n,
  getLangPreference,
  isEnglish,
  onLanguageChange,
  t,
  tf,
  tk
} from './i18n.js';
import { isVmPoweredOff } from './vm-state.js';
import { renderRemotePage } from './remote-page.js';
import { createVmDataSync } from './app/vm-data-sync.js';
import { createVmList } from './app/vm-list.js';
import { createVmSummary } from './app/vm-summary.js';
import { createVmOverview } from './app/vm-overview.js';
import { createVmSettingsCore } from './app/vm-settings-core.js';
import { createVmSettingsProcessor } from './app/vm-settings-processor.js';
import { createVmSettingsTabs } from './app/vm-settings-tabs.js';
import { createVmAddRunner } from './app/vm-add-runner.js';
import { createVmAddView } from './app/vm-add-view.js';
import { createAppSettings } from './app/app-settings.js';
import { createShellSync } from './app/shell-sync.js';
import {
  bindNoticeDetailsModal,
  closeNoticeDetailsModal,
  formatNoticePayload,
  openNoticeDetailsModal,
  setLastNoticeFullText
} from './notice-modal.js';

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
    topoEdgeMode: 'consumer-color',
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
    if (!state.showExtensionEntries && raw === 'External') return 'RdpBasic';
    return raw === 'External' || raw === 'RdpEnhanced' ? raw : 'RdpBasic';
  }

  function persistVmConsolePrefs() {
    try { localStorage.setItem('exhyperv.console.vmPreferences', JSON.stringify(state.vmConsolePrefs || {})); } catch {}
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
      try { localStorage.setItem('exhyperv.console.defaultBackend', safeMode); } catch {}
      return;
    }
    const id = String(vmId);
    state.vmConsolePrefs = { ...(state.vmConsolePrefs || {}), [id]: { ...(state.vmConsolePrefs?.[id] || {}), defaultConsoleMode: safeMode } };
    persistVmConsolePrefs();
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
          getShowExtensionEntries: () => state.showExtensionEntries,
          getDefaultPowerAction: () => state.defaultPowerAction || 'Shutdown',
          getServerConnection: (vm, mode, watchOnly, ceiling) => (serverAdapter.isLive ? serverAdapter.issueConsoleTicket(vm.id, mode, watchOnly, ceiling) : Promise.resolve(null)),
          isExternalExtensionAvailable: () => !serverAdapter.isLive || Boolean(serverAdapter.state.serverInfo?.extensionBackends?.length > 0),
          executeVmPowerAction: async (vmId, action) => {
            if (!serverAdapter.isLive) return false;
            await serverAdapter.executeVmPower(vmId, action);
            return true;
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

  const UNIFIED_VM_PATH_KEY = 'exhyperv.unifiedVmPath';

  const UNIFIED_VM_PATH_FALLBACKS = ['C:\\Hyper-V', 'D:\\Hyper-V', 'E:\\Hyper-V'];

  function resolveAppDefaultVmPath() {
    if (serverAdapter?.isLive) {
      const snapPath = serverAdapter.state?.liveHostSnapshot?.saved?.defaultVmPath;
      if (snapPath) return snapPath;
      const optPath = state?.vmAddLiveOptions?.defaultVmPath;
      if (optPath) return optPath;
    }
    const fromHost = hostMod?.getHostDefaultVmPath?.();
    if (fromHost) return fromHost;
    try {
      const saved = typeof localStorage !== 'undefined' ? localStorage.getItem(UNIFIED_VM_PATH_KEY) : '';
      if (saved && saved.trim()) return saved.trim();
    } catch {
      // Ignore storage access failures in restricted environments.
    }
    return UNIFIED_VM_PATH_FALLBACKS[0];
  }

  function getRecommendedSecureBootTemplate(osName) {
    return String(osName || 'Windows') === 'Windows' ? 'MicrosoftWindows' : 'MicrosoftUEFICertificateAuthority';
  }

  const state = {
    navTarget: 'vm',
    selectedVmId: initialSelectedVmId,
    vmAddOpen: false,
    vmAddLevel: 'basic', // 'basic' | 'advanced'
    vmAddStep: 1, // 1: 准备安装媒介 | 2: 配置虚拟机 | 3: 创建虚拟机 | 4: 安装系统
    vmAddError: '',
    vmAddConfigExpanded: false,
    vmAddHostArch: fixtureTransport.host?.isArm64 === false ? 'x64' : 'arm64', // 'arm64' | 'x64'
    vmAddLiveOptions: null,
    vmAddLiveOptionsUrl: '',
    vmAddLiveOptionsPending: false,
    vmAddLiveProbe: null, // { isoPath, generation, probe }
    vmAddDropVariant: 'pair', // 'pair' | 'stack' | 'frameless'
    vmAddProgressVariant: 'flow-energy', // 'flow-energy' | 'ring-focus' | 'win11-line' | 'horizontal-stepper' | 'split-card' | 'bento-summary' | 'stage-console'
    vmAddFlowIconMode: 'screen-inside', // 'media-to-os' | 'merge-to-os' | 'stack-fusion' | 'screen-inside'
    vmAddCompareAll: false,
    vmAddCompareFlowIcons: false,
    vmAddCreate: {
      runToken: 0,
      status: 'idle', // 'idle' | 'creating' | 'success' | 'error'
      simOutcome: 'success', // 'success' | 'name-conflict' | 'disk-error' | 'tpm-error'
      loopPreview: false,
      startedAt: 0,
      elapsedMs: 0,
      progress: 0,
      createdVmId: '',
      actualName: '',
      nameAdjusted: false,
      homeDir: '',
      diskPath: '',
      switchLabel: '',
      stages: [],
      failedStageTitle: '',
      errorMessage: '',
      errorHint: '',
      rollbackSummary: '',
      retainedPaths: [],
      liveCreationReceipt: null
    },
    vmAddInstall: {
      runToken: 0,
      phase: 'config', // 'config' | 'installing' | 'done' | 'error'
      sourceKey: '',
      edition: '',
      language: '',
      multiLangDemo: false,
      username: 'Admin',
      password: '',
      showPassword: false,
      bypassChecks: true,
      autoLogon: true,
      livePreview: (() => {
        try { return localStorage.getItem('exhyperv.wow.installLivePreview') !== '0'; }
        catch { return true; }
      })(),
      loopPreview: false,
      progress: 0,
      stageText: '',
      errorMessage: ''
    },
    vmAddDraft: {
      osKey: 'win11', // 'win11' | 'win10' | 'linux' | 'other'
      osType: 'Windows', // matched from OS_TYPES
      sourceFile: '', // selected or dropped file path
      sourceKind: '', // '' | 'iso' | 'disk' | 'esd' | 'empty'
      name: 'NewVM',
      path: resolveAppDefaultVmPath(),
      manualPathEdited: false,
      diskMode: 'iso', // 'iso' | 'existing' | 'empty'
      isoPath: '',
      diskSizeGb: 128,
      diskType: 'Dynamic', // 'Dynamic' | 'Fixed'
      existingDiskPath: '',
      createDiffDisk: false,
      cpuCount: 4,
      memoryGb: 4,
      switchName: 'Default Switch',
      switchId: '',
      _switchInitUrl: '',
      startAfterCreate: true,
      quantity: 1,
      generation: 2,
      version: '12.3',
      secureBoot: true,
      secureBootTemplate: 'MicrosoftWindows',
      tpm: true,
      dynamicMemory: true,
      nestedVirtualization: false,
      snapshotsEnabled: true,
      isolation: 'Disabled',
      igvmPath: '',
      storeDisksWithVm: true
    },
    searchQuery: '',
    activeTabKey: 'overview',
    deviceSubKey: 'gpu',
    advancedSubKey: 'power',
    consoleSubTab: 'general',
    tailOrder: 'checkpoints-first',
    advSettings: {
      secureBoot: true,
      secureBootTemplate: 'Microsoft Windows',
      tpmEnabled: true,
      encryptState: false,
      shielding: false,
      bindHostTpm: false,
      vbsOptOut: false,
      migratableDisabled: false,
      fullScsi: false,
      numLock: false,
      consoleSupport: true,
      consoleClipboard: true,
      consoleAudioOutput: true,
      consoleAudioInput: true,
      resolution: tk('默认'),
      lockOnDisconnect: false,
      hibernation: false,
      turnOffOnRestart: false,
      batteryPassthrough: true
    },
    uiLang: isEnglish() ? 'en' : 'zh',
    enShort: false,
    selectedResource: 'cpu', // 'cpu' | 'mem'
    overviewLayout: 'tm-adaptive', // 'tm-adaptive' | 'original'
    vmScreenPreviewMode: 'hover', // 'hover' | 'click' | 'overview'
    vmScreenPreviewOpen: false,
    vmScreenRefreshSeq: 1,
    stressDataMode: false,
    tcSelected: { kind: 'cpu', idx: 0 },
    selectedDeviceTab: 0,    // 0: 显卡, 1: 存储, 2: 网卡
    selectedGpuIdx: 0,
    selectedDiskIdx: 0,
    selectedNetIdx: 0,
    processorSectionIdx: 0,
    memorySectionIdx: 0,
    affinityMask: new Set([0, 1, 2, 3, 4, 5, 6, 7]),
    storageItems: structuredClone(INITIAL_STORAGE_ITEMS),
    storageItemsByVm: {
      'vm-test': structuredClone(INITIAL_STORAGE_ITEMS)
    },
    storageMode: 'list', // 'list' | 'add' | 'progress'
    storageAddIntent: 'existing', // 'existing' | 'new-disk' | 'new-iso' | 'physical'
    storageInlineEditIdx: null,
    storageForm: {
      driveType: 'HardDisk',
      sourceMode: 'existing',
      mediaSource: 'Virtual',
      operation: 'Existing',
      filePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      existingFilePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      newDiskPath: 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx',
      isoPath: '',
      sizeGb: '128',
      vhdType: 'Dynamic',
      sectorFormat: 'Default',
      blockSize: 'Default',
      parentPath: '',
      showAdvancedDiskOptions: false,
      isoSourceDir: 'C:\\Drivers\\Qualcomm_GPU',
      isoVolumeLabel: 'Qualcomm_GPU',
      isoOutputPath: 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso',
      isoOutputCustom: false,
      physicalKind: 'disk',
      selectedPhysicalDiskNumber: 1,
      selectedPhysicalOpticalId: 'opt-0',
      autoLocation: true,
      controllerType: 'SCSI',
      controllerNumber: 0,
      location: 3
    },
    gpuMode: 'list', // 'list' | 'select' | 'deploy'
    gpuVariant: 'tiles', // 'expander' | 'tiles' | 'compact' | 'layered'
    gpuAddPlacement: 'list-bottom-row', // 'list-bottom-row' | 'below-right' | 'floating-fab' | 'tabs-right'
    gpuAddBtnStyle: 'secondary-icon-text', // 'accent-icon-text' | 'accent-text' | 'accent-circle' | 'round-icon' | 'secondary-icon-text'
    gpuIconStyle: 'vector', // 'fluent' | 'vector'
    gpuDriverMismatch: true,
    gpuUpdateIcon: 'upgrade-base',
    gpuUpdateColor: 'white', // 'white' | 'accent' | 'red'
    selectedHostGpuId: HOST_GPUS[0].id,
    installGpuDrivers: true,
    gpuDeployMode: 'add-with-drivers',
    gpuDeployTargetOs: null,
    gpuLinuxBundleSource: 'online',
    gpuLinuxLocalBundlePath: '',
    gpuLinuxLocalFile: null,
    gpuLinuxBundleInspect: null,
    gpuDeployBundleError: '',
    gpuDeployProgressPhase: null,
    gpuDeployDecision: 'SelectPartition',
    gpuSelectedPartitionId: INITIAL_GPU_PARTITIONS[0].id,
    gpuLogExpanded: false,
    gpuAssignmentsByVm: {
      'vm-test': structuredClone(INITIAL_GPU_ASSIGNMENTS),
      'vm-win11-arm64': structuredClone(INITIAL_GPU_ASSIGNMENTS),
      'vm-win7-gen1': []
    },
    netVlanMode: 'Access',
    nicVariant: 'unified', // 'unified' | 'inline-converged' | 'pill-tabs' | 'legacy'
    nicScenario: 'single', // 'single' | 'multi' | 'empty'
    nicMode: 'list', // 'list' | 'add' | 'policy'
    nicHostSwitches: 'one', // 'one' | 'many' | 'none'
    nicEditTargetId: null,
    nicPolicyTab: 'connection',
    nicAdvLabel: tk('策略'),
    nicAdvIcon: 'E71C',
    networkAdaptersByVm: {},
    bootEntries: structuredClone(INITIAL_BOOT_ENTRIES),
    serialPortsByVm: {
      'vm-test': structuredClone(INITIAL_SERIAL_PORTS),
      'vm-win11-arm64': structuredClone(INITIAL_SERIAL_PORTS),
      'vm-win7-gen1': structuredClone(INITIAL_SERIAL_PORTS)
    },
    vtpmByVm: structuredClone(INITIAL_VTPM_BY_VM),
    vtpmMode: 'main',
    vtpmSettingsTab: 'keys',
    vtpmConfirmDisable: false,
    pcieDevicesByVm: {
      'vm-test': [
        {
          id: 'pcie-nic-test',
          hostId: 'host-pcie-nic',
          name: 'Intel(R) Ethernet Controller I226-V',
          classType: 'Net',
          glyph: '\uE774',
          guestMode: '0',
          instanceId: 'PCI\\VEN_8086&DEV_125C&SUBSYS_00008086\\6&3B912A&0&0010',
          path: 'PCIROOT(0)#PCI(0201)#PCI(0000)',
          vendor: 'Intel Corporation',
          expanded: false
        }
      ],
      'vm-win11-arm64': structuredClone(INITIAL_PCIE_DEVICES),
      'vm-win7-gen1': []
    },
    checkpointSelectedId: 'node-current',
    checkpointCandidate: 'c-brand-matte', // 'c-brand-matte' | 'c-iso-chain' | 'a-vm-desktop' | 'a-console-shell'
    checkpointFocusId: 'node-root',
    checkpointPanX: 0,
    checkpointPanY: 0,
    checkpointMenuOpenId: null,
    checkpointCreatePopover: false,
    checkpointActiveBranchIdx: 0,
    checkpointExpandedBranches: {},
    checkpointShowThumbs: true,
    checkpointSearch: '',
    checkpointFilter: 'all', // 'all' | 'active' | 'historical-disk'
    checkpointZoom: 1,
    checkpointNewMode: 'standard', // 'standard' | 'production'
    checkpointNewName: '',
    checkpointConfirmAction: null, // null | 'restore' | 'merge' | 'delete'
    checkpointRenaming: false,
    checkpointNodes: structuredClone(CHECKPOINT_NODES),
    checkpointEnabled: true,
    appSettingsLayout: 'subnav', // 'subnav' | 'centered-expander'
    appSettingsSub: 'appearance',
    useThemeAccentForHeader: true,
    accentHex: '#4CC2FF',
    themeMode: 'default',
    language: getLangPreference(),
    autoStartMode: 'off', // 'off' | 'normal' | 'silent'
    closeBehavior: 'exit', // 'exit' | 'tray'
    autoOpenConsole: false,
    showExtensionEntries: (() => {
      try {
        return localStorage.getItem('exhyperv.extensions.showEntries') !== '0';
      } catch {}
      return true;
    })(),
    defaultConsoleMode: (() => {
      try {
        const showExt = localStorage.getItem('exhyperv.extensions.showEntries') !== '0';
        const saved = localStorage.getItem('exhyperv.console.defaultBackend');
        if (saved === 'External' && showExt) return 'External';
        if (saved === 'RdpEnhanced') return 'RdpEnhanced';
      } catch {}
      return 'RdpBasic';
    })(),
    vmConsolePrefs: (() => {
      try {
        const raw = localStorage.getItem('exhyperv.console.vmPreferences');
        const parsed = raw ? JSON.parse(raw) : null;
        if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) return parsed;
      } catch {}
      return {};
    })(),
    defaultPowerAction: (() => {
      try {
        const saved = localStorage.getItem('exhyperv.defaultPowerAction') || localStorage.getItem('exhyperv.console.defaultPowerAction');
        if (saved === 'Save' || saved === 'Shutdown') return saved;
      } catch {}
      return 'Shutdown';
    })(),
    hasLoadedLiveVms: false,
    procStatesByVm: {},
    memStatesByVm: {},
    affinityReselectByVm: {},
    powerPendingByVm: {},
    deletingVmIds: new Set(),
    loggingEnabled: true,
    verboseDiagnostics: false,
    autoCheckUpdate: true,
    aboutExpanded: true,
    updateStatusText: tk('当前已是最新版本'),
    isaVariant: 'single-row-equal',
    isaMigDesign: 'three-way',
    isaMigTerms: 'friendly',
    isaLegacyName: tk('老旧系统兼容'),
    isaByVm: {},
    computeVariant: 'energy-fader',
    computeThumbStyle: 'slim-bar',
    computeActionMode: 'winui-rect',
    noticeMode: 'toast',
    memComputeLayoutMode: '2-1-3',
    memDynamicOffMode: 'disable',
    memSmartPagingAlert: false,
    singleChartHeight: 136,
    diskCandidate: 'a', // 'a' | 'b' | 'c'
    isoChartMode: 'single', // 'single' | 'dual'
    storageAddVariant: 'pivot-2x3', // 'pivot-2x3' | 'pivot-3x2' | 'matrix-card'
    diskCapLayout: 'header-edge-6', // 'header-edge-6' | 'header-edge-8' | 'header-edge' | 'bar-only' | 'bar-pct'
    diskPreviewMode: 'virtual', // 'virtual' | 'fixed' | 'differencing' | 'iso' | 'physical' | 'stale'
    netPreviewMode: 'connected', // 'connected' | 'bridge' | 'disconnected'
    netCandidate: 'a', // 'a' | 'b' | 'c'
    netHeaderMode: 'switch-ip', // 'switch-ip' | 'adapter-switch'
    diskParts: {
      slotInSub: false,
      iops: false,
      errorAlert: false
    },
    computeFlags: {
      jumboSize: false,
      valTopRight: true,
      showSteppers: false,
      showEquivalent: false,
      dragTooltip: true,
      weightPresetMode: false
    },
    computeByVm: {},
    memoryByVm: {},
    bootEntriesByVm: {},
    checkpointNodesByVm: {},
    checkpointEnabledByVm: {},
    advSettingsByVm: {},
    pcieSettingsByVm: {},
    fixturePresetId: activeFixturePresetId,
    demoVmDetailsByVm: {},
    hostLogicalCores: fixtureTransport.host?.logicalCores || 12,
    hostCpuModel: fixtureTransport.host?.cpuModel || '',
    _hydratedVmId: ''
  };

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

  function applyAccentVariables() {
    const isLight = winEl.getAttribute('data-theme') === 'light';
    const effectiveAccent = state.useThemeAccentForHeader ? state.accentHex : (isLight ? '#5A5A5A' : '#BEBEBE');
    const rgb = hexToRgbTuple(effectiveAccent);
    winEl.style.setProperty('--VmAccentColor', effectiveAccent);
    winEl.style.setProperty('--VmAccentRgb', rgb);
    winEl.style.setProperty('--VmAccentBrush', effectiveAccent);
    if (state.useThemeAccentForHeader) {
      winEl.style.setProperty('--VmHeaderCheckedBrush', state.accentHex);
      winEl.style.setProperty('--VmHeaderForegroundBrush', getContrastOnColor(state.accentHex));
    } else {
      winEl.style.setProperty('--VmHeaderCheckedBrush', isLight ? '#E9E9E9' : '#393939');
      winEl.style.setProperty('--VmHeaderForegroundBrush', isLight ? '#000000' : '#FFFFFF');
    }
    winEl.style.setProperty('--VmChartFillBrush', `rgba(${rgb}, 0.25)`);
    winEl.style.setProperty('--VmGpuChartFillBrush', `rgba(${rgb}, 0.40)`);
    const colorText = document.getElementById('settingsColorValueText');
    if (colorText) {
      colorText.textContent = state.useThemeAccentForHeader ? state.accentHex : t('中性灰');
    }
    const accentSwitch = document.getElementById('settingsAccentSwitch');
    if (accentSwitch) {
      accentSwitch.classList.toggle('on', state.useThemeAccentForHeader);
      accentSwitch.setAttribute('aria-checked', String(state.useThemeAccentForHeader));
    }
    const accentSwitchLabel = document.getElementById('settingsAccentSwitchLabel');
    if (accentSwitchLabel) {
      accentSwitchLabel.textContent = state.useThemeAccentForHeader ? t('开启') : t('关闭');
    }
    const paletteRow = document.getElementById('settingsPaletteRow');
    if (paletteRow) {
      paletteRow.classList.toggle('is-disabled', !state.useThemeAccentForHeader);
    }
    document.querySelectorAll('[data-swatch-hex]').forEach((btn) => {
      const hex = btn.getAttribute('data-swatch-hex') || '';
      const active = hex.toUpperCase() === state.accentHex.toUpperCase();
      const chk = btn.querySelector('.swatch-check');
      if (chk) chk.style.visibility = active ? 'visible' : 'hidden';
    });
    consoleCtrl?.syncTheme();
  }

  let noticeTimer = null;

  let inlineNoticeTimer = null;

  function showNotice(message, severity = 'success', options = null) {
    const toast = document.getElementById('vmSuccessToast');
    const toastTxt = document.getElementById('vmSuccessToastText');
    const banner = document.getElementById('vmNoticeBanner');
    const bannerTxt = document.getElementById('vmNoticeBannerText');
    const bannerIcon = document.getElementById('vmNoticeBannerIcon');
    const detailsBtn = document.getElementById('vmNoticeDetailsBtn');
    const mode = state.noticeMode || 'toast';

    if (noticeTimer) {
      clearTimeout(noticeTimer);
      noticeTimer = null;
    }
    if (inlineNoticeTimer) {
      clearTimeout(inlineNoticeTimer);
      inlineNoticeTimer = null;
    }

    const fallbackText = options && typeof options === 'object' && options.fallback ? String(options.fallback) : t('操作失败');
    const formatted = formatNoticePayload(message, fallbackText);
    const hasAction = Boolean(options && typeof options === 'object' && options.actionLabel && typeof options.onAction === 'function');
    const useToast = severity === 'success' && mode !== 'banner' && !hasAction;
    if (useToast && toast && toastTxt) {
      if (banner) banner.hidden = true;
      closeNoticeDetailsModal();
      toastTxt.textContent = formatted.summary;
      toast.hidden = false;
      noticeTimer = setTimeout(() => {
        toast.hidden = true;
      }, 2600);
      if (typeof noticeTimer?.unref === 'function') noticeTimer.unref();
      return;
    }

    if (toast) toast.hidden = true;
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

    const dedicatedHost = document.getElementById('vmNoticeActionHost');
    const actionsHost = dedicatedHost || detailsBtn?.parentElement || banner.querySelector('.winui-floating-banner-actions');
    document.getElementById('vmNoticeActionBtn')?.remove();
    if (dedicatedHost) {
      dedicatedHost.replaceChildren();
      dedicatedHost.hidden = !hasAction;
    }
    if (hasAction && actionsHost) {
      const actionBtn = document.createElement('button');
      actionBtn.type = 'button';
      actionBtn.id = 'vmNoticeActionBtn';
      actionBtn.className = 'winui-btn winui-floating-banner-details';
      actionBtn.textContent = String(options.actionLabel);
      actionBtn.addEventListener('click', () => {
        try { options.onAction(); } catch {}
      });
      if (!dedicatedHost && detailsBtn && detailsBtn.parentElement === actionsHost) {
        actionsHost.insertBefore(actionBtn, detailsBtn);
      } else {
        actionsHost.appendChild(actionBtn);
      }
    }

    banner.hidden = false;
    if (detailsBtn) {
      detailsBtn.hidden = !explicitOverflow;
      requestAnimationFrame(() => {
        if (!banner.hidden) {
          detailsBtn.hidden = !(explicitOverflow || bannerTxt.scrollWidth > bannerTxt.clientWidth + 1);
        }
      });
    }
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
        hostMod.renderHostPage();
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
        if (typeof previousFocus?.focus === 'function') previousFocus.focus();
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
    let liveConn = null;
    if (serverAdapter.isLive) {
      try {
        if (!state.advSettingsByVm[vm.id]) {
          await serverAdapter.loadVmDetails(vm.id);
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
    UNIFIED_VM_PATH_FALLBACKS,
    applyAccentVariables,
    demoSnapshots,
    emitConsoleSync,
    escapeHtmlText,
    fixtureTransport,
    getContrastOnColor,
    getRecommendedSecureBootTemplate,
    getVmAutoOpenConsole,
    getVmDefaultConsoleMode,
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
  const appSettings = createAppSettings(appCtx);
  const shellSync = createShellSync(appCtx);

  vmDataSync.mount();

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
    const msg = event.detail;
    if (!msg || typeof msg !== 'object') return;
    if (msg.channel === 'exhyperv:console-need-ticket' && msg.from !== 'host') return;
    if (msg.channel === 'exhyperv:host-candidate') {
      appCtx.applyHostCandidatePayload(msg.payload);
    } else if (msg.channel === 'exhyperv:gpu-candidate') {
      appCtx.applyGpuCandidateData(msg.payload);
    } else if (msg.channel === 'exhyperv:console-power') {
      void handleConsolePowerMessage(msg, { activeVms, appCtx, serverAdapter, executePowerCommand, updateDemoVmPower, renderActiveWorkspace });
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
