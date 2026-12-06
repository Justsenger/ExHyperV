import {
  OS_TYPES,
  PAGE_TABS,
  MERGED_SUBNAV_GROUPS,
  renderNpuIconSvg,
  VM_ITEMS,
  PROCESSOR_SECTIONS,
  MEMORY_SECTIONS,
  INITIAL_STORAGE_ITEMS,
  HOST_PHYSICAL_DISKS,
  HOST_OPTICAL_DRIVES,
  INITIAL_GPU_ASSIGNMENTS,
  HOST_GPUS,
  INITIAL_GPU_PARTITIONS,
  INITIAL_BOOT_ENTRIES,
  INITIAL_SERIAL_PORTS,
  INITIAL_VTPM_BY_VM,
  INITIAL_PCIE_DEVICES,
  HOST_PCIE_DEVICES,
  CHECKPOINT_NODES,
  storageItemsToVmDisks,
  formatVmSummaryConfigText,
  createNicAdapterState,
  networkItemsToVmAdapters
} from './ui-design-data.js';
import { networkScale, networkTraceSvg } from './network-chart.js';
import { createServerAdapter } from './server-adapter.js';
import { openHostFsPicker } from './host-fs-picker.js';
import { renderRemotePage } from './remote-page.js';

export function initUiDesignWorkbench() {
  const winEl = document.getElementById('winuiWindow');
  if (!winEl || winEl.dataset.bound === 'true') return;
  winEl.dataset.bound = 'true';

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
      consoleAudioInput: adv.consoleAudioInput !== false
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

  function preferredConsoleMode(vmItem = getVm()) {
    const mode = getVmDefaultConsoleMode(vmItem);
    return mode === 'External' ? 'external' : mode === 'RdpEnhanced' ? 'enhanced' : 'basic';
  }
  function loadConsoleCtrl() {
    if (consoleCtrl) return Promise.resolve(consoleCtrl);
    if (!consoleCtrlPromise) {
      consoleCtrlPromise = import('./ui-design-console.js').then((mod) => {
        consoleCtrl = mod.createConsoleController({
          getVm: () => ({ ...getVm(), mode: preferredConsoleMode() }),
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
          getServerConnection: (vm, mode, watchOnly, ceiling) => (serverAdapter.isLive ? serverAdapter.issueConsoleTicket(vm.id, mode, watchOnly, ceiling) : Promise.resolve(null)),
          executeVmPowerAction: async (vmId, action) => {
            if (!serverAdapter.isLive) return false;
            await serverAdapter.executeVmPower(vmId, action);
            return true;
          },
          onVmPowerChanged: () => {
            notifyParentHostState();
            renderVmList();
            renderDashboardSummary();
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
      computeModPromise = import('./ui-design-compute.js').then((mod) => {
        computeMod = mod;
        return mod;
      });
    }
    return computeModPromise;
  }

  function loadDevicesMod() {
    if (devicesMod) return Promise.resolve(devicesMod);
    if (!devicesModPromise) {
      devicesModPromise = import('./ui-design-devices.js').then((mod) => {
        devicesMod = mod;
        return mod;
      });
    }
    return devicesModPromise;
  }

  function loadHostMod() {
    if (hostMod) return Promise.resolve(hostMod);
    if (!hostModPromise) {
      hostModPromise = import('./ui-design-host.js').then((mod) => {
        hostMod = mod;
        mod.initHostPage({
          onRender: () => {
            layoutDynamicGrids();
            notifyParentHostState();
          }
        });
        return mod;
      });
    }
    return hostModPromise;
  }

  function loadCheckpointMod() {
    if (checkpointMod) return Promise.resolve(checkpointMod);
    if (!checkpointModPromise) {
      checkpointModPromise = import('./ui-checkpoint-designs.js').then((mod) => {
        checkpointMod = mod;
        return mod;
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
    selectedVmId: VM_ITEMS[0].id,
    vmAddOpen: false,
    vmAddLevel: 'basic', // 'basic' | 'advanced'
    vmAddStep: 1, // 1: 准备安装媒介 | 2: 配置虚拟机 | 3: 创建虚拟机 | 4: 安装系统
    vmAddError: '',
    vmAddConfigExpanded: false,
    vmAddHostArch: 'arm64', // 'arm64' | 'x64'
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
      resolution: '默认',
      lockOnDisconnect: false,
      hibernation: false,
      turnOffOnRestart: false,
      batteryPassthrough: true
    },
    uiLang: 'zh',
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
    nicAdvLabel: '策略',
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
    appSettingsExpanded: {
      appearance: true,
      autostart: false,
      tray: false,
      behavior: false,
      diagnostics: false
    },
    useThemeAccentForHeader: true,
    accentHex: '#4CC2FF',
    themeMode: 'default',
    language: 'system',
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
    defaultPowerAction: 'Shutdown',
    loggingEnabled: true,
    verboseDiagnostics: false,
    autoCheckUpdate: true,
    aboutExpanded: true,
    updateStatusText: '当前已是最新版本',
    isaVariant: 'single-row-equal',
    isaMigDesign: 'three-way',
    isaMigTerms: 'friendly',
    isaLegacyName: '老旧系统兼容',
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
    hostLogicalCores: 12,
    hostCpuModel: '',
    _hydratedVmId: ''
  };

  const EMPTY_LIVE_VM = {
    id: '',
    guid: '',
    name: '暂无虚拟机',
    osImage: '/ui-design/os/Windows.svg',
    osIcon: 'Windows.svg',
    osText: '--',
    running: false,
    stateText: '暂无虚拟机',
    liveUptime: '00:00:00',
    cores: 0,
    memoryGb: 0,
    usedMemoryGb: 0,
    configText: '当前宿主机暂无已注册的 Hyper-V 虚拟机',
    ipWhenRunning: '--',
    gpus: [],
    disks: [],
    adapters: [],
    _empty: true
  };

  let activeVms = structuredClone(VM_ITEMS);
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

  function getEffectiveVmCores(vm) {
    if (!vm) return 12;
    return state.computeByVm?.[vm.id]?.saved?.Count ?? vm.cores ?? 12;
  }

  function ensureMemoryStateForVm(vm) {
    if (!vm?.id) return null;
    if (!state.memoryByVm) state.memoryByVm = {};
    if (!state.memoryByVm[vm.id]) {
      const map = {};
      for (const sec of MEMORY_SECTIONS) {
        for (const f of sec.fields || []) {
          const snap = demoSnapshots.memoryFields[f.id];
          const val = snap ? snap.value : f.value;
          map[f.id] = { value: val, savedValue: snap ? snap.savedValue : val };
        }
      }
      const startupMib = String(Math.max(32, Math.round((Number(vm.memoryGb) || 2) * 1024)));
      map.Startup = { value: startupMib, savedValue: startupMib };
      state.memoryByVm[vm.id] = map;
    }
    return state.memoryByVm[vm.id];
  }

  function syncMemorySectionFieldsFromVm(vm) {
    const map = ensureMemoryStateForVm(vm);
    if (!map) return;
    for (const sec of MEMORY_SECTIONS) {
      for (const f of sec.fields || []) {
        const entry = map[f.id];
        if (entry) {
          f.value = entry.value;
          f.savedValue = entry.savedValue;
        }
      }
    }
  }

  function saveMemorySectionFieldsToVm(vm) {
    if (!vm?.id) return;
    const map = ensureMemoryStateForVm(vm) || {};
    for (const sec of MEMORY_SECTIONS) {
      for (const f of sec.fields || []) {
        map[f.id] = { value: f.value, savedValue: f.savedValue ?? f.value };
      }
    }
    state.memoryByVm[vm.id] = map;
  }

  function syncProcessorFieldsFromVm(vm) {
    if (!vm?.id) return;
    const countVal = String(getEffectiveVmCores(vm));
    const countF = getProcessorField('Count');
    if (countF) {
      countF.value = countVal;
      countF.savedValue = countVal;
    }
    const isaSaved = state.isaByVm?.[vm.id]?.saved;
    const nestedF = getProcessorField('ExposeVirtualizationExtensions');
    if (nestedF && isaSaved) {
      nestedF.value = Boolean(isaSaved.nested);
      nestedF.savedValue = Boolean(isaSaved.nested);
    }
  }

  function buildDemoBootEntriesForVm(vm) {
    const isGen1 = Number(vm?.generation ?? vm?.gen ?? 2) === 1;
    const entries = [];
    if (!isGen1) {
      entries.push({ id: `boot-${vm.id}-efi`, name: '固件文件', description: '\\EFI\\Microsoft\\Boot\\bootmgfw.efi', glyph: '\uE74C' });
    }
    (vm?.disks || []).forEach((d, idx) => {
      if (d.driveType === 'DvdDrive') {
        entries.push({ id: `boot-${vm.id}-dvd-${idx}`, name: 'DVD 驱动器', description: d.title || '光驱', glyph: '\uE958' });
      } else {
        entries.push({ id: `boot-${vm.id}-disk-${idx}`, name: '硬盘驱动器', description: d.title || '虚拟磁盘.vhdx', glyph: '\uEDA2' });
      }
    });
    (vm?.adapters || []).forEach((a, idx) => {
      entries.push({ id: `boot-${vm.id}-net-${idx}`, name: a.title || '网络适配器', description: a.subtitle || 'Default Switch', glyph: '\uE774' });
    });
    return entries.length > 0 ? entries : structuredClone(demoSnapshots.bootEntries);
  }

  function ensureDemoBootEntriesForVm(vm) {
    if (!vm?.id) return structuredClone(demoSnapshots.bootEntries);
    if (!state.bootEntriesByVm[vm.id]) {
      state.bootEntriesByVm[vm.id] = buildDemoBootEntriesForVm(vm);
    }
    return state.bootEntriesByVm[vm.id];
  }

  function ensureDemoAdvSettingsForVm(vm) {
    if (!vm?.id) return structuredClone(demoSnapshots.advSettings);
    if (!state.advSettingsByVm[vm.id]) {
      const cloned = structuredClone(demoSnapshots.advSettings);
      if (Number(vm.generation ?? vm.gen ?? 2) === 1) {
        cloned.secureBoot = false;
        cloned.tpmEnabled = false;
        cloned.encryptState = false;
        cloned.shielding = false;
      }
      state.advSettingsByVm[vm.id] = cloned;
    }
    return state.advSettingsByVm[vm.id];
  }

  function ensureDemoCheckpointsForVm(vm) {
    if (!vm?.id) return structuredClone(CHECKPOINT_NODES);
    if (!state.checkpointNodesByVm[vm.id]) {
      const firstDisk = (vm.disks || []).find((d) => d.driveType !== 'DvdDrive' && d.diskType !== 'Physical');
      const baseTitle = String(firstDisk?.title || vm.name || 'VM').replace(/\.(a?vhdx?|vhd)$/i, '');
      const ext = /\.vhd$/i.test(String(firstDisk?.title || '')) ? 'vhd' : 'vhdx';
      const nodes = structuredClone(CHECKPOINT_NODES).map((n) => ({
        ...n,
        diskName: String(n.diskName || 'Win11-Dev.vhdx')
          .replace(/^Win11-Dev/i, baseTitle)
          .replace(/\.vhdx$/i, `.${ext}`)
          .replace(/\.avhdx$/i, `.a${ext}`)
      }));
      state.checkpointNodesByVm[vm.id] = nodes;
    }
    return state.checkpointNodesByVm[vm.id];
  }

  function hydrateDemoVm(vm) {
    if (!vm || !vm.id || serverAdapter.isLive) return;
    if (!Array.isArray(state.storageItemsByVm[vm.id])) {
      if (vm.id === 'vm-test') {
        state.storageItemsByVm[vm.id] = structuredClone(INITIAL_STORAGE_ITEMS);
      } else if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
        state.storageItemsByVm[vm.id] = structuredClone(vm.storageItems);
      } else {
        state.storageItemsByVm[vm.id] = (vm.disks || []).map((d, idx) => ({
          id: d.key || `st-${vm.id}-${idx}`,
          driveType: d.driveType || 'HardDisk',
          diskType: d.diskType || 'Virtual',
          vhdType: d.vhdType || (String(d.vhdFormat || '').includes('差') ? 'Differencing' : String(d.vhdFormat || '').includes('固') ? 'Fixed' : 'Dynamic'),
          vhdFormat: d.vhdFormat || '动态扩展',
          displayName: d.title || '虚拟磁盘.vhdx',
          sizeText: d.fileSizeText || d.capacityText || '',
          capacityText: d.capacityText || '',
          parentPath: d.parentPath || '',
          basePath: d.basePath || '',
          diffDepth: d.diffDepth,
          controllerType: d.controllerType || (Number(vm.generation ?? vm.gen ?? 2) === 1 ? 'IDE' : 'SCSI'),
          controllerNumber: d.controllerNumber ?? 0,
          controllerLocation: d.controllerLocation ?? idx,
          path: d.path || '',
          hasIsoMedia: Boolean(d.hasIsoMedia),
          isPassthroughStale: Boolean(d.isPassthroughStale),
          expanded: false
        }));
      }
    }
    vm.storageItems = state.storageItemsByVm[vm.id];
    vm.disks = storageItemsToVmDisks(state.storageItemsByVm[vm.id], vm.disks || []);

    if (!Array.isArray(state.networkAdaptersByVm[vm.id])) {
      state.networkAdaptersByVm[vm.id] = (vm.adapters || []).map((a, idx) => createNicAdapterState(a, idx));
    }
    vm.adapters = networkItemsToVmAdapters(state.networkAdaptersByVm[vm.id], vm.adapters || []);

    if (!Array.isArray(state.gpuAssignmentsByVm[vm.id])) {
      state.gpuAssignmentsByVm[vm.id] = Array.isArray(vm.gpus) ? structuredClone(vm.gpus) : [];
    }
    if (!state.isaByVm[vm.id]) {
      const initIsa = {
        nested: true,
        legacyOs: false,
        migrationEnabled: false,
        migrationMode: 'MinimumFeatureSet',
        cpuBrand: ''
      };
      state.isaByVm[vm.id] = { saved: { ...initIsa }, draft: { ...initIsa } };
    }
    ensureMemoryStateForVm(vm);
    vm.configText = formatVmSummaryConfigText(vm);
  }

  function hydrateDemoVms(vms) {
    if (serverAdapter.isLive || !Array.isArray(vms)) return;
    vms.forEach((vm) => hydrateDemoVm(vm));
  }

  function activateDemoVm(vmId) {
    if (serverAdapter.isLive) return;
    const vm = activeVms.find((v) => v.id === vmId) || activeVms[0];
    if (!vm) return;
    hydrateDemoVm(vm);
    state.storageItems = state.storageItemsByVm[vm.id] || [];
    state.bootEntries = ensureDemoBootEntriesForVm(vm);
    state.advSettings = ensureDemoAdvSettingsForVm(vm);
    state.checkpointNodes = ensureDemoCheckpointsForVm(vm);
    state.checkpointEnabled = state.checkpointEnabledByVm[vm.id] ?? true;
    if (!state.checkpointNodes.some((n) => n.id === state.checkpointSelectedId)) {
      const curNode = state.checkpointNodes.find((n) => n.type === 'Current') || state.checkpointNodes[state.checkpointNodes.length - 1];
      state.checkpointSelectedId = curNode?.id || '';
    }
    syncMemorySectionFieldsFromVm(vm);
    syncProcessorFieldsFromVm(vm);
  }

  const getVm = () => activeVms.find((v) => v.id === state.selectedVmId) || activeVms[0] || EMPTY_LIVE_VM;

  const KNOWN_SB_TEMPLATES = {
    '1734c6e8-3154-4dda-ba5f-a874cc483422': 'Microsoft Windows',
    '272e7447-90a4-4563-a4b9-8e4ab00526ce': 'Microsoft UEFI 证书颁发机构',
    '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3': '受防护的开源 VM'
  };

  function resolveSecureBootTemplateLabel(templateId, templates = []) {
    const clean = String(templateId || '').trim().toLowerCase().replace(/[{}]/g, '');
    if (!clean) return 'Microsoft Windows';
    if (KNOWN_SB_TEMPLATES[clean]) return KNOWN_SB_TEMPLATES[clean];
    const hit = (Array.isArray(templates) ? templates : []).find((t) =>
      String(t.Id ?? t.id ?? '').trim().toLowerCase().replace(/[{}]/g, '') === clean
    );
    const name = String(hit?.Name ?? hit?.name ?? '').toLowerCase();
    if (name.includes('uefi')) return 'Microsoft UEFI 证书颁发机构';
    if (name.includes('shielded') || name.includes('open source') || name.includes('开源')) return '受防护的开源 VM';
    return 'Microsoft Windows';
  }

  function applyVmDetailToState(vmId, detailOverride = null) {
    if (!serverAdapter.isLive || !vmId) return false;
    const detail = detailOverride || serverAdapter.state.vmDetailsByVm?.[vmId];
    const vm = activeVms.find((v) => v.id === vmId);
    const isSelected = vmId === state.selectedVmId;

    if (!detail) {
      if (isSelected && state._hydratedVmId !== vmId) {
        state.bootEntries = [];
        state.checkpointNodes = [];
        state.checkpointSelectedId = '';
        state.storageItems = structuredClone(state.storageItemsByVm[vmId] || []);
        if (!state.serialPortsByVm[vmId]) state.serialPortsByVm[vmId] = [];
        if (!state.networkAdaptersByVm[vmId]) state.networkAdaptersByVm[vmId] = vm?.adapters ? structuredClone(vm.adapters) : [];
        state.affinityMask = new Set();
        state.savedAffinityMask = new Set();
        const vmFeatures = readCachedVmConsoleFeatures(vmId);
        state.advSettings = {
          secureBoot: false,
          secureBootTemplate: 'Microsoft Windows',
          tpmEnabled: false,
          encryptState: false,
          shielding: false,
          bindHostTpm: false,
          vbsOptOut: false,
          migratableDisabled: false,
          fullScsi: false,
          numLock: false,
          consoleSupport: true,
          ...vmFeatures,
          resolution: '默认',
          lockOnDisconnect: false,
          hibernation: false,
          turnOffOnRestart: false,
          batteryPassthrough: false
        };
      }
      return false;
    }

    state.storageItemsByVm[vmId] = structuredClone(detail.storageItems || []);
    if (Array.isArray(detail.gpus)) {
      if (vm) {
        vm.gpus = detail.gpus;
        vm.gpuText = detail.gpus[0]?.title || '';
      }
      state.gpuAssignmentsByVm[vmId] = detail.gpus;
    }
    if (vm) {
      if (detail.configurationFilePath) vm.configPath = detail.configurationFilePath;
      vm.disks = detail.disks || vm.disks;
      vm.storageItems = detail.storageItems || vm.storageItems;
      if (Array.isArray(detail.networkAdapters)) vm.adapters = detail.networkAdapters;
    }
    state.bootEntriesByVm[vmId] = structuredClone(detail.bootEntries || []);
    state.checkpointNodesByVm[vmId] = structuredClone(detail.checkpointNodes || []);
    state.checkpointEnabledByVm[vmId] = detail.checkpointsEnabled !== false;
    state.serialPortsByVm[vmId] = structuredClone(detail.serialPorts || []);
    if (vm) syncVmNetworkAdaptersState(vmId, vm.adapters);

    if (detail.vtpm) {
      const rawHosts = detail.vtpm.AuthorizedHosts ?? detail.vtpm.authorizedHosts;
      const authHosts = Array.isArray(rawHosts)
        ? rawHosts.map((h, i) => ({
            id: (h.IsLocal ?? h.isLocal) ? 'local' : `host-${i}`,
            name: h.Name ?? h.name ?? '',
            thumbprint:
              h.SigningThumbprint ?? h.signingThumbprint ?? h.EncryptionThumbprint ?? h.encryptionThumbprint ?? '',
            isLocal: Boolean(h.IsLocal ?? h.isLocal)
          }))
        : [];
      const guardian = detail.vtpm.LocalGuardianName ?? detail.vtpm.localGuardianName ?? '';
      state.vtpmByVm[vmId] = {
        kpConfigured: Boolean(detail.vtpm.KeyProtectorConfigured ?? detail.vtpm.keyProtectorConfigured),
        hasPreviousKey: Boolean(detail.vtpm.HasPreviousKey ?? detail.vtpm.hasPreviousKey),
        boundHost: guardian ? `当前宿主 (${guardian})` : authHosts[0]?.name || '',
        authorizedHosts: authHosts,
        signingThumbprint: detail.vtpm.LocalSigningThumbprint ?? detail.vtpm.localSigningThumbprint ?? '',
        guestStateFile:
          detail.vtpm.GuestStateFile ?? detail.vtpm.guestStateFile ?? detail.vtpm.GuestStateDescription ?? ''
      };
    }

    state.pcieDevicesByVm[vmId] = structuredClone(detail.pcieDevices || []);
    if (detail.pcie) {
      state.pcieSettingsByVm[vmId] = {
        emulationEnabled: Boolean(detail.pcie.EmulationEnabled ?? detail.pcie.emulationEnabled ?? true),
        topology: String(detail.pcie.Topology ?? detail.pcie.topology ?? '0'),
        bootVpci: Boolean(detail.pcie.BootPciExpress ?? detail.pcie.bootPciExpress ?? false)
      };
    }

    const res = detail.displayResolution;
    const resType = res?.ResolutionType ?? res?.resolutionType;
    const resW = res?.Width ?? res?.width;
    const resH = res?.Height ?? res?.height;
    const resolutionText =
      resType === 3 && resW && resH
        ? `${resW} x ${resH}`
        : '默认';

    const sec = detail.sec || {};
    const vtpm = detail.vtpm || {};
    const consoleFeatures = detail.consoleFeatures || {};
    const vmAdv = {
      secureBoot: Boolean(sec.SecureBootEnabled ?? sec.secureBootEnabled),
      secureBootTemplate: resolveSecureBootTemplateLabel(
        sec.SecureBootTemplateId ?? sec.secureBootTemplateId,
        detail.secureBootTemplates
      ),
      tpmEnabled: Boolean(vtpm.TpmEnabled ?? vtpm.tpmEnabled ?? sec.TpmEnabled ?? sec.tpmEnabled),
      encryptState: Boolean(vtpm.EncryptEnabled ?? vtpm.encryptEnabled ?? sec.EncryptEnabled ?? sec.encryptEnabled),
      shielding: Boolean(vtpm.Shielded ?? vtpm.shielded ?? sec.Shielded ?? sec.shielded),
      bindHostTpm: Boolean(vtpm.BindToHostTpm ?? vtpm.bindToHostTpm),
      vbsOptOut: Boolean(vtpm.VirtualizationBasedSecurityOptOut ?? vtpm.virtualizationBasedSecurityOptOut),
      migratableDisabled: Boolean(
        vtpm.MigrationDisabled ?? vtpm.migrationDisabled ?? (vtpm.MigratablePolicy === 1)
      ),
      fullScsi: detail.allowFullScsiCommandSet != null ? Boolean(detail.allowFullScsiCommandSet) : false,
      numLock: Boolean(detail.numLock),
      consoleSupport:
        detail.consoleSupportEnabled != null ? Boolean(detail.consoleSupportEnabled) : true,
      consoleClipboard: (consoleFeatures.Clipboard ?? consoleFeatures.clipboard) !== false,
      consoleAudioOutput: (consoleFeatures.AudioOutput ?? consoleFeatures.audioOutput) !== false,
      consoleAudioInput: (consoleFeatures.AudioInput ?? consoleFeatures.audioInput) !== false,
      resolution: resolutionText,
      lockOnDisconnect: detail.lockOnDisconnect != null ? Boolean(detail.lockOnDisconnect) : false,
      hibernation: detail.enableHibernation != null ? Boolean(detail.enableHibernation) : false,
      turnOffOnRestart: detail.turnOffOnGuestRestart != null ? Boolean(detail.turnOffOnGuestRestart) : false,
      batteryPassthrough: Boolean(detail.battery?.Enabled ?? detail.battery?.enabled)
    };
    state.advSettingsByVm[vmId] = vmAdv;

    if (!isSelected) return true;

    const switchedVm = state._hydratedVmId !== vmId;
    state._hydratedVmId = vmId;
    state.storageItems = structuredClone(detail.storageItems || []);
    state.bootEntries = structuredClone(detail.bootEntries || []);
    state.checkpointNodes = structuredClone(detail.checkpointNodes || []);
    state.checkpointEnabled = detail.checkpointsEnabled !== false;
    if (!state.checkpointNodes.some((n) => n.id === state.checkpointSelectedId)) {
      const curNode =
        state.checkpointNodes.find((n) => n.isCurrent || n.type === 'Current') ||
        state.checkpointNodes[state.checkpointNodes.length - 1];
      state.checkpointSelectedId = curNode?.id || '';
    }
    state.advSettings = structuredClone(vmAdv);

    if (detail.procRaw) {
      const pr = detail.procRaw;
      const computeObj = {
        Count: Number(pr.Count ?? vm?.cores ?? 1),
        Reservation: Math.round(Number(pr.Reservation ?? 0) / 1000),
        Limit: Math.min(100, Math.round(Number(pr.Limit ?? 100000) / 1000)),
        RelativeWeight: Number(pr.RelativeWeight ?? 100)
      };
      const curComp = state.computeByVm[vmId];
      const compClean =
        !curComp ||
        switchedVm ||
        (curComp.draft.Count === curComp.saved.Count &&
          curComp.draft.Reservation === curComp.saved.Reservation &&
          curComp.draft.Limit === curComp.saved.Limit &&
          curComp.draft.RelativeWeight === curComp.saved.RelativeWeight);
      if (compClean) {
        state.computeByVm[vmId] = { saved: { ...computeObj }, draft: { ...computeObj } };
      } else {
        state.computeByVm[vmId].saved = { ...computeObj };
      }

      for (const secDef of PROCESSOR_SECTIONS) {
        for (const f of secDef.fields || []) {
          if (!(f.id in pr)) continue;
          const rawVal = pr[f.id];
          let nextVal;
          if (f.kind === 'toggle') {
            nextVal = Boolean(rawVal);
          } else if (f.id === 'Reservation' || f.id === 'Limit') {
            nextVal = rawVal == null ? '' : String(Math.min(100, Math.round(Number(rawVal) / 1000)));
          } else {
            nextVal = rawVal == null ? '' : String(rawVal);
          }
          const wasDirty = !switchedVm && f.savedValue !== undefined && f.value !== f.savedValue;
          f.savedValue = nextVal;
          if (!wasDirty) f.value = nextVal;
        }
      }

      const isaObj = {
        nested: Boolean(pr.ExposeVirtualizationExtensions),
        legacyOs: Boolean(pr.CompatibilityForOlderOperatingSystemsEnabled),
        migrationEnabled: Boolean(pr.CompatibilityForMigrationEnabled),
        migrationMode: String(pr.CompatibilityForMigrationMode || 'MinimumFeatureSet'),
        cpuBrand: String(pr.CpuBrandString || '')
      };
      const curIsa = state.isaByVm[vmId];
      const isaClean =
        !curIsa ||
        switchedVm ||
        (curIsa.draft.nested === curIsa.saved.nested &&
          curIsa.draft.legacyOs === curIsa.saved.legacyOs &&
          curIsa.draft.migrationEnabled === curIsa.saved.migrationEnabled &&
          curIsa.draft.migrationMode === curIsa.saved.migrationMode &&
          curIsa.draft.cpuBrand === curIsa.saved.cpuBrand);
      if (isaClean) {
        state.isaByVm[vmId] = { saved: { ...isaObj }, draft: { ...isaObj } };
      } else {
        state.isaByVm[vmId].saved = { ...isaObj };
      }
    }

    if (detail.memRaw) {
      const mr = detail.memRaw;
      for (const secDef of MEMORY_SECTIONS) {
        for (const f of secDef.fields || []) {
          if (!(f.id in mr)) continue;
          const rawVal = mr[f.id];
          const nextVal = f.kind === 'toggle' ? Boolean(rawVal) : rawVal == null ? '' : String(rawVal);
          const wasDirty = !switchedVm && f.savedValue !== undefined && f.value !== f.savedValue;
          f.savedValue = nextVal;
          if (!wasDirty) f.value = nextVal;
        }
      }
      saveMemorySectionFieldsToVm(vm);
    }

    if (detail.affinityState) {
      const affRaw =
        detail.affinityState.SavedProcessors ??
        detail.affinityState.savedProcessors ??
        detail.affinityState.AppliedProcessors ??
        detail.affinityState.appliedProcessors ??
        [];
      const nextAff = Array.isArray(affRaw) ? affRaw.map((n) => Number(n)).filter(Number.isFinite) : [];
      const affClean =
        switchedVm ||
        !state.savedAffinityMask ||
        (state.affinityMask?.size === state.savedAffinityMask.size &&
          Array.from(state.affinityMask).every((x) => state.savedAffinityMask.has(x)));
      state.savedAffinityMask = new Set(nextAff);
      if (affClean) {
        state.affinityMask = new Set(nextAff);
      }
    }

    return true;
  }

  function updateRemoteNavIndicator(st) {
    const demoBadge = document.getElementById('winuiDemoBadge');
    if (demoBadge) {
      demoBadge.hidden = st.mode === 'live' && st.status === 'connected';
    }
    const dot = document.getElementById('navRemoteDot');
    const item = document.getElementById('navRemoteItem');
    if (!dot) return;
    dot.classList.remove('is-live', 'is-connecting', 'is-error');
    if (st.mode === 'live' && st.status === 'connected') {
      dot.hidden = false;
      dot.classList.add('is-live');
      if (item) item.title = `远程（已连接 ${st.serverUrl}）`;
    } else if (st.status === 'connecting') {
      dot.hidden = false;
      dot.classList.add('is-connecting');
      if (item) item.title = '远程（正在连接宿主机）';
    } else if (st.status === 'error') {
      dot.hidden = false;
      dot.classList.add('is-error');
      if (item) item.title = '远程（连接失败，当前保持演示模式）';
    } else {
      dot.hidden = true;
      if (item) item.title = '远程（当前为演示模式）';
    }
  }

  function syncTelemetryTarget() {
    if (!serverAdapter.isLive) return;
    const vm = getVm();
    if (state.navTarget === 'host') {
      const runningIds = activeVms.filter((v) => v.running && v.id).map((v) => v.id);
      void serverAdapter.syncTelemetrySubscription({ host: true, vmIds: runningIds });
    } else if (state.navTarget === 'vm') {
      const vmIds = vm && vm.id && !vm._empty ? [vm.id] : [];
      void serverAdapter.syncTelemetrySubscription({ host: serverAdapter.hasToolset('host') && vmIds.length === 0, vmIds });
    }
  }

  async function safeLoadVmDetails(vmId) {
    if (!vmId || !serverAdapter.isLive) return null;
    try {
      return await serverAdapter.loadVmDetails(vmId);
    } catch (err) {
      showNotice(err?.message || '读取虚拟机详情失败', 'error');
      return null;
    }
  }

  function syncVmNetworkAdaptersState(vmId, nextAdapters) {
    const prevList = Array.isArray(state.networkAdaptersByVm[vmId]) ? state.networkAdaptersByVm[vmId] : [];
    const prevUiByKey = new Map(prevList.map((a) => [String(a.deviceId || a.id || a.key || ''), { expanded: Boolean(a.expanded), activeSubTab: a.activeSubTab }]));
    state.networkAdaptersByVm[vmId] = (Array.isArray(nextAdapters) ? nextAdapters : []).map((a) => {
      const k = String(a.deviceId || a.id || a.key || '');
      const keep = prevUiByKey.get(k);
      return keep ? { ...a, expanded: keep.expanded, activeSubTab: keep.activeSubTab || a.activeSubTab } : a;
    });
  }

  function applyLiveVmListToUi(vms) {
    activeVms = Array.isArray(vms) ? vms : [];
    if (!activeVms.some((v) => v.id === state.selectedVmId)) {
      state.selectedVmId = activeVms[0]?.id || '';
    }
    activeVms.forEach((vm) => {
      const cachedDetail = serverAdapter.state.vmDetailsByVm?.[vm.id];
      if (Array.isArray(cachedDetail?.gpus)) {
        vm.gpus = cachedDetail.gpus;
        vm.gpuText = cachedDetail.gpus[0]?.title || '';
      }
      state.gpuAssignmentsByVm[vm.id] = vm.gpus || [];
      if (cachedDetail?.storageItems?.length) {
        vm.disks = cachedDetail.disks || vm.disks;
        vm.storageItems = cachedDetail.storageItems;
        state.storageItemsByVm[vm.id] = structuredClone(cachedDetail.storageItems);
      } else {
        state.storageItemsByVm[vm.id] = vm.storageItems?.length ? vm.storageItems : vm.disks || [];
      }
      if (Array.isArray(cachedDetail?.networkAdapters) && cachedDetail.networkAdapters.length > 0) {
        const merged = cachedDetail.networkAdapters.map((det) => {
          const live = (vm.adapters || []).find((a) => (a.deviceId || a.id) === (det.deviceId || det.id));
          return live ? { ...det, ips: live.ips, ipv4: live.ipv4, ipv6: live.ipv6, sendRate: live.sendRate, recvRate: live.recvRate, txRate: live.txRate, rxRate: live.rxRate, sendPts: live.sendPts, recvPts: live.recvPts } : det;
        });
        vm.adapters = merged;
      }
      syncVmNetworkAdaptersState(vm.id, vm.adapters);
    });
    if (serverAdapter.isLive) {
      hostMod?.applyLiveHostTelemetry?.({
        liveVms: activeVms,
        sys: {
          runningVmCount: activeVms.filter((v) => v.running).length,
          totalVmCount: activeVms.length,
          vmAllocatedRamGb: Number(activeVms.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1)),
          vmAllocatedVcpu: activeVms.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0)
        }
      });
    }
    if (serverAdapter.isLive && state.selectedVmId) {
      applyVmDetailToState(state.selectedVmId);
      const curVm = getVm();
      if (curVm && !curVm._empty) {
        void safeLoadVmDetails(curVm.id);
      }
    }
    if (!renamingVmId && !renamingGroupId) renderVmList();
    renderDashboardSummary();
    const editingCheckpointUi =
      state.activeTabKey === 'checkpoints' &&
      Boolean(state.checkpointMenuOpenId || state.checkpointRenaming || state.checkpointConfirmDeleteId);
    if (state.navTarget === 'vm' && !editingCheckpointUi) {
      renderActiveWorkspace();
    }
    syncTelemetryTarget();
  }

  serverAdapter = createServerAdapter({
    onStatusChange: (st) => {
      updateRemoteNavIndicator(st);
      if (state.navTarget === 'remote') {
        const pageRemote = document.getElementById('pageRemote');
        if (pageRemote) renderRemotePage(pageRemote, serverAdapter);
      }
    },
    onVmsUpdated: (vms) => {
      applyLiveVmListToUi(vms);
    },
    onVmDetailsUpdated: (vmId, detail) => {
      applyVmDetailToState(vmId, detail);
      if (vmId === state.selectedVmId) {
        if (!renamingVmId && !renamingGroupId) renderVmList();
        renderDashboardSummary();
        const editingCheckpointUi =
          state.activeTabKey === 'checkpoints' &&
          Boolean(state.checkpointMenuOpenId || state.checkpointRenaming || state.checkpointConfirmDeleteId);
        if (state.navTarget === 'vm' && !editingCheckpointUi) {
          renderActiveWorkspace();
        }
      }
    },
    onHostUpdated: (snapshot) => {
      if (snapshot?.sys) {
        if (snapshot.sys.threads) state.hostLogicalCores = snapshot.sys.threads;
        if (snapshot.sys.cpu) state.hostCpuModel = snapshot.sys.cpu;
      }
      if (typeof syncLiveVmGroups === 'function' && snapshot?.vmGroups) {
        syncLiveVmGroups(snapshot.vmGroups);
      }
      loadHostMod().then((mod) => {
        mod.applyLiveHostSnapshot(snapshot);
        mod.setHostActionHandler((action, payload) => serverAdapter.executeHostAction(action, payload));
        mod.setHostFsPicker((pickerOpts) => openHostFsPicker({ client: serverAdapter.client, ...pickerOpts }));
      });
    },
    onHostTelemetryTick: (snapshot) => {
      hostMod?.applyLiveHostTelemetry?.(snapshot);
    },
    onVmTelemetryTick: () => {
      if (state.navTarget === 'vm') {
        renderDashboardSummary();
        if (state.activeTabKey === 'overview') renderOverview();
      }
    },
    onModeSwitched: (nextMode, meta) => {
      if (typeof clearLiveVmScreenshotCache === 'function') {
        clearLiveVmScreenshotCache();
      }
      renderPageTabs();
      if (nextMode === 'demo') {
        if (typeof resetDemoVmGroups === 'function') resetDemoVmGroups();
        activeVms = structuredClone(VM_ITEMS);
        state.selectedVmId = activeVms[0]?.id || 'vm-test';
        state.hostLogicalCores = 12;
        state.hostCpuModel = '';
        state._hydratedVmId = '';
        state.bootEntriesByVm = {};
        state.checkpointNodesByVm = {};
        state.checkpointEnabledByVm = {};
        state.advSettingsByVm = {};
        state.gpuAssignmentsByVm = structuredClone(demoSnapshots.gpuAssignmentsByVm);
        state.storageItemsByVm = structuredClone(demoSnapshots.storageItemsByVm);
        state.networkAdaptersByVm = structuredClone(demoSnapshots.networkAdaptersByVm);
        state.computeByVm = structuredClone(demoSnapshots.computeByVm);
        state.memoryByVm = {};
        state.isaByVm = structuredClone(demoSnapshots.isaByVm);
        state.bootEntries = structuredClone(demoSnapshots.bootEntries);
        state.serialPortsByVm = structuredClone(demoSnapshots.serialPortsByVm);
        state.vtpmByVm = structuredClone(demoSnapshots.vtpmByVm);
        state.pcieDevicesByVm = structuredClone(demoSnapshots.pcieDevicesByVm);
        state.pcieSettingsByVm = structuredClone(demoSnapshots.pcieSettingsByVm);
        state.hostPcieDevices = null;
        state.affinityMask = new Set([0, 1, 2, 3, 4, 5, 6, 7]);
        state.savedAffinityMask = new Set(state.affinityMask);
        state.checkpointNodes = structuredClone(demoSnapshots.checkpointNodes);
        state.checkpointSelectedId = demoSnapshots.checkpointSelectedId;
        state.checkpointEnabled = demoSnapshots.checkpointEnabled;
        state.advSettings = structuredClone(demoSnapshots.advSettings);
        for (const secDef of PROCESSOR_SECTIONS) {
          for (const f of secDef.fields || []) {
            const snapF = demoSnapshots.processorFields[f.id];
            if (snapF) {
              f.value = snapF.value;
              f.savedValue = snapF.savedValue;
            }
          }
        }
        for (const secDef of MEMORY_SECTIONS) {
          for (const f of secDef.fields || []) {
            const snapF = demoSnapshots.memoryFields[f.id];
            if (snapF) {
              f.value = snapF.value;
              f.savedValue = snapF.savedValue;
            }
          }
        }
        hydrateDemoVms(activeVms);
        activateDemoVm(state.selectedVmId);
        hostMod?.resetHostToDemo?.();
        renderVmList();
        renderDashboardSummary();
        renderActiveWorkspace();
        if (meta?.reason === 'unauthorized') {
          showNotice(meta.error || '访问口令或令牌无效，或会话已过期', 'warning');
        } else {
          showNotice('已切回演示模式', 'info');
        }
      } else {
        state._hydratedVmId = '';
        state.hostCpuModel = serverAdapter.state.liveHostSnapshot?.sys?.cpu || '';
        state.computeByVm = {};
        state.isaByVm = {};
        state.vtpmByVm = {};
        state.pcieDevicesByVm = {};
        state.pcieSettingsByVm = {};
        state.serialPortsByVm = {};
        const brandField = getProcessorField('CpuBrandString');
        if (brandField) {
          brandField.value = '';
          brandField.savedValue = '';
        }
        if (state.selectedVmId) {
          applyVmDetailToState(state.selectedVmId);
          const curVm = getVm();
          if (curVm && !curVm._empty) void safeLoadVmDetails(curVm.id);
        }
        syncTelemetryTarget();
        if (state.navTarget === 'vm') renderActiveWorkspace();
        showNotice(`已连接到宿主机 ${serverAdapter.state.serverUrl}`, 'success');
      }
    }
  });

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
      colorText.textContent = state.useThemeAccentForHeader ? state.accentHex : '中性灰';
    }
    const accentSwitch = document.getElementById('settingsAccentSwitch');
    if (accentSwitch) {
      accentSwitch.classList.toggle('on', state.useThemeAccentForHeader);
      accentSwitch.setAttribute('aria-checked', String(state.useThemeAccentForHeader));
    }
    const accentSwitchLabel = document.getElementById('settingsAccentSwitchLabel');
    if (accentSwitchLabel) {
      accentSwitchLabel.textContent = state.useThemeAccentForHeader ? '开启' : '关闭';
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
  let lastNoticeFullText = '';
  let noticeCopyResetTimer = null;

  function showNotice(message, severity = 'success') {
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

    const useToast = severity === 'success' && mode !== 'banner';
    if (useToast && toast && toastTxt) {
      if (banner) banner.hidden = true;
      toastTxt.textContent = message;
      toast.hidden = false;
      noticeTimer = setTimeout(() => {
        toast.hidden = true;
      }, 2600);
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
    const rawText = String(message || '').trim() || '操作失败';
    lastNoticeFullText = rawText;
    const lines = rawText
      .replace(/\r\n/g, '\n')
      .split('\n')
      .map((s) => s.trim())
      .filter(Boolean);
    const explicitOverflow = lines.length > 1 || rawText.length > 60;
    bannerTxt.textContent = lines.length > 2 ? lines.join(' ') : rawText;
    banner.hidden = false;
    if (detailsBtn) {
      detailsBtn.hidden = !explicitOverflow;
      requestAnimationFrame(() => {
        if (!banner.hidden) {
          detailsBtn.hidden = !(explicitOverflow || bannerTxt.scrollHeight > bannerTxt.clientHeight + 2);
        }
      });
    }
    if (severity === 'success' || severity === 'info') {
      noticeTimer = setTimeout(() => {
        banner.hidden = true;
      }, 2600);
    }
  }

  // Generate smooth SVG area + stroke path for VmUsageChart when VM is running
  function buildChartSvg(points, isGpu = false) {
    const w = 240;
    const h = 100;
    const step = w / (points.length - 1);
    const coords = points.map((v, idx) => {
      const x = (idx * step).toFixed(1);
      const y = (h - Math.max(2, Math.min(96, v))).toFixed(1);
      return `${x},${y}`;
    });
    const linePts = coords.join(' ');
    const areaPts = `0,${h} ${linePts} ${w},${h}`;
    const fillVar = isGpu ? 'var(--VmGpuChartFillBrush)' : 'var(--VmChartFillBrush)';
    return `
      <svg class="vm-usage-chart-svg" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none">
        <polygon points="${areaPts}" fill="${fillVar}" />
        <polyline points="${linePts}" fill="none" stroke="var(--VmAccentBrush)" stroke-width="1.5" />
      </svg>
    `;
  }

  function createUsageChartHtml(caption, active, valueText, points = [], isGpu = false, customHeight = null, scale = null) {
    const styleAttr = customHeight ? `style="height:${customHeight}px;"` : '';
    return `
      <div class="vm-usage-chart" ${styleAttr}>
        <span class="vm-usage-chart-caption">${caption}</span>
        ${active && scale ? networkTraceSvg(points, scale) : active && points.length > 1 ? buildChartSvg(points, isGpu) : ''}
        ${active ? `<span class="vm-usage-chart-value">${escapeHtmlText(valueText)}</span>` : ''}
      </div>
    `;
  }

  function renderSparkThumbSvg(points, active, strokeColor = 'var(--VmAccentBrush)', fillColor = 'var(--VmChartFillBrush)') {
    const w = 52;
    const h = 46;
    if (!active || points.length < 2) {
      return '';
    }
    const step = w / (points.length - 1);
    const coords = points.map((v, idx) => {
      const x = (idx * step).toFixed(1);
      const y = (h - Math.max(3, Math.min(h - 4, (v / 100) * (h - 6) + 3))).toFixed(1);
      return `${x},${y}`;
    });
    const linePts = coords.join(' ');
    const areaPts = `0,${h} ${linePts} ${w},${h}`;
    return `
      <svg viewBox="0 0 ${w} ${h}" preserveAspectRatio="none">
        <polygon points="${areaPts}" fill="var(--spark-fill, ${fillColor})" />
        <polyline points="${linePts}" fill="none" stroke="var(--spark-stroke, ${strokeColor})" stroke-width="1.45" />
      </svg>
    `;
  }

  function getCoreSample(idx) {
    const vm = getVm();
    if (serverAdapter.isLive) {
      const perCore = vm?.telemetry?.perCoreHistories?.[idx];
      const hist =
        Array.isArray(perCore) && perCore.length > 0
          ? perCore
          : Array.isArray(vm?.telemetry?.cpuHistory) && vm.telemetry.cpuHistory.length > 0
            ? vm.telemetry.cpuHistory
            : [0, 0];
      const latest = hist[hist.length - 1] ?? 0;
      return { base: latest, pts: hist.slice(-7) };
    }
    const base = 14 + ((idx * 11) % 36);
    const pts = [base - 6, base + 4, base - 2, base + 9, base + 3, base + 12, base];
    return { base, pts };
  }

  const STRESS_GPUS = [
    {
      id: 'stress-gpu-0',
      name: 'NVIDIA GeForce RTX 4090 Laptop GPU (DDA 直通)',
      vendor: 'NVIDIA',
      memoryText: '24564 MB',
      driverVersion: '32.0.15.6636',
      instanceId: 'PCI\\VEN_10DE&DEV_2684&SUBSYS_409010DE&REV_A1\\4&2C8B14A&0&0008'
    },
    {
      id: 'stress-gpu-1',
      name: 'AMD Radeon(TM) RX 7900 XTX Workstation Edition (GPU-P 分区 50%)',
      vendor: 'AMD',
      memoryText: '24576 MB',
      driverVersion: '31.0.24002.92',
      instanceId: 'PCI\\VEN_1002&DEV_744C&SUBSYS_0E3A1002&REV_C8\\6&18C2F1A&0&00000009'
    }
  ];

  const STRESS_DISKS = [
    {
      key: 's-disk-0',
      title: 'Windows11_24H2_Enterprise_SystemBoot_OSDisk_Gen2.vhdx',
      subtitle: '动态扩展 (SCSI 0:0)',
      glyph: '\uEC59',
      fileSizeText: '68.4 GB',
      capacityText: '128 GB',
      ratio: 0.534,
      readRate: '2.4 MB/s',
      writeRate: '610 KB/s',
      path: 'D:\\Hyper-V\\VMs\\Prod-Cluster\\Windows11_24H2_Enterprise_SystemBoot_OSDisk_Gen2.vhdx'
    },
    {
      key: 's-disk-1',
      title: 'Production_SQL_Server_Cluster_Node01_TransactionLogs_Volume.vhdx',
      subtitle: '固定大小 (SCSI 0:1)',
      glyph: '\uEC59',
      fileSizeText: '184.2 GB',
      capacityText: '512 GB',
      ratio: 0.36,
      readRate: '18.6 MB/s',
      writeRate: '9.4 MB/s',
      path: 'E:\\NVMe_Array_01\\SQL\\Production_SQL_Server_Cluster_Node01_TransactionLogs_Volume.vhdx'
    },
    {
      key: 's-disk-2',
      title: 'NVMe_Scratch_Cache_TempDB_HighIOPS_Passthrough_Disk_03.vhdx',
      subtitle: '物理直通 (SCSI 0:2)',
      glyph: '\uEC59',
      fileSizeText: '12.8 GB',
      capacityText: '256 GB',
      ratio: 0.05,
      readRate: '420 KB/s',
      writeRate: '128 KB/s',
      path: '\\\\.\\PhysicalDrive4 (Samsung PM9A3 1.92TB U.3 Enterprise)'
    },
    {
      key: 's-disk-3',
      title: 'Cold_Archive_Backup_Snapshots_Repository_2026_Q4_Mirror.vhdx',
      subtitle: '差异磁盘 (SCSI 0:3)',
      glyph: '\uEC59',
      fileSizeText: '410.0 GB',
      capacityText: '1 TB',
      ratio: 0.40,
      readRate: '0 KB/s',
      writeRate: '32 KB/s',
      path: 'Z:\\NAS_Mount\\Archives\\Cold_Archive_Backup_Snapshots_Repository_2026_Q4_Mirror.vhdx'
    }
  ];

  const STRESS_ADAPTERS = [
    {
      key: 's-net-0',
      title: 'Microsoft Hyper-V 网络适配器 #1 — Intel(R) Ethernet Controller (3) I226-V',
      subtitle: '外部高速虚拟交换机 (Default Uplink)',
      mac: '00155D012A0B',
      ipv4: '172.24.118.94',
      ipv6: 'fe80::215:5dff:fe01:2a0b',
      txRate: '128 KB/s',
      rxRate: '4.6 MB/s'
    },
    {
      key: 's-net-1',
      title: 'Microsoft Hyper-V 网络适配器 #2 — Mellanox ConnectX-6 Lx 25GbE SFP28 存储专网',
      subtitle: 'iSCSI / SMB Direct VLAN-104 专用交换机',
      mac: '00155D012A0C',
      ipv4: '10.104.12.88',
      ipv6: 'fe80::215:5dff:fe01:2a0c',
      txRate: '14.2 MB/s',
      rxRate: '22.8 MB/s'
    },
    {
      key: 's-net-2',
      title: 'Microsoft Hyper-V 网络适配器 #3 — Tailscale WireGuard Overlay Tunnel Adapter',
      subtitle: '内网加密隔离交换机 (Internal Switch)',
      mac: '00155D012A0D',
      ipv4: '100.89.14.2',
      ipv6: 'fd7a:115c:a1e0::2',
      txRate: '12 KB/s',
      rxRate: '64 KB/s'
    }
  ];

  function getEffectiveOverviewTarget() {
    const baseVm = getVm();
    const baseGpus = state.gpuAssignmentsByVm[baseVm.id] || [];
    if (!state.stressDataMode) {
      return { vm: baseVm, gpuAssigns: baseGpus };
    }
    return {
      vm: {
        ...baseVm,
        cores: Math.max(12, baseVm.cores),
        memoryGb: 32.0,
        usedMemoryGb: 21.4,
        disks: STRESS_DISKS,
        adapters: STRESS_ADAPTERS
      },
      gpuAssigns: STRESS_GPUS
    };
  }

  let renamingVmId = null;
  let renamingGroupId = null;
  let vmGroupBadgeMode = 'collapsed'; // 'collapsed' | 'always' | 'off'

  const vmGroupsState = [
    {
      id: 'grp-dev',
      name: '开发环境',
      collapsed: false,
      vmIds: activeVms[1] ? [activeVms[1].id] : []
    }
  ];

  function resetDemoVmGroups() {
    vmGroupsState.splice(0, vmGroupsState.length, {
      id: 'grp-dev',
      name: '开发环境',
      collapsed: false,
      vmIds: VM_ITEMS[1] ? [VM_ITEMS[1].id] : []
    });
  }

  function syncLiveVmGroups(rawGroups) {
    if (!serverAdapter.isLive || !Array.isArray(rawGroups)) return;
    const collapsedMap = new Map(vmGroupsState.map((g) => [g.id, Boolean(g.collapsed)]));
    const nextGroups = rawGroups
      .filter((g) => String(g.kind || 'VirtualMachines').toLowerCase() !== 'managementcollection')
      .map((g) => ({
        id: g.id,
        name: g.name,
        collapsed: collapsedMap.get(g.id) || false,
        vmIds: Array.isArray(g.vms) ? [...g.vms] : []
      }));
    vmGroupsState.splice(0, vmGroupsState.length, ...nextGroups);
    if (!renamingVmId && !renamingGroupId) renderVmList();
  }

  function findGroupForVm(vmId) {
    return vmGroupsState.find((g) => g.vmIds.includes(vmId)) || null;
  }

  function moveVmToGroup(vmId, targetGroupId) {
    if (serverAdapter.isLive) {
      const curGrp = findGroupForVm(vmId);
      const nextTarget = targetGroupId || null;
      if ((curGrp?.id || null) === nextTarget) return;
      void serverAdapter
        .moveVmGroup(
          [{ id: vmId, isGroup: false, sourceParentId: curGrp?.id || null }],
          nextTarget
        )
        .catch((err) => {
          showNotice(err?.message || '移动虚拟机分组失败', 'error');
        });
      return;
    }
    vmGroupsState.forEach((g) => {
      g.vmIds = g.vmIds.filter((id) => id !== vmId);
    });
    if (targetGroupId) {
      const target = vmGroupsState.find((g) => g.id === targetGroupId);
      if (target && !target.vmIds.includes(vmId)) {
        target.vmIds.push(vmId);
        target.collapsed = false;
      }
    }
    renderVmList();
  }

  async function createLiveGroupAndStartRename(vmId = null) {
    try {
      const defaultName = `新建分组 ${vmGroupsState.length + 1}`;
      const createdId = await serverAdapter.createVmGroup(defaultName, 'VirtualMachines', null);
      if (vmId && createdId) {
        const curGrp = findGroupForVm(vmId);
        await serverAdapter.moveVmGroup(
          [{ id: vmId, isGroup: false, sourceParentId: curGrp?.id || null }],
          createdId
        );
      }
      if (createdId) {
        renamingGroupId = createdId;
        renderVmList();
        const input = document.getElementById('vmGroupInlineRenameInput');
        if (input) { input.focus(); input.select(); }
      }
    } catch (err) {
      showNotice(err?.message || '新建分组失败', 'error');
    }
  }

  function createGroupWithOptionalVm(name, vmId = null) {
    const clean = String(name || '').trim() || `新建分组 ${vmGroupsState.length + 1}`;
    const newGrp = {
      id: `grp-${Date.now().toString(16)}`,
      name: clean,
      collapsed: false,
      vmIds: []
    };
    vmGroupsState.push(newGrp);
    if (vmId) moveVmToGroup(vmId, newGrp.id);
    else renderVmList();
    return newGrp;
  }

  function closeVmListContextMenu() {
    const existing = document.getElementById('vmListContextMenu');
    if (existing) existing.remove();
  }

  function showDeleteVmDialog(vm) {
    document.getElementById('vmDeleteDialogBackdrop')?.remove();
    if (!vm) return;

    const isLive = serverAdapter.isLive;
    let deleteDisks = false;
    let deleting = false;
    let previewLoading = false;
    let previewLoaded = false;
    let previewError = '';
    let previewData = null;

    const backdrop = document.createElement('div');
    backdrop.id = 'vmDeleteDialogBackdrop';
    backdrop.className = 'vm-delete-backdrop';

    const mockFiles = [
      { path: `D:\\Hyper-V\\VMs\\${vm.name}\\Virtual Hard Disks\\${vm.name}.vhdx`, tag: '虚拟磁盘' },
      { path: `D:\\Hyper-V\\VMs\\${vm.name}\\Virtual Machines\\${vm.id}.vmcx`, tag: '配置' }
    ];

    const ensureLivePurgePreview = async () => {
      if (!isLive || previewLoading || previewLoaded) return;
      previewLoading = true;
      previewError = '';
      renderDialog();
      try {
        previewData = await serverAdapter.previewVmPurge(vm.id);
        previewLoaded = true;
      } catch (err) {
        previewError = err?.message || '无法预览待删除文件清单';
      } finally {
        previewLoading = false;
        if (backdrop.isConnected) renderDialog();
      }
    };

    const buildLiveFilesHtml = () => {
      if (previewLoading) {
        return '<div class="vm-delete-files"><div class="vm-delete-file-row"><span class="vm-delete-file-path">正在核对宿主机关联配置文件与虚拟磁盘…</span></div></div>';
      }
      if (previewError) {
        return `<div class="vm-delete-files"><div class="vm-delete-file-row"><span class="vm-delete-file-path" style="color:#f87171;">${escapeHtmlText(previewError)}</span></div></div>`;
      }
      const cfgFiles = previewData?.ConfigFiles ?? previewData?.configFiles ?? [];
      const diskFiles = previewData?.DiskFiles ?? previewData?.diskFiles ?? [];
      const retainedDisks = previewData?.RetainedDiskFiles ?? previewData?.retainedDiskFiles ?? [];
      const issues = previewData?.DiskDependencyIssues ?? previewData?.diskDependencyIssues ?? [];
      const rows = [
        ...diskFiles.map((p) => ({ path: p, tag: '计划删除磁盘' })),
        ...cfgFiles.map((p) => ({ path: p, tag: '计划删除配置' })),
        ...retainedDisks.map((p) => ({ path: p, tag: '受保护保留' }))
      ];
      const rowsHtml = rows.length > 0
        ? rows.map((f) => `
            <div class="vm-delete-file-row">
              <span class="vm-delete-file-path" title="${escapeHtmlText(f.path)}">${escapeHtmlText(f.path)}</span>
              <span class="vm-delete-file-size">${escapeHtmlText(f.tag)}</span>
            </div>
          `).join('')
        : '<div class="vm-delete-file-row"><span class="vm-delete-file-path">未发现专属配置文件或可安全删除的独占磁盘</span></div>';
      const issueHtml = issues.length > 0
        ? `<div class="vm-delete-file-row" style="color:#fbbf24;"><span class="vm-delete-file-path">${escapeHtmlText(issues.join('，'))}</span></div>`
        : '';
      return `<div class="vm-delete-files">${rowsHtml}${issueHtml}</div>`;
    };

    const renderDialog = () => {
      const filesSectionHtml = !deleteDisks
        ? ''
        : isLive
          ? buildLiveFilesHtml()
          : `
            <div class="vm-delete-files">
              ${mockFiles.map((f) => `
                <div class="vm-delete-file-row">
                  <span class="vm-delete-file-path" title="${escapeHtmlText(f.path)}">${escapeHtmlText(f.path)}</span>
                  <span class="vm-delete-file-size">${f.tag}</span>
                </div>
              `).join('')}
            </div>
          `;

      backdrop.innerHTML = `
        <div class="vm-delete-dialog" role="dialog" aria-modal="true">
          <div class="vm-delete-body">
            <div class="vm-delete-title">删除虚拟机“${escapeHtmlText(vm.name)}”？</div>
            <label class="vm-add-radio">
              <input type="checkbox" id="vmDeleteDiskCheck" ${deleteDisks ? 'checked' : ''} ${deleting ? 'disabled' : ''} />
              同时删除关联的虚拟磁盘与配置文件（不可恢复）
            </label>
            ${filesSectionHtml}
          </div>
          <div class="vm-delete-footer">
            <button type="button" class="vm-delete-danger-btn" id="vmDeleteConfirmBtn" ${deleting ? 'disabled' : ''}>
              ${deleting ? '正在删除…' : (deleteDisks ? '确认彻底删除' : '确认删除')}
            </button>
            <button type="button" class="vm-add-btn-sm" id="vmDeleteCancelBtn" ${deleting ? 'disabled' : ''}>取消</button>
          </div>
        </div>
      `;

      document.getElementById('vmDeleteDiskCheck')?.addEventListener('change', (e) => {
        deleteDisks = Boolean(e.target.checked);
        renderDialog();
        if (deleteDisks && isLive) {
          void ensureLivePurgePreview();
        }
      });
      document.getElementById('vmDeleteCancelBtn')?.addEventListener('click', () => {
        if (!deleting) backdrop.remove();
      });
      document.getElementById('vmDeleteConfirmBtn')?.addEventListener('click', async () => {
        if (deleting) return;
        if (isLive) {
          deleting = true;
          renderDialog();
          try {
            const res = await serverAdapter.deleteVm(vm.id, vm.name, deleteDisks);
            clearLiveVmScreenshotCache(vm.id);
            backdrop.remove();
            const retained = res?.RetainedPaths ?? res?.retainedPaths ?? [];
            const retainedHint = Array.isArray(retained) && retained.length > 0
              ? `（已保留 ${retained.length} 项共享或受保护路径）`
              : '';
            showNotice(
              deleteDisks
                ? `已彻底删除 ${vm.name}${retainedHint}`
                : `已移除 ${vm.name}（保留磁盘文件）`,
              'info'
            );
          } catch (err) {
            deleting = false;
            if (backdrop.isConnected) renderDialog();
            showNotice(err?.message || '删除虚拟机失败', 'error');
          }
          return;
        }
        const idx = activeVms.findIndex((item) => item.id === vm.id);
        if (idx >= 0) activeVms.splice(idx, 1);
        if (state.selectedVmId === vm.id) {
          state.selectedVmId = activeVms[0]?.id || null;
        }
        backdrop.remove();
        syncVmAddVisibility();
        renderVmList();
        renderDashboardSummary();
        renderActiveWorkspace();
        showNotice(
          deleteDisks
            ? `已彻底删除 ${vm.name} 及其关联磁盘文件`
            : `已从列表移除 ${vm.name}（保留磁盘文件）`,
          'info'
        );
      });
    };

    backdrop.addEventListener('click', (e) => {
      if (e.target === backdrop && !deleting) backdrop.remove();
    });
    document.body.appendChild(backdrop);
    renderDialog();
  }

  function showGroupContextMenu(grp, clientX, clientY) {
    closeVmListContextMenu();
    if (!grp) return;
    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-grp-ctx="rename">
        <span class="fi">&#xE8AC;</span><span>重命名分组</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item is-danger" data-grp-ctx="dissolve">
        <span class="fi">&#xE74D;</span><span>解散分组</span>
      </button>
    `;
    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    menu.style.left = `${Math.max(8, Math.min(clientX, window.innerWidth - rect.width - 8))}px`;
    menu.style.top = `${Math.max(8, Math.min(clientY, window.innerHeight - rect.height - 8))}px`;

    menu.querySelectorAll('[data-grp-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const act = btn.getAttribute('data-grp-ctx');
        closeVmListContextMenu();
        if (act === 'rename') {
          renamingGroupId = grp.id;
          renderVmList();
          const input = document.getElementById('vmGroupInlineRenameInput');
          if (input) { input.focus(); input.select(); }
        } else if (act === 'dissolve') {
          if (serverAdapter.isLive) {
            void serverAdapter
              .deleteVmGroup(grp.id)
              .then(() => showNotice(`已解散分组“${grp.name}”，组内虚拟机保留在列表中`, 'info'))
              .catch((err) => showNotice(err?.message || '解散分组失败', 'error'));
            return;
          }
          const idx = vmGroupsState.findIndex((g) => g.id === grp.id);
          if (idx >= 0) vmGroupsState.splice(idx, 1);
          renderVmList();
          showNotice(`已解散分组“${grp.name}”，组内虚拟机保留在列表中`, 'info');
        }
      });
    });
  }

  function showListBlankContextMenu(clientX, clientY) {
    closeVmListContextMenu();
    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-blank-ctx="new-group">
        <span class="fi">&#xE8F4;</span><span>新建分组…</span>
      </button>
      ${vmGroupsState.length > 0 ? `
        <div class="cp-ctx-sep"></div>
        <button type="button" class="cp-ctx-item" data-blank-ctx="expand-all">
          <span class="fi">&#xE70D;</span><span>全部展开</span>
        </button>
        <button type="button" class="cp-ctx-item" data-blank-ctx="collapse-all">
          <span class="fi">&#xE76C;</span><span>全部折叠</span>
        </button>
      ` : ''}
    `;
    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    menu.style.left = `${Math.max(8, Math.min(clientX, window.innerWidth - rect.width - 8))}px`;
    menu.style.top = `${Math.max(8, Math.min(clientY, window.innerHeight - rect.height - 8))}px`;

    menu.querySelectorAll('[data-blank-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const act = btn.getAttribute('data-blank-ctx');
        closeVmListContextMenu();
        if (act === 'new-group') {
          if (serverAdapter.isLive) {
            void createLiveGroupAndStartRename(null);
            return;
          }
          const grp = createGroupWithOptionalVm('');
          renamingGroupId = grp.id;
          renderVmList();
          const input = document.getElementById('vmGroupInlineRenameInput');
          if (input) { input.focus(); input.select(); }
        } else if (act === 'expand-all') {
          vmGroupsState.forEach((g) => { g.collapsed = false; });
          renderVmList();
        } else if (act === 'collapse-all') {
          vmGroupsState.forEach((g) => { g.collapsed = true; });
          renderVmList();
        }
      });
    });
  }

  function showVmListContextMenu(vm, clientX, clientY) {
    closeVmListContextMenu();
    if (!vm) return;

    const menu = document.createElement('div');
    menu.id = 'vmListContextMenu';
    menu.className = 'cp-ctx-menu vm-list-ctx-menu';
    const currentGroup = findGroupForVm(vm.id);

    menu.innerHTML = `
      <button type="button" class="cp-ctx-item" data-vm-ctx="power">
        <span class="fi">&#xE7E8;</span><span>${vm.running ? '关机' : '启动'}</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <div class="cp-ctx-item-wrap">
        <button type="button" class="cp-ctx-item" style="width:100%;">
          <span class="fi">&#xE8B7;</span><span>移动到分组</span><span class="fi cp-ctx-item-arrow">&#xE76C;</span>
        </button>
        <div class="cp-ctx-menu vm-ctx-submenu">
          ${vmGroupsState.map((g) => `
            <button type="button" class="cp-ctx-item" data-vm-move-grp="${escapeHtmlText(g.id)}">
              <span class="fi">${currentGroup?.id === g.id ? '&#xE73E;' : ''}</span><span>${escapeHtmlText(g.name)}</span>
            </button>
          `).join('')}
          ${currentGroup ? `
            <div class="cp-ctx-sep"></div>
            <button type="button" class="cp-ctx-item" data-vm-move-grp="">
              <span class="fi">&#xE711;</span><span>移出分组</span>
            </button>
          ` : ''}
          ${vmGroupsState.length > 0 ? '<div class="cp-ctx-sep"></div>' : ''}
          <button type="button" class="cp-ctx-item" data-vm-new-grp="true">
            <span class="fi">&#xE710;</span><span>新建分组…</span>
          </button>
        </div>
      </div>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-vm-ctx="open-folder">
        <span class="fi">&#xE838;</span><span>打开文件夹</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item" data-vm-ctx="rename">
        <span class="fi">&#xE8AC;</span><span>重命名</span>
      </button>
      <div class="cp-ctx-sep"></div>
      <button type="button" class="cp-ctx-item is-danger" data-vm-ctx="delete">
        <span class="fi">&#xE74D;</span><span>删除</span>
      </button>
    `;

    document.body.appendChild(menu);
    const rect = menu.getBoundingClientRect();
    const x = Math.min(clientX, window.innerWidth - rect.width - 8);
    const y = Math.min(clientY, window.innerHeight - rect.height - 8);
    menu.style.left = `${Math.max(8, x)}px`;
    menu.style.top = `${Math.max(8, y)}px`;

    menu.querySelectorAll('[data-vm-move-grp]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const targetId = btn.getAttribute('data-vm-move-grp') || null;
        closeVmListContextMenu();
        moveVmToGroup(vm.id, targetId);
      });
    });

    menu.querySelector('[data-vm-new-grp]')?.addEventListener('click', (e) => {
      e.stopPropagation();
      closeVmListContextMenu();
      if (serverAdapter.isLive) {
        void createLiveGroupAndStartRename(vm.id);
        return;
      }
      const grp = createGroupWithOptionalVm('', vm.id);
      renamingGroupId = grp.id;
      renderVmList();
      const input = document.getElementById('vmGroupInlineRenameInput');
      if (input) { input.focus(); input.select(); }
    });

    menu.querySelectorAll('[data-vm-ctx]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const action = btn.getAttribute('data-vm-ctx');
        closeVmListContextMenu();

        if (action === 'power') {
          state.selectedVmId = vm.id;
          toggleVmPower();
        } else if (action === 'open-folder') {
          if (serverAdapter.isLive) {
            void (async () => {
              let pathVal = vm.configPath || '';
              if (!pathVal) {
                const detail = await safeLoadVmDetails(vm.id);
                pathVal = detail?.configurationFilePath || vm.configPath || '';
              }
              if (!pathVal) {
                showNotice(`暂未获取到 ${vm.name} 的配置文件路径`, 'info');
                return;
              }
              navigator.clipboard?.writeText(pathVal).catch(() => {});
              const sepIdx = Math.max(pathVal.lastIndexOf('\\'), pathVal.lastIndexOf('/'));
              await openHostFsPicker({
                client: serverAdapter.client,
                title: `配置文件目录（${vm.name}）`,
                mode: 'file',
                initialPath: sepIdx > 0 ? pathVal.slice(0, sepIdx) : pathVal
              });
            })();
            return;
          }
          showNotice(`将打开 ${vm.name} 的配置所在目录`, 'info');
        } else if (action === 'rename') {
          renamingVmId = vm.id;
          renderVmList();
          const input = document.getElementById('vmInlineRenameInput');
          if (input) {
            input.focus();
            input.select();
          }
        } else if (action === 'delete') {
          showDeleteVmDialog(vm);
        }
      });
    });
  }

  document.addEventListener('click', (e) => {
    const menu = document.getElementById('vmListContextMenu');
    if (menu && !menu.contains(e.target)) closeVmListContextMenu();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeVmListContextMenu();
  });

  // 1. Render Left VM List (VirtualMachinesPage.xaml lines 15-38)
  function renderVmList() {
    const container = document.getElementById('vmListContainer');
    if (!container) return;
    const q = state.searchQuery.trim().toLowerCase();
    const sortVms = (list) =>
      [...list].sort((a, b) => {
        const aRun = a.running ? 0 : 1;
        const bRun = b.running ? 0 : 1;
        if (aRun !== bRun) return aRun - bRun;
        return String(a.name || '').localeCompare(String(b.name || ''), undefined, { numeric: true, sensitivity: 'base' });
      });
    const filtered = sortVms(
      activeVms.filter(
        (vm) =>
          !q ||
          String(vm.name || '').toLowerCase().includes(q) ||
          String(vm.id || '').toLowerCase().includes(q)
      )
    );
    const filteredById = new Map(filtered.map((vm) => [vm.id, vm]));

    const vmRowIconHtml =
      '<svg viewBox="0 0 20 20" width="17" height="17" aria-hidden="true" focusable="false" style="display:block;flex-shrink:0;">' +
      '<path d="M4.45 3H15.55A2.2 2.2 0 0 1 17.75 5.2V11.05A2.2 2.2 0 0 1 15.55 13.25H4.45A2.2 2.2 0 0 1 2.25 11.05V5.2A2.2 2.2 0 0 1 4.45 3Z" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round"/>' +
      '<path d="M10 13.25V16.75" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round"/>' +
      '<path d="M6.25 16.75H13.75" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round"/>' +
      '</svg>';
    const renderVmRowHtml = (vm, inGroup) => {
      const selected = vm.id === state.selectedVmId;
      const isRenaming = vm.id === renamingVmId;
      return `
        <div class="vm-listitem ${selected ? 'selected' : ''} ${inGroup ? 'in-group' : ''}" data-vm-id="${escapeHtmlText(vm.id)}" title="${escapeHtmlText(vm.name)}" draggable="${!isRenaming}">
          <span class="vm-state-ellipse ${vm.running ? 'running' : ''}"></span>
          <span class="fi fi-vec vm-item-glyph">${vmRowIconHtml}</span>
          ${isRenaming
            ? `<input type="text" class="vm-rename-input" id="vmInlineRenameInput" value="${escapeHtmlText(vm.name)}" />`
            : `<span class="vm-item-name">${escapeHtmlText(vm.name)}</span>`}
        </div>
      `;
    };

    const groupedVmIds = new Set();
    let html = '';

    vmGroupsState.forEach((grp) => {
      const members = sortVms(grp.vmIds.map((id) => filteredById.get(id)).filter(Boolean));
      members.forEach((m) => groupedVmIds.add(m.id));
      if (q && members.length === 0) return;

      const isGrpRenaming = grp.id === renamingGroupId;
      const showCount = vmGroupBadgeMode === 'always' || (vmGroupBadgeMode === 'collapsed' && grp.collapsed && !q);
      html += `
        <div class="vm-group-header" data-grp-id="${escapeHtmlText(grp.id)}" title="${escapeHtmlText(grp.name)}">
          <span class="fi vm-group-chevron">${grp.collapsed && !q ? '&#xE76C;' : '&#xE70D;'}</span>
          <span class="fi vm-group-icon">&#xE8B7;</span>
          ${isGrpRenaming
            ? `<input type="text" class="vm-rename-input" id="vmGroupInlineRenameInput" value="${escapeHtmlText(grp.name)}" />`
            : `<span class="vm-group-name">${escapeHtmlText(grp.name)}</span>`}
          ${showCount ? `<span class="vm-group-count">${members.length}</span>` : ''}
        </div>
      `;
      if (!grp.collapsed || q) {
        html += members.map((m) => renderVmRowHtml(m, true)).join('');
      }
    });

    const ungrouped = filtered.filter((vm) => !groupedVmIds.has(vm.id));
    html += ungrouped.map((vm) => renderVmRowHtml(vm, false)).join('');
    if (!html && q && activeVms.length > 0) {
      html = '<div class="vm-list-empty">未找到匹配的虚拟机</div>';
    }
    container.innerHTML = html;

    if (container.dataset.blankBound !== 'true') {
      container.dataset.blankBound = 'true';
      container.addEventListener('contextmenu', (e) => {
        if (e.target.closest('[data-vm-id]') || e.target.closest('[data-grp-id]')) return;
        e.preventDefault();
        showListBlankContextMenu(e.clientX, e.clientY);
      });
      container.addEventListener('dragover', (e) => {
        if (e.target.closest('[data-grp-id]')) return;
        e.preventDefault();
        container.classList.add('dragover-ungroup');
      });
      container.addEventListener('dragleave', (e) => {
        if (e.target === container) container.classList.remove('dragover-ungroup');
      });
      container.addEventListener('drop', (e) => {
        if (e.target.closest('[data-grp-id]')) return;
        e.preventDefault();
        container.classList.remove('dragover-ungroup');
        const draggedVmId = e.dataTransfer?.getData('text/plain');
        if (draggedVmId) moveVmToGroup(draggedVmId, null);
      });
    }

    const grpRenameInput = document.getElementById('vmGroupInlineRenameInput');
    if (grpRenameInput) {
      const targetGrp = vmGroupsState.find((g) => g.id === renamingGroupId);
      let grpCommitted = false;
      const commitGrpRename = () => {
        if (grpCommitted) return;
        grpCommitted = true;
        const nextName = grpRenameInput.value.trim();
        renamingGroupId = null;
        if (targetGrp && nextName && nextName !== targetGrp.name) {
          const prevName = targetGrp.name;
          targetGrp.name = nextName;
          if (serverAdapter.isLive) {
            void serverAdapter
              .renameVmGroup(targetGrp.id, nextName)
              .catch((err) => {
                targetGrp.name = prevName;
                renderVmList();
                showNotice(err?.message || '重命名分组失败', 'error');
              });
          }
        }
        renderVmList();
      };
      grpRenameInput.addEventListener('click', (e) => e.stopPropagation());
      grpRenameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); commitGrpRename(); }
        else if (e.key === 'Escape') { e.preventDefault(); grpCommitted = true; renamingGroupId = null; renderVmList(); }
      });
      grpRenameInput.addEventListener('blur', commitGrpRename);
    }

    let groupClickTimer = null;
    container.querySelectorAll('[data-grp-id]').forEach((el) => {
      const grpId = el.getAttribute('data-grp-id');
      const grp = vmGroupsState.find((g) => g.id === grpId);
      if (!grp) return;
      el.addEventListener('click', (e) => {
        if (renamingGroupId) return;
        if (e.detail >= 2) {
          if (groupClickTimer) { clearTimeout(groupClickTimer); groupClickTimer = null; }
          return;
        }
        if (groupClickTimer) clearTimeout(groupClickTimer);
        groupClickTimer = setTimeout(() => {
          groupClickTimer = null;
          grp.collapsed = !grp.collapsed;
          renderVmList();
        }, 180);
      });
      el.addEventListener('dblclick', (e) => {
        e.preventDefault();
        e.stopPropagation();
        if (groupClickTimer) { clearTimeout(groupClickTimer); groupClickTimer = null; }
        renamingGroupId = grp.id;
        renderVmList();
        const input = document.getElementById('vmGroupInlineRenameInput');
        if (input) { input.focus(); input.select(); }
      });
      el.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        e.stopPropagation();
        showGroupContextMenu(grp, e.clientX, e.clientY);
      });
      el.addEventListener('dragover', (e) => {
        e.preventDefault();
        el.classList.add('dragover');
      });
      el.addEventListener('dragleave', () => el.classList.remove('dragover'));
      el.addEventListener('drop', (e) => {
        e.preventDefault();
        e.stopPropagation();
        el.classList.remove('dragover');
        const draggedVmId = e.dataTransfer?.getData('text/plain');
        if (draggedVmId) moveVmToGroup(draggedVmId, grp.id);
      });
    });

    container.querySelectorAll('[data-vm-id]').forEach((el) => {
      el.addEventListener('dragstart', (e) => {
        const vmId = el.getAttribute('data-vm-id');
        if (vmId && e.dataTransfer) e.dataTransfer.setData('text/plain', vmId);
      });
      el.addEventListener('dblclick', (e) => {
        e.preventDefault();
        e.stopPropagation();
        const vmId = el.getAttribute('data-vm-id');
        if (!vmId) return;
        renamingVmId = vmId;
        renderVmList();
        const input = document.getElementById('vmInlineRenameInput');
        if (input) { input.focus(); input.select(); }
      });
    });

    const renameInput = document.getElementById('vmInlineRenameInput');
    if (renameInput) {
      const targetVm = filtered.find((v) => v.id === renamingVmId);
      let vmCommitted = false;
      const commitRename = () => {
        if (vmCommitted) return;
        vmCommitted = true;
        const nextName = renameInput.value.trim();
        renamingVmId = null;
        if (targetVm && nextName && nextName !== targetVm.name) {
          const prevName = targetVm.name;
          targetVm.name = nextName;
          renderDashboardSummary();
          if (serverAdapter.isLive) {
            void serverAdapter
              .renameVm(targetVm.id, nextName)
              .then(() => showNotice(`已重命名为 ${nextName}`))
              .catch((err) => {
                targetVm.name = prevName;
                renderDashboardSummary();
                renderVmList();
                showNotice(err?.message || '重命名虚拟机失败', 'error');
              });
          }
        }
        renderVmList();
      };
      renameInput.addEventListener('click', (e) => e.stopPropagation());
      renameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); commitRename(); }
        else if (e.key === 'Escape') { e.preventDefault(); vmCommitted = true; renamingVmId = null; renderVmList(); }
      });
      renameInput.addEventListener('blur', commitRename);
    }

    container.querySelectorAll('[data-vm-id]').forEach((el) => {
      el.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        const vmId = el.getAttribute('data-vm-id');
        const vm = activeVms.find((item) => item.id === vmId);
        if (!vm) return;
        if (state.selectedVmId !== vmId) {
          state.vmAddOpen = false;
          syncVmAddVisibility();
          state.selectedVmId = vmId;
          if (!serverAdapter.isLive) activateDemoVm(vmId);
          renderVmList();
          renderDashboardSummary();
          renderActiveWorkspace();
        }
        showVmListContextMenu(vm, e.clientX, e.clientY);
      });

      el.addEventListener('click', () => {
        if (renamingVmId) return;
        state.vmAddOpen = false;
        syncVmAddVisibility();
        state.selectedVmId = el.getAttribute('data-vm-id');
        state.selectedGpuIdx = 0;
        state.selectedDiskIdx = 0;
        state.selectedNetIdx = 0;
        state.gpuMode = 'list';
        state.storageMode = 'list';
        state.storageInlineEditIdx = null;
        state.nicMode = 'list';
        state.vtpmMode = 'main';
        state.vtpmSettingsTab = 'keys';
        state.vtpmConfirmDisable = false;
        state.gpuScenario = 'normal';
        state.gpuSelectedRebindId = '';
        state.ribbonComboOpen = false;
        notifyParentHostState();
        if (serverAdapter.isLive && state.selectedVmId) {
          applyVmDetailToState(state.selectedVmId);
        } else if (state.selectedVmId) {
          activateDemoVm(state.selectedVmId);
        }
        renderVmList();
        renderDashboardSummary();
        renderActiveWorkspace();
        syncTelemetryTarget();
        if (serverAdapter.isLive && state.selectedVmId) {
          void safeLoadVmDetails(state.selectedVmId);
        }
      });
    });
  }

  let activeVmTipTarget = null;
  let activeVmTipId = null;

  function getVmBadgeTooltipEl() {
    if (typeof document === 'undefined' || !document.body) return null;
    let tip = document.getElementById('vmBadgeTooltip');
    if (!tip) {
      tip = document.createElement('div');
      tip.id = 'vmBadgeTooltip';
      tip.className = 'vm-badge-tooltip';
      tip.hidden = true;
      document.body.appendChild(tip);
    }
    return tip;
  }

  function hideVmBadgeTooltip() {
    activeVmTipTarget = null;
    activeVmTipId = null;
    const tip = document.getElementById('vmBadgeTooltip');
    if (tip) tip.hidden = true;
  }

  function syncVmBadgeTooltip(targetEl = activeVmTipTarget) {
    const tip = getVmBadgeTooltipEl();
    if (!tip) return;
    if (!targetEl || !targetEl.isConnected) {
      tip.hidden = true;
      activeVmTipTarget = null;
      return;
    }
    const osFlyout = document.getElementById('osPickerFlyout');
    if (osFlyout && !osFlyout.hidden) {
      tip.hidden = true;
      return;
    }
    const raw = targetEl.getAttribute('data-vm-tip');
    if (!raw) {
      tip.hidden = true;
      return;
    }
    activeVmTipTarget = targetEl;
    activeVmTipId = targetEl.getAttribute('data-vm-tip-id') || null;
    tip.textContent = raw;
    tip.hidden = false;
    const rect = targetEl.getBoundingClientRect?.();
    if (rect) {
      const tipRect = tip.getBoundingClientRect();
      const left = Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
      const fitsBelow = rect.bottom + 8 + tipRect.height <= window.innerHeight - 8;
      const top = fitsBelow ? rect.bottom + 8 : Math.max(8, rect.top - tipRect.height - 8);
      tip.style.left = `${Math.round(left)}px`;
      tip.style.top = `${Math.round(top)}px`;
    }
  }

  function applyVmBadgeTipAttr(el, tipText, tipId = '') {
    if (!el) return;
    if (!tipText) {
      el.removeAttribute('data-vm-tip');
      el.removeAttribute('data-vm-tip-id');
      return;
    }
    el.removeAttribute('title');
    if (tipId) el.setAttribute('data-vm-tip-id', tipId);
    el.setAttribute('data-vm-tip', String(tipText));
  }

  if (!winEl.dataset.vmBadgeTipBound) {
    winEl.dataset.vmBadgeTipBound = '1';
    winEl.addEventListener('mouseover', (e) => {
      const target = e.target.closest?.('[data-vm-tip]');
      if (target !== activeVmTipTarget) {
        activeVmTipTarget = target || null;
        syncVmBadgeTooltip(activeVmTipTarget);
      }
    });
    winEl.addEventListener('focusin', (e) => {
      const target = e.target.closest?.('[data-vm-tip]');
      if (target) syncVmBadgeTooltip(target);
    });
    winEl.addEventListener('focusout', () => {
      hideVmBadgeTooltip();
    });
    winEl.addEventListener('mouseleave', () => {
      hideVmBadgeTooltip();
    });
    winEl.addEventListener('scroll', () => {
      if (activeVmTipTarget) syncVmBadgeTooltip(activeVmTipTarget);
    }, true);
  }

  let vmScreenHoverEnterTimer = null;
  let vmScreenHoverLeaveTimer = null;

  function clearVmScreenHoverTimers() {
    if (vmScreenHoverEnterTimer) {
      clearTimeout(vmScreenHoverEnterTimer);
      vmScreenHoverEnterTimer = null;
    }
    if (vmScreenHoverLeaveTimer) {
      clearTimeout(vmScreenHoverLeaveTimer);
      vmScreenHoverLeaveTimer = null;
    }
  }

  function buildVmScreenSvg(vm, variant = 'hd') {
    const safeName = escapeHtmlText(vm?.name || 'NewVM');
    const osText = `${vm?.osText || ''} ${vm?.name || ''}`;
    const isLinux = /linux|ubuntu|debian|fedora|openwrt|arch|alpine/i.test(osText);
    const seq = Math.max(1, Number(state.vmScreenRefreshSeq) || 1);
    const minOff = (seq - 1) % 60;
    const hh = String(12 + Math.floor((seq - 1) / 60)).padStart(2, '0');
    const mm = String((50 + minOff) % 60).padStart(2, '0');
    const cpuNum = vm?.running ? Math.min(92, Math.max(6, (12 + seq * 7) % 48)) : 0;
    const memVal = (vm?.usedMemoryGb || 1.4).toFixed(1);
    const memCap = (vm?.memoryGb || 4.0).toFixed(1);
    const genNum = Number(vm?.generation || vm?.gen || 2) === 1 ? 1 : 2;
    const bgId = `vmScrBg_${variant}_${seq}`;
    const preserveMode = variant === 'thumb' ? 'xMidYMid slice' : 'xMidYMid meet';

    if (isLinux) {
      return `
        <svg viewBox="0 0 1280 720" preserveAspectRatio="${preserveMode}" class="vm-screen-svg ${variant === 'thumb' ? 'is-thumb' : 'is-hd'}" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="${safeName} Linux 屏幕画面">
          <defs>
            <linearGradient id="${bgId}" x1="0%" y1="0%" x2="100%" y2="100%">
              <stop offset="0%" stop-color="#191026"/>
              <stop offset="55%" stop-color="#2B143D"/>
              <stop offset="100%" stop-color="#0F172A"/>
            </linearGradient>
          </defs>
          <rect width="1280" height="720" fill="url(#${bgId})"/>
          <circle cx="980" cy="180" r="240" fill="#A855F7" fill-opacity="0.16"/>
          <circle cx="240" cy="580" r="210" fill="#EC4899" fill-opacity="0.12"/>
          <rect x="0" y="0" width="1280" height="38" fill="rgba(12, 12, 16, 0.84)"/>
          <text x="22" y="25" fill="#E5E7EB" font-size="16" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">Activities</text>
          <text x="640" y="25" text-anchor="middle" fill="#F9FAFB" font-size="16" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${hh}:${mm}</text>
          <text x="1252" y="25" text-anchor="end" fill="#A7F3D0" font-size="14" font-family="Consolas, monospace">ETH0 172.24.118.94</text>
          <g transform="translate(150, 96)">
            <rect width="980" height="516" rx="14" fill="#18181F" stroke="rgba(255,255,255,0.16)" stroke-width="2"/>
            <rect width="980" height="44" rx="14" fill="#23232D"/>
            <rect y="30" width="980" height="14" fill="#23232D"/>
            <circle cx="26" cy="22" r="7" fill="#EF4444"/>
            <circle cx="48" cy="22" r="7" fill="#F59E0B"/>
            <circle cx="70" cy="22" r="7" fill="#10B981"/>
            <text x="490" y="27" text-anchor="middle" fill="#D1D5DB" font-size="16" font-family="Consolas, monospace">admin@${safeName}: ~/workspace</text>
            <text x="36" y="96" fill="#4ADE80" font-size="22" font-family="Consolas, monospace">$ uname -a &amp;&amp; uptime</text>
            <text x="36" y="138" fill="#E5E7EB" font-size="20" font-family="Consolas, monospace">Linux ${safeName} 6.8.0-generic x86_64/arm64 (Gen ${genNum})</text>
            <text x="36" y="190" fill="#4ADE80" font-size="22" font-family="Consolas, monospace">$ vmstat --session</text>
            <text x="36" y="232" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">HOST_NODE   : ${safeName}</text>
            <text x="36" y="268" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">CPU_LOAD    : ${cpuNum}% across ${vm?.cores || 4} vCPU</text>
            <text x="36" y="304" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">MEMORY      : ${memVal} GB / ${memCap} GB</text>
            <text x="36" y="340" fill="#93C5FD" font-size="20" font-family="Consolas, monospace">DISPLAY     : 1280 x 720 (Hyper-V Basic Video Frame #${seq})</text>
            <text x="36" y="400" fill="#FDE68A" font-size="20" font-family="Consolas, monospace">systemd-journald: system ready, waiting for SSH / console</text>
            <rect x="36" y="434" width="14" height="26" fill="#4CC2FF"/>
          </g>
        </svg>
      `;
    }

    return `
      <svg viewBox="0 0 1280 720" preserveAspectRatio="${preserveMode}" class="vm-screen-svg ${variant === 'thumb' ? 'is-thumb' : 'is-hd'}" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="${safeName} Windows 屏幕画面">
        <defs>
          <linearGradient id="${bgId}" x1="0%" y1="0%" x2="100%" y2="100%">
            <stop offset="0%" stop-color="#07152B"/>
            <stop offset="50%" stop-color="#0C2A57"/>
            <stop offset="100%" stop-color="#091D3E"/>
          </linearGradient>
        </defs>
        <rect width="1280" height="720" fill="url(#${bgId})"/>
        <ellipse cx="640" cy="340" rx="430" ry="250" fill="#2563EB" fill-opacity="0.22"/>
        <ellipse cx="760" cy="390" rx="280" ry="170" fill="#38BDF8" fill-opacity="0.18"/>
        <g transform="translate(170, 92)">
          <rect width="940" height="492" rx="14" fill="#141820" stroke="rgba(255,255,255,0.18)" stroke-width="2"/>
          <rect width="940" height="46" rx="14" fill="#1E2430"/>
          <rect y="32" width="940" height="14" fill="#1E2430"/>
          <rect x="18" y="13" width="20" height="20" rx="4" fill="#2563EB"/>
          <text x="23" y="28" fill="#FFFFFF" font-size="13" font-family="Consolas, monospace">&gt;_</text>
          <text x="50" y="29" fill="#F3F4F6" font-size="17" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">管理员 Windows PowerShell</text>
          <line x1="874" y1="23" x2="888" y2="23" stroke="#9CA3AF" stroke-width="2"/>
          <rect x="904" y="16" width="12" height="12" fill="none" stroke="#9CA3AF" stroke-width="2"/>
          <text x="36" y="102" fill="#E5E7EB" font-size="22" font-family="Consolas, monospace">PS C:\\Users\\Administrator&gt; Get-VmHealthSummary</text>
          <text x="36" y="156" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">ComputerName      : ${safeName}</text>
          <text x="36" y="194" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">FirmwareGen       : Generation ${genNum} (Hyper-V VideoHead)</text>
          <text x="36" y="232" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">LogicalProcessors : ${vm?.cores || 4} vCPU  (Load ${cpuNum}%)</text>
          <text x="36" y="270" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">MemoryAssigned    : ${memVal} GB / ${memCap} GB</text>
          <text x="36" y="308" fill="#60A5FA" font-size="20" font-family="Consolas, monospace">IPv4Address       : ${escapeHtmlText(vm?.running ? (vm?.ipWhenRunning || '172.24.118.94') : '--')}</text>
          <text x="36" y="346" fill="#34D399" font-size="20" font-family="Consolas, monospace">ThumbnailStream   : Active  1280 x 720  Frame #${seq}</text>
          <line x1="36" y1="380" x2="904" y2="380" stroke="rgba(255,255,255,0.12)" stroke-width="1"/>
          <text x="36" y="422" fill="#CBD5E1" font-size="19" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">当前来宾会话运行平稳，点击“连接”即可进入键鼠交互控制台</text>
          <rect x="36" y="446" width="13" height="24" fill="#4CC2FF"/>
        </g>
        <rect x="0" y="656" width="1280" height="64" fill="rgba(16, 20, 28, 0.88)"/>
        <g transform="translate(556, 672)">
          <rect x="0" y="0" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="16" y="0" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="0" y="16" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="16" y="16" width="13" height="13" rx="1.5" fill="#4CC2FF"/>
          <rect x="52" y="2" width="26" height="26" rx="6" fill="rgba(255,255,255,0.16)"/>
          <rect x="92" y="2" width="26" height="26" rx="6" fill="#2563EB"/>
          <rect x="132" y="2" width="26" height="26" rx="6" fill="rgba(52,211,153,0.35)"/>
        </g>
        <text x="1250" y="695" text-anchor="end" fill="#E5E7EB" font-size="17" font-family="Segoe UI Variable Text, Microsoft YaHei UI, sans-serif">${hh}:${mm}</text>
      </svg>
    `;
  }

  const vmLiveScreenshotCache = new Map();

  function clearLiveVmScreenshotCache(targetVmId = null) {
    if (targetVmId) {
      const prev = vmLiveScreenshotCache.get(targetVmId);
      if (prev?.url) {
        try { URL.revokeObjectURL(prev.url); } catch {}
      }
      vmLiveScreenshotCache.delete(targetVmId);
      return;
    }
    vmLiveScreenshotCache.forEach((entry) => {
      if (entry?.url) {
        try { URL.revokeObjectURL(entry.url); } catch {}
      }
    });
    vmLiveScreenshotCache.clear();
  }

  function renderVmScreenStageContent(vm, variant = 'hd') {
    if (!serverAdapter.isLive) {
      return buildVmScreenSvg(vm, variant);
    }
    const entry = vm?.id ? vmLiveScreenshotCache.get(vm.id) : null;
    if (entry?.url) {
      return `<img class="vm-screen-live-img" src="${entry.url}" alt="${escapeHtmlText(vm?.name || 'VM 画面')}" style="width:100%;height:100%;object-fit:cover;display:block;border-radius:inherit;" />`;
    }
    const label = entry?.failed
      ? '暂未获取到虚拟机显存画面'
      : '正在获取实时屏幕画面…';
    return `<div style="width:100%;height:100%;min-height:${variant === 'thumb' ? '64px' : '200px'};display:flex;align-items:center;justify-content:center;background:#10141c;color:var(--TextFillColorSecondaryBrush);font-size:${variant === 'thumb' ? '11px' : '13px'};text-align:center;padding:8px;">${label}</div>`;
  }

  async function requestLiveVmScreenshot(vm, force = false) {
    if (!serverAdapter.isLive || !vm?.id || !vm.running) return;
    const seq = Math.max(1, Number(state.vmScreenRefreshSeq) || 1);
    const existing = vmLiveScreenshotCache.get(vm.id);
    if (!force && existing?.pending) return;
    const failedCoolingDown = Boolean(existing?.failed && existing.failedAt && Date.now() - existing.failedAt < 2500);
    if (!force && existing?.seq === seq && (existing.url || failedCoolingDown)) return;
    const prevUrl = existing?.url || '';
    vmLiveScreenshotCache.set(vm.id, {
      url: prevUrl,
      seq,
      width: existing?.width || 960,
      height: existing?.height || 540,
      pending: true,
      failed: false,
      failedAt: 0
    });
    try {
      const shot = await serverAdapter.captureVmScreenshot(vm.id, 960, 540);
      if (!serverAdapter.isLive) return;
      if (shot?.blob) {
        const nextUrl = URL.createObjectURL(shot.blob);
        if (prevUrl) {
          try { URL.revokeObjectURL(prevUrl); } catch {}
        }
        vmLiveScreenshotCache.set(vm.id, {
          url: nextUrl,
          seq,
          width: shot.width || 960,
          height: shot.height || 540,
          pending: false,
          failed: false,
          failedAt: 0
        });
      } else {
        vmLiveScreenshotCache.set(vm.id, {
          url: prevUrl,
          seq,
          width: 960,
          height: 540,
          pending: false,
          failed: true,
          failedAt: Date.now()
        });
      }
    } catch {
      vmLiveScreenshotCache.set(vm.id, {
        url: prevUrl,
        seq,
        width: 960,
        height: 540,
        pending: false,
        failed: true,
        failedAt: Date.now()
      });
    }
    if (getVm()?.id === vm.id) {
      syncVmScreenPreviewSurfaces();
      const overviewCard = document.getElementById('vmOverviewScreenCard');
      if (overviewCard && state.navTarget === 'vm' && state.activeTabKey === 'overview') {
        const inlineStage = overviewCard.querySelector('.vm-screen-stage.is-overview-inline');
        if (inlineStage) inlineStage.innerHTML = renderVmScreenStageContent(vm, 'hd');
        const shot = vmLiveScreenshotCache.get(vm.id);
        const kvVal = overviewCard.querySelector('.vm-overview-screen-kv-val');
        if (kvVal && vm.running) {
          kvVal.textContent = `运行中 (${shot?.width || 960} × ${shot?.height || 540}，帧 #${seq})`;
        }
      }
    }
  }

  function setVmScreenHoverOpen(open) {
    const popover = document.getElementById('vmScreenHoverPopover');
    if (!popover) return;
    const vm = getVm();
    const hasSignal = Boolean(vm?.running) && vm?.screenSignal !== false;
    const canShow =
      Boolean(open) &&
      state.navTarget === 'vm' &&
      !state.vmAddOpen &&
      state.vmScreenPreviewMode === 'hover' &&
      hasSignal &&
      !vm?._empty;
    popover.hidden = !canShow;
    if (canShow) {
      if (serverAdapter.isLive) void requestLiveVmScreenshot(vm);
      const stageEl = document.getElementById('vmScreenHoverStage');
      if (stageEl) stageEl.innerHTML = renderVmScreenStageContent(vm, 'hd');
    }
  }

  function setVmScreenLightboxOpen(open) {
    const modal = document.getElementById('vmScreenLightbox');
    const vm = getVm();
    const hasSignal = Boolean(vm?.running) && vm?.screenSignal !== false;
    const canShow = Boolean(open) && hasSignal && !vm?._empty;
    state.vmScreenPreviewOpen = canShow;
    if (!modal) return;
    modal.hidden = !canShow;
    if (canShow) {
      if (serverAdapter.isLive) void requestLiveVmScreenshot(vm);
      const shot = serverAdapter.isLive ? vmLiveScreenshotCache.get(vm.id) : null;
      const dims = serverAdapter.isLive ? `${shot?.width || 960} × ${shot?.height || 540}` : '1280 × 720';
      const titleEl = document.getElementById('vmScreenLightboxTitle');
      const metaEl = document.getElementById('vmScreenLightboxMeta');
      const stageEl = document.getElementById('vmScreenLightboxStage');
      const noteEl = document.getElementById('vmScreenLightboxNote');
      if (titleEl) titleEl.textContent = `${vm.name || 'NewVM'} 屏幕预览`;
      if (metaEl) metaEl.textContent = `${dims} (帧 #${state.vmScreenRefreshSeq})`;
      if (stageEl) stageEl.innerHTML = renderVmScreenStageContent(vm, 'hd');
      if (noteEl) noteEl.textContent = '通过 WMI 基本会话显存抓取，无需开启控制台连接即可清晰查看桌面状态';
    }
  }

  function syncVmScreenPreviewSurfaces() {
    const vm = getVm();
    const previewBorder = document.getElementById('vmPreviewBorder');
    const monitorInner = document.getElementById('vmMonitorInner') || previewBorder?.querySelector('.vm-monitor-inner');
    const zoomBadge = document.getElementById('vmMonitorZoomBadge');
    const mode = state.vmScreenPreviewMode || 'hover';
    const hasSignal = Boolean(vm?.running) && vm?.screenSignal !== false;

    if (serverAdapter.isLive && hasSignal && !vm?._empty) {
      void requestLiveVmScreenshot(vm);
    }

    if (monitorInner) {
      monitorInner.hidden = !hasSignal;
      monitorInner.innerHTML = hasSignal ? renderVmScreenStageContent(vm, 'thumb') : '';
    }
    if (previewBorder) {
      const interactive = hasSignal && !vm?._empty && (mode === 'hover' || mode === 'click');
      previewBorder.classList.toggle('has-preview-interactive', interactive);
      previewBorder.classList.toggle('is-mode-hover', hasSignal && mode === 'hover');
      previewBorder.classList.toggle('is-mode-click', hasSignal && mode === 'click');
      previewBorder.title = !hasSignal
        ? ''
        : mode === 'hover'
          ? '悬停查看高清画面'
          : mode === 'click'
            ? '点击查看高清画面'
            : '下方状态页已固定展示高清画面，点击可直接开启控制台';
    }
    if (zoomBadge) {
      zoomBadge.hidden = !(hasSignal && mode === 'click');
    }
    if (mode !== 'hover' || !hasSignal || state.vmAddOpen || state.navTarget !== 'vm') {
      setVmScreenHoverOpen(false);
    } else if (!document.getElementById('vmScreenHoverPopover')?.hidden) {
      setVmScreenHoverOpen(true);
    }
    if (state.vmScreenPreviewOpen && (!hasSignal || mode !== 'click' || state.vmAddOpen || state.navTarget !== 'vm')) {
      setVmScreenLightboxOpen(false);
    } else if (state.vmScreenPreviewOpen) {
      setVmScreenLightboxOpen(true);
    }
  }

  function bindVmScreenPreviewInteractions() {
    const previewBorder = document.getElementById('vmPreviewBorder');
    const lightbox = document.getElementById('vmScreenLightbox');

    if (previewBorder && !previewBorder.dataset.screenPreviewBound) {
      previewBorder.dataset.screenPreviewBound = '1';
      previewBorder.addEventListener('mouseenter', () => {
        if (state.vmScreenPreviewMode !== 'hover') return;
        const vm = getVm();
        if (!vm?.running || vm?._empty || vm?.screenSignal === false) return;
        clearVmScreenHoverTimers();
        vmScreenHoverEnterTimer = setTimeout(() => {
          setVmScreenHoverOpen(true);
        }, 120);
      });
      previewBorder.addEventListener('mouseleave', () => {
        clearVmScreenHoverTimers();
        vmScreenHoverLeaveTimer = setTimeout(() => {
          setVmScreenHoverOpen(false);
        }, 80);
      });
      previewBorder.addEventListener('click', (e) => {
        e.stopPropagation();
        const vm = getVm();
        if (!vm?.running || vm?._empty || vm?.screenSignal === false) return;
        if (state.vmScreenPreviewMode === 'click') {
          setVmScreenLightboxOpen(true);
        } else if (state.vmScreenPreviewMode === 'hover') {
          const hoverPopover = document.getElementById('vmScreenHoverPopover');
          const isOpen = hoverPopover && !hoverPopover.hidden;
          setVmScreenHoverOpen(!isOpen);
        } else if (state.vmScreenPreviewMode === 'overview') {
          document.getElementById('vmOverviewScreenCard')?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        }
      });
    }

    if (lightbox && !lightbox.dataset.screenLightboxBound) {
      lightbox.dataset.screenLightboxBound = '1';
      lightbox.addEventListener('click', (e) => {
        if (e.target === lightbox) setVmScreenLightboxOpen(false);
      });
      document.getElementById('vmScreenLightboxCloseBtn')?.addEventListener('click', () => {
        setVmScreenLightboxOpen(false);
      });
      document.getElementById('vmScreenLightboxRefreshBtn')?.addEventListener('click', () => {
        state.vmScreenRefreshSeq += 1;
        const curVm = getVm();
        if (serverAdapter.isLive && curVm?.running) {
          void requestLiveVmScreenshot(curVm, true);
        }
        syncVmScreenPreviewSurfaces();
      });
      document.getElementById('vmScreenLightboxConnectBtn')?.addEventListener('click', () => {
        setVmScreenLightboxOpen(false);
        document.getElementById('vmConnectBtn')?.click();
      });
      window.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && state.vmScreenPreviewOpen) {
          setVmScreenLightboxOpen(false);
        }
      });
    }
  }

  function buildVmOverviewScreenCardHtml(vm) {
    const running = Boolean(vm?.running);
    const osName = vm?.osText || 'Windows';
    const seq = state.vmScreenRefreshSeq || 1;
    if (serverAdapter.isLive && running && vm?.id) {
      void requestLiveVmScreenshot(vm);
    }
    const liveShot = serverAdapter.isLive && vm?.id ? vmLiveScreenshotCache.get(vm.id) : null;
    const dims = serverAdapter.isLive ? `${liveShot?.width || 960} × ${liveShot?.height || 540}` : '1280 × 720';
    const statusText = running ? `运行中 (${dims}，帧 #${seq})` : '已关机';
    const descText = running
      ? '通过基本会话显存定时抓取来宾屏幕，无需连接即可清晰查看桌面与引导界面'
      : '虚拟机当前未开机，启动后将在此卡片持续显示清晰屏幕缩略图';
    const stageHtml = running
      ? `<div class="vm-screen-stage is-overview-inline">${renderVmScreenStageContent(vm, 'hd')}</div>`
      : `
        <div class="vm-overview-screen-standby">
          <img class="vm-overview-standby-os" src="${escapeHtmlText(vm?.osImage || '/ui-design/os/Windows.svg')}" alt="${escapeHtmlText(osName)}" />
          <div class="vm-overview-standby-text">当前虚拟机未开机</div>
          <button type="button" class="winui-btn accent" data-vm-screen-action="demo-start">启动并查看画面</button>
        </div>
      `;
    return `
      <section class="vm-overview-screen-card" id="vmOverviewScreenCard" aria-label="状态页屏幕实时预览">
        <div class="vm-overview-screen-viewport">${stageHtml}</div>
        <div class="vm-overview-screen-info">
          <div class="vm-overview-screen-title-row">
            <span class="vm-screen-live-dot ${running ? '' : 'is-off'}" aria-hidden="true"></span>
            <span class="vm-overview-screen-title">屏幕画面预览</span>
            <span class="vm-screen-meta-pill">${escapeHtmlText(running ? '基本会话显存' : '已停止')}</span>
          </div>
          <div class="vm-overview-screen-desc">${escapeHtmlText(descText)}</div>
          <div class="vm-overview-screen-kv">
            <div class="vm-overview-screen-kv-item">
              <span class="vm-overview-screen-kv-label">采集状态</span>
              <span class="vm-overview-screen-kv-val">${escapeHtmlText(statusText)}</span>
            </div>
            <div class="vm-overview-screen-kv-item">
              <span class="vm-overview-screen-kv-label">刷新策略</span>
              <span class="vm-overview-screen-kv-val">${running ? '每 6 秒自动同步' : '开机后自动开始'}</span>
            </div>
          </div>
          <div class="vm-overview-screen-actions">
            ${running ? `
              <button type="button" class="winui-btn" data-vm-screen-action="refresh">刷新画面</button>
              <button type="button" class="winui-btn accent" data-vm-screen-action="connect">连接控制台</button>
            ` : `
              <button type="button" class="winui-btn accent" data-vm-screen-action="demo-start">立即启动预览</button>
            `}
          </div>
        </div>
      </section>
    `;
  }

  // 2. Render Summary Card (VmDashboardView.xaml lines 11-54 & Presentation.cs)
  function renderDashboardSummary() {
    const vm = getVm();
    const osImg = document.getElementById('vmOsImage');
    const sysIconPanel = document.getElementById('vmSystemIconPanel');
    const previewBorder = document.getElementById('vmPreviewBorder');
    if (osImg) osImg.src = vm.osImage;
    if (sysIconPanel) {
      sysIconPanel.style.cursor = vm._empty ? 'default' : 'pointer';
      sysIconPanel.title = vm._empty ? '' : '点击切换系统标志';
      if (!sysIconPanel.dataset.osPickerBound) {
        sysIconPanel.dataset.osPickerBound = '1';
        sysIconPanel.addEventListener('click', (e) => {
          e.stopPropagation();
          if (!getVm()._empty) toggleOsPickerFlyout();
        });
      }
    }
    if (sysIconPanel && previewBorder) {
      sysIconPanel.style.display = vm.running ? 'none' : 'flex';
      previewBorder.hidden = !vm.running;
    }
    bindVmScreenPreviewInteractions();
    syncVmScreenPreviewSurfaces();

    const titleEl = document.getElementById('vmTitleText');
    if (titleEl) titleEl.textContent = vm.name;

    const powerWrap = document.getElementById('vmPowerWrap');
    const powerMainBtn = document.getElementById('vmPowerMainBtn');
    const powerDropBtn = document.getElementById('vmPowerDropBtn');
    const powerFlyout = document.getElementById('vmPowerFlyout');
    if (powerWrap && powerMainBtn && powerDropBtn) {
      const isSavedState = !vm.running && (String(vm.state || '').toLowerCase() === 'saved' || vm.saved === true || vm.stateText === '已保存');
      const preferSave = String(state.defaultPowerAction || 'Shutdown').toLowerCase() === 'save';
      powerWrap.className = `power-split-wrap ${vm.running ? 'running' : 'stopped'}`;
      powerMainBtn.textContent = vm.running ? (preferSave ? '保存状态' : '关机') : (isSavedState ? '恢复' : '启动');
      powerMainBtn.disabled = Boolean(vm._empty);
      powerDropBtn.hidden = !vm.running || Boolean(vm._empty);
      if ((!vm.running || vm._empty) && powerFlyout) powerFlyout.hidden = true;
    }
    const connectBtn = document.getElementById('vmConnectBtn');
    if (connectBtn) connectBtn.disabled = Boolean(vm._empty);

    const stateBadge = document.getElementById('vmStateBadge');
    const uptimeBadge = document.getElementById('vmUptimeBadge');
    const stateVerWrap = document.getElementById('vmStateVersionWrap');
    const configBadgeBox = document.getElementById('vmConfigBadgeBox');
    const stateText = document.getElementById('vmStateText');
    const uptimeText = document.getElementById('vmUptimeText');
    const genTextEl = document.getElementById('vmGenText');
    const displayStateText = serverAdapter.isLive
      ? (vm.stateText || (vm.running ? '运行中' : '已关机'))
      : (vm.running ? '运行中' : '已关机');
    const displayUptimeText = vm.running ? vm.liveUptime : '00:00:00';
    const genNum = Number(vm.gen || vm.generation || 2) === 1 ? 1 : 2;
    const verLabel = vm.versionText || '版本 11.0';

    if (stateText) stateText.textContent = displayStateText;
    if (uptimeText) uptimeText.textContent = displayUptimeText;
    if (genTextEl) genTextEl.textContent = `${genNum}代`;

    const genSwitchBtn = document.getElementById('vmGenSwitchBtn');

    applyVmBadgeTipAttr(stateBadge, vm.running
      ? '虚拟机当前正在运行，可通过右侧按钮关机或重启。'
      : '虚拟机当前处于关机状态，点击右侧“启动”即可开机。', 'state');
    applyVmBadgeTipAttr(uptimeBadge, vm.running
      ? '自上次启动或从已保存状态恢复以来的连续运行时长。'
      : '关机状态下不累计运行时长，开机后自动开始计时。', 'uptime');
    applyVmBadgeTipAttr(genSwitchBtn, genNum === 2
      ? '第 2 代采用 UEFI 固件，支持安全启动与 vTPM。'
      : '第 1 代采用传统 BIOS 固件，适配旧版系统。', 'gen');
    applyVmBadgeTipAttr(stateVerWrap, '决定虚拟硬件功能与宿主机兼容性的配置版本，支持升级但不支持降级。', 'state-ver');
    applyVmBadgeTipAttr(configBadgeBox, '汇总当前分配的虚拟处理器、内存与磁盘规格。', 'config');

    const cfgBadge = document.getElementById('vmConfigBadgeText');
    if (cfgBadge) cfgBadge.textContent = vm.configText;

    const genBadge = document.getElementById('vmGenerationBadge');
    const genText = document.getElementById('vmGenerationBadgeText');
    if (genBadge && genText) {
      genBadge.hidden = !vm.generationText;
      genText.textContent = vm.generationText;
      applyVmBadgeTipAttr(genBadge, '当前虚拟机的硬件固件代数（第 1 代 BIOS 或第 2 代 UEFI）。', 'gen-alt');
    }

    const verBadge = document.getElementById('vmVersionBadge');
    const verText = document.getElementById('vmVersionBadgeText');
    if (verBadge && verText) {
      verBadge.hidden = !vm.versionText;
      verText.textContent = vm.versionText;
      applyVmBadgeTipAttr(verBadge, '决定虚拟硬件功能与宿主兼容性的配置版本，支持升级但不支持降级。', 'ver-alt');
    }

    const ipVal = vm.running ? vm.ipWhenRunning : '--';

    if (!state.activeTags) {
      state.activeTags = {
        os: true,
        ip: false,
        spec: false,
        version: false,
        guid: true,
        folder: false
      };
    }
    const t = state.activeTags;

    const stateVerText = document.getElementById('vmStateVersionText');
    if (stateVerText) stateVerText.textContent = verLabel;

    const escapeTipAttr = (text) => escapeHtmlText(String(text || ''));

    const badgeRow2 = document.getElementById('vmBadgeRow2');
    if (badgeRow2) {
      const chips = [];
      if (t.os) {
        const osName = escapeHtmlText(vm.osText || 'Windows');
        const osTip = escapeTipAttr('点击切换系统图标标识，仅用于外观显示，不影响实际来宾系统。');
        chips.push(
          `<button class="vm-badge" data-open-os-picker="true" data-vm-tip-id="os" data-vm-tip="${osTip}"><span class="fi vm-badge-icon">&#xE74C;</span><span class="vm-badge-text">${osName}</span><span class="fi vm-os-badge-chevron">&#xE70D;</span></button>`
        );
      }
      if (t.guid !== false) {
        const guidVal = escapeHtmlText(vm.guid || '7A9C4E12-8B3F-4D21-9E6A-0F1B2C3D4E5F');
        const guidTip = escapeTipAttr('Hyper-V 分配的虚拟机全局唯一标识。');
        chips.push(
          `<div class="vm-badge" data-vm-tip-id="guid" data-vm-tip="${guidTip}"><span class="vm-badge-text vm-guid-text">${guidVal}</span></div>`
        );
      }
      if (t.spec) {
        const specTip = escapeTipAttr(`已分配 ${vm.cores} 个虚拟处理器核心与 ${vm.memoryGb} GB 内存。`);
        chips.push(
          `<div class="vm-badge" data-vm-tip-id="spec" data-vm-tip="${specTip}"><span class="fi vm-badge-icon">&#xE81E;</span><span class="vm-badge-text">${escapeHtmlText(vm.cores)} 核 / ${escapeHtmlText(vm.memoryGb)} GB</span></div>`
        );
      }
      if (t.ip) {
        const safeIpVal = escapeHtmlText(ipVal);
        const ipTip = escapeTipAttr(ipVal === '--'
          ? '当前暂未获取到经由 KVP 采集的来宾 IP 地址。'
          : '当前采集到的来宾网络 IP 地址，点击即可复制。');
        chips.push(
          `<button class="vm-badge" data-copy-ip="${safeIpVal}" data-vm-tip-id="ip" data-vm-tip="${ipTip}"><span class="fi vm-badge-icon">&#xE839;</span><span class="vm-badge-text">${safeIpVal}</span></button>`
        );
      }
      if (t.version) {
        const verRow2Tip = escapeTipAttr('决定虚拟硬件功能与宿主兼容性的配置版本，支持升级但不支持降级。');
        chips.push(
          `<div class="vm-badge" data-vm-tip-id="ver-row2" data-vm-tip="${verRow2Tip}"><span class="fi vm-badge-icon">&#xE946;</span><span class="vm-badge-text">${escapeHtmlText(verLabel)}</span></div>`
        );
      }
      if (t.folder) {
        const cfgPath = vm.configPath || (serverAdapter.isLive ? '' : `D:\\Hyper-V\\Virtual Machines\\${vm.name}.vmcx`);
        if (cfgPath) {
          const cfgTip = escapeTipAttr(serverAdapter.isLive
            ? `浏览配置所在目录或复制路径（${cfgPath}）`
            : `在资源管理器中定位配置文件（${cfgPath}）`);
          chips.push(
            `<button class="vm-badge" data-open-cfg="true" data-cfg-path="${escapeHtmlText(cfgPath)}" data-vm-tip-id="folder" data-vm-tip="${cfgTip}"><span class="fi fi-fluent vm-badge-icon">&#xF6B0;</span><span class="vm-badge-text">配置目录</span></button>`
          );
        }
      }
      badgeRow2.innerHTML = chips.join('');

      badgeRow2.querySelectorAll('[data-open-os-picker]').forEach((btn) => {
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          hideVmBadgeTooltip();
          toggleOsPickerFlyout();
        });
      });
      badgeRow2.querySelectorAll('[data-copy-guid]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy-guid') || '';
          if (val) {
            navigator.clipboard?.writeText(val).catch(() => {});
            showNotice(`已复制 GUID：${val}`);
          }
        });
      });
      badgeRow2.querySelectorAll('[data-toggle-fw]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (serverAdapter.isLive) {
            showNotice('虚拟机创建后不支持直接切换 BIOS / UEFI 世代', 'info');
            return;
          }
          vm.firmware = (vm.firmware || 'UEFI') === 'UEFI' ? 'MBR' : 'UEFI';
          renderDashboardSummary();
        });
      });
      badgeRow2.querySelectorAll('[data-copy-ip]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy-ip') || '';
          if (val && val !== '--') {
            navigator.clipboard?.writeText(val).catch(() => {});
            showNotice(`已复制 IP 地址：${val}`);
          }
        });
      });
      badgeRow2.querySelectorAll('[data-open-cfg]').forEach((btn) => {
        btn.addEventListener('click', async () => {
          const pathVal = btn.getAttribute('data-cfg-path') || vm.configPath || '';
          if (!pathVal) return;
          navigator.clipboard?.writeText(pathVal).catch(() => {});
          if (serverAdapter.isLive) {
            const sepIdx = Math.max(pathVal.lastIndexOf('\\'), pathVal.lastIndexOf('/'));
            const dirPath = sepIdx > 0 ? pathVal.slice(0, sepIdx) : pathVal;
            await openHostFsPicker({
              client: serverAdapter.client,
              title: `配置文件目录（${vm.name}）`,
              mode: 'file',
              initialPath: dirPath
            });
            return;
          }
          showNotice(`已在资源管理器定位：${pathVal}`);
        });
      });
    }

    const matrixOs = document.getElementById('vmMatrixOs');
    const matrixSpec = document.getElementById('vmMatrixSpec');
    const matrixIp = document.getElementById('vmMatrixIp');
    if (matrixOs) matrixOs.textContent = vm.osText;
    if (matrixSpec) matrixSpec.textContent = `${vm.cores} 核 / ${vm.memoryGb} GB`;
    if (matrixIp) matrixIp.textContent = ipVal;
    if (activeVmTipTarget && activeVmTipTarget.isConnected) {
      syncVmBadgeTooltip(activeVmTipTarget);
    } else if (activeVmTipId) {
      const nextTarget = winEl.querySelector?.(`[data-vm-tip-id="${activeVmTipId}"]`);
      if (nextTarget) {
        syncVmBadgeTooltip(nextTarget);
      } else {
        hideVmBadgeTooltip();
      }
    } else if (activeVmTipTarget) {
      hideVmBadgeTooltip();
    }
  }

  function closeOsPickerFlyout() {
    const flyout = document.getElementById('osPickerFlyout');
    if (flyout) flyout.hidden = true;
  }

  function renderOsPickerGrid(query = '') {
    const grid = document.getElementById('osPickerGrid');
    if (!grid) return;
    const vm = getVm();
    const currentOs = (vm.osText || 'Windows').toLowerCase();
    const q = query.trim().toLowerCase();
    const list = q ? OS_TYPES.filter((name) => name.toLowerCase().includes(q)) : OS_TYPES;

    if (list.length === 0) {
      grid.innerHTML = '<div class="os-picker-empty">未找到匹配的系统</div>';
      return;
    }

    grid.innerHTML = list
      .map((name) => {
        const selected = name.toLowerCase() === currentOs ? ' selected' : '';
        const safeName = escapeHtmlText(name);
        return `<button type="button" class="os-picker-item${selected}" data-pick-os="${safeName}" title="${safeName}">
          <img class="os-picker-item-img" src="/ui-design/os/${encodeURIComponent(name)}.svg" alt="" />
          <span class="os-picker-item-label">${safeName}</span>
        </button>`;
      })
      .join('');

    grid.querySelectorAll('[data-pick-os]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const picked = btn.getAttribute('data-pick-os');
        if (!picked) return;
        const curVm = getVm();
        if (!curVm || curVm._empty) return;
        closeOsPickerFlyout();
        if (serverAdapter.isLive) {
          serverAdapter
            .setVmOsType(curVm.id, picked)
            .then(() => showNotice('系统图标已同步到宿主机元数据'))
            .catch((err) => showNotice(err?.message || '修改系统图标失败', 'error'));
          return;
        }
        curVm.osText = picked;
        curVm.osImage = `/ui-design/os/${picked}.svg`;
        renderDashboardSummary();
      });
    });
  }

  function toggleOsPickerFlyout() {
    const flyout = document.getElementById('osPickerFlyout');
    const search = document.getElementById('osPickerSearch');
    if (!flyout) return;
    const willOpen = flyout.hidden;
    if (!willOpen) {
      closeOsPickerFlyout();
      return;
    }
    if (!flyout.dataset.bound) {
      flyout.dataset.bound = '1';
      flyout.addEventListener('click', (e) => e.stopPropagation());
      search?.addEventListener('input', () => renderOsPickerGrid(search.value));
      search?.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') closeOsPickerFlyout();
      });
      document.addEventListener('click', closeOsPickerFlyout);
    }
    if (search) search.value = '';
    renderOsPickerGrid('');
    flyout.hidden = false;
    search?.focus();
  }

  // 3. Render PageTabs (VmDashboardView.Settings.cs lines 24-25 + VmTabs.cs)
  function ensureSelectedTabVisible(bar) {
    const selBtn = bar.querySelector('.vm-tab-btn.selected');
    if (!selBtn || bar.clientWidth <= 0) return;
    const left = selBtn.offsetLeft;
    const right = left + selBtn.offsetWidth;
    if (left < bar.scrollLeft || selBtn.offsetWidth > bar.clientWidth) {
      bar.scrollLeft = left;
    } else if (right > bar.scrollLeft + bar.clientWidth) {
      bar.scrollLeft = right - bar.clientWidth;
    }
  }

  function getLocalizedLabel(item) {
    if (state.uiLang === 'en') {
      if (state.enShort && item.titleEnShort) return item.titleEnShort;
      return item.titleEn || item.title;
    }
    return item.title;
  }

  function renderPageTabs() {
    const bar = document.getElementById('vmPageTabsBar');
    if (!bar) return;
    const prevScroll = bar.scrollLeft;
    const existingTrailing = document.getElementById('vmPageTabsTrailing');

    const tabs = [...PAGE_TABS];
    if (state.tailOrder === 'advanced-first') {
      const spIdx = tabs.findIndex((t) => t.key === 'checkpoints');
      const adIdx = tabs.findIndex((t) => t.key === 'advanced');
      if (spIdx !== -1 && adIdx !== -1 && spIdx < adIdx) {
        [tabs[spIdx], tabs[adIdx]] = [tabs[adIdx], tabs[spIdx]];
      }
    }
    bar.innerHTML = tabs.map((tab) => {
      const selected = tab.key === state.activeTabKey;
      const iconHtml = tab.glyph
        ? `<span class="fi ${tab.fluent ? 'fi-fluent' : ''}" style="font-size:16px;${tab.rotate ? `transform:rotate(${tab.rotate}deg);` : ''}">${tab.glyph}</span>`
        : '';
      return `
        <button class="vm-tab-btn ${selected ? 'selected' : ''}" data-page-tab="${tab.key}">
          ${iconHtml}
          <span>${getLocalizedLabel(tab)}</span>
        </button>
      `;
    }).join('');
    if (existingTrailing) bar.appendChild(existingTrailing);
    bar.scrollLeft = prevScroll;
    requestAnimationFrame(() => ensureSelectedTabVisible(bar));

    if (!bar.dataset.wheelBound) {
      bar.dataset.wheelBound = 'true';
      bar.addEventListener(
        'wheel',
        (e) => {
          if (bar.scrollWidth <= bar.clientWidth) return;
          if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
            e.preventDefault();
            bar.scrollLeft += (e.deltaY / 100) * 80;
          }
        },
        { passive: false }
      );
    }

    bar.querySelectorAll('[data-page-tab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.activeTabKey = btn.getAttribute('data-page-tab');
        renderPageTabs();
        renderActiveWorkspace();
      });
    });
  }

  // 4. Render Overview (状态) — Original + 3 Desktop-Native Interaction Modes
  function getOverviewTelemetry(vm, gpuAssigns) {
    state.selectedGpuIdx = Math.min(state.selectedGpuIdx, Math.max(0, gpuAssigns.length - 1));
    state.selectedDiskIdx = Math.min(state.selectedDiskIdx, Math.max(0, vm.disks.length - 1));
    state.selectedNetIdx = Math.min(state.selectedNetIdx, Math.max(0, vm.adapters.length - 1));
    const activeGpu = gpuAssigns[state.selectedGpuIdx] || gpuAssigns[0] || null;
    const activeDisk = vm.disks[state.selectedDiskIdx] || vm.disks[0];
    const activeNet = vm.adapters[state.selectedNetIdx] || vm.adapters[0];
    const isLive = serverAdapter.isLive;
    const cpuPctNum = isLive ? Number(vm.telemetry?.cpuPct ?? 0) : 24.8;
    const cpuPctText = vm.running ? `${cpuPctNum.toFixed(1)}%` : '0%';
    const cpuHist = isLive
      ? Array.isArray(vm.telemetry?.cpuHistory) && vm.telemetry.cpuHistory.length >= 2
        ? vm.telemetry.cpuHistory.slice(-7)
        : [0, 0]
      : [18, 22, 20, 29, 26, 25, 25];
    const memPctRaw = vm.running && vm.memoryGb > 0 ? Math.round((vm.usedMemoryGb / vm.memoryGb) * 100) : 0;
    const memPct = Math.min(100, Math.max(0, memPctRaw));
    const memHist = isLive
      ? Array.isArray(vm.telemetry?.memHistory) && vm.telemetry.memHistory.length >= 2
        ? vm.telemetry.memHistory.slice(-7)
        : [memPct, memPct]
      : [58, 60, 62, 65, 67, 69, memPct];
    const usedMemText = vm.running ? vm.usedMemoryGb.toFixed(1) : '0.0';
    const totalMemText = vm.memoryGb.toFixed(1);
    const availGb = vm.running ? Math.max(0, vm.memoryGb - vm.usedMemoryGb).toFixed(1) : vm.memoryGb.toFixed(1);
    const coreSamples = Array.from({ length: vm.cores }, (_, i) => getCoreSample(i));
    return {
      activeGpu,
      activeDisk,
      activeNet,
      cpuPctNum,
      cpuPctText,
      cpuHist,
      memPct,
      memHist,
      usedMemText,
      totalMemText,
      availGb,
      coreSamples
    };
  }

  function renderKvGridHtml(items, gridClass = '') {
    const cls = gridClass ? `dt-kv-grid ${gridClass}` : 'dt-kv-grid';
    return `
      <div class="${cls}">
        ${items
          .map(
            (it) => {
              const safeLabel = escapeHtmlText(it.label);
              const safeValue = escapeHtmlText(it.value);
              const safeCopy = it.copyVal ? escapeHtmlText(it.copyVal) : '';
              const safeTitle = escapeHtmlText(it.title || it.value);
              return `
          <div class="dt-kv-item">
            <span class="dt-kv-label">${safeLabel}</span>
            ${
              safeCopy
                ? `<button class="dt-copy-link" data-copy="${safeCopy}" title="点击复制：${safeCopy}"><span>${safeValue}</span><span class="fi" style="font-size:11px;opacity:0.55;">&#xE8C8;</span></button>`
                : `<span class="dt-kv-val ${it.mono ? 'mono' : ''}" title="${safeTitle}">${safeValue}</span>`
            }
          </div>
        `;
            }
          )
          .join('')}
      </div>
    `;
  }

  const CPU_TOPOLOGY_PRESETS = {
    single: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz',
    mixed: 'AMD EPYC 9654 96-Core Processor × 1\nIntel(R) Xeon(R) Gold 6430 × 1'
  };

  function escapeHtmlText(text = '') {
    return String(text ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function formatCpuTitleHtml(rawModel = '') {
    const lines = String(rawModel)
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter(Boolean);
    if (!lines.length) return 'CPU';
    return lines.map((line) => escapeHtmlText(line)).join('<br>');
  }

  function getProcessorField(fieldId) {
    for (const sec of PROCESSOR_SECTIONS) {
      const hit = sec.fields?.find((f) => f.id === fieldId);
      if (hit) return hit;
    }
    return null;
  }

  function getCpuSummaryMeta(vm) {
    const affinitySec = PROCESSOR_SECTIONS.find((s) => s.kind === 'affinity');
    const hostCpuModel = serverAdapter.isLive
      ? state.hostCpuModel || 'CPU'
      : state.hostCpuModel || affinitySec?.cpuModel || 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz';
    const isaSaved = vm?.id ? state.isaByVm?.[vm.id]?.saved : null;
    const nestedOn =
      isaSaved !== null && isaSaved !== undefined
        ? Boolean(isaSaved.nested)
        : Boolean(getProcessorField('ExposeVirtualizationExtensions')?.value);
    const smtVal = getProcessorField('SmtMode')?.value || 'Inherit';
    const htText = smtVal === 'MultiThread' ? '开启' : smtVal === 'SingleThread' ? '关闭' : '自动';
    const htTitle =
      smtVal === 'MultiThread'
        ? '同时多线程 (SMT)：多线程'
        : smtVal === 'SingleThread'
          ? '同时多线程 (SMT)：单线程'
          : '同时多线程 (SMT)：继承宿主机（自动）';
    return {
      hostCpuModel,
      nestedText: nestedOn ? '开启' : '关闭',
      htText,
      htTitle
    };
  }

  function buildCpuCanvasHtml(vm, t, chartHeight = 84) {
    const meta = getCpuSummaryMeta(vm);
    const coreCards = t.coreSamples
      .map((s, i) => createUsageChartHtml(`${i}`, vm.running, `${Number(s.base || 0).toFixed(1)}%`, s.pts, false, chartHeight))
      .join('');
    return `
      <div class="dt-core-grid">${coreCards}</div>
      <div class="dt-kv-grid is-title-first">
        <div class="dt-kv-item">
          <span class="dt-kv-title">嵌套虚拟化</span>
          <span class="dt-kv-state">${meta.nestedText}</span>
        </div>
        <div class="dt-kv-item" title="${meta.htTitle}">
          <span class="dt-kv-title">超线程</span>
          <span class="dt-kv-state">${meta.htText}</span>
        </div>
      </div>
    `;
  }

  function getMemoryField(fieldId) {
    for (const sec of MEMORY_SECTIONS) {
      const hit = sec.fields?.find((f) => f.id === fieldId);
      if (hit) return hit;
    }
    return null;
  }

  function formatMibCapacity(mib) {
    const n = Number(mib) || 0;
    if (n >= 1024) {
      const gb = n / 1024;
      return `${Number.isInteger(gb) ? gb : gb.toFixed(1)} GB`;
    }
    return `${Math.round(n)} MB`;
  }

  function formatMibCapacitySmart(mib) {
    const n = Number(mib) || 0;
    if (n >= 1048576) {
      const tb = n / 1048576;
      const num = Number.isInteger(tb) ? String(tb) : tb.toFixed(2).replace(/\.?0+$/, '');
      return { text: `${num} TB`, num, unit: 'TB' };
    }
    if (n >= 1024) {
      const gb = n / 1024;
      const num = Number.isInteger(gb) ? String(gb) : gb.toFixed(1).replace(/\.0$/, '');
      return { text: `${num} GB`, num, unit: 'GB' };
    }
    const num = String(Math.round(n));
    return { text: `${num} MB`, num, unit: 'MB' };
  }

  function ensureDemoMemoryRangeActive(vm) {
    if (!vm || vm._empty || serverAdapter.isLive) return;
    const map = ensureMemoryStateForVm(vm);
    if (map) {
      map.DynamicMemoryEnabled = { value: true, savedValue: true };
      map.Minimum = { value: '2048', savedValue: '2048' };
      map.Maximum = { value: '1048576', savedValue: '1048576' };
      if (!map.Startup || Number(map.Startup.savedValue ?? map.Startup.value) < 2048) {
        map.Startup = { value: '2048', savedValue: '2048' };
      }
    }
    vm.running = true;
    vm.stateText = '运行中';
    vm.uptime = vm.liveUptime || '00:18:42';
    const totalGb = Number(vm.memoryGb) > 0 ? Number(vm.memoryGb) : 2.0;
    const demoUsedGb = vm.usedMemoryGb > 0 && vm.usedMemoryGb <= totalGb ? vm.usedMemoryGb : Number((totalGb * 0.7).toFixed(2));
    vm.demandMemoryGb = demoUsedGb;
    vm.usedMemoryGb = demoUsedGb;
  }

  function getMemorySummaryMeta(vm, t) {
    const vmMemMap = vm?.id ? state.memoryByVm?.[vm.id] : null;
    const dynamicEnabled = Boolean(vmMemMap?.DynamicMemoryEnabled?.savedValue ?? vmMemMap?.DynamicMemoryEnabled?.value ?? getMemoryField('DynamicMemoryEnabled')?.value);
    const minMib = Number(vmMemMap?.Minimum?.savedValue ?? vmMemMap?.Minimum?.value ?? getMemoryField('Minimum')?.value ?? 512);
    const maxMib = Number(vmMemMap?.Maximum?.savedValue ?? vmMemMap?.Maximum?.value ?? getMemoryField('Maximum')?.value ?? 16384);
    const assignedMib = Number(vmMemMap?.Startup?.savedValue ?? vmMemMap?.Startup?.value ?? Math.round((Number(vm?.memoryGb) || 2) * 1024));
    const demandMib = vm.running
      ? serverAdapter.isLive
        ? Math.round((vm.demandMemoryGb ?? vm.usedMemoryGb ?? 0) * 1024)
        : Math.round((vm.demandMemoryGb ?? vm.usedMemoryGb ?? 1.4) * 1024)
      : 0;
    const pressureValue =
      serverAdapter.isLive && Number.isFinite(vm.pressurePct)
        ? Math.round(vm.pressurePct)
        : t.memPct;
    const smartPagingActive = serverAdapter.isLive
      ? Boolean(vm.running && vm.smartPagingMiB > 0)
      : Boolean(vm.running && dynamicEnabled && state.memSmartPagingAlert);
    const minSmart = formatMibCapacitySmart(minMib);
    const maxSmart = formatMibCapacitySmart(maxMib);
    const rangeText = `${minSmart.text} ~ ${maxSmart.text}`;

    return {
      dynamicEnabled,
      minMib,
      maxMib,
      assignedMib,
      demandMib,
      rangeText,
      rangeHtml: escapeHtmlText(rangeText),
      pressureText: vm.running ? `${pressureValue}%` : '--',
      pressureHigh: Boolean(vm.running && Number.isFinite(pressureValue) && pressureValue > 100),
      demandText: vm.running && demandMib > 0 ? formatMibCapacitySmart(demandMib).text : '--',
      smartPagingActive,
      smartPagingText: smartPagingActive
        ? serverAdapter.isLive
          ? `${formatMibCapacitySmart(vm.smartPagingMiB).text}（使用中）`
          : '256 MB（使用中）'
        : ''
    };
  }

  function buildMemCanvasHtml(vm, t, chartHeight = 184) {
    const meta = getMemorySummaryMeta(vm, t);
    const memSeries = t.memHist || [t.memPct, t.memPct];
    const chart = createUsageChartHtml(
      '内存使用趋势',
      vm.running,
      `${t.memPct}%`,
      memSeries,
      false,
      chartHeight
    );
    const itemDefs = [
      {
        title: '动态内存',
        valueHtml: escapeHtmlText(meta.dynamicEnabled ? '开启' : '关闭'),
        tooltip: '动态内存开关 (DynamicMemoryEnabled)',
        wide: !meta.dynamicEnabled
      }
    ];
    if (meta.dynamicEnabled) {
      itemDefs.push({
        title: '内存范围',
        valueHtml: meta.rangeHtml,
        tooltip: '动态内存上下限 (Minimum ~ Maximum)'
      });
    }
    itemDefs.push(
      {
        title: '内存压力',
        valueHtml: escapeHtmlText(meta.pressureText),
        tooltip: '虚拟机当前内存需求占已分配可见内存的百分比，超过 100% 表示内存吃紧',
        caution: meta.pressureHigh
      },
      {
        title: '内存需求',
        valueHtml: escapeHtmlText(meta.demandText),
        tooltip: '当前估算的内存需求'
      }
    );
    if (meta.smartPagingActive) {
      itemDefs.push({
        title: '智能分页',
        valueHtml: escapeHtmlText(meta.smartPagingText),
        tooltip: '正在使用磁盘智能分页文件',
        caution: true,
        wide: true
      });
    }
    const kvItems = itemDefs.map(
      (item) => `
        <div class="dt-kv-item${item.wide ? ' is-wide' : ''}" title="${escapeHtmlText(item.tooltip)}">
          <span class="dt-kv-title">${item.title}</span>
          <span class="dt-kv-state${item.caution ? ' is-caution' : ''}">${item.valueHtml}</span>
        </div>
      `
    );
    return `
      ${chart}
      <div class="dt-kv-grid is-title-first">${kvItems.join('')}</div>
    `;
  }

  function isNpuDevice(gpu) {
    return String(gpu?.deviceKind || '').toLowerCase() === 'npu';
  }

  function parseMemoryTextGb(raw) {
    const cleaned = String(raw || '').replace(/,/g, '').trim();
    const match = cleaned.match(/^([\d.]+)\s*(TB|GB|MB)$/i);
    if (!match) return 0;
    const val = parseFloat(match[1]) || 0;
    const unit = match[2].toUpperCase();
    if (unit === 'TB') return val * 1024;
    if (unit === 'MB') return val / 1024;
    return val;
  }

  function formatMergedGpuMemory(gpu, active) {
    const rawDedicated = String(gpu?.memoryText || '').replace(/,/g, '').trim();
    const rawShared = String(gpu?.sharedMemoryText || '').replace(/,/g, '').trim();
    const dedicatedGb = parseMemoryTextGb(rawDedicated);
    const totalText = dedicatedGb > 0 && dedicatedGb < 0.5 && rawShared
      ? rawShared
      : (rawDedicated && rawDedicated !== '--' ? rawDedicated : rawShared);
    const usedText = String(gpu?.memoryUsedText || '').trim();
    const hasUsed = Boolean(active && usedText && usedText !== '--');
    if (hasUsed && totalText) return `${usedText} / ${totalText}`;
    if (hasUsed) return usedText;
    return totalText || '--';
  }

  function resolveLiveGpuTelemetry(gpu, idx = 0) {
    const isNpu = isNpuDevice(gpu);
    const vm = getVm();
    const liveTel = serverAdapter.isLive ? vm?.telemetry : null;
    if (liveTel && (Array.isArray(liveTel.gpu3dHistory) || Array.isArray(liveTel.gpuHistory))) {
      const ptsCompute = (liveTel.gpuComputeHistory || [0, 0]).slice(-6);
      const pts3d = (liveTel.gpu3dHistory || liveTel.gpuHistory || [0, 0]).slice(-6);
      const ptsCopy = (liveTel.gpuCopyHistory || [0, 0]).slice(-6);
      const ptsEnc = (liveTel.gpuEncHistory || [0, 0]).slice(-6);
      const ptsDec = (liveTel.gpuDecHistory || [0, 0]).slice(-6);
      const p3d = Number(liveTel.gpu3dPct ?? pts3d.at(-1) ?? 0);
      const pCopy = Number(ptsCopy.at(-1) ?? 0);
      const pEnc = Number(ptsEnc.at(-1) ?? 0);
      const pDec = Number(ptsDec.at(-1) ?? 0);
      const peakPct = isNpu ? Number(liveTel.gpuComputePct ?? ptsCompute.at(-1) ?? 0) : Math.max(p3d, pCopy, pEnc, pDec);
      return {
        pct: peakPct,
        pct3d: p3d,
        ptsCompute,
        pts3d,
        ptsCopy,
        ptsEnc,
        ptsDec
      };
    }
    if (isNpu) {
      return {
        pct: 12.0,
        pct3d: 12.0,
        ptsCompute: [6, 10, 14, 11, 13, 12],
        pts3d: [6, 10, 14, 11, 13, 12],
        ptsCopy: [0, 0, 0, 0, 0, 0],
        ptsEnc: [0, 0, 0, 0, 0, 0],
        ptsDec: [0, 0, 0, 0, 0, 0]
      };
    }
    const p3d = idx === 0 ? 18.0 : 6.0;
    return {
      pct: p3d,
      pct3d: p3d,
      ptsCompute: [0, 0, 0, 0, 0, 0],
      pts3d: [10, 14, 22, 16, 19, 18],
      ptsCopy: [2, 3, 5, 4, 4, 4],
      ptsEnc: [0, 0, 0, 0, 0, 0],
      ptsDec: [3, 5, 8, 6, 7, 6]
    };
  }

  function buildGpuCanvasHtml(gpu, vm, chartHeight = 82, gpuIdx = 0) {
    if (!gpu) {
      return `<div style="opacity:0.65;font-size:13px;padding:18px 4px;">未分配 GPU</div>`;
    }
    const isNpu = isNpuDevice(gpu);
    const active = Boolean(vm && vm.running);
    const live = resolveLiveGpuTelemetry(gpu, gpuIdx);
    const manuText =
      gpu.manu ||
      (gpu.name && gpu.name.includes('AMD')
        ? 'AMD'
        : gpu.name && gpu.name.includes('Intel')
          ? 'Intel'
          : gpu.name && (gpu.name.includes('Qualcomm') || gpu.name.includes('Adreno') || gpu.name.includes('Hexagon'))
            ? 'Qualcomm Incorporated'
            : 'NVIDIA');
    const vendorText = gpu.vendor || manuText;
    const drvText = gpu.driverVersion || '--';
    const instText = gpu.instanceId || '--';
    const memoryTitle = isNpu ? '共享内存' : '显存';
    const memoryValue = formatMergedGpuMemory(gpu, active);
    const fmtPct1 = (v) => `${Number(v || 0).toFixed(1)}%`;
    const chartsHtml = isNpu
      ? `
      <div class="gpu-charts-grid is-npu-single">
        ${createUsageChartHtml('计算', active, fmtPct1(live.pct), live.ptsCompute || live.pts3d, true, chartHeight)}
      </div>
    `
      : `
      <div class="gpu-charts-grid">
        ${createUsageChartHtml('3D 渲染', active, fmtPct1(live.pct3d ?? live.pct), live.pts3d, true, chartHeight)}
        ${createUsageChartHtml('数据复制', active, fmtPct1(live.ptsCopy.at(-1) ?? 0), live.ptsCopy, true, chartHeight)}
        ${createUsageChartHtml('视频编码', active, fmtPct1(live.ptsEnc.at(-1) ?? 0), live.ptsEnc, true, chartHeight)}
        ${createUsageChartHtml('视频解码', active, fmtPct1(live.ptsDec.at(-1) ?? 0), live.ptsDec, true, chartHeight)}
      </div>
    `;
    const kvItems = [
      renderTitleFirstKvItemHtml({
        title: '芯片厂商',
        stateText: manuText
      }),
      renderTitleFirstKvItemHtml({
        title: '板卡厂商',
        stateText: vendorText
      }),
      renderTitleFirstKvItemHtml({
        title: '驱动版本',
        stateText: drvText
      }),
      renderTitleFirstKvItemHtml({
        title: memoryTitle,
        stateText: memoryValue
      }),
      renderTitleFirstKvItemHtml({
        title: '设备实例路径',
        stateText: instText,
        wide: true
      })
    ];
    return `
      ${chartsHtml}
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  const MANUAL_DIFF_DEMO_PRESET = {
    title: 'win11_dev_diff.vhdx',
    vhdFormat: 'VHDX 差异',
    vhdType: 'Differencing',
    diffDepth: 1,
    parentPath: 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
    basePath: 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
    path: 'D:\\Hyper-V\\VMs\\win11_dev_diff.vhdx',
    fileSizeText: '4.2 GB',
    capacityText: '128 GB',
    ratio: 4.2 / 128
  };

  function resolveDiskHierarchyInfo(disk, isDifferencing) {
    const pathVal = String(disk?.path || '');
    const fileFromPath = pathVal ? pathVal.split(/[\\/]/).pop() : '';
    const rawTitle = String(disk?.title || fileFromPath || '磁盘');
    const parentPath = isDifferencing ? String(disk?.parentPath || '') : '';
    const basePath = isDifferencing ? String(disk?.basePath || '') : '';
    const rawDepth = Number(disk?.diffDepth);
    const diffDepth = isDifferencing
      ? Number.isFinite(rawDepth) && rawDepth > 0
        ? Math.round(rawDepth)
        : 1
      : 0;
    const nameCandidate = fileFromPath || rawTitle;
    const avhdMatch = nameCandidate.match(
      /^(.+)_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.(avhdx|avhd)$/i
    );
    const isCheckpointAvhd = /\.(avhdx|avhd)$/i.test(nameCandidate);
    const baseFromPath = basePath ? basePath.split(/[\\/]/).pop() : '';
    const restoredAvhdName = avhdMatch
      ? `${avhdMatch[1]}.${avhdMatch[2].toLowerCase() === 'avhd' ? 'vhd' : 'vhdx'}`
      : '';
    const title = isDifferencing && isCheckpointAvhd ? baseFromPath || restoredAvhdName || rawTitle : rawTitle;
    return { title, rawTitle, parentPath, basePath, diffDepth, isCheckpointAvhd };
  }

  function resolveNonVirtualDiskViewModel(disk, idx, vm, slot) {
    if (!disk) return null;
    const readPts = Array.isArray(disk.readPts) && disk.readPts.length >= 2 ? disk.readPts.slice(-7) : null;
    const writePts = Array.isArray(disk.writePts) && disk.writePts.length >= 2 ? disk.writePts.slice(-7) : null;
    if (disk.driveType === 'DvdDrive') {
      const isPhysCd = disk.diskType === 'Physical';
      const hasMedia = isPhysCd || Boolean(disk.hasIsoMedia && disk.path);
      const title = hasMedia ? (disk.title || 'ISO 镜像') : '虚拟光驱';
      const capText = hasMedia && disk.capacityText && disk.capacityText !== '--' ? disk.capacityText : hasMedia ? '已挂载' : '未挂载';
      const readRate = vm.running && hasMedia ? (disk.readRate && disk.readRate !== '0 B/s' ? disk.readRate : '6.4 MB/s') : '0 B/s';
      return {
        isPhysical: isPhysCd,
        isIso: true,
        hasMedia,
        isDifferencing: false,
        isCheckpointAvhd: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        diskNumber: disk.diskNumber,
        serialNumber: disk.serialNumber || '',
        sourceState: isPhysCd ? '物理光驱' : '虚拟光驱',
        rightTitle: isPhysCd ? '序列号' : '',
        rightState: isPhysCd ? (disk.serialNumber || '--') : '',
        rightCopy: isPhysCd ? (disk.serialNumber || '') : '',
        title,
        rawTitle: title,
        fileSizeText: disk.fileSizeText && disk.fileSizeText !== '--' ? disk.fileSizeText : capText,
        capacityText: capText,
        pctText: hasMedia ? '只读' : '空',
        headerReading: capText,
        railStat: vm.running && hasMedia ? `读 ${readRate} 写 0 B/s` : '',
        railTip: disk.path ? `${title}\n${disk.path}` : title,
        readRate,
        writeRate: '0 B/s',
        readIops: disk.readIops ?? 0,
        writeIops: 0,
        readPts: readPts || (hasMedia ? [8, 16, 12, 22, 18, 14] : [0, 0]),
        writePts: [0, 0],
        diskTypeState: '',
        parentPath: '',
        basePath: '',
        diffDepth: 0,
        pathTitle: '路径',
        pathText: disk.path || '未挂载',
        pathCopy: disk.path || ''
      };
    }
    if (disk.diskType === 'Physical' || disk.physicalInfo) {
      const p = disk.physicalInfo || {};
      const isStale = Boolean(disk.isPassthroughStale);
      const diskNum = p.diskNumber ?? disk.diskNumber ?? idx;
      const physPath = disk.path || `\\\\.\\PhysicalDrive${diskNum}`;
      const capText = disk.capacityText || p.capacityText || '--';
      const serialNum = p.serialNumber || disk.serialNumber || '--';
      const readRate = vm.running ? (disk.readRate && disk.readRate !== '0 B/s' ? disk.readRate : p.readRate || '0 B/s') : '0 B/s';
      const writeRate = vm.running ? (disk.writeRate && disk.writeRate !== '0 B/s' ? disk.writeRate : p.writeRate || '0 B/s') : '0 B/s';
      const title = isStale ? `PhysicalDrive${diskNum}` : (p.model || disk.title || `PhysicalDrive${diskNum}`);
      return {
        isPhysical: true,
        isIso: false,
        isDifferencing: false,
        isCheckpointAvhd: false,
        isStale,
        icon: '&#xEDA2;',
        slot,
        diskNumber: diskNum,
        serialNumber: serialNum,
        sourceState: isStale ? '物理磁盘（脱机）' : '物理磁盘',
        rightTitle: '序列号',
        rightState: serialNum,
        rightCopy: serialNum === '--' ? '' : serialNum,
        title,
        rawTitle: title,
        fileSizeText: capText,
        capacityText: capText,
        pctText: '100%',
        headerReading: isStale ? '已脱机' : capText,
        railStat: isStale ? '已脱机' : vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
        railTip: `${title}\n${physPath}`,
        readRate,
        writeRate,
        readIops: disk.readIops ?? p.readIops ?? 0,
        writeIops: disk.writeIops ?? p.writeIops ?? 0,
        readPts: readPts || [14, 28, 22, 36, 26, 30],
        writePts: writePts || [8, 14, 10, 18, 12, 16],
        diskTypeState: isStale ? '物理直通（脱机）' : '物理直通',
        parentPath: '',
        basePath: '',
        diffDepth: 0,
        pathTitle: '路径',
        pathText: physPath,
        pathCopy: isStale ? '' : physPath
      };
    }
    return null;
  }

  function resolveDiskViewModel(disk, idx, vm) {
    if (!disk) {
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: false,
        isStale: false,
        icon: '&#xEDA2;',
        slot: `SCSI 0:${idx}`,
        sourceState: '虚拟磁盘',
        rightTitle: '类型',
        rightState: '--',
        rightCopy: '',
        title: '暂无磁盘',
        fileSizeText: '--',
        capacityText: '--',
        ratio: 0,
        pctText: '0%',
        headerReading: '--',
        railStat: '',
        railTip: '',
        readRate: '0 B/s',
        writeRate: '0 B/s',
        readIops: 0,
        writeIops: 0,
        readPts: [0, 0],
        writePts: [0, 0],
        diskFormatState: 'VHDX',
        diskTypeState: '--',
        parentPath: '',
        pathTitle: '路径',
        pathText: '未配置',
        pathCopy: ''
      };
    }

    const slot = disk.controllerLoc || `SCSI 0:${idx}`;
    const mode = serverAdapter.isLive ? 'live' : idx === 0 ? state.diskPreviewMode : 'virtual';

    if (mode === 'live') {
      const nonVirtLive = resolveNonVirtualDiskViewModel(disk, idx, vm, slot);
      if (nonVirtLive) return nonVirtLive;

      const readRate = vm.running ? (disk.readRate || '0 B/s') : '0 B/s';
      const writeRate = vm.running ? (disk.writeRate || '0 B/s') : '0 B/s';
      const readPts = Array.isArray(disk.readPts) && disk.readPts.length >= 2 ? disk.readPts.slice(-7) : [0, 0];
      const writePts = Array.isArray(disk.writePts) && disk.writePts.length >= 2 ? disk.writePts.slice(-7) : [0, 0];

      const rawType = String(disk.vhdType || disk.vhdFormat || disk.subtitle || 'Dynamic');
      const isFixed = rawType === 'Fixed' || rawType.includes('固定');
      const isCheckpointFile = /\.(avhdx|avhd)$/i.test(disk.path || disk.title || '');
      const isDiff =
        !isFixed &&
        (rawType === 'Differencing' ||
          Boolean(disk.parentPath) ||
          isCheckpointFile ||
          rawType.includes('差异') ||
          rawType.includes('差分'));
      const hier = resolveDiskHierarchyInfo(disk, isDiff);
      const diskTypeState = isFixed ? '固定大小' : isDiff ? '差异' : '动态扩展';
      const ext = (disk.path || '').toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX';
      const fileSizeText = isFixed ? disk.capacityText : disk.fileSizeText;
      const capacityText = disk.capacityText;
      const ratio = isFixed ? 1 : disk.ratio || 0;
      const pctNum = ratio * 100;
      const pctText = `${pctNum < 1 && pctNum > 0 ? pctNum.toFixed(1) : Math.round(pctNum)}%`;
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: isDiff,
        isCheckpointAvhd: hier.isCheckpointAvhd,
        isStale: false,
        icon: '&#xEDA2;',
        slot,
        sourceState: '虚拟磁盘',
        rightTitle: '类型',
        rightState: diskTypeState,
        rightCopy: '',
        title: hier.title,
        rawTitle: hier.rawTitle,
        fileSizeText,
        capacityText,
        ratio,
        pctText,
        headerReading: `${fileSizeText} / ${capacityText}`,
        railStat: vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
        railTip: `${hier.title}\n${disk.path || ''}`,
        readRate,
        writeRate,
        readIops: disk.readIops ?? 0,
        writeIops: disk.writeIops ?? 0,
        readPts,
        writePts,
        diskFormatState: ext,
        diskTypeState,
        diffDepth: hier.diffDepth,
        parentPath: hier.parentPath,
        basePath: hier.basePath,
        pathTitle: '路径',
        pathText: disk.path || '--',
        pathCopy: disk.path || ''
      };
    }

    if (mode === 'physical-cd') {
      const cdModel = 'ASUS BW-16D1HT Blu-ray Drive';
      const cdPath = '\\\\.\\CDROM0';
      const cdSerial = 'ASUS-BW16D1HT-882A';
      const readRate = '8.2 MB/s';
      const writeRate = '0 KB/s';
      return {
        isPhysical: true,
        isIso: true,
        isDifferencing: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        diskNumber: 0,
        serialNumber: cdSerial,
        sourceState: '物理光驱',
        rightTitle: '序列号',
        rightState: cdSerial,
        rightCopy: cdSerial,
        title: cdModel,
        fileSizeText: '4.7 GB',
        capacityText: '4.7 GB',
        pctText: '100%',
        headerReading: '4.7 GB',
        railStat: vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
        railTip: `${cdModel}\n${cdPath}`,
        readRate,
        writeRate,
        readIops: 120,
        writeIops: 0,
        readPts: [6, 14, 18, 12, 16, 14],
        writePts: [0, 0, 0, 0, 0, 0],
        parentPath: '',
        pathTitle: '路径',
        pathText: cdPath,
        pathCopy: cdPath
      };
    }

    if (mode === 'physical' || mode === 'stale') {
      const p = disk.physicalInfo || {
        model: 'WDC SN850X 1000GB',
        diskNumber: 2,
        serialNumber: 'WD-WCC6Y4K8921A',
        capacityText: '1.0 TB',
        readRate: '24.6 MB/s',
        writeRate: '8.4 MB/s',
        readIops: 410,
        writeIops: 96
      };
      const isStale = mode === 'stale';
      const physPath = `\\\\.\\PhysicalDrive${p.diskNumber}`;
      return {
        isPhysical: true,
        isIso: false,
        isDifferencing: false,
        isStale,
        icon: '&#xEDA2;',
        slot,
        diskNumber: p.diskNumber,
        serialNumber: p.serialNumber,
        sourceState: isStale ? '物理磁盘（脱机）' : '物理磁盘',
        rightTitle: '序列号',
        rightState: p.serialNumber,
        rightCopy: p.serialNumber,
        title: isStale ? `PhysicalDrive${p.diskNumber}` : p.model,
        fileSizeText: p.capacityText,
        capacityText: p.capacityText,
        pctText: '100%',
        headerReading: isStale ? '已脱机' : p.capacityText,
        railStat: isStale ? '已脱机' : vm.running ? `读 ${p.readRate} 写 ${p.writeRate}` : '',
        railTip: `${p.model}\n${physPath}`,
        readRate: p.readRate,
        writeRate: p.writeRate,
        readIops: p.readIops,
        writeIops: p.writeIops,
        readPts: [14, 28, 22, 36, 26, 30],
        writePts: [8, 14, 10, 18, 12, 16],
        diskTypeState: isStale ? '物理直通（脱机）' : '物理直通',
        parentPath: '',
        pathTitle: '路径',
        pathText: physPath,
        pathCopy: isStale ? '' : physPath
      };
    }

    if (mode === 'iso') {
      const isoName = 'Win11_24H2_Chinese_Simplified_x64.iso';
      const isoPath = 'E:\\ISO\\Win11_24H2_Chinese_Simplified_x64.iso';
      const isoSize = '5.4 GB';
      const readRate = '12.4 MB/s';
      const writeRate = '0 KB/s';
      return {
        isPhysical: false,
        isIso: true,
        isDifferencing: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        sourceState: '虚拟光驱',
        rightTitle: '',
        rightState: '',
        rightCopy: '',
        title: isoName,
        fileSizeText: isoSize,
        capacityText: isoSize,
        pctText: '只读',
        headerReading: isoSize,
        railStat: vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
        railTip: `${isoName}\n${isoPath}`,
        readRate,
        writeRate,
        readIops: 280,
        writeIops: 0,
        readPts: [10, 24, 32, 18, 26, 22],
        writePts: [0, 0, 0, 0, 0, 0],
        diskTypeState: '',
        parentPath: '',
        pathTitle: '路径',
        pathText: isoPath,
        pathCopy: isoPath
      };
    }

    if (mode === 'differencing') {
      const preset = MANUAL_DIFF_DEMO_PRESET;
      const hier = resolveDiskHierarchyInfo(preset, true);
      const pctText = '3.3%';
      const readRate = '3.6 MB/s';
      const writeRate = '860 KB/s';
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: true,
        isCheckpointAvhd: hier.isCheckpointAvhd,
        isStale: false,
        icon: '&#xEDA2;',
        slot,
        sourceState: '虚拟磁盘',
        rightTitle: '类型',
        rightState: '差异',
        rightCopy: '',
        title: hier.title,
        rawTitle: hier.rawTitle,
        fileSizeText: preset.fileSizeText,
        capacityText: preset.capacityText,
        ratio: preset.ratio,
        pctText,
        headerReading: `${preset.fileSizeText} / ${preset.capacityText}`,
        railStat: vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
        railTip: `${hier.title}\n${preset.path}`,
        readRate,
        writeRate,
        readIops: 186,
        writeIops: 64,
        readPts: [12, 22, 16, 28, 19, 21],
        writePts: [6, 12, 9, 15, 11, 10],
        diskFormatState: 'VHDX',
        diskTypeState: '差异',
        diffDepth: hier.diffDepth,
        parentPath: hier.parentPath,
        basePath: hier.basePath,
        pathTitle: '路径',
        pathText: preset.path,
        pathCopy: preset.path
      };
    }

    const forceFixed = mode === 'fixed';
    const effDisk = disk;
    if (!forceFixed) {
      const nonVirtDemo = resolveNonVirtualDiskViewModel(effDisk, idx, vm, slot);
      if (nonVirtDemo) return nonVirtDemo;
    }
    const rawType = forceFixed ? '固定大小' : effDisk.vhdType || effDisk.vhdFormat || effDisk.subtitle || '动态扩展';
    const isFixed = forceFixed || rawType === 'Fixed' || rawType.includes('固定');
    const isCheckpointFile = /\.(avhdx|avhd)$/i.test(effDisk.path || effDisk.title || '');
    const isDiff =
      !isFixed &&
      (rawType === 'Differencing' ||
        Boolean(effDisk.parentPath) ||
        isCheckpointFile ||
        rawType.includes('差异') ||
        rawType.includes('差分'));
    const hier = resolveDiskHierarchyInfo(effDisk, isDiff);
    const diskTypeState = isFixed ? '固定大小' : isDiff ? '差异' : '动态扩展';
    const ext = (effDisk.path || '').toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX';
    const fileSizeText = isFixed ? effDisk.capacityText : effDisk.fileSizeText;
    const capacityText = effDisk.capacityText;
    const ratio = isFixed ? 1 : effDisk.ratio || 0;
    const pctNum = ratio * 100;
    const pctText = `${pctNum < 1 && pctNum > 0 ? pctNum.toFixed(1) : Math.round(pctNum)}%`;
    const readRate = effDisk.readRate || '1.2 MB/s';
    const writeRate = effDisk.writeRate || '420 KB/s';

    return {
      isPhysical: false,
      isIso: false,
      isDifferencing: isDiff,
      isCheckpointAvhd: hier.isCheckpointAvhd,
      isStale: false,
      icon: '&#xEDA2;',
      slot,
      sourceState: '虚拟磁盘',
      rightTitle: '类型',
      rightState: diskTypeState,
      rightCopy: '',
      title: hier.title,
      rawTitle: hier.rawTitle,
      fileSizeText,
      capacityText,
      ratio,
      pctText,
      headerReading: `${fileSizeText} / ${capacityText}`,
      railStat: vm.running ? `读 ${readRate} 写 ${writeRate}` : '',
      railTip: `${hier.title}\n${effDisk.path}`,
      readRate,
      writeRate,
      readIops: effDisk.readIops ?? 142,
      writeIops: effDisk.writeIops ?? 38,
      readPts: [8, 18, 12, 24, 15, 14],
      writePts: [4, 9, 6, 12, 8, 7],
      diskFormatState: ext,
      diskTypeState,
      diffDepth: hier.diffDepth,
      parentPath: hier.parentPath,
      basePath: hier.basePath,
      pathTitle: '路径',
      pathText: effDisk.path,
      pathCopy: effDisk.path
    };
  }

  function renderTitleFirstKvItemHtml({
    title,
    stateText,
    titleTip = '',
    caution = false,
    wide = false,
    revealVal = ''
  }) {
    const itemCls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
    const stateCls = `${caution ? 'dt-kv-state is-caution' : 'dt-kv-state'}${wide ? ' tc-mid-fit' : ''}`;
    const safeReveal = revealVal ? escapeHtmlText(revealVal) : '';
    const safeTitle = escapeHtmlText(title);
    const safeState = escapeHtmlText(stateText);
    const safeTip = escapeHtmlText(titleTip || stateText);
    const revealBtn = safeReveal
      ? `<button class="dt-kv-head-copy" data-reveal="${safeReveal}" title="打开所在文件夹：${safeReveal}" type="button"><span class="fi" style="font-size:13px;">&#xE838;</span></button>`
      : '';
    const headActions = revealBtn ? `<span class="dt-kv-head-actions">${revealBtn}</span>` : '';
    const stateEl = `<span class="${stateCls}" title="${safeTip}">${safeState}</span>`;
    return `
      <div class="${itemCls}">
        <div class="dt-kv-head">
          <span class="dt-kv-title">${safeTitle}</span>
          ${headActions}
        </div>
        ${stateEl}
      </div>
    `;
  }

  const DISK_CAP_EDGE_CLASS = {
    'header-edge': '',
    'header-edge-6': 'is-edge-6',
    'header-edge-8': 'is-edge-8'
  };

  function getDiskCapacityMeta(info) {
    if (!info || info.isIso || info.isPhysical) return { show: false };
    const ratioNum = Number.isFinite(info.ratio) ? Math.max(0, Math.min(1, info.ratio)) : 0;
    const ratioPct = ratioNum * 100;
    const fillStyle =
      ratioNum <= 0 ? 'width:0%;' : `width:${ratioPct.toFixed(1)}%;min-width:6px;`;
    const pctLabel = info.pctText || `${ratioPct.toFixed(1)}%`;
    const tooltip = `文件占用 ${info.fileSizeText}，容量 ${info.capacityText}`;
    return { show: true, ratioPct, fillStyle, pctLabel, tooltip };
  }

  function buildDiskCanvasHtml(disk, idx, vm, chartHeight = 136) {
    const info = resolveDiskViewModel(disk, idx, vm);
    const active = vm.running && !info.isStale;
    const depthLabel = info.isDifferencing && info.diffDepth > 0 ? `第 ${info.diffDepth} 层` : '';
    const rootBaseName = info.basePath ? String(info.basePath).split(/[\\/]/).pop() : '';
    const depthTip = depthLabel
      ? info.basePath && info.basePath !== info.parentPath
        ? `当前位于第 ${info.diffDepth} 层差异磁盘，根父盘 ${rootBaseName}`
        : `差异磁盘深度第 ${info.diffDepth} 层`
      : '';

    const kvItems = [
      renderTitleFirstKvItemHtml({
        title: '介质',
        stateText: info.sourceState,
        caution: info.isStale
      })
    ];

    if (info.rightTitle) {
      const typeStateText =
        info.isDifferencing && depthLabel ? `${info.rightState}（${depthLabel}）` : info.rightState;
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.rightTitle,
          stateText: typeStateText,
          titleTip: depthTip ? `${typeStateText}，${depthTip}` : typeStateText
        })
      );
    }

    if (info.isDifferencing && !info.isStale && !info.isPhysical && !info.isIso && info.parentPath) {
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: '父盘路径',
          stateText: info.parentPath,
          revealVal: info.parentPath,
          wide: true
        })
      );
    }

    // 路径始终独占最底下一整行 (wide: true)
    kvItems.push(
      renderTitleFirstKvItemHtml({
        title: info.pathTitle,
        stateText: info.pathText,
        revealVal: !info.isPhysical && info.pathCopy ? info.pathCopy : '',
        wide: true
      })
    );

    const cap = getDiskCapacityMeta(info);
    const capMode = state.diskCapLayout || 'header-edge-6';
    let capacityBarHtml = '';
    if (cap.show && !(capMode in DISK_CAP_EDGE_CLASS)) {
      if (capMode === 'bar-only') {
        capacityBarHtml = `
          <div class="storage-capacity-meter is-slim" style="margin:2px 0 0 0;" title="${escapeHtmlText(cap.tooltip)}">
            <div class="storage-capacity-fill" style="${cap.fillStyle}"></div>
          </div>
        `;
      } else {
        capacityBarHtml = `
          <div class="storage-cap-inline" title="${escapeHtmlText(cap.tooltip)}">
            <div class="storage-capacity-meter is-slim">
              <div class="storage-capacity-fill" style="${cap.fillStyle}"></div>
            </div>
            <span class="storage-cap-pct">${escapeHtmlText(cap.pctLabel)}</span>
          </div>
        `;
      }
    }

    const chartsHtml =
      info.isIso && info.hasMedia === false
        ? ''
        : info.isIso && state.isoChartMode === 'single'
          ? createUsageChartHtml('读取', active, info.readRate, info.readPts, false, chartHeight)
          : `
            <div class="transfer-charts-grid">
              ${createUsageChartHtml('读取', active, info.readRate, info.readPts, false, chartHeight)}
              ${createUsageChartHtml('写入', active && !info.isIso, info.writeRate, info.writePts, false, chartHeight)}
            </div>
          `;

    return `
      ${capacityBarHtml}
      ${chartsHtml}
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  function formatMacAddress(raw = '') {
    const clean = String(raw).replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) {
      return clean.match(/.{1,2}/g).join(':');
    }
    return raw || '00:15:5D:01:2A:0B';
  }

  function resolveNetViewModel(net, vm = getVm()) {
    const isRunning = Boolean(vm && vm.running);
    if (serverAdapter.isLive) {
      if (!net) {
        return {
          isConnected: false,
          switchName: '',
          switchType: '--',
          macAddress: '--',
          macMode: '--',
          ipv4List: [],
          ipv6List: [],
          vlanText: '未启用',
          sendRate: '--',
          recvRate: '--',
          sendPts: [],
          recvPts: [],
          activeChart: false,
          railSub: '未连接',
          railStat: '',
          headerTitle: '未连接',
          headerReading: ''
        };
      }
      const isConn = Boolean(net.isConnected);
      const sName = isConn ? net.subtitle || '虚拟交换机' : '';
      const macAddr = net.mac ? formatMacAddress(net.mac) : '--';
      const macMod = net.isStaticMac ? '静态' : '动态';
      const rawIps = Array.isArray(net.ips) ? net.ips.filter(Boolean) : [];
      const ipv4s = isRunning ? rawIps.filter((x) => !x.includes(':')) : [];
      if (isRunning && !ipv4s.length && net.ipv4 && net.ipv4 !== '--') ipv4s.push(...[].concat(net.ipv4).filter(Boolean));
      const ipv6s = isRunning ? rawIps.filter((x) => x.includes(':')) : [];
      if (isRunning && !ipv6s.length && net.ipv6) ipv6s.push(...[].concat(net.ipv6).filter(Boolean));
      const sRate = isRunning ? net.sendRate || net.txRate || '--' : '--';
      const rRate = isRunning ? net.recvRate || net.rxRate || '--' : '--';
      const sPts = Array.isArray(net.sendPts) ? net.sendPts.slice(-7) : [];
      const rPts = Array.isArray(net.recvPts) ? net.recvPts.slice(-7) : [];
      const act = isRunning && isConn;
      const hMode = state.netHeaderMode || 'switch-ip';
      const hTitle = hMode === 'adapter-switch' ? net.title || '网络适配器' : isConn ? sName : '未连接';
      const hReading = hMode === 'adapter-switch' ? (isConn ? sName : '未连接') : '';
      return {
        isConnected: isConn,
        switchName: sName,
        switchType: isConn ? net.switchType || '虚拟交换机' : '--',
        macAddress: macAddr,
        macMode: macMod,
        ipv4List: ipv4s,
        ipv6List: ipv6s,
        vlanText: net.vlanText || '未启用',
        sendRate: sRate,
        recvRate: rRate,
        sendPts: sPts,
        recvPts: rPts,
        activeChart: act, scale: networkScale(net),
        railSub: isConn ? sName : '未连接',
        railStat: act ? `发 ${sRate} 收 ${rRate}` : '',
        headerTitle: hTitle,
        headerReading: hReading
      };
    }

    const mode = state.netPreviewMode || 'connected';
    let isConnected = true;
    let switchName = (net && net.subtitle) || 'Default Switch';
    let switchType = 'NAT';
    let macAddress = formatMacAddress((net && net.mac) || '00:15:5D:01:2A:0B');
    let macMode = '动态';
    let ipv4List = isRunning ? [(net && net.ipv4) || vm.ipWhenRunning || '172.24.118.94'] : [];
    let ipv6List = isRunning
      ? ['fd00:172:24::94', (net && net.ipv6) || vm.ipv6WhenRunning || 'fe80::215:5dff:fe01:2a0b']
      : [];
    let vlanText = '未启用';
    let sendRate = isRunning ? (net && net.txRate) || '48 KB/s' : '0 KB/s';
    let recvRate = isRunning ? (net && net.rxRate) || '1.2 MB/s' : '0 KB/s';
    let sendPts = [10, 14, 12, 18, 15, 13];
    let recvPts = [16, 28, 22, 38, 30, 26];

    if (mode === 'bridge') {
      switchName = 'External-LAN';
      switchType = '外部桥接';
      macAddress = '00:15:5D:01:2A:0B';
      macMode = '静态';
      ipv4List = isRunning ? ['192.168.1.128'] : [];
      ipv6List = isRunning
        ? ['240e:3b0:1280:1::128', '240e:3b0:1280:1:8c4a:91ff:fe2b:41a0', 'fe80::215:5dff:fe01:2a0b']
        : [];
      vlanText = 'VLAN 20';
      sendRate = isRunning ? '860 KB/s' : '0 KB/s';
      recvRate = isRunning ? '14.5 MB/s' : '0 KB/s';
      sendPts = [18, 26, 22, 34, 28, 24];
      recvPts = [28, 46, 38, 62, 52, 48];
    } else if (mode === 'disconnected') {
      isConnected = false;
      switchName = '';
      switchType = '--';
      macAddress = '00:15:5D:01:2A:0B';
      macMode = '动态';
      ipv4List = [];
      ipv6List = [];
      vlanText = '未启用';
      sendRate = '0 KB/s';
      recvRate = '0 KB/s';
      sendPts = [6, 6, 6, 6, 6, 6];
      recvPts = [6, 6, 6, 6, 6, 6];
    }

    const activeChart = isRunning && isConnected;
    const railSub = isConnected ? switchName : '未连接';
    const railStat = activeChart ? `发 ${sendRate} 收 ${recvRate}` : '';
    const headerMode = state.netHeaderMode || 'switch-ip';
    const headerTitle =
      headerMode === 'adapter-switch' ? '网络适配器' : isConnected ? switchName : '未连接';
    const headerReading =
      headerMode === 'adapter-switch'
        ? isConnected
          ? switchName
          : '未连接'
        : '';

    return {
      isConnected,
      switchName,
      switchType,
      macAddress,
      macMode,
      ipv4List,
      ipv6List,
      vlanText,
      sendRate,
      recvRate,
      sendPts,
      recvPts,
      activeChart,
      railSub,
      railStat,
      headerTitle,
      headerReading
    };
  }

  function renderNetIpKvItemHtml({ title, ipList = [], wide = false }) {
    const cls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
    if (!ipList || ipList.length === 0) {
      return renderTitleFirstKvItemHtml({
        title,
        stateText: '--',
        wide
      });
    }
    if (ipList.length === 1) {
      const onlyIp = ipList[0];
      return renderTitleFirstKvItemHtml({
        title,
        stateText: onlyIp,
        wide
      });
    }
    const rowsHtml = ipList
      .map(
        (ip) => `
        <div class="dt-kv-multi-row">
          <span class="dt-kv-multi-val">${escapeHtmlText(ip)}</span>
        </div>
      `
      )
      .join('');
    return `
      <div class="${cls}">
        <div class="dt-kv-head">
          <span class="dt-kv-title">${escapeHtmlText(title)}</span>
        </div>
        <div class="dt-kv-multi-list">${rowsHtml}</div>
      </div>
    `;
  }

  function buildNetCanvasHtml(net, vm, chartHeight = 136) {
    const info = resolveNetViewModel(net, vm);
    const effectiveHeight = state.singleChartHeight || chartHeight || 136;
    const cand = state.netCandidate || 'a';
    const kvItems = [];

    if ( cand === 'a' ) {
      // 方案 A（推荐，2上1下同磁盘节奏）：顶部标题已是 Default Switch / 未连接
      // 左上 IPv4 地址 | 右上 MAC 地址 | 下方通栏 IPv6 地址
      kvItems.push(
        renderNetIpKvItemHtml({
          title: 'IPv4 地址',
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: 'MAC 地址',
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: 'IPv6 地址',
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else if (cand === 'b') {
      // 方案 B：左上 虚拟交换机（未连接时为 连接状态：未连接）| 右上 MAC 地址 + 下方 IPv4 通栏 + IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? '虚拟交换机' : '连接状态',
          stateText: info.isConnected ? info.switchName : '未连接'
        }),
        renderTitleFirstKvItemHtml({
          title: 'MAC 地址',
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: 'IPv4 地址',
          ipList: info.ipv4List,
          wide: true
        }),
        renderNetIpKvItemHtml({
          title: 'IPv6 地址',
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else {
      // 方案 C（带 VLAN 与动态/静态 MAC）：左上 网络类型/状态 | 右上 VLAN + 左中 IPv4 | 右中 MAC + 下方 IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? '网络模式' : '连接状态',
          stateText: info.isConnected ? info.switchType : '未连接'
        }),
        renderTitleFirstKvItemHtml({
          title: 'VLAN',
          stateText: info.vlanText
        }),
        renderNetIpKvItemHtml({
          title: 'IPv4 地址',
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: 'MAC 地址',
          stateText: `${info.macAddress} (${info.macMode})`
        }),
        renderNetIpKvItemHtml({
          title: 'IPv6 地址',
          ipList: info.ipv6List,
          wide: true
        })
      );
    }

    return `
      <div class="transfer-charts-grid">
        ${createUsageChartHtml('发送', info.activeChart, info.sendRate, info.sendPts, false, effectiveHeight, info.scale)}
        ${createUsageChartHtml('接收', info.activeChart, info.recvRate, info.recvPts, false, effectiveHeight, info.scale)}
      </div>
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  function clampTcSelection(sel, vm, gpuAssigns) {
    if (sel.kind === 'gpu' && (!gpuAssigns.length || sel.idx >= gpuAssigns.length)) {
      return { kind: gpuAssigns.length ? 'gpu' : 'cpu', idx: 0 };
    }
    if (sel.kind === 'disk' && sel.idx >= vm.disks.length) {
      return { kind: 'disk', idx: Math.max(0, vm.disks.length - 1) };
    }
    if (sel.kind === 'net' && sel.idx >= vm.adapters.length) {
      return { kind: 'net', idx: Math.max(0, vm.adapters.length - 1) };
    }
    return sel;
  }

  function renderTcDetailCardHtml(sel, vm, gpuAssigns, t) {
    let icon = '&#xF58E;';
    let rotate = 90;
    let title = getCpuSummaryMeta().hostCpuModel;
    let pill = '';
    let sub = '';
    let reading = t.cpuPctText;
    let cfgTab = 'processor';
    let cfgDev = '';
    let cfgSec = '0';
    let cfgLabel = 'CPU';
    let bodyHtml = buildCpuCanvasHtml(vm, t, 84);

    const chartH = state.singleChartHeight || 136;

    let headCapEdgeHtml = '';
    let headCapEdgeCls = '';

    let customIconHtml = '';
    if (sel.kind === 'mem') {
      icon = '&#xEEA0;';
      rotate = 0;
      title = '内存';
      pill = '';
      sub = '';
      const usedSmart = formatMibCapacitySmart(vm.running ? Math.round((Number(vm.usedMemoryGb) || 0) * 1024) : 0);
      const totalSmart = formatMibCapacitySmart(Math.round((Number(vm.memoryGb) || 0) * 1024));
      reading = `${usedSmart.text} / ${totalSmart.text}`;
      cfgTab = 'memory';
      cfgSec = '0';
      cfgLabel = '内存';
      bodyHtml = buildMemCanvasHtml(vm, t, chartH);
    } else if (sel.kind === 'gpu') {
      const gIdx = gpuAssigns[sel.idx] ? sel.idx : 0;
      const g = gpuAssigns[gIdx];
      const isNpu = isNpuDevice(g);
      const live = resolveLiveGpuTelemetry(g, gIdx);
      icon = isNpu ? '' : '&#xF211;';
      customIconHtml = isNpu ? renderNpuIconSvg(18) : '';
      rotate = 0;
      title = g ? g.name : (isNpu ? '未分配 NPU' : '未分配 GPU');
      pill = '';
      sub = '';
      reading = vm.running && g ? `${Number(live.pct || 0).toFixed(1)}%` : g ? '0.0%' : '';
      cfgTab = 'devices';
      cfgDev = isNpu ? 'npu' : 'gpu';
      cfgSec = '';
      cfgLabel = isNpu ? 'NPU' : 'GPU';
      bodyHtml = buildGpuCanvasHtml(g, vm, 82, gIdx);
    } else if (sel.kind === 'disk') {
      const diskIdx = vm.disks[sel.idx] ? sel.idx : 0;
      const d = vm.disks[diskIdx] || vm.disks[0];
      const dInfo = resolveDiskViewModel(d, diskIdx, vm);
      icon = dInfo.icon || '&#xEDA2;';
      rotate = 0;
      title = dInfo.title;
      pill = '';
      sub = '';
      reading = dInfo.headerReading;
      cfgTab = 'devices';
      cfgDev = 'storage';
      cfgSec = '';
      cfgLabel = '存储';
      bodyHtml = buildDiskCanvasHtml(d, diskIdx, vm, chartH);
      const cap = getDiskCapacityMeta(dInfo);
      const capMode = state.diskCapLayout || 'header-edge-6';
      if (cap.show && capMode in DISK_CAP_EDGE_CLASS) {
        headCapEdgeCls = DISK_CAP_EDGE_CLASS[capMode];
        const energyBubblesHtml = cap.ratioPct > 0
          ? '<span class="energy-bubble"></span>'.repeat(7)
          : '';
        headCapEdgeHtml = `
          <div class="tc-head-cap-edge is-energy" title="${escapeHtmlText(cap.tooltip)}">
            <div class="tc-head-cap-fill" style="${cap.fillStyle}">${energyBubblesHtml}</div>
          </div>
        `;
      }
    } else if (sel.kind === 'net') {
      const n = vm.adapters[sel.idx] || vm.adapters[0];
      const netInfo = resolveNetViewModel(n, vm);
      icon = '&#xE839;';
      rotate = 0;
      title = netInfo.headerTitle;
      pill = '';
      sub = '';
      reading = netInfo.headerReading;
      cfgTab = 'devices';
      cfgDev = 'network';
      cfgSec = '';
      cfgLabel = '网络';
      bodyHtml = buildNetCanvasHtml(n, vm, chartH);
    }

    const headIconBoxHtml = `<div class="tc-head-icon-box">
      ${customIconHtml || `<span class="fi" style="${rotate ? `transform:rotate(${rotate}deg);` : ''}">${icon}</span>`}
    </div>`;
    const identitySingleLine = !sub;
    const isCpu = sel.kind === 'cpu';
    const titleHtml = isCpu ? formatCpuTitleHtml(title) : escapeHtmlText(title);
    const titleTooltip = isCpu ? ` title="${escapeHtmlText(String(title).replace(/\r?\n/g, ' + '))}"` : '';

    const cfgTitle = cfgLabel === 'CPU' || cfgLabel === 'GPU' || cfgLabel === 'NPU' ? `配置 ${cfgLabel}` : `配置${cfgLabel}`;

    return `
      <div class="tc-right-card">
        <div class="tc-canvas-head${headCapEdgeHtml ? ` has-cap-edge${headCapEdgeCls ? ` ${headCapEdgeCls}` : ''}` : ''}">
          <div class="tc-canvas-identity ${identitySingleLine ? 'is-single-line' : ''}">
            ${headIconBoxHtml}
            <div class="tc-canvas-title-wrap">
              <div class="tc-canvas-title-row">
                <span class="tc-canvas-title ${isCpu ? 'is-model-title' : ''}"${titleTooltip}>${titleHtml}</span>
                ${pill ? `<span class="tc-kind-pill">${escapeHtmlText(pill)}</span>` : ''}
              </div>
              ${sub ? `<div class="tc-canvas-sub">${escapeHtmlText(sub)}</div>` : ''}
            </div>
          </div>
          <div class="tc-canvas-head-right">
            <div class="tc-canvas-reading">${escapeHtmlText(reading)}</div>
            <button class="tc-cfg-icon-btn" data-jump-tab="${cfgTab}" data-jump-dev="${cfgDev}" data-jump-sec="${cfgSec}" title="${cfgTitle}" aria-label="${cfgTitle}">
              <span class="fi">&#xE713;</span>
            </button>
          </div>
          ${headCapEdgeHtml}
        </div>
        <div class="tc-canvas-body">${bodyHtml}</div>
      </div>
    `;
  }

  // Win11 实时波形双栏：开启主题色时为波形 2（主题强调色），关闭主题色时自动切为波形 1（Win11 原生分类配色）
  function renderOverviewTmRail(altHost, vm, gpuAssigns, accentMode = false) {
    const t = getOverviewTelemetry(vm, gpuAssigns);
    state.tcSelected = clampTcSelection(state.tcSelected, vm, gpuAssigns);
    const isSel = (kind, idx = 0) => state.tcSelected.kind === kind && state.tcSelected.idx === idx;
    const strokeOf = (fallback) => (accentMode ? 'var(--VmAccentBrush)' : fallback);
    const fillOf = (fallback) => (accentMode ? 'var(--VmChartFillBrush)' : fallback);

    const memUsedRailSmart = formatMibCapacitySmart(vm.running ? Math.round((Number(vm.usedMemoryGb) || 0) * 1024) : 0);
    const memTotalRailSmart = formatMibCapacitySmart(Math.round((Number(vm.memoryGb) || 0) * 1024));
    const rows = [
      {
        kind: 'cpu',
        idx: 0,
        title: 'CPU',
        sub: '',
        stat: `${t.cpuPctText} ${vm.cores} 核心`,
        pts: t.cpuHist,
        color: '#3898EC',
        fill: 'rgba(56, 152, 236, 0.22)',
        tip: `CPU (${vm.cores} 核)`
      },
      {
        kind: 'mem',
        idx: 0,
        title: '内存',
        sub: '',
        stat: `${t.memPct}% ${memUsedRailSmart.text}/${memTotalRailSmart.text}`,
        pts: t.memHist,
        color: '#9D5CE6',
        fill: 'rgba(157, 92, 230, 0.22)',
        tip: `内存 ${memTotalRailSmart.text}`
      }
    ];

    const indexedAccelerators = gpuAssigns.map((g, idx) => ({ g, idx, isNpu: isNpuDevice(g) }));
    const gpuItems = indexedAccelerators.filter((item) => !item.isNpu);
    const npuItems = indexedAccelerators.filter((item) => item.isNpu);
    let gpuOrdinal = 0;
    let npuOrdinal = 0;
    [...gpuItems, ...npuItems].forEach(({ g, idx, isNpu }) => {
      const live = resolveLiveGpuTelemetry(g, idx);
      const railTitle = isNpu
        ? (npuItems.length > 1 ? `NPU ${npuOrdinal++}` : 'NPU')
        : (gpuItems.length > 1 ? `GPU ${gpuOrdinal++}` : 'GPU');
      rows.push({
        kind: 'gpu',
        idx,
        title: railTitle,
        sub: g.name,
        stat: vm.running ? `${Number(live.pct || 0).toFixed(1)}%` : '0.0%',
        pts: isNpu ? (live.ptsCompute || live.pts3d) : live.pts3d,
        color: '#8B5CF6',
        fill: 'rgba(139, 92, 246, 0.24)',
        tip: g.name
      });
    });

    vm.disks.forEach((d, idx) => {
      const dInfo = resolveDiskViewModel(d, idx, vm);
      const combinedDiskPts = (dInfo.readPts || []).map((v, i) => Math.min(100, Number(v || 0) + Number(dInfo.writePts?.[i] || 0)));
      rows.push({
        kind: 'disk',
        idx,
        title: vm.disks.length > 1 ? `磁盘 ${idx}` : '磁盘',
        sub: dInfo.title,
        stat: dInfo.railStat,
        pts: combinedDiskPts.length >= 2 ? combinedDiskPts : dInfo.readPts,
        color: dInfo.isStale ? '#D8A334' : '#4BA63A',
        fill: dInfo.isStale ? 'rgba(216, 163, 52, 0.22)' : 'rgba(75, 166, 58, 0.22)',
        tip: dInfo.railTip
      });
    });

    vm.adapters.forEach((n, idx) => {
      const nInfo = resolveNetViewModel(n, vm);
      const combinedNetPts = (nInfo.recvPts || []).map((v, i) =>
        nInfo.scale ? Number(v || 0) + Number(nInfo.sendPts?.[i] || 0) : Math.min(100, Number(v || 0) + Number(nInfo.sendPts?.[i] || 0))
      );
      rows.push({
        kind: 'net',
        idx,
        title: vm.adapters.length > 1 ? `网卡 ${idx}` : '网卡',
        sub: nInfo.railSub,
        stat: nInfo.railStat,
        pts: combinedNetPts.length >= 2 ? combinedNetPts : nInfo.recvPts,
        scale: nInfo.scale,
        color: '#D946EF',
        fill: 'rgba(217, 70, 239, 0.22)',
        tip: `${n.title} — ${nInfo.railSub}`
      });
    });

    const railHtml = rows
      .map(
        (r) => `
        <button class="tmw-item ${accentMode ? 'accent-mode' : ''} ${isSel(r.kind, r.idx) ? 'selected' : ''}" data-tc-select="${r.kind}:${r.idx}" title="${escapeHtmlText(r.tip)}">
          <div class="tmw-thumb">${r.scale ? networkTraceSvg(r.pts, r.scale, strokeOf(r.color)) : renderSparkThumbSvg(r.pts, vm.running && (r.kind !== 'net' || resolveNetViewModel(vm.adapters[r.idx] || null, vm).isConnected), strokeOf(r.color), fillOf(r.fill))}</div>
          <div class="tmw-info">
            <div class="tmw-title-row">
              <span class="tmw-title">${escapeHtmlText(r.title)}</span>
            </div>
            ${r.sub ? `<div class="tmw-sub tc-mid-fit">${escapeHtmlText(r.sub)}</div>` : ''}
            <div class="tmw-stat">${escapeHtmlText(r.stat)}</div>
          </div>
        </button>
      `
      )
      .join('');

    const scrollSelectors = ['.tc-left-rail', '.tc-right-card', '.tc-canvas-body'];
    const savedScrolls = scrollSelectors.map((sel) => {
      const el = altHost.querySelector?.(sel);
      return el ? { sel, top: el.scrollTop, left: el.scrollLeft } : null;
    });

    const screenCardHtml = state.vmScreenPreviewMode === 'overview' ? buildVmOverviewScreenCardHtml(vm) : '';
    altHost.innerHTML = `
      ${screenCardHtml}
      <div class="tc-shell tm-wide">
        <div class="tc-left-rail">${railHtml}</div>
        ${renderTcDetailCardHtml(state.tcSelected, vm, gpuAssigns, t)}
      </div>
    `;

    const restoreAltScrolls = () => {
      savedScrolls.forEach((entry) => {
        if (!entry) return;
        const el = altHost.querySelector?.(entry.sel);
        if (el) {
          el.scrollTop = entry.top;
          el.scrollLeft = entry.left;
        }
      });
    };
    restoreAltScrolls();
    return restoreAltScrolls;
  }

  function bindInlinePathActions(scope) {
    if (!scope) return;
    scope.querySelectorAll('[data-copy]').forEach((btn) => {
      if (btn.dataset.copyBound) return;
      btn.dataset.copyBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = btn.getAttribute('data-copy') || '';
        if (!val) return;
        navigator.clipboard?.writeText(val).catch(() => {});
        showNotice(`已复制到剪贴板：${val}`);
      });
    });
    scope.querySelectorAll('[data-reveal]').forEach((btn) => {
      if (btn.dataset.revealBound) return;
      btn.dataset.revealBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = btn.getAttribute('data-reveal') || '';
        if (!val) return;
        navigator.clipboard?.writeText(val).catch(() => {});
        if (serverAdapter.isLive) {
          void openHostFsPicker({
            client: serverAdapter.client,
            title: '宿主机文件位置',
            mode: 'file',
            initialPath: val
          });
          return;
        }
        showNotice(`已在资源管理器定位：${val}`);
      });
    });
  }

  function bindVmScreenActionButtons(scope) {
    if (!scope) return;
    scope.querySelectorAll('[data-vm-screen-action]').forEach((btn) => {
      if (btn.dataset.screenActionBound) return;
      btn.dataset.screenActionBound = '1';
      btn.addEventListener('click', () => {
        const action = btn.getAttribute('data-vm-screen-action');
        if (action === 'refresh') {
          state.vmScreenRefreshSeq += 1;
          const curVm = getVm();
          if (serverAdapter.isLive && curVm?.running) {
            void requestLiveVmScreenshot(curVm, true);
          }
          renderDashboardSummary();
          renderOverview();
        } else if (action === 'connect') {
          document.getElementById('vmConnectBtn')?.click();
        } else if (action === 'demo-start') {
          void applyHostCandidatePayload({ vmScreenDemoPower: 'start' });
        }
      });
    });
  }

  function bindDesktopAltEvents(altHost) {
    bindInlinePathActions(altHost);
    bindVmScreenActionButtons(altHost);
    altHost.querySelectorAll('[data-tc-select]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const [kind, idxStr] = (btn.getAttribute('data-tc-select') || 'cpu:0').split(':');
        const idx = Number(idxStr) || 0;
        state.tcSelected = { kind, idx };
        if (kind === 'gpu') state.selectedGpuIdx = idx;
        if (kind === 'disk') state.selectedDiskIdx = idx;
        if (kind === 'net') state.selectedNetIdx = idx;
        renderOverview();
      });
    });
    altHost.querySelectorAll('[data-jump-tab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const tab = btn.getAttribute('data-jump-tab');
        const dev = btn.getAttribute('data-jump-dev');
        const sec = btn.getAttribute('data-jump-sec');
        if (!tab) return;
        state.activeTabKey = tab;
        if (tab === 'processor' && sec !== null && sec !== '') {
          state.processorSectionIdx = Number(sec) || 0;
        } else if (tab === 'memory' && sec !== null && sec !== '') {
          state.memorySectionIdx = Number(sec) || 0;
        } else if (tab === 'devices' && dev) {
          state.deviceSubKey = dev;
        }
        renderPageTabs();
        renderActiveWorkspace();
      });
    });
  }

  function renderOverview() {
    const { vm, gpuAssigns } = getEffectiveOverviewTarget();
    const origEl = document.getElementById('vmOverviewOriginal');
    const altHost = document.getElementById('vmOverviewAltHost');
    const origScreenHost = document.getElementById('vmOverviewScreenOriginalHost');
    const overviewScrollEl = document.getElementById('vmOverviewScroll');
    const savedOuterScroll = overviewScrollEl
      ? { top: overviewScrollEl.scrollTop, left: overviewScrollEl.scrollLeft }
      : null;

    if (origScreenHost) {
      const showOrigScreen = state.overviewLayout === 'original' && state.vmScreenPreviewMode === 'overview';
      origScreenHost.hidden = !showOrigScreen;
      origScreenHost.innerHTML = showOrigScreen ? buildVmOverviewScreenCardHtml(vm) : '';
      if (showOrigScreen) bindVmScreenActionButtons(origScreenHost);
    }

    if (origEl && altHost) {
      const isOrig = state.overviewLayout === 'original';
      origEl.hidden = !isOrig;
      altHost.hidden = isOrig;
      altHost.classList.toggle('mode-fill', !isOrig);
      altHost.classList.toggle('has-overview-screen', !isOrig && state.vmScreenPreviewMode === 'overview');
      if (!isOrig) {
        const restoreAltScrolls = renderOverviewTmRail(altHost, vm, gpuAssigns, state.useThemeAccentForHeader);
        bindDesktopAltEvents(altHost);
        layoutDynamicGrids();
        restoreAltScrolls();
        if (overviewScrollEl && savedOuterScroll) {
          overviewScrollEl.scrollTop = savedOuterScroll.top;
          overviewScrollEl.scrollLeft = savedOuterScroll.left;
        }
        requestAnimationFrame(layoutDynamicGrids);
        return;
      }
    }

    const cpuCard = document.getElementById('metricCpuCard');
    const memCard = document.getElementById('metricMemCard');
    const cpuVal = document.getElementById('cpuReadingVal');
    const memVal = document.getElementById('memReadingVal');
    const resourceDetailsBox = document.getElementById('resourceDetailsBox');
    const coreCharts = document.getElementById('overviewCoreCharts');
    const memBox = document.getElementById('overviewMemoryBox');
    const savedResourceScroll = resourceDetailsBox
      ? { top: resourceDetailsBox.scrollTop, left: resourceDetailsBox.scrollLeft }
      : null;
    const savedCoreScroll = coreCharts
      ? { top: coreCharts.scrollTop, left: coreCharts.scrollLeft }
      : null;

    if (cpuCard && memCard) {
      cpuCard.classList.toggle('selected', state.selectedResource === 'cpu');
      memCard.classList.toggle('selected', state.selectedResource === 'mem');
    }

    const origTelemetry = getOverviewTelemetry(vm, gpuAssigns);

    if (cpuVal) {
      cpuVal.innerHTML = vm.running
        ? `${origTelemetry.cpuPctNum.toFixed(1)}<span class="unit"> %</span>`
        : `0.0<span class="unit"> %</span>`;
    }
    if (memVal) {
      memVal.innerHTML = vm.running
        ? `${vm.usedMemoryGb.toFixed(1)} / ${vm.memoryGb.toFixed(1)}<span class="unit"> GB</span>`
        : `0.0 / 0.0<span class="unit"> GB</span>`;
    }

    if (coreCharts && memBox) {
      const showCpu = state.selectedResource === 'cpu';
      coreCharts.hidden = !showCpu;
      memBox.hidden = showCpu;

      if (showCpu) {
        const cards = [];
        for (let i = 0; i < vm.cores; i++) {
          const { base, pts } = getCoreSample(i);
          cards.push(createUsageChartHtml(`${i}`, vm.running, `${base}%`, pts, false, 104));
        }
        coreCharts.innerHTML = cards.join('');
      } else {
        // VmDashboardView.xaml.cs line 16: new("内存使用趋势", VmUsageChartKind.Memory)
        const memChartHost = document.getElementById('overviewMemoryChartHost');
        const pct = origTelemetry.memPct;
        if (memChartHost) {
          memChartHost.innerHTML = createUsageChartHtml(
            '内存使用趋势',
            vm.running,
            `${pct}%`,
            origTelemetry.memHist,
            false,
            214
          );
        }
      }
    }
    layoutDynamicGrids();

    // DeviceTabs (VmDashboardView.Settings.cs lines 26-27: SetGlyphs("\uF211", "\uEDA2", "\uE774"))
    const devTabsBar = document.getElementById('deviceTabsBar');
    if (devTabsBar) {
      const devTabs = [
        { glyph: '&#xF211;', label: `显卡 ${gpuAssigns.length}` },
        { glyph: '&#xEDA2;', label: `存储 ${vm.disks.length}` },
        { glyph: '&#xE839;', label: `网卡 ${vm.adapters.length}` }
      ];
      devTabsBar.innerHTML = devTabs
        .map(
          (dt, idx) => `
          <button class="vm-tab-btn ${state.selectedDeviceTab === idx ? 'selected' : ''}" data-dev-tab="${idx}">
            <span class="fi" style="font-size:16px;">${dt.glyph}</span>
            <span>${dt.label}</span>
          </button>
        `
        )
        .join('');
      devTabsBar.querySelectorAll('[data-dev-tab]').forEach((btn) => {
        btn.addEventListener('click', () => {
          state.selectedDeviceTab = Number(btn.getAttribute('data-dev-tab'));
          renderOverview();
        });
      });
    }

    const gpuPanel = document.getElementById('devPanelGpu');
    const storagePanel = document.getElementById('devPanelStorage');
    const netPanel = document.getElementById('devPanelNetwork');
    if (gpuPanel && storagePanel && netPanel) {
      gpuPanel.hidden = state.selectedDeviceTab !== 0;
      storagePanel.hidden = state.selectedDeviceTab !== 1;
      netPanel.hidden = state.selectedDeviceTab !== 2;

      // Panel 0: GPU (VmDashboardView.Presentation.cs lines 12, 85-93)
      if (gpuAssigns.length === 0) {
        gpuPanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">未分配 GPU</div>`;
      } else {
        const selectors = gpuAssigns
          .map(
            (g, idx) => `
            <button class="vm-metric-card ${idx === 0 ? 'selected' : ''}">
              <span class="fi vm-metric-icon">&#xF211;</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${escapeHtmlText(g.name)}</div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `
          )
          .join('');
        const liveGpu = resolveLiveGpuTelemetry(gpuAssigns[0], 0);
        const bodyHtml = !vm.running
          ? `<div style="opacity:0.6;font-size:13px;margin:0 4px;">虚拟机未启动</div>`
          : `
            <div class="gpu-charts-grid">
              ${createUsageChartHtml('3D 渲染', true, `${liveGpu.pct}%`, liveGpu.pts3d, true, 148)}
              ${createUsageChartHtml('数据复制', true, `${liveGpu.ptsCopy.at(-1) ?? 0}%`, liveGpu.ptsCopy, true, 148)}
              ${createUsageChartHtml('视频编码', true, `${liveGpu.ptsEnc.at(-1) ?? 0}%`, liveGpu.ptsEnc, true, 148)}
              ${createUsageChartHtml('视频解码', true, `${liveGpu.ptsDec.at(-1) ?? 0}%`, liveGpu.ptsDec, true, 148)}
            </div>
          `;
        gpuPanel.innerHTML = `
          <div class="metric-selectors-grid">${selectors}</div>
          ${bodyHtml}
        `;
      }

      // Panel 1: Storage (VmDashboardView.Devices.cs lines 90-133, 149-175)
      const diskCards = vm.disks
        .map((d, idx) => {
          const sel = idx === state.selectedDiskIdx;
          return `
            <button class="vm-metric-card ${sel ? 'selected' : ''}" data-disk-idx="${idx}">
              <span class="fi vm-metric-icon">${escapeHtmlText(d.glyph)}</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${escapeHtmlText(d.title)}</div>
                <div class="vm-metric-subline">
                  <span class="vm-metric-subtitle">${escapeHtmlText(d.subtitle)}</span>
                  <span class="vm-metric-secreading">${escapeHtmlText(d.fileSizeText)} / ${escapeHtmlText(d.capacityText)}</span>
                </div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `;
        })
        .join('');
      const activeDisk = vm.disks[state.selectedDiskIdx] || vm.disks[0];
      if (!activeDisk) {
        storagePanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">暂无存储设备</div>`;
      } else {
        const dView = resolveDiskViewModel(activeDisk, state.selectedDiskIdx, vm);
        const [fileNum = dView.fileSizeText, fileUnit = ''] = String(dView.fileSizeText || '--').split(' ');
        const [capNum = dView.capacityText, capUnit = ''] = String(dView.capacityText || '--').split(' ');
        storagePanel.innerHTML = `
          <div class="metric-selectors-grid">${diskCards}</div>
          <div style="display:flex;flex-direction:column;gap:12px;">
            <div>
              <div class="storage-capacity-line">
                <div><span class="cap-label">文件占用</span><span class="cap-num">${escapeHtmlText(fileNum)}</span> <span>${escapeHtmlText(fileUnit)}</span></div>
                <div><span class="cap-label">虚拟容量</span><span class="cap-num">${escapeHtmlText(capNum)}</span> <span>${escapeHtmlText(capUnit)}</span></div>
              </div>
              <div class="storage-capacity-meter">
                <div class="storage-capacity-fill" style="width:${((dView.ratio || 0) * 100).toFixed(1)}%;"></div>
              </div>
            </div>
            <div class="transfer-charts-grid">
              ${createUsageChartHtml('读取', vm.running, dView.readRate, dView.readPts, false, 132)}
              ${createUsageChartHtml('写入', vm.running && !dView.isIso, dView.writeRate, dView.writePts, false, 132)}
            </div>
          </div>
        `;
      }
      storagePanel.querySelectorAll('[data-disk-idx]').forEach((btn) => {
        btn.addEventListener('click', () => {
          state.selectedDiskIdx = Number(btn.getAttribute('data-disk-idx'));
          renderOverview();
        });
      });

      // Panel 2: Network (VmDashboardView.Devices.cs lines 135-146, 207-277)
      const netCards = vm.adapters
        .map((n, idx) => {
          const sel = idx === state.selectedNetIdx;
          const nv = resolveNetViewModel(n, vm);
          const secReading = nv.railStat;
          return `
            <button class="vm-metric-card ${sel ? 'selected' : ''}" data-net-idx="${idx}">
              <span class="fi vm-metric-icon">&#xE839;</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${escapeHtmlText(n.title)}</div>
                <div class="vm-metric-subline">
                  <span class="vm-metric-subtitle">${escapeHtmlText(n.subtitle)}</span>
                  <span class="vm-metric-secreading">${escapeHtmlText(secReading)}</span>
                </div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `;
        })
        .join('');
      const activeNet = vm.adapters[state.selectedNetIdx] || vm.adapters[0];
      if (!activeNet) {
        netPanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">暂无网络适配器</div>`;
      } else {
        const netInfo = resolveNetViewModel(activeNet, vm);
        const firstIpv4 = netInfo.ipv4List[0] || '';
        const firstIpv6 = netInfo.ipv6List[0] || '';
        const safeIpv4 = escapeHtmlText(firstIpv4);
        const safeIpv6 = escapeHtmlText(firstIpv6);
        const safeMac = escapeHtmlText(netInfo.macAddress);
        const ipv4Html =
          vm.running && safeIpv4
            ? `<button class="network-copy-btn" data-copy="${safeIpv4}"><span>${safeIpv4}</span><span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span></button>`
            : `<span style="font-size:12px;opacity:0.8;">--</span>`;
        const ipv6Html =
          vm.running && safeIpv6
            ? `<button class="network-copy-btn" data-copy="${safeIpv6}"><span>${safeIpv6}</span><span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span></button>`
            : `<span style="font-size:12px;opacity:0.8;">--</span>`;

        netPanel.innerHTML = `
          <div class="metric-selectors-grid">${netCards}</div>
          <div class="network-addresses-stack">
            <div class="network-addresses-pair">
              <div class="network-addr-group">
                <span class="network-addr-title">MAC</span>
                <button class="network-copy-btn" data-copy="${safeMac}">
                  <span>${safeMac}</span>
                  <span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span>
                </button>
              </div>
              <div class="network-addr-group">
                <span class="network-addr-title">IPv4</span>
                ${ipv4Html}
              </div>
            </div>
            <div class="network-addr-group">
              <span class="network-addr-title">IPv6</span>
              ${ipv6Html}
            </div>
          </div>
          <div class="transfer-charts-grid">
            ${createUsageChartHtml('发送', netInfo.activeChart, netInfo.sendRate, netInfo.sendPts, false, 132, netInfo.scale)}
            ${createUsageChartHtml('接收', netInfo.activeChart, netInfo.recvRate, netInfo.recvPts, false, 132, netInfo.scale)}
          </div>
        `;
      }
      netPanel.querySelectorAll('[data-copy]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy');
          navigator.clipboard?.writeText(val).catch(() => {});
          showNotice(`已复制到剪贴板：${val}`);
        });
      });
    }
    if (resourceDetailsBox && savedResourceScroll) {
      resourceDetailsBox.scrollTop = savedResourceScroll.top;
      resourceDetailsBox.scrollLeft = savedResourceScroll.left;
    }
    if (coreCharts && savedCoreScroll) {
      coreCharts.scrollTop = savedCoreScroll.top;
      coreCharts.scrollLeft = savedCoreScroll.left;
    }
    if (overviewScrollEl && savedOuterScroll) {
      overviewScrollEl.scrollTop = savedOuterScroll.top;
      overviewScrollEl.scrollLeft = savedOuterScroll.left;
    }
    requestAnimationFrame(layoutDynamicGrids);
  }

  // Offscreen canvas for VmMiddleText.Fit() (VmMetricCard.cs lines 76-99)
  const measureCanvas = document.createElement('canvas');
  const measureCtx = measureCanvas.getContext('2d');
  function measureTextPx(str, fontSize = 14) {
    if (!measureCtx) return str.length * fontSize;
    measureCtx.font = `${fontSize <= 12 ? 500 : 400} ${fontSize}px 'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', sans-serif`;
    return measureCtx.measureText(str).width;
  }

  function fitMiddleText(el, fontSize = 14) {
    const fullText = el.getAttribute('data-full-text') ?? el.textContent.trim();
    if (!el.hasAttribute('data-full-text')) el.setAttribute('data-full-text', fullText);
    const availW = el.clientWidth;
    if (availW <= 4) {
      el.textContent = '';
      return;
    }
    if (measureTextPx(fullText, fontSize) <= availW) {
      el.textContent = fullText;
      return;
    }
    const chars = Array.from(fullText);
    function shorten(count) {
      const left = Math.floor((count + 1) / 2);
      const right = Math.floor(count / 2);
      return (
        (left === 0 ? '' : chars.slice(0, left).join('')) +
        '…' +
        (right === 0 ? '' : chars.slice(chars.length - right).join(''))
      );
    }
    let lo = 0;
    let hi = Math.max(0, chars.length - 1);
    while (lo < hi) {
      const mid = Math.floor((lo + hi + 1) / 2);
      if (measureTextPx(shorten(mid), fontSize) <= availW) lo = mid;
      else hi = mid - 1;
    }
    const candidate = shorten(lo);
    el.textContent = measureTextPx(candidate, fontSize) <= availW ? candidate : '';
  }

  let lastAutoNavMode = 'compact';

  // Exact C# Responsive Layout Engine (NavigationView Auto Mode, LayoutCoreCharts, LayoutDeviceSelectors, SettingsFieldPanel, ArrangeProcessors, VmMiddleText)
  function layoutDynamicGrids() {
    // 0. MainWindow.xaml lines 20-21: NavigationView PaneDisplayMode="Auto", default closed (compact)
    const navView = document.getElementById('winuiNavView');
    if (navView && winEl) {
      const winW = winEl.clientWidth || 1080;
      const targetMode = winW < 820 ? 'minimal' : 'compact';
      if (targetMode !== lastAutoNavMode) {
        lastAutoNavMode = targetMode;
        navView.classList.toggle('minimal', targetMode === 'minimal');
        navView.classList.toggle('compact', targetMode === 'compact');
        if (targetMode !== 'minimal') {
          navView.classList.remove('minimal-open');
          const backdrop = document.getElementById('navDrawerBackdrop');
          if (backdrop) backdrop.hidden = true;
        }
      }
      const vmPageGrid = document.getElementById('pageVirtualMachines');
      if (vmPageGrid) {
        vmPageGrid.classList.toggle('vm-compact-list', winW < 760);
      }
    }

    // Overview Dual-Column Narrow Adaptation
    const altHost = document.getElementById('vmOverviewAltHost');
    if (altHost) {
      const tcShell = altHost.querySelector('.tc-shell.tm-wide');
      if (tcShell) {
        const w = altHost.clientWidth || 0;
        tcShell.classList.toggle('tc-stacked', w > 0 && w < 560);
        tcShell.classList.toggle('tc-compact-rail', w >= 560 && w < 680);
      }
    }

    // Settings Narrow Adaptation
    const settingsArea = document.getElementById('vmSettingsArea');
    if (settingsArea && !settingsArea.classList.contains('no-subnav')) {
      const sw = settingsArea.clientWidth || 0;
      settingsArea.classList.toggle('settings-compact-subnav', sw > 0 && sw < 500);
    }

    // 1. VmDashboardView.Presentation.cs lines 34-55: LayoutCoreCharts()
    const resourceDetailsBox = document.getElementById('resourceDetailsBox');
    const coreCharts = document.getElementById('overviewCoreCharts');
    if (state.overviewLayout === 'original' && resourceDetailsBox && coreCharts) {
      const { vm } = getEffectiveOverviewTarget();
      const count = Math.max(1, vm.cores);
      const gap = 6;
      const minimumChartWidth = 104;
      const maximumColumns = 8;
      const actualW = resourceDetailsBox.clientWidth || 542;
      const limit = Math.max(
        1,
        Math.min(Math.min(maximumColumns, count), Math.floor((actualW + gap) / (minimumChartWidth + gap)))
      );
      const rows = Math.ceil(count / limit);
      const columns = Math.ceil(count / rows);
      const resourceHeight = rows * 104 + (rows - 1) * gap;
      coreCharts.style.gridTemplateColumns = `repeat(${columns}, minmax(0, 1fr))`;
      resourceDetailsBox.style.height = `${resourceHeight}px`;
      const memChartEl = document.querySelector('#overviewMemoryChartHost .vm-usage-chart');
      if (memChartEl) {
        memChartEl.style.height = `${resourceHeight}px`;
      }
    }

    // 2. VmDashboardView.Devices.cs lines 38-48: LayoutDeviceSelectors()
    document.querySelectorAll('.device-selector-grid').forEach((grid) => {
      const w = grid.clientWidth;
      if (w > 0) {
        const cols = w < 560 ? 1 : 2;
        grid.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      }
    });

    // 3. SettingsFieldPanel.cs lines 9-12: Columns(double width) => width >= 210 * 2 + 16 ? 2 : 1
    document.querySelectorAll('.settings-field-panel').forEach((panel) => {
      const w = panel.clientWidth;
      if (w > 0) {
        const cols = w >= 436 ? 2 : 1;
        panel.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      }
    });

    // 4. VmCpuAffinitySettingsView.cs lines 170-194: ArrangeProcessors()
    document.querySelectorAll('.affinity-cores-grid').forEach((grid) => {
      const w = grid.clientWidth;
      const count = grid.children.length || 16;
      if (w > 0 && count > 0) {
        let bestCols = Math.min(8, count);
        let bestScore = Infinity;
        for (let candidate = 4; candidate <= Math.min(10, count); candidate++) {
          const r = Math.ceil(count / candidate);
          const rem = (candidate - (count % candidate)) % candidate;
          const score = (2 * rem) / candidate + Math.abs(candidate / r - 1.5);
          if (score < bestScore) {
            bestScore = score;
            bestCols = candidate;
          }
        }
        const cols = Math.min(bestCols, Math.max(1, Math.floor((w + 8) / 64)));
        grid.style.gridTemplateColumns = `repeat(${cols}, minmax(56px, 1fr))`;
      }
    });

    // 5. VmMetricCard.cs lines 76-99: VmMiddleText.Fit()
    document.querySelectorAll('.vm-metric-title').forEach((el) => fitMiddleText(el));
    document.querySelectorAll('.tc-mid-fit').forEach((el) => fitMiddleText(el, 11.5));
  }

  // Helper: SettingLabel (VmSettingsView.cs lines 262-275: title on left, \uE946 32x32 info button on right)
  function renderSettingLabelHtml(title, desc, disabledReason = '', reasonTone = 'action') {
    const safeDesc = desc ? escapeHtmlText(desc) : '';
    const safeReason = disabledReason ? escapeHtmlText(disabledReason) : '';
    const reasonAttrs = safeReason ? ` data-info-reason="${safeReason}" data-info-tone="${escapeHtmlText(reasonTone || 'action')}"` : '';
    const titleAttr = [safeDesc, safeReason].filter(Boolean).join('\n\n');
    const infoBtn = (safeDesc || safeReason)
      ? `<button class="setting-info-btn" type="button" data-info-desc="${safeDesc}"${reasonAttrs} title="${titleAttr}"><span class="fi" style="font-size:15px;">&#xE946;</span></button>`
      : '';
    return `
      <div class="setting-label-grid">
        <span class="setting-label-title">${escapeHtmlText(title)}</span>
        ${infoBtn}
      </div>
    `;
  }

  function openSettingInfoFlyout(btn, desc) {
    const flyout = document.getElementById('settingInfoFlyout');
    if (!flyout || !btn) return;
    const winRect = winEl.getBoundingClientRect();
    const btnRect = btn.getBoundingClientRect();
    const reason = (btn.getAttribute('data-info-reason') || '').trim();
    const tone = btn.getAttribute('data-info-tone') || 'action';
    flyout.innerHTML = '';
    if (desc) {
      const descEl = document.createElement('div');
      descEl.className = 'setting-info-flyout-desc';
      descEl.textContent = desc;
      flyout.appendChild(descEl);
    }
    if (reason && reason !== desc) {
      if (desc) {
        const divEl = document.createElement('div');
        divEl.className = 'setting-info-flyout-divider';
        flyout.appendChild(divEl);
      }
      const reasonEl = document.createElement('div');
      reasonEl.className = `setting-info-flyout-reason is-${tone}`;
      reasonEl.textContent = reason;
      flyout.appendChild(reasonEl);
    }
    flyout.hidden = false;
    const flyW = Math.min(340, Math.max(200, flyout.offsetWidth || 300));
    const flyH = flyout.offsetHeight || 72;
    const left = Math.max(12, Math.min(winRect.width - flyW - 12, btnRect.left - winRect.left - 8));
    const spaceBelow = winRect.bottom - btnRect.bottom;
    const spaceAbove = btnRect.top - winRect.top;
    const top = spaceBelow < flyH + 14 && spaceAbove > spaceBelow
      ? Math.max(12, btnRect.top - winRect.top - flyH - 6)
      : btnRect.bottom - winRect.top + 6;
    flyout.style.left = `${Math.round(left)}px`;
    flyout.style.top = `${Math.round(top)}px`;
  }

  // 5. Render Settings Area (处理器 / 内存 / 设备[显卡、存储、网卡、PCIe] / 快照 / 高级[引导、安全、控制台、电源])
  function renderSubnavItems(subnav, items, activeId, onSelect) {
    subnav.innerHTML = items
      .map((item, idx) => {
        const id = item.key ?? String(idx);
        const selected = id === String(activeId);
        const dividerHtml = item.dividerBefore ? '<div class="subnav-divider" role="separator"></div>' : '';
        const iconHtml = item.customIcon === 'npu'
          ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;">${renderNpuIconSvg(16)}</span>`
          : item.glyph
            ? `<span class="fi ${item.fluent ? 'fi-fluent' : ''} subnav-icon">${item.glyph}</span>`
            : '';
        return `${dividerHtml}<button class="subnav-btn ${selected ? 'selected' : ''}" data-subnav-id="${id}"${item.extension ? ' disabled' : ''}>${iconHtml}<span>${getLocalizedLabel(item)}</span></button>`;
      })
      .join('');
    subnav.querySelectorAll('[data-subnav-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (!btn.disabled) onSelect(btn.getAttribute('data-subnav-id'));
      });
    });
  }

  function bindSettingsHostControls(host) {
    host.querySelectorAll('.winui-switch').forEach((sw) => {
      if (sw.dataset.boundSwitch || sw.dataset.customSwitch === 'true') return;
      sw.dataset.boundSwitch = 'true';
      sw.addEventListener('click', () => {
        if (sw.classList.contains('disabled')) return;
        sw.classList.toggle('on');
        const isOn = sw.classList.contains('on');
        if (sw.hasAttribute('aria-checked')) sw.setAttribute('aria-checked', String(isOn));
        const settingKey = sw.getAttribute('data-setting-key');
        if (settingKey && settingKey in state.advSettings) {
          state.advSettings[settingKey] = isOn;
          const curVm = getVm();
          if (curVm && !curVm._empty) {
            if (!state.advSettingsByVm[curVm.id]) {
              state.advSettingsByVm[curVm.id] = structuredClone(state.advSettings);
            } else {
              state.advSettingsByVm[curVm.id][settingKey] = isOn;
            }
          }
          if (
            settingKey === 'consoleClipboard' ||
            settingKey === 'consoleAudioOutput' ||
            settingKey === 'consoleAudioInput'
          ) {
            const syncedAdv = structuredClone(state.advSettings);
            if (curVm && !curVm._empty) {
              emitConsoleSync(curVm.id, syncedAdv);
            }
            if (serverAdapter.isLive && curVm && !curVm._empty) {
              serverAdapter
                .saveConsoleSetting(curVm.id, 'enhancedFeatures', {
                  clipboard: syncedAdv.consoleClipboard !== false,
                  audioOutput: syncedAdv.consoleAudioOutput !== false,
                  audioInput: syncedAdv.consoleAudioInput !== false
                })
                .then(() => showNotice('已保存至宿主机，将在下次连接或重连增强会话时生效'))
                .catch((err) => {
                  state.advSettings[settingKey] = !isOn;
                  if (state.advSettingsByVm[curVm.id]) {
                    state.advSettingsByVm[curVm.id][settingKey] = !isOn;
                  }
                  emitConsoleSync(curVm.id, state.advSettings);
                  renderActiveWorkspace();
                  showNotice(err?.message || '保存设置失败', 'error');
                });
            } else {
              showNotice('已应用，将在下次连接或重连增强会话时生效');
            }
          } else if (serverAdapter.isLive && curVm && !curVm._empty) {
            let req = null;
            if (settingKey === 'hibernation' || settingKey === 'turnOffOnRestart' || settingKey === 'batteryPassthrough') {
              req = serverAdapter.savePowerSetting(curVm.id, settingKey, isOn);
            } else if (settingKey === 'consoleSupport' || settingKey === 'lockOnDisconnect') {
              req = serverAdapter.saveConsoleSetting(curVm.id, settingKey, isOn);
            } else if (settingKey === 'numLock') {
              req = serverAdapter.saveCompatSetting(curVm.id, settingKey, isOn);
            }
            if (req) {
              req
                .then(() => showNotice('已保存至宿主机'))
                .catch((err) => {
                  state.advSettings[settingKey] = !isOn;
                  renderActiveWorkspace();
                  showNotice(err?.message || '保存设置失败', 'error');
                });
            } else {
              showNotice('已应用');
            }
          } else {
            showNotice('已应用');
          }
        }
        const procFieldId = sw.getAttribute('data-proc-field-id');
        if (procFieldId) {
          const procField = getProcessorField(procFieldId);
          if (procField) procField.value = isOn;
        }
        const lbl = sw.querySelector('.switch-state-label');
        if (lbl) {
          const onTxt = sw.getAttribute('data-on-text') || '启用';
          const offTxt = sw.getAttribute('data-off-text') || '关闭';
          lbl.textContent = isOn ? onTxt : offTxt;
        }
      });
    });

    bindInlinePathActions(host);

    host.querySelectorAll('[data-info-desc]').forEach((btn) => {
      if (btn.dataset.infoBound) return;
      btn.dataset.infoBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        openSettingInfoFlyout(btn, btn.getAttribute('data-info-desc') || '');
      });
    });
  }

  function runLazyHostRender(host, token, cachedMod, loader, renderFn, bindAfter = false) {
    if (cachedMod) {
      renderFn(cachedMod);
      if (bindAfter) bindSettingsHostControls(host);
      return;
    }
    host.innerHTML = '';
    loader().then((mod) => {
      if (token !== settingsRenderToken) return;
      renderFn(mod);
      if (bindAfter) bindSettingsHostControls(host);
    });
  }

  function renderExtensionDevice(host, tool, renderToken, initialList = null) {
    const vm = getVm();
    const vmId = vm.id;
    const demo = serverAdapter.state.mode === 'demo';
    const origin = serverAdapter.client.baseUrl;
    const current = () => settingsRenderToken === renderToken && getVm()?.id === vmId && state.showExtensionEntries
      && state.navTarget === 'vm' && (demo ? serverAdapter.state.mode === 'demo' : serverAdapter.isLive && serverAdapter.client.baseUrl === origin)
      && (tool === 'display'
        ? state.activeTabKey === 'advanced' && state.advancedSubKey === 'console' && state.consoleSubTab === 'external'
        : state.activeTabKey === 'devices' && state.deviceSubKey === tool);
    const tr = (zh, en) => state.uiLang === 'en' ? en : zh;
    const grid = document.createElement('div');
    grid.className = 'dev-stack';
    grid.style.gap = tool === 'usb' ? '10px' : '12px';
    host.replaceChildren(grid);

    function addRow(label, value) {
      const card = document.createElement('div');
      card.className = 'isa-card uniform-1row';
      const row = document.createElement('div');
      row.className = 'isa-card-row';
      const name = document.createElement('span');
      name.className = 'setting-label-title';
      name.textContent = label;
      if (typeof value === 'string') {
        const text = document.createElement('span');
        text.className = 'app-settings-about-kv-val';
        text.textContent = value;
        value = text;
      }
      row.append(name, value);
      card.append(row);
      grid.append(card);
    }
    const status = value => addRow(tr('状态', 'Status'), value);
    function appendInlineBanner(severity, text) {
      const banner = document.createElement('div');
      banner.className = `winui-floating-banner is-inline is-${severity} span-2`;
      banner.setAttribute('role', 'status');
      const glyph = severity === 'warning' ? '&#xF13C;' : severity === 'error' ? '&#xE711;' : '&#xE946;';
      banner.innerHTML = `<span class="winui-floating-banner-badge is-${severity}"><span class="fi">${glyph}</span></span><span>${escapeHtmlText(text)}</span>`;
      grid.append(banner);
    }
    function renderDisplay(list, transportList = null, warnings = []) {
      const modes = list?.items
        ? list.items.map(item => {
            const match = /^(\d+)x(\d+)@(\d+)$/.exec(item.label);
            if (!match) throw new Error(tr('无效显示模式', 'Invalid display mode'));
            return { ...item, size: match[1] + ' × ' + match[2], hz: Number(match[3]) };
          })
        : [];
      const active = modes.find(m => m.active);
      const transportItems = Array.isArray(transportList?.items) ? transportList.items : [];
      const activeTransport = transportItems.find(m => m.active);
      if (!active && !activeTransport) {
        appendInlineBanner('info', tr('当前暂时无法读取极致会话显示设置', 'Extreme session display settings are temporarily unavailable.'));
        return;
      }
      for (const msg of warnings) {
        if (msg) appendInlineBanner('warning', msg);
      }
      function selector(label, values, selected, disabled, choose) {
        const element = document.createElement('select');
        element.className = 'isa-select';
        element.setAttribute('aria-label', label);
        for (const [val, text] of values) element.add(new Option(text, val));
        if (selected != null) element.value = selected;
        element.disabled = disabled;
        if (!disabled && choose) element.onchange = () => choose(element.value);
        addRow(label, element);
      }
      if (active) {
        const available = modes.filter(m => m.size === active.size);
        selector(
          tr('刷新率', 'Refresh rate'),
          available.map(m => [m.id, `${m.hz} Hz`]),
          active.id,
          !list.canChange,
          (id) => load('apply', { id })
        );
      } else {
        selector(tr('刷新率', 'Refresh rate'), [['', '--']], '', true, null);
      }
      if (activeTransport) {
        const formatTransport = (label) => {
          const lower = String(label || '').toLowerCase();
          if (lower === 'auto') return tr('自动', 'Auto');
          if (lower === 'cpu') return 'CPU';
          if (lower === 'gpu') return 'GPU';
          return label;
        };
        selector(
          tr('传输模式', 'Transport mode'),
          transportItems.map(m => [m.id, formatTransport(m.label)]),
          activeTransport.id,
          !transportList.canChange,
          (id) => load('applyTransport', { id })
        );
      } else {
        selector(tr('传输模式', 'Transport mode'), [['', '--']], '', true, null);
      }
    }
    const camera = tool === 'camera';
    function getDemoUsbItems() {
      state.demoUsbByVm ??= new Map();
      if (!state.demoUsbByVm.has(vmId)) {
        state.demoUsbByVm.set(vmId, [
          {
            id: 'usb-yubikey',
            label: 'Yubico YubiKey OTP+FIDO+CCID',
            active: true,
            availability: 'AttachedHere',
            usb: { model: 'Yubico YubiKey OTP+FIDO+CCID', deviceClass: 11, capacity: 0, letters: '', hub: 1, port: 6, hardware: '1050:0407' }
          },
          {
            id: 'usb-sandisk',
            label: 'SanDisk Extreme PRO USB 3.2',
            active: false,
            availability: 'RecoverHere',
            usb: { model: 'SanDisk Extreme PRO USB 3.2', deviceClass: 8, capacity: 256 * 1073741824, letters: 'EF', hub: 2, port: 4, hardware: '0781:5588' }
          },
          {
            id: 'usb-logi',
            label: 'Logitech G Pro Wireless Receiver',
            active: false,
            availability: 'Available',
            usb: { model: 'Logitech G Pro Wireless Receiver', deviceClass: 3, capacity: 0, letters: '', hub: 1, port: 2, hardware: '046D:C547' }
          },
          {
            id: 'usb-sony',
            label: 'Sony WH-1000XM5 USB Audio',
            active: false,
            availability: 'OtherVm',
            usb: { model: 'Sony WH-1000XM5 USB Audio', deviceClass: 1, capacity: 0, letters: '', hub: 2, port: 1, hardware: '054C:0E49' }
          },
          {
            id: 'usb-t7',
            label: 'Samsung Portable SSD T7',
            active: false,
            availability: 'SystemDisk',
            usb: { model: 'Samsung Portable SSD T7', deviceClass: 8, capacity: 1024 * 1073741824, letters: 'C', hub: 3, port: 2, hardware: '04E8:61F5' }
          }
        ]);
      }
      return state.demoUsbByVm.get(vmId);
    }
    function demoList() {
      const canChange = !!vm.running && vm.deviceGrants?.includes(tool) === true;
      if (camera) {
        state.demoCameraActiveByVm ??= new Map();
        const activeId = state.demoCameraActiveByVm.get(vmId) || null;
        const items = activeId === 'file'
          ? [
              { id: 'file', label: tr('示例视频.mp4', 'demo.mp4'), active: true },
              { id: 'cam-brio', label: 'Logitech Brio 4K Stream Edition', active: false }
            ]
          : [
              { id: 'cam-brio', label: 'Logitech Brio 4K Stream Edition', active: activeId === 'cam-brio' }
            ];
        return { canChange, canSelectFile: true, items };
      }
      return { canChange, items: getDemoUsbItems().map(item => ({ ...item, usb: item.usb ? { ...item.usb } : null })) };
    }
    function usbGlyph(item) {
      const info = item?.usb;
      if (!info) return '&#xECF0;';
      if ((info.capacity || 0) > 0 || info.deviceClass === 8) return '&#xEDA2;';
      switch (info.deviceClass) {
        case 1: return '&#xE995;';
        case 2:
        case 10:
        case 0xE0: return '&#xE839;';
        case 3: return '&#xE962;';
        case 6:
        case 14: return '&#xE722;';
        case 7: return '&#xE749;';
        case 11: return '&#xE8D7;';
        default: return '&#xECF0;';
      }
    }
    function usbName(item) {
      return (item?.usb?.model && item.usb.model.length > 0) ? item.usb.model : (item?.label || '');
    }
    function usbAvailabilityKey(item) {
      if (item?.availability) return String(item.availability);
      return item?.active ? 'AttachedHere' : 'Available';
    }
    function usbPickerStatus(avail) {
      switch (avail) {
        case 'Available': return { badge: tr('可分配', 'Available'), reason: null };
        case 'OtherVm': return { badge: tr('其他虚拟机使用中', 'In use by another VM'), reason: null };
        case 'AttachedHere': return { badge: tr('使用中', 'In use'), reason: null };
        case 'RecoverHere': return { badge: tr('待归还宿主机', 'Pending return to host'), reason: null };
        default: {
          const reasons = {
            SystemDisk: tr('宿主机系统盘', 'Host system disk'),
            RunningVmDisk: tr('运行中的虚拟机正在使用此盘', 'In use by a running VM'),
            Busy: tr('宿主机正在使用', 'In use by host'),
            Hub: tr('集线器不能整组直通', 'Hubs cannot be passed through'),
            NoInterface: tr('未提供独立直通接口', 'No standalone interface available'),
            Restricted: tr('当前账户没有此设备的分配权限', 'Not authorized for this device'),
            ReadOnlyUnavailable: tr('此设备不支持只读直通', 'Read-only passthrough unavailable'),
            Unsupported: tr('当前驱动不支持此设备', 'Unsupported by driver'),
            Missing: tr('设备已断开', 'Device disconnected'),
            Recovery: tr('上次直通给其他虚拟机，尚未归还宿主机', 'Previously assigned to another VM, awaiting return to host'),
            ServiceDenied: tr('USB 服务拒绝访问', 'USB service access denied'),
            Unknown: tr('未能确认设备状态', 'Device status could not be verified')
          };
          return { badge: tr('不可直通', 'Unavailable'), reason: reasons[avail] || reasons.Unknown };
        }
      }
    }
    function usbClassLabel(info) {
      if (!info) return null;
      if ((info.capacity || 0) > 0 || info.deviceClass === 8) return tr('大容量存储', 'Mass storage');
      switch (info.deviceClass) {
        case 1: return tr('音频设备', 'Audio');
        case 2:
        case 10:
        case 0xE0: return tr('通信设备', 'Communications');
        case 3: return tr('人体学输入设备', 'HID');
        case 6: return tr('图像设备', 'Imaging');
        case 7: return tr('打印机', 'Printer');
        case 11: return tr('智能卡读卡器', 'Smart card reader');
        case 14: return tr('视频设备', 'Video');
        case 0:
        case 0xEF: return tr('复合设备', 'Composite device');
        default: return null;
      }
    }
    function buildUsbDetailsEl(item) {
      const info = item?.usb;
      if (!info) return null;
      const typeLabel = usbClassLabel(info);
      let capacityLabel = null;
      if ((info.capacity || 0) > 0) {
        const cap = Number(info.capacity);
        const trim = (n) => n.toFixed(2).replace(/\.?0+$/, '');
        const size = cap >= 1024 ** 4
          ? `${trim(cap / 1024 ** 4)} TiB`
          : cap >= 1024 ** 3
            ? `${trim(cap / 1024 ** 3)} GiB`
            : cap >= 1024 ** 2
              ? `${trim(cap / 1024 ** 2)} MiB`
              : cap >= 1024
                ? `${trim(cap / 1024)} KiB`
                : `${Math.max(1, Math.round(cap))} B`;
        const letters = info.letters ? info.letters.split('').map(c => `${c}:`).join(' / ') : '';
        capacityLabel = letters ? `${size}（${letters}）` : size;
      } else if (info.letters) {
        capacityLabel = info.letters.split('').map(c => `${c}:`).join(' / ');
      }
      const fields = [];
      const hasStorage = !!capacityLabel;
      if (typeLabel) fields.push({ title: tr('类别', 'Class'), stateText: typeLabel, wide: !hasStorage });
      if (capacityLabel) fields.push({ title: (info.capacity || 0) > 0 ? tr('容量', 'Capacity') : tr('盘符', 'Volumes'), stateText: capacityLabel, wide: !typeLabel });
      const hasPort = (info.hub || 0) > 0 && (info.port || 0) > 0;
      const hasHw = !!info.hardware;
      if (hasPort) fields.push({ title: tr('USB 端口', 'USB Port'), stateText: tr(`集线器 ${info.hub} / 端口 ${info.port}`, `Hub ${info.hub} / Port ${info.port}`), wide: !hasHw });
      if (hasHw) fields.push({ title: 'VID / PID', stateText: String(info.hardware).replace(':', ' / '), wide: !hasPort });
      if (!fields.length) return null;
      const wrap = document.createElement('div');
      wrap.className = 'dev-b-body';
      wrap.innerHTML = `<div class="dt-kv-grid is-title-first is-2col">${fields.map(renderTitleFirstKvItemHtml).join('')}</div>`;
      return wrap;
    }
    let pickingUsb = false;
    function renderUsb(list) {
      const switchPage = picking => { pickingUsb = picking; load(); };
      if (!pickingUsb) {
        setPageTabsTrailingAction('', null);
        const activeItems = list.items.filter(item => item.active);
        const pendingReturnItems = list.items.filter(item => !item.active && usbAvailabilityKey(item) === 'RecoverHere');
        const add = document.createElement('button');
        add.type = 'button';
        add.className = 'dev-add-card-row';
        add.classList.toggle('is-empty', activeItems.length === 0 && pendingReturnItems.length === 0);
        add.innerHTML = '<div class="dev-add-card-left"><div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div><div><div class="dev-add-card-title"></div></div></div>';
        add.querySelector('.dev-add-card-title').textContent = tr('添加 USB 设备', 'Add USB device');
        add.disabled = !list.canChange;
        add.onclick = () => switchPage(true);
        grid.append(add);

        const appendMainCard = (item, isPendingReturn) => {
          const card = document.createElement('div');
          card.className = 'dev-b-card';
          const head = document.createElement('div');
          head.className = 'dev-b-head';
          const detailsEl = buildUsbDetailsEl(item);
          if (!detailsEl) head.classList.add('is-static');
          const iconBox = document.createElement('div');
          iconBox.className = 'tc-head-icon-box';
          iconBox.style.cssText = 'width:38px;height:38px;font-size:17px;';
          iconBox.innerHTML = `<span class="fi">${usbGlyph(item)}</span>`;
          const ident = document.createElement('div');
          ident.className = 'dev-b-identity';
          const title = document.createElement('div');
          title.className = 'dev-b-title';
          title.style.fontWeight = '400';
          title.textContent = usbName(item);
          ident.append(title);
          const actions = document.createElement('div');
          actions.className = 'dev-b-actions';
          if (isPendingReturn) {
            const tag = document.createElement('span');
            tag.className = 'dev-picker-tag';
            tag.textContent = tr('待归还宿主机', 'Pending return to host');
            const recoverBtn = document.createElement('button');
            recoverBtn.type = 'button';
            recoverBtn.className = 'winui-btn';
            recoverBtn.textContent = tr('归还宿主机', 'Return to host');
            recoverBtn.title = tr('结束此设备上次的直通连接，并归还宿主机', 'Close this device’s previous connection and return it to the host');
            recoverBtn.disabled = !list.canChange;
            recoverBtn.onclick = (e) => { e.stopPropagation(); load('recover', item); };
            actions.append(tag, recoverBtn);
          } else {
            const release = document.createElement('button');
            release.type = 'button';
            release.className = 'round-icon-btn';
            release.title = list.canChange ? tr('断开并归还宿主机', 'Return to host') : tr('当前不可操作', 'Unavailable');
            release.setAttribute('aria-label', `${tr('归还', 'Return')} ${usbName(item)}`);
            release.disabled = !list.canChange;
            release.innerHTML = '<span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span>';
            release.onclick = (e) => { e.stopPropagation(); load('return', item); };
            actions.append(release);
          }
          let expanded = false;
          if (detailsEl) {
            const chevron = document.createElement('button');
            chevron.type = 'button';
            chevron.className = 'round-icon-btn';
            chevron.style.cssText = 'width:28px;height:28px;';
            chevron.title = tr('展开详情', 'Expand details');
            chevron.innerHTML = '<span class="fi" style="font-size:12px;">&#xE70D;</span>';
            const toggleExpand = () => {
              expanded = !expanded;
              card.classList.toggle('is-expanded', expanded);
              if (expanded) {
                card.append(detailsEl);
                requestAnimationFrame(layoutDynamicGrids);
              } else {
                detailsEl.remove();
              }
              chevron.title = expanded ? tr('收起详情', 'Collapse details') : tr('展开详情', 'Expand details');
              chevron.innerHTML = `<span class="fi" style="font-size:12px;">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>`;
            };
            chevron.onclick = (e) => { e.stopPropagation(); toggleExpand(); };
            head.onclick = () => toggleExpand();
            actions.append(chevron);
          }
          head.append(iconBox, ident, actions);
          card.append(head);
          grid.append(card);
        };

        for (const item of activeItems) appendMainCard(item, false);
        for (const item of pendingReturnItems) appendMainCard(item, true);
        bindSettingsHostControls(host);
        return;
      }

      const selected = new Set();
      setPageTabsTrailingAction(
        `<button class="winui-btn" id="usbAddBackBtn" type="button">${tr('返回', 'Back')}</button><button class="winui-btn accent" id="usbAddConfirmBtn" type="button" disabled>${tr('添加', 'Add')}</button>`,
        null
      );
      const backBtn = document.getElementById('usbAddBackBtn');
      const confirmBtn = document.getElementById('usbAddConfirmBtn');
      if (backBtn) backBtn.onclick = () => switchPage(false);
      if (confirmBtn) confirmBtn.onclick = () => {
        if (!selected.size) return;
        pickingUsb = false;
        load('assign', [...selected]);
      };

      const orderOf = (avail) => ({ Available: 0, OtherVm: 1, RecoverHere: 2, AttachedHere: 3 }[avail] ?? 4);
      const sorted = [...list.items].sort((a, b) => {
        const d = orderOf(usbAvailabilityKey(a)) - orderOf(usbAvailabilityKey(b));
        return d !== 0 ? d : usbName(a).localeCompare(usbName(b));
      });
      if (!sorted.length) {
        const emptyEl = document.createElement('div');
        emptyEl.style.cssText = 'font-size:13px;color:var(--TextFillColorSecondaryBrush);padding:6px 2px;';
        emptyEl.textContent = tr('没有可添加的 USB 设备', 'No USB devices available to add');
        grid.append(emptyEl);
        return;
      }

      for (const item of sorted) {
        const avail = usbAvailabilityKey(item);
        const selectable = !!list.canChange && (avail === 'Available' || avail === 'OtherVm');
        const recoverable = !!list.canChange && avail === 'RecoverHere';
        const statusInfo = usbPickerStatus(avail);
        const card = document.createElement('div');
        card.className = `dev-b-card ${selectable || recoverable ? '' : 'is-disabled'}`;
        const head = document.createElement('div');
        head.className = `dev-b-head${selectable ? '' : ' is-static'}`;

        const leftWrap = document.createElement('div');
        leftWrap.style.cssText = 'display:flex;align-items:center;gap:12px;flex-shrink:0;';
        const checkbox = document.createElement('span');
        checkbox.className = 'dev-checkbox';
        if (!selectable) checkbox.style.opacity = '0.35';
        const iconBox = document.createElement('div');
        iconBox.className = 'tc-head-icon-box';
        iconBox.style.cssText = 'width:38px;height:38px;font-size:17px;';
        iconBox.innerHTML = `<span class="fi">${usbGlyph(item)}</span>`;
        leftWrap.append(checkbox, iconBox);

        const ident = document.createElement('div');
        ident.className = 'dev-b-identity';
        const title = document.createElement('div');
        title.className = 'dev-b-title';
        title.style.fontWeight = '400';
        title.textContent = usbName(item);
        ident.append(title);

        const actions = document.createElement('div');
        actions.className = 'dev-b-actions';
        if (statusInfo.reason) {
          const tagWrap = document.createElement('span');
          tagWrap.className = 'dev-picker-tag-wrap';
          tagWrap.onclick = (e) => e.stopPropagation();
          const tag = document.createElement('span');
          tag.className = 'dev-picker-tag';
          tag.textContent = statusInfo.badge;
          const infoBtn = document.createElement('button');
          infoBtn.type = 'button';
          infoBtn.className = 'setting-info-btn';
          infoBtn.style.cssText = 'width:18px;height:18px;padding:0;';
          infoBtn.dataset.infoDesc = statusInfo.reason;
          infoBtn.title = statusInfo.reason;
          infoBtn.setAttribute('aria-label', statusInfo.reason);
          infoBtn.innerHTML = '<span class="fi" style="font-size:14px;">&#xE946;</span>';
          infoBtn.onclick = (e) => e.stopPropagation();
          tagWrap.append(tag, infoBtn);
          actions.append(tagWrap);
        } else {
          const tag = document.createElement('span');
          tag.className = 'dev-picker-tag';
          tag.textContent = statusInfo.badge;
          actions.append(tag);
        }
        if (recoverable) {
          const recoverBtn = document.createElement('button');
          recoverBtn.type = 'button';
          recoverBtn.className = 'winui-btn';
          recoverBtn.textContent = tr('归还宿主机', 'Return to host');
          recoverBtn.title = tr('结束此设备上次的直通连接，并归还宿主机', 'Close this device’s previous connection and return it to the host');
          recoverBtn.onclick = (e) => { e.stopPropagation(); load('recover', item); };
          actions.append(recoverBtn);
        }
        const detailsEl = buildUsbDetailsEl(item);
        let expanded = false;
        if (detailsEl) {
          const chevron = document.createElement('button');
          chevron.type = 'button';
          chevron.className = 'round-icon-btn';
          chevron.style.cssText = 'width:28px;height:28px;';
          chevron.title = tr('展开详情', 'Expand details');
          chevron.innerHTML = '<span class="fi" style="font-size:12px;">&#xE70D;</span>';
          chevron.onclick = (e) => {
            e.stopPropagation();
            expanded = !expanded;
            card.classList.toggle('is-expanded', expanded);
            if (expanded) {
              card.append(detailsEl);
              requestAnimationFrame(layoutDynamicGrids);
            } else {
              detailsEl.remove();
            }
            chevron.title = expanded ? tr('收起详情', 'Collapse details') : tr('展开详情', 'Expand details');
            chevron.innerHTML = `<span class="fi" style="font-size:12px;">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>`;
          };
          actions.append(chevron);
        }

        head.append(leftWrap, ident, actions);
        card.append(head);

        if (selectable) {
          head.onclick = () => {
            const isSel = !selected.has(item);
            if (isSel) selected.add(item); else selected.delete(item);
            card.classList.toggle('is-selected', isSel);
            leftWrap.classList.toggle('is-selected', isSel);
            checkbox.innerHTML = isSel ? '<span class="fi">&#xE73E;</span>' : '';
            if (confirmBtn) confirmBtn.disabled = selected.size === 0;
          };
        }
        grid.append(card);
      }
      bindSettingsHostControls(host);
    }
    function renderDevices(list) {
      if (!camera) { renderUsb(list); return; }
      if (list.canSelectFile && !list.items.some(item => item.active)) {
        const controls = document.createElement('div');
        controls.style.cssText = 'display:inline-flex;align-items:center;gap:8px;flex-wrap:wrap;';
        if (demo) {
          const choose = document.createElement('button');
          choose.type = 'button';
          choose.className = 'winui-btn';
          choose.textContent = tr('选择文件并播放…', 'Choose file and play...');
          choose.disabled = !list.canChange;
          choose.onclick = () => load('startFile', { id: 'file' });
          controls.append(choose);
        } else {
          const fileInput = document.createElement('input');
          fileInput.type = 'file';
          fileInput.accept = '.mp4,.mkv,.mov,.avi,.webm,.m4v';
          fileInput.hidden = true;
          fileInput.onchange = () => {
            const file = fileInput.files?.[0];
            fileInput.value = '';
            if (file) void load('startFile', { file });
          };
          const uploadBtn = document.createElement('button');
          uploadBtn.type = 'button';
          uploadBtn.className = 'winui-btn';
          uploadBtn.textContent = tr('上传本地视频…', 'Upload video...');
          uploadBtn.disabled = !list.canChange;
          uploadBtn.onclick = () => fileInput.click();
          const hostBtn = document.createElement('button');
          hostBtn.type = 'button';
          hostBtn.className = 'winui-btn';
          hostBtn.textContent = tr('宿主机文件…', 'Host file...');
          hostBtn.disabled = !list.canChange;
          hostBtn.onclick = async () => {
            const picked = await openHostFsPicker({
              client: serverAdapter.client,
              title: tr('选择宿主机视频文件', 'Select host video file'),
              mode: 'file',
              ext: '.mp4,.mkv,.mov,.avi,.webm,.m4v'
            });
            if (picked) void load('startFile', { hostPath: picked });
          };
          controls.append(fileInput, uploadBtn, hostBtn);
        }
        addRow(tr('视频文件', 'Video file'), controls);
      }
      if (!list.items.length && !list.canSelectFile) status(tr('此虚拟机没有可用视频源', 'No video sources available'));
      for (const item of list.items) {
        const action = item.active ? 'stop' : 'start';
        const controls = document.createElement('div');
        controls.style.cssText = 'display:inline-flex;align-items:center;gap:12px;flex-shrink:0;';
        if (item.active) {
          const looping = document.createElement('span');
          looping.style.cssText = 'font-size:13px;color:var(--TextFillColorSecondaryBrush);';
          looping.textContent = tr('循环视频源已启动', 'Looping video source started');
          controls.append(looping);
        }
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'winui-btn';
        btn.textContent = item.active ? tr('停止', 'Stop') : tr('开始', 'Start');
        btn.setAttribute('aria-label', `${btn.textContent} ${item.label}`);
        btn.disabled = !list.canChange;
        btn.onclick = () => load(action, item);
        controls.append(btn);
        addRow(item.label, controls);
      }
    }
    let busy = false;
    async function load(action, item) {
      if (busy || !current()) return;
      busy = true;
      grid.replaceChildren();
      status(tr('正在读取…', 'Loading…'));
      try {
        if (tool === 'display') {
          if (!vm?.running) {
            grid.replaceChildren();
            appendInlineBanner('info', tr('虚拟机运行时可调整极致会话显示与传输设置', 'Extreme session display and transfer settings are available while the virtual machine is running.'));
            return;
          }
          let list = null;
          let transportList = null;
          const warnings = [];
          try {
            list = action === 'apply'
              ? await serverAdapter.client.changeConsoleDevice(vmId, tool, 'apply', item.id)
              : await serverAdapter.client.consoleDevices(vmId, tool);
          } catch (error) {
            if (action === 'apply' && current()) {
              warnings.push(tr('虚拟机未应用所选显示模式', 'The VM did not apply the selected display mode'));
              list = await serverAdapter.client.consoleDevices(vmId, tool).catch(() => null);
            }
          }
          try {
            transportList = action === 'applyTransport'
              ? await serverAdapter.client.changeConsoleDevice(vmId, 'transport', 'apply', item.id)
              : await serverAdapter.client.consoleDevices(vmId, 'transport');
          } catch (error) {
            if (action === 'applyTransport' && current()) {
              warnings.push(tr('虚拟机未应用所选传输模式', 'The VM did not apply the selected transport mode'));
              transportList = await serverAdapter.client.consoleDevices(vmId, 'transport').catch(() => null);
            }
          }
          if (!current()) return;
          grid.replaceChildren();
          renderDisplay(list, transportList, warnings);
        } else {
          let list;
          let deviceError;
          if (tool === 'usb' && action) {
            try {
              for (const device of (action === 'assign' ? item : [item])) {
                if (!current()) return;
                if (demo) {
                  const demoItems = getDemoUsbItems();
                  const target = demoItems.find(d => d.id === device.id);
                  if (target) {
                    if (action === 'assign') {
                      target.active = true;
                      target.availability = 'AttachedHere';
                    } else if (action === 'return' || action === 'recover') {
                      target.active = false;
                      target.availability = 'Available';
                    }
                  }
                } else await serverAdapter.client.changeConsoleDevice(vmId, tool, action, device.id);
              }
            } catch (error) { deviceError = error; }
            if (!current()) return;
            list = demo ? demoList() : await serverAdapter.client.consoleDevices(vmId, tool);
          } else if (demo) {
            if (camera && action) {
              state.demoCameraActiveByVm ??= new Map();
              if (action === 'startFile') state.demoCameraActiveByVm.set(vmId, 'file');
              else if (action === 'start') state.demoCameraActiveByVm.set(vmId, item.id);
              else if (action === 'stop') state.demoCameraActiveByVm.set(vmId, null);
            }
            list = demoList();
          } else if (camera && action === 'startFile') {
            list = item?.file
              ? await serverAdapter.uploadCameraFile(vmId, item.file)
              : await serverAdapter.startCameraHostPath(vmId, item?.hostPath || item?.id || '');
          } else {
            list = action ? await serverAdapter.client.changeConsoleDevice(vmId, tool, action, item.id)
              : await serverAdapter.client.consoleDevices(vmId, tool);
          }
          if (!current()) return;
          grid.replaceChildren();
          renderDevices(list);
          if (deviceError) showNotice(deviceError.message || tr('USB 操作失败', 'USB operation failed'), 'error');
        }
      } catch (error) {
        if (!current()) return;
        grid.replaceChildren();
        if (tool === 'display') {
          const reason = error?.message || tr('当前暂时无法读取极致会话显示设置', 'Extreme session display settings are temporarily unavailable.');
          appendInlineBanner('info', reason);
        } else {
          const reason = error.message || tr('暂时无法读取设备状态', 'Device status unavailable');
          showNotice(reason, 'error');
          appendInlineBanner('error', reason);
        }
      } finally { busy = false; }
    }
    if (initialList) renderDevices(initialList);
    else load();
  }

  function checkDeviceNavigation(subnav, host, vm, renderToken, item) {
    const button = subnav.querySelector(`[data-subnav-id="${item.key}"]`);
    const demo = serverAdapter.state.mode === 'demo';
    const origin = serverAdapter.client.baseUrl;
    const current = () => renderToken === settingsRenderToken && button.isConnected && state.navTarget === 'vm'
      && state.activeTabKey === 'devices' && state.showExtensionEntries && getVm()?.id === vm.id
      && (demo ? serverAdapter.state.mode === 'demo' : serverAdapter.isLive && serverAdapter.client.baseUrl === origin);
    let opened = false;
    async function check() {
      if (!current()) return;
      let list;
      if (demo || vm?.running) {
        try {
          list = demo ? { canChange: vm.deviceGrants?.includes(item.key) === true } : await serverAdapter.client.consoleDevices(vm.id, item.key, AbortSignal.timeout(5000));
        } catch { /* An unconfirmed grant leaves the entry disabled. */ }
      }
      if (!current()) return;
      button.disabled = demo ? list?.canChange !== true : !list;
      if (state.deviceSubKey === item.key) {
        if (button.disabled) {
          state.deviceSubKey = 'pcie';
          renderSettingsArea();
          return;
        }
        if (!opened) {
          opened = true;
          renderExtensionDevice(host, item.key, renderToken, demo ? null : list);
        }
      }
      if (!demo && vm?.running) window.setTimeout(check, 10000);
    }
    check();
  }

  function renderSettingsArea() {
    const settingsArea = document.getElementById('vmSettingsArea');
    const subnav = document.getElementById('vmSettingsSubnav');
    const host = document.getElementById('vmSettingsHost');
    if (!settingsArea || !subnav || !host) return;
    const renderToken = ++settingsRenderToken;
    setPageTabsTrailingAction('', null);

    const key = state.activeTabKey;
    const hasSubnav = key === 'processor' || key === 'memory' || key === 'devices' || key === 'advanced';
    settingsArea.classList.toggle('no-subnav', !hasSubnav);
    settingsArea.classList.toggle('is-checkpoints-mode', key === 'checkpoints');
    subnav.hidden = !hasSubnav;

    const viewRenderers = {
      gpu: (h, t) => renderGpuTab(h, t, 'gpu'),
      storage: renderStorageTab,
      network: renderNetworkTab,
      serial: renderSerialTab,
      vtpm: renderVtpmTab,
      pcie: renderPcieTab,
      npu: (h, t) => renderGpuTab(h, t, 'npu'),
      power: renderPowerTab,
      security: renderSecurityTab,
      boot: renderBootTab,
      console: renderConsoleTab,
      compat: renderCompatTab
    };

    if (key === 'processor') {
      renderSubnavItems(subnav, PROCESSOR_SECTIONS, state.processorSectionIdx, (id) => {
        state.processorSectionIdx = Number(id);
        host.scrollTop = 0;
        renderSettingsArea();
      });
      if (computeMod?.isComputeSectionDirty(state, getVm())) {
        const compBtn = subnav.querySelector('[data-subnav-id="0"]');
        if (compBtn && !compBtn.querySelector('.subnav-dirty-dot')) {
          const dot = document.createElement('span');
          dot.className = 'subnav-dirty-dot';
          compBtn.appendChild(dot);
        }
      }
      renderProcessorSection(host, PROCESSOR_SECTIONS[state.processorSectionIdx], renderToken);
    } else if (key === 'memory') {
      renderSubnavItems(subnav, MEMORY_SECTIONS, state.memorySectionIdx, (id) => {
        state.memorySectionIdx = Number(id);
        host.scrollTop = 0;
        renderSettingsArea();
      });
      renderMemorySection(host, MEMORY_SECTIONS[state.memorySectionIdx]);
    } else if (key === 'checkpoints') {
      renderCheckpointsTab(host, renderToken);
    } else if (key === 'devices' || key === 'advanced') {
      const showDevices = state.showExtensionEntries && (serverAdapter.state.mode === 'demo' || serverAdapter.isLive);
      const items = MERGED_SUBNAV_GROUPS[key].filter(item => !item.extension || showDevices);
      const subProp = key === 'devices' ? 'deviceSubKey' : 'advancedSubKey';
      const activeSubKey = items.some((it) => it.key === state[subProp]) ? state[subProp] : items[0]?.key;
      state[subProp] = activeSubKey;
      renderSubnavItems(subnav, items, activeSubKey, (id) => {
        state[subProp] = id;
        host.scrollTop = 0;
        renderActiveWorkspace();
      });
      const renderFn = viewRenderers[activeSubKey];
      if (renderFn) renderFn(host, renderToken);
      else host.replaceChildren();
      const vm = getVm();
      if (vm && !vm._empty) {
        for (const item of items.filter(item => item.extension))
          checkDeviceNavigation(subnav, host, vm, renderToken, item);
      }
    }

    bindSettingsHostControls(host);
  }

  // Tab 1: 处理器 (VmProcessorSettingsView.cs + VmCpuAffinitySettingsView.cs)
  function renderProcessorSection(host, sec, renderToken = settingsRenderToken) {
    if (sec === PROCESSOR_SECTIONS[0]) {
      const vm = getVm();
      runLazyHostRender(
        host,
        renderToken,
        computeMod,
        loadComputeMod,
        (mod) => {
          mod.renderComputeSection(host, {
            state,
            vm,
            processorFields: sec.fields,
            onApplied: (saved, targetVm, changedKeys) => {
              if (serverAdapter.isLive && vm && !vm._empty) {
                const dirtyProps = Array.isArray(changedKeys) && changedKeys.length > 0
                  ? changedKeys
                  : ['Count', 'Reservation', 'Limit', 'RelativeWeight'];
                return serverAdapter
                  .saveProcessorSettings(vm.id, saved, dirtyProps)
                  .then(() => showNotice('处理器配置已保存至宿主机'))
                  .catch((err) => showNotice(err?.message || '保存处理器配置失败', 'error'));
              }
              vm.configText = formatVmSummaryConfigText(vm);
              renderVmList();
              renderDashboardSummary();
            },
            showNotice,
            onLayoutNeeded: layoutDynamicGrids,
            setPageTabsTrailingAction
          });
        },
        true
      );
      return;
    }

    // Section 2: 核心绑定 (VmCpuAffinitySettingsView.cs lines 16-295)
    if (sec.kind === 'affinity') {
      const curVm = getVm();
      if (!state.savedAffinityMask) state.savedAffinityMask = new Set(state.affinityMask);
      const liveAffProcs = serverAdapter.isLive ? serverAdapter.state.liveHostSnapshot?.affinityProcs : null;
      const totalCores =
        Array.isArray(liveAffProcs) && liveAffProcs.length > 0
          ? liveAffProcs.length
          : Math.max(1, state.hostLogicalCores || 12);
      const splitIdx = Math.ceil(totalCores / 2);
      const isAffinityDirty = () => {
        if (state.affinityMask.size !== state.savedAffinityMask.size) return true;
        for (const id of state.affinityMask) {
          if (!state.savedAffinityMask.has(id)) return true;
        }
        return false;
      };
      const formatAffinityStatus = () => {
        const count = state.affinityMask.size;
        return count === 0 ? '自由调度' : `已绑定 ${count} / ${totalCores}`;
      };

      const coreMeta =
        Array.isArray(liveAffProcs) && liveAffProcs.length > 0
          ? liveAffProcs.map((p, idx) => ({
              index: Number.isFinite(p.index) ? p.index : idx,
              type: String(p.coreType || '').toLowerCase() === 'efficient' ? 'eff' : 'perf'
            }))
          : Array.from({ length: totalCores }, (_, i) => ({
              index: i,
              type: totalCores >= 8 ? (i < splitIdx ? 'perf' : 'eff') : 'perf'
            }));
      const perfIndices = coreMeta.filter((c) => c.type === 'perf').map((c) => c.index);
      const effIndices = coreMeta.filter((c) => c.type === 'eff').map((c) => c.index);
      const hasHybridCores = perfIndices.length > 0 && effIndices.length > 0;

      const PERF_BOLT_SVG = `<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" stroke="rgba(0,0,0,0.35)" stroke-width="1" stroke-linejoin="round" aria-hidden="true"><path d="M9.5 1.5L3.8 8.8h3.7L6.5 14.5l5.7-7.3H8.5l1-5.7z"/></svg>`;
      const EFF_LEAF_SVG = `<svg viewBox="0 0 24 24" width="13" height="13" fill="currentColor" stroke="rgba(0,0,0,0.35)" stroke-width="1" stroke-linejoin="round" aria-hidden="true"><path d="M17 8C8 10 5.9 16.17 3.82 21.34l1.89.66.95-2.3c.48.17.98.3 1.34.3C19 20 22 3 22 3c-1 2-8 2.25-13 3.25S2 11.5 2 13.5s1.75 3.75 1.75 3.75C7 8 17 8 17 8z"/></svg>`;

      const tiles = coreMeta.map(({ index: i, type }) => {
        const checked = state.affinityMask.has(i);
        const badgeIcon = type === 'perf' ? PERF_BOLT_SVG : type === 'eff' ? EFF_LEAF_SVG : '';
        const badgeClass = type === 'perf' ? 'perf' : type === 'eff' ? 'eff' : '';
        const tileTip = type === 'perf' ? `性能核 (P-Core) ${i}` : type === 'eff' ? `能效核 (E-Core) ${i}` : `逻辑核心 ${i}`;
        return `
          <div class="cpu-affinity-tile ${checked ? 'selected' : ''}" data-core-idx="${i}" title="${tileTip}">
            ${badgeIcon ? `<span class="cpu-affinity-badge ${badgeClass}">${badgeIcon}</span>` : ''}
            <span class="cpu-affinity-num">${i}</span>
          </div>
        `;
      });
      const hybridQuickHtml = hasHybridCores
        ? `
          <button class="cpu-affinity-quick-btn" data-affinity-quick="perf" type="button">仅 P 核</button>
          <button class="cpu-affinity-quick-btn" data-affinity-quick="eff" type="button">仅 E 核</button>
        `
        : '';
      const dirty = isAffinityDirty();
      host.innerHTML = `
        <div class="cpu-affinity-view">
          <div class="cpu-affinity-heading">
            <div class="cpu-affinity-status-group">
              <span class="cpu-affinity-model" id="affinityStatusText">${formatAffinityStatus()}</span>
              <button class="setting-info-btn" data-info-desc="${sec.desc}" title="${sec.desc}">
                <span class="fi" style="font-size:15px;">&#xE946;</span>
              </button>
            </div>
            <div class="cpu-affinity-quick-group">
              <button class="cpu-affinity-quick-btn" data-affinity-quick="all" type="button">全选</button>
              <button class="cpu-affinity-quick-btn" data-affinity-quick="clear" type="button">清空</button>
              ${hybridQuickHtml}
            </div>
          </div>
          <div class="cpu-affinity-grid" id="affinityGrid">${tiles.join('')}</div>
        </div>
      `;
      setPageTabsTrailingAction(
        `<button class="winui-btn" id="affinityRevertBtn" ${dirty ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="affinityApplyBtn" ${dirty ? '' : 'disabled'} type="button">应用</button>`,
        null
      );

      const syncAffinityDom = () => {
        host.querySelectorAll('[data-core-idx]').forEach((el) => {
          const idx = Number(el.getAttribute('data-core-idx'));
          el.classList.toggle('selected', state.affinityMask.has(idx));
        });
        const isPerfOnly =
          perfIndices.length > 0 &&
          state.affinityMask.size === perfIndices.length &&
          perfIndices.every((i) => state.affinityMask.has(i));
        const isEffOnly =
          effIndices.length > 0 &&
          state.affinityMask.size === effIndices.length &&
          effIndices.every((i) => state.affinityMask.has(i));
        host.querySelector('[data-affinity-quick="perf"]')?.classList.toggle('active', isPerfOnly);
        host.querySelector('[data-affinity-quick="eff"]')?.classList.toggle('active', isEffOnly);
        const statusEl = host.querySelector('#affinityStatusText');
        if (statusEl) statusEl.textContent = formatAffinityStatus();
        const isDirty = isAffinityDirty();
        const revBtn = document.getElementById('affinityRevertBtn');
        const appBtn = document.getElementById('affinityApplyBtn');
        if (revBtn) revBtn.disabled = !isDirty;
        if (appBtn) appBtn.disabled = !isDirty;
      };

      const toggleTile = (idx) => {
        if (state.affinityMask.has(idx)) state.affinityMask.delete(idx);
        else state.affinityMask.add(idx);
        syncAffinityDom();
      };

      // WinUI 3 drag-to-toggle per entered tile (BeginSelection / MoveSelection / EndSelection)
      const gridEl = host.querySelector('#affinityGrid');
      if (gridEl) {
        let dragging = false;
        let lastToggledIdx = null;
        gridEl.addEventListener('pointerdown', (e) => {
          if (e.button !== 0) return;
          const tile = e.target.closest('[data-core-idx]');
          if (!tile) return;
          e.preventDefault();
          dragging = true;
          const idx = Number(tile.getAttribute('data-core-idx'));
          lastToggledIdx = idx;
          toggleTile(idx);
          gridEl.setPointerCapture(e.pointerId);
        });
        gridEl.addEventListener('pointermove', (e) => {
          if (!dragging) return;
          const hit = document.elementFromPoint(e.clientX, e.clientY)?.closest('[data-core-idx]');
          if (!hit || !gridEl.contains(hit)) return;
          const idx = Number(hit.getAttribute('data-core-idx'));
          if (idx !== lastToggledIdx) {
            lastToggledIdx = idx;
            toggleTile(idx);
          }
        });
        const endDrag = (e) => {
          if (!dragging) return;
          dragging = false;
          lastToggledIdx = null;
          try {
            gridEl.releasePointerCapture(e.pointerId);
          } catch {}
        };
        gridEl.addEventListener('pointerup', endDrag);
        gridEl.addEventListener('pointercancel', endDrag);
      }

      host.querySelectorAll('[data-affinity-quick]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const mode = btn.getAttribute('data-affinity-quick');
          if (mode === 'all') state.affinityMask = new Set(coreMeta.map((c) => c.index));
          else if (mode === 'clear') state.affinityMask = new Set();
          else if (mode === 'perf') state.affinityMask = new Set(perfIndices);
          else if (mode === 'eff') state.affinityMask = new Set(effIndices);
          syncAffinityDom();
        });
      });

      document.getElementById('affinityRevertBtn')?.addEventListener('click', () => {
        state.affinityMask = new Set(state.savedAffinityMask);
        syncAffinityDom();
      });
      document.getElementById('affinityApplyBtn')?.addEventListener('click', () => {
        const prevMask = new Set(state.savedAffinityMask);
        const nextArr = Array.from(state.affinityMask).sort((a, b) => a - b);
        state.savedAffinityMask = new Set(state.affinityMask);
        syncAffinityDom();
        if (serverAdapter.isLive && curVm && !curVm._empty) {
          serverAdapter
            .saveCpuAffinity(curVm.id, nextArr)
            .then(() => showNotice('核心绑定已保存至宿主机'))
            .catch((err) => {
              state.savedAffinityMask = prevMask;
              state.affinityMask = new Set(prevMask);
              syncAffinityDom();
              showNotice(err?.message || '保存核心绑定失败', 'error');
            });
          return;
        }
        showNotice(state.uiLang === 'en' ? 'Applied' : '已应用');
      });
      syncAffinityDom();
      return;
    }

    // Section 3: 指令集能力 (Candidates A / B / C / Original)
    if (sec === PROCESSOR_SECTIONS[2] && state.isaVariant !== 'original-5cards') {
      const vm = getVm();
      const hostCpuModel = serverAdapter.isLive
        ? state.hostCpuModel || 'CPU'
        : state.hostCpuModel ||
          PROCESSOR_SECTIONS.find((s) => s.kind === 'affinity')?.cpuModel ||
          'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz';
      if (!state.isaByVm[vm.id]) {
        const initObj = {
          nested: true,
          legacyOs: false,
          migrationEnabled: false,
          migrationMode: 'MinimumFeatureSet',
          cpuBrand: ''
        };
        state.isaByVm[vm.id] = {
          saved: { ...initObj },
          draft: { ...initObj }
        };
      }
      const store = state.isaByVm[vm.id];
      const d = store.draft;
      const s = store.saved;
      const dirty =
        d.nested !== s.nested ||
        d.legacyOs !== s.legacyOs ||
        d.migrationEnabled !== s.migrationEnabled ||
        d.migrationMode !== s.migrationMode ||
        d.cpuBrand !== s.cpuBrand;
      const disabled = Boolean(vm.running);
      const variant = state.isaVariant || 'grid-2x2';
      const migDesign = state.isaMigDesign || 'three-way';
      const migTerms = state.isaMigTerms || 'friendly';
      const legacyTitle = state.isaLegacyName || '老旧系统兼容';

      const termMap = {
        friendly: {
          cardTitle: '跨机迁移兼容',
          subCardTitle: '迁移兼容范围',
          minLabel: '通用模式',
          clusterLabel: '集群模式',
          offHint: '完整性能',
          minHint: '兼容任意同厂主机',
          clusterHint: '兼容集群内节点'
        },
        scene: {
          cardTitle: '跨机迁移兼容',
          subCardTitle: '可迁移目标范围',
          minLabel: '任意同厂主机',
          clusterLabel: '集群内节点',
          offHint: '仅限同款 CPU',
          minHint: '跨代同厂可迁移',
          clusterHint: '集群节点可迁移'
        },
        concise: {
          cardTitle: '迁移兼容',
          subCardTitle: '兼容指令集',
          minLabel: '最小特征集',
          clusterLabel: '集群公共集',
          offHint: '宿主机全部指令',
          minHint: '固定最小特征集',
          clusterHint: '集群公共特征集'
        }
      };
      const t = termMap[migTerms] || termMap.friendly;

      const nestedLabel = renderSettingLabelHtml(
        '嵌套虚拟化',
        '允许在虚拟机内继续运行虚拟机或容器。'
      );
      const legacyLabel = renderSettingLabelHtml(
        legacyTitle,
        '屏蔽部分新指令，兼容 Windows 7 等老旧系统。'
      );
      const migLabel = renderSettingLabelHtml(
        t.cardTitle,
        `${t.minLabel}：只保留基础指令，可在不同型号的 CPU 间迁移。\n${t.clusterLabel}：保留集群各节点共有的指令，兼顾迁移与性能。`
      );
      const migModeLabel = renderSettingLabelHtml(
        t.subCardTitle,
        `${t.minLabel}：只保留基础指令，可在不同型号的 CPU 间迁移。${t.clusterLabel}：保留集群各节点共有的指令。`
      );
      const brandLabel = renderSettingLabelHtml(
        '自定义 CPU 名称',
        '修改虚拟机内显示的处理器名称，留空使用宿主机型号。'
      );

      const renderTwoWayPill = (isSubDisabled, inlineWidth = false) => `
        <div class="isa-pill-track ${inlineWidth ? 'inline-width' : ''}">
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'MinimumFeatureSet' ? 'active' : !d.migrationEnabled && d.migrationMode === 'MinimumFeatureSet' ? 'active-neutral' : ''}" data-isa-mode="MinimumFeatureSet" ${disabled || isSubDisabled ? 'disabled' : ''}>${t.minLabel}</button>
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'CommonClusterFeatureSet' ? 'active' : !d.migrationEnabled && d.migrationMode === 'CommonClusterFeatureSet' ? 'active-neutral' : ''}" data-isa-mode="CommonClusterFeatureSet" ${disabled || isSubDisabled ? 'disabled' : ''}>${t.clusterLabel}</button>
        </div>
      `;

      const renderMergedMigrationCard = (span2 = false) => {
        if (migDesign === 'three-way') {
          return `
            <div class="isa-card ${span2 ? 'span-2' : ''} ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${migLabel}
              </div>
              <div class="isa-sub-full">
                <div class="isa-pill-track cols-3">
                  <button type="button" class="isa-pill-btn ${!d.migrationEnabled ? 'active' : ''}" data-isa-three="off" ${disabled ? 'disabled' : ''}>关闭</button>
                  <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'MinimumFeatureSet' ? 'active' : ''}" data-isa-three="MinimumFeatureSet" ${disabled ? 'disabled' : ''}>${t.minLabel}</button>
                  <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'CommonClusterFeatureSet' ? 'active' : ''}" data-isa-three="CommonClusterFeatureSet" ${disabled ? 'disabled' : ''}>${t.clusterLabel}</button>
                </div>
              </div>
            </div>
          `;
        }
        if (migDesign === 'switch-reveal') {
          return `
            <div class="isa-card ${span2 ? 'span-2' : ''} ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${migLabel}
                <div class="winui-switch ${d.migrationEnabled ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="migrationEnabled">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
              <div class="isa-sub-full">
                ${
                  d.migrationEnabled
                    ? renderTwoWayPill(false)
                    : `<div class="isa-off-banner">未开启，使用宿主完整指令集</div>`
                }
              </div>
            </div>
          `;
        }
        // 'switch-pill'
        return `
          <div class="isa-card ${span2 ? 'span-2' : ''} ${disabled ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${migLabel}
              <div class="winui-switch ${d.migrationEnabled ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="migrationEnabled">
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
            <div class="isa-sub-full ${!d.migrationEnabled ? 'is-disabled' : ''}">
              ${renderTwoWayPill(!d.migrationEnabled)}
            </div>
          </div>
        `;
      };

      const brandPlaceholder = '';

      const renderThreeWayPillHtml = (inlineWidth = false) => `
        <div class="isa-pill-track cols-3" ${inlineWidth ? 'style="width:310px;flex-shrink:0;"' : ''}>
          <button type="button" class="isa-pill-btn ${!d.migrationEnabled ? 'active' : ''}" data-isa-three="off" ${disabled ? 'disabled' : ''}>关闭</button>
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'MinimumFeatureSet' ? 'active' : ''}" data-isa-three="MinimumFeatureSet" ${disabled ? 'disabled' : ''}>${t.minLabel}</button>
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'CommonClusterFeatureSet' ? 'active' : ''}" data-isa-three="CommonClusterFeatureSet" ${disabled ? 'disabled' : ''}>${t.clusterLabel}</button>
        </div>
      `;

      const renderBoolPillHtml = (key, val) => `
        <div class="isa-pill-track">
          <button type="button" class="isa-pill-btn ${!val ? 'active' : ''}" data-isa-bool-key="${key}" data-isa-bool-val="false" ${disabled ? 'disabled' : ''}>关闭</button>
          <button type="button" class="isa-pill-btn ${val ? 'active' : ''}" data-isa-bool-key="${key}" data-isa-bool-val="true" ${disabled ? 'disabled' : ''}>开启</button>
        </div>
      `;

      let gridBodyHtml = '';
      if (variant === 'single-row-equal') {
        // 破法 2：全部单行 68px 等高（上二半宽 + 下二通栏单行）
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-1row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${nestedLabel}
                <div class="winui-switch ${d.nested ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="nested">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
            <div class="isa-card uniform-1row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${legacyLabel}
                <div class="winui-switch ${d.legacyOs ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="legacyOs">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
            <div class="isa-card uniform-1row span-2 ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${migLabel}
                ${renderThreeWayPillHtml(true)}
              </div>
            </div>
            <div class="isa-card uniform-1row span-2 ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${brandLabel}
                <input type="text" class="winui-textbox" id="isaBrandInput" style="width:310px;height:38px;flex-shrink:0;" value="${escapeHtmlText(d.cpuBrand)}" placeholder="${escapeHtmlText(brandPlaceholder)}" ${disabled ? 'disabled' : ''} />
              </div>
            </div>
          </div>
        `;
      } else if (variant === 'grid-switch-equal') {
        // 破法 3：2×2 四宫格保留开关，强制 114px 等高（标题在上，开关居右下与底栏对齐）
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${nestedLabel}
              </div>
              <div class="isa-card-row" style="min-height:38px;">
                <span style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${d.nested ? '已开启' : '已关闭'}</span>
                <div class="winui-switch ${d.nested ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="nested">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${legacyLabel}
              </div>
              <div class="isa-card-row" style="min-height:38px;">
                <span style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${d.legacyOs ? '已开启' : '已关闭'}</span>
                <div class="winui-switch ${d.legacyOs ? 'on' : ''}" data-bound-switch="true" data-isa-toggle="legacyOs">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${migLabel}
              </div>
              <div class="isa-sub-full">
                ${renderThreeWayPillHtml(false)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${brandLabel}
              </div>
              <input type="text" class="winui-textbox" id="isaBrandInput" style="width:100%;height:38px;" value="${escapeHtmlText(d.cpuBrand)}" placeholder="${escapeHtmlText(brandPlaceholder)}" ${disabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      } else {
        // 破法 1（默认 grid-pill-equal）：2×2 四宫格统一底栏（全部 114px 等高，顶排也用 [关闭 | 开启] 胶囊）
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${nestedLabel}
              </div>
              <div class="isa-sub-full">
                ${renderBoolPillHtml('nested', d.nested)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${legacyLabel}
              </div>
              <div class="isa-sub-full">
                ${renderBoolPillHtml('legacyOs', d.legacyOs)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${migLabel}
              </div>
              <div class="isa-sub-full">
                ${renderThreeWayPillHtml(false)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${disabled ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${brandLabel}
              </div>
              <input type="text" class="winui-textbox" id="isaBrandInput" style="width:100%;height:38px;" value="${escapeHtmlText(d.cpuBrand)}" placeholder="${escapeHtmlText(brandPlaceholder)}" ${disabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      }

      host.innerHTML = `
        <div class="proc-group-stack">
          ${gridBodyHtml}
        </div>
      `;
      setPageTabsTrailingAction(
        `<button class="winui-btn" id="isaRevertBtn" ${dirty && !disabled ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="isaApplyBtn" ${dirty && !disabled ? '' : 'disabled'} type="button">应用</button>`,
        null
      );

      host.querySelectorAll('[data-isa-toggle]').forEach((sw) => {
        sw.addEventListener('click', () => {
          if (disabled) return;
          const key = sw.getAttribute('data-isa-toggle');
          d[key] = !d[key];
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-bool-key]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled) return;
          const key = btn.getAttribute('data-isa-bool-key');
          d[key] = btn.getAttribute('data-isa-bool-val') === 'true';
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-three]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled) return;
          const val = btn.getAttribute('data-isa-three');
          if (val === 'off') {
            d.migrationEnabled = false;
          } else {
            d.migrationEnabled = true;
            d.migrationMode = val;
          }
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-mode]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled || !d.migrationEnabled) return;
          d.migrationMode = btn.getAttribute('data-isa-mode');
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });
      });

      const brandInp = host.querySelector('#isaBrandInput');
      brandInp?.addEventListener('input', () => {
        d.cpuBrand = brandInp.value;
        const nextDirty =
          d.nested !== s.nested ||
          d.legacyOs !== s.legacyOs ||
          d.migrationEnabled !== s.migrationEnabled ||
          d.migrationMode !== s.migrationMode ||
          d.cpuBrand !== s.cpuBrand;
        const revBtn = document.getElementById('isaRevertBtn');
        const appBtn = document.getElementById('isaApplyBtn');
        if (revBtn) revBtn.disabled = !nextDirty || disabled;
        if (appBtn) appBtn.disabled = !nextDirty || disabled;
      });

      document.getElementById('isaRevertBtn')?.addEventListener('click', () => {
        store.draft = { ...store.saved };
        renderProcessorSection(host, sec);
        bindSettingsHostControls(host);
      });

      document.getElementById('isaApplyBtn')?.addEventListener('click', () => {
        const changedProps = [];
        const vals = {};
        if (d.nested !== s.nested) {
          changedProps.push('ExposeVirtualizationExtensions');
          vals.ExposeVirtualizationExtensions = Boolean(d.nested);
        }
        if (d.legacyOs !== s.legacyOs) {
          changedProps.push('CompatibilityForOlderOperatingSystemsEnabled');
          vals.CompatibilityForOlderOperatingSystemsEnabled = Boolean(d.legacyOs);
        }
        if (d.migrationEnabled !== s.migrationEnabled) {
          changedProps.push('CompatibilityForMigrationEnabled');
          vals.CompatibilityForMigrationEnabled = Boolean(d.migrationEnabled);
        }
        if (d.migrationMode !== s.migrationMode) {
          changedProps.push('CompatibilityForMigrationMode');
          vals.CompatibilityForMigrationMode = d.migrationMode || 'MinimumFeatureSet';
        }
        if (d.cpuBrand !== s.cpuBrand) {
          changedProps.push('CpuBrandString');
          vals.CpuBrandString = d.cpuBrand || '';
        }
        if (serverAdapter.isLive && vm && !vm._empty && changedProps.length > 0) {
          serverAdapter
            .saveProcessorSettings(vm.id, vals, changedProps)
            .then(() => {
              store.saved = { ...store.draft };
              renderProcessorSection(host, sec);
              bindSettingsHostControls(host);
              showNotice('指令集配置已保存至宿主机');
            })
            .catch((err) => showNotice(err?.message || '保存指令集配置失败', 'error'));
          return;
        }
        store.saved = { ...store.draft };
        renderProcessorSection(host, sec);
        bindSettingsHostControls(host);
        showNotice('已应用');
      });
      return;
    }

    // Section 5: 处理器拓扑 — 意图驱动拓扑划分交互 vs 原始 WMI 除数输入
    if (sec.titleEnShort === 'Topology') {
      sec.fields.forEach((f) => {
        if (f.savedValue === undefined) f.savedValue = f.value;
      });
      if (!state.topologyUiMode) state.topologyUiMode = 'intent';

      const topoVm = getVm();
      const vcpu = Math.max(1, getEffectiveVmCores(topoVm));

      // Pure Planner: Convert between High-level Intent & Low-level WMI fields
      const readIntentFromFields = () => {
        const smt = getProcessorField('SmtMode')?.value || 'Inherit';
        const maxPerNuma = Math.max(1, parseInt(getProcessorField('MaxProcessorsPerNumaNode')?.value || String(vcpu), 10) || vcpu);
        const maxNumaPerSocket = Math.max(1, parseInt(getProcessorField('MaxNumaNodesPerSocket')?.value || '1', 10) || 1);
        const maxPerL3Raw = parseInt(getProcessorField('MaxProcessorCountPerL3')?.value || '0', 10) || 0;
        const maxClusterRaw = parseInt(getProcessorField('MaxClusterCountPerSocket')?.value || '0', 10) || 0;
        const l3Dist = getProcessorField('L3DistributionPolicy')?.value || 'SmallToLarge';
        const l3Ways = parseInt(getProcessorField('L3CacheWays')?.value || '0', 10) || 0;

        const numaCount = Math.max(1, Math.min(vcpu, Math.ceil(vcpu / maxPerNuma)));
        const socketCount = Math.max(1, Math.min(numaCount, Math.ceil(numaCount / maxNumaPerSocket)));
        const vpPerNode = Math.ceil(vcpu / numaCount);
        const l3PerNode = maxPerL3Raw > 0 ? Math.max(1, Math.ceil(vpPerNode / maxPerL3Raw)) : 0; // 0 = 自动

        return {
          smt,
          socketCount,
          numaCount,
          l3PerNode,
          clustersPerSocket: maxClusterRaw, // 0 = 自动, 1..8
          l3Dist,
          l3Ways,
          // Derived WMI values:
          wmiMaxPerNuma: maxPerNuma,
          wmiMaxNumaPerSocket: maxNumaPerSocket,
          wmiMaxPerL3: maxPerL3Raw,
          wmiMaxCluster: maxClusterRaw
        };
      };

      // Compute exact Hyper-V achievable discrete counts for NUMA & Sockets
      const getAchievableCounts = (total) => {
        const set = new Set();
        for (let k = 1; k <= total; k++) {
          set.add(Math.ceil(total / k));
        }
        return Array.from(set).sort((a, b) => a - b);
      };
      const validNumaSteps = getAchievableCounts(vcpu);
      const snapToSteps = (val, steps) =>
        steps.reduce((best, s) => (Math.abs(s - val) < Math.abs(best - val) ? s : best), steps[0]);

      const writeIntentToFields = (intent) => {
        const validNuma = snapToSteps(Math.max(1, Math.min(vcpu, intent.numaCount)), validNumaSteps);
        const validSocketSteps = getAchievableCounts(validNuma);
        const validSockets = snapToSteps(Math.max(1, Math.min(validNuma, intent.socketCount)), validSocketSteps);
        // Find exact MaxProcessorsPerNumaNode that yields validNuma (prefer largest/evenly balanced)
        let maxPerNuma = Math.ceil(vcpu / validNuma);
        while (maxPerNuma > 1 && Math.ceil(vcpu / maxPerNuma) !== validNuma) maxPerNuma--;
        let maxNumaPerSocket = Math.ceil(validNuma / validSockets);
        while (maxNumaPerSocket > 1 && Math.ceil(validNuma / maxNumaPerSocket) !== validSockets) maxNumaPerSocket--;
        const vpPerNode = maxPerNuma;
        const maxPerL3 = intent.l3PerNode > 0 ? Math.max(1, Math.ceil(vpPerNode / intent.l3PerNode)) : '';
        const maxCluster = intent.clustersPerSocket > 0 ? String(Math.min(8, Math.max(1, intent.clustersPerSocket))) : '';

        const setF = (id, val) => {
          const f = getProcessorField(id);
          if (f) f.value = String(val);
        };
        setF('SmtMode', intent.smt);
        setF('MaxProcessorsPerNumaNode', maxPerNuma);
        setF('MaxNumaNodesPerSocket', maxNumaPerSocket);
        setF('MaxProcessorCountPerL3', maxPerL3);
        setF('MaxClusterCountPerSocket', maxCluster);
        setF('L3DistributionPolicy', intent.l3Dist);
        setF('L3CacheWays', intent.l3Ways);
      };

      const computeL3BucketsPreview = (vpInNode, maxPerL3, policy) => {
        if (!maxPerL3 || maxPerL3 <= 0) return [`${vpInNode}`];
        const count = Math.ceil(vpInNode / maxPerL3);
        if (count <= 1) return [`${vpInNode}`];
        if (policy === 'EvenSmallToLarge' || policy === 'EvenLargeToSmall') {
          const base = Math.floor(vpInNode / count);
          const rem = vpInNode % count;
          const arr = Array.from({ length: count }, (_, i) => (i < rem ? base + 1 : base));
          return policy === 'EvenSmallToLarge' ? arr.reverse() : arr;
        }
        const full = count - 1;
        const rem = vpInNode - full * maxPerL3;
        const arr = [...Array(full).fill(maxPerL3), rem];
        return policy === 'SmallToLarge' ? arr.slice().reverse() : arr;
      };

      const cur = readIntentFromFields();
      const dynamicMemOn = Boolean(getMemoryField('DynamicMemoryEnabled')?.value);
      const maxTopoSockets = dynamicMemOn ? 1 : (cur.smt === 'MultiThread' ? Math.max(1, Math.floor(vcpu / 2)) : vcpu);
      const maxTopoNuma = dynamicMemOn ? 1 : vcpu;
      if (dynamicMemOn) {
        cur.numaCount = 1;
        cur.socketCount = 1;
      } else if (cur.socketCount > maxTopoSockets) {
        cur.socketCount = maxTopoSockets;
      }
      const vpPerNode = Math.ceil(vcpu / cur.numaCount);
      const totalL3 = cur.l3PerNode > 0 ? cur.numaCount * cur.l3PerNode : cur.numaCount;
      const hasUnevenL3 = cur.wmiMaxPerL3 > 0 && vpPerNode % cur.wmiMaxPerL3 !== 0 && Math.ceil(vpPerNode / cur.wmiMaxPerL3) > 1;
      const bucketArr = computeL3BucketsPreview(vpPerNode, cur.wmiMaxPerL3, cur.l3Dist);
      const coreDesc =
        cur.smt === 'SingleThread'
          ? `${vcpu} 核 ${vcpu} 线程`
          : cur.smt === 'MultiThread'
          ? `${Math.max(1, Math.ceil(vcpu / 2))} 核 ${vcpu} 线程`
          : `${vcpu} vCPU（自动超线程）`;

      const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);

      if (state.topologyUiMode === 'intent') {
        const smtLabel = renderSettingLabelHtml(
          '超线程',
          '自动：跟随宿主机每核心线程数。\n关闭：每个虚拟核心 1 个线程。\n开启：每 2 个逻辑 CPU 组成 1 个双线程物理核心。'
        );
        const socketLabel = renderSettingLabelHtml(
          '插槽',
          '设置虚拟机呈现给操作系统的虚拟 CPU 插槽数量，每个插槽可包含一个或多个 NUMA 节点。',
          dynamicMemOn ? '已开启动态内存，拓扑固定为 1 路插槽' : ''
        );
        const numaLabel = renderSettingLabelHtml(
          'NUMA 节点',
          '设置虚拟 NUMA 节点数量，合理匹配宿主机节点可降低跨节点内存访问延迟。',
          dynamicMemOn ? '已开启动态内存，NUMA 拓扑固定为 1 个节点' : ''
        );
        const l3CountLabel = renderSettingLabelHtml(
          '每节点 L3 域',
          '设置每个 NUMA 节点内拆分的虚拟 L3 缓存域数量（自动表示整节点共享 1 块 L3）。'
        );
        const clusterLabel = renderSettingLabelHtml(
          '每插槽簇数',
          '设置每个虚拟 CPU 插槽内划分的处理器簇数量（1～8，自动由 Hyper-V 默认处理）。'
        );
        const l3DistLabel = renderSettingLabelHtml(
          'L3 余数分配',
          `当节点内 ${vpPerNode} 个核心无法被 ${cur.l3PerNode || 1} 组 L3 整除时，决定各缓存域的核心排布（当前：${bucketArr.join(' + ')}）。`
        );
        const l3WaysLabel = renderSettingLabelHtml(
          'L3 缓存路数',
          '设置传入虚拟化引擎的 L3 缓存相联路数参数（0 为默认）。'
        );

        const smtPills = [
          ['Inherit', '自动'],
          ['SingleThread', '关闭'],
          ['MultiThread', '开启']
        ]
          .map(
            ([val, text]) =>
              `<button type="button" class="isa-pill-btn ${cur.smt === val ? 'active' : ''}" data-topo-smt="${val}">${text}</button>`
          )
          .join('');

        const distPills = [
          ['SmallToLarge', '由小到大'],
          ['LargeToSmall', '由大到小'],
          ['EvenSmallToLarge', '均匀小到大'],
          ['EvenLargeToSmall', '均匀大到小']
        ]
          .map(
            ([val, text]) =>
              `<button type="button" class="isa-pill-btn ${cur.l3Dist === val ? 'active' : ''}" data-topo-dist="${val}" ${cur.l3PerNode <= 1 ? 'disabled' : ''}>${text}</button>`
          )
          .join('');

        const renderCoreTilesHtml = (startCpu, count) => {
          if (count > 24) {
            return `<span class="topo-core-chip">${count} 个逻辑 CPU（CPU ${startCpu}–${startCpu + count - 1}）</span>`;
          }
          if (cur.smt === 'MultiThread') {
            const chips = [];
            for (let i = 0; i < count; i += 2) {
              const t0 = startCpu + i;
              const t1 = i + 1 < count ? startCpu + i + 1 : null;
              chips.push(
                `<span class="topo-core-chip is-smt">核心 ${Math.floor(t0 / 2)}<span class="topo-thread-tag">${t0}</span>${
                  t1 !== null ? `<span class="topo-thread-tag">${t1}</span>` : ''
                }</span>`
              );
            }
            return chips.join('');
          }
          if (cur.smt === 'SingleThread') {
            return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">核心 ${startCpu + i}</span>`).join('');
          }
          return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">CPU ${startCpu + i}</span>`).join('');
        };

        const renderSocketsDiagramHtml = () => {
          const numaSizes = [];
          let remVcpu = vcpu;
          for (let n = 0; n < cur.numaCount; n++) {
            const take = Math.min(cur.wmiMaxPerNuma, remVcpu);
            if (take > 0) {
              numaSizes.push(take);
              remVcpu -= take;
            }
          }
          const actualNumaCount = numaSizes.length;
          let nextCpuId = 0;
          let numaOffset = 0;
          return Array.from({ length: cur.socketCount }, (_, sIdx) => {
            const remainingSockets = cur.socketCount - sIdx;
            const remainingNumas = actualNumaCount - numaOffset;
            if (remainingNumas <= 0) return '';
            const takeNumas = Math.min(cur.wmiMaxNumaPerSocket, Math.max(1, remainingNumas - (remainingSockets - 1)));
            const renderNodeContent = (nVcpus) => {
              const l3Buckets = cur.l3PerNode > 1 ? computeL3BucketsPreview(nVcpus, cur.wmiMaxPerL3, cur.l3Dist) : null;
              if (!l3Buckets) {
                const startId = nextCpuId;
                nextCpuId += nVcpus;
                return `<div class="topo-cores-wrap">${renderCoreTilesHtml(startId, nVcpus)}</div>`;
              }
              return `<div class="topo-l3-grid">${l3Buckets
                .map((bSize, lIdx) => {
                  const startId = nextCpuId;
                  nextCpuId += bSize;
                  return `
                    <div class="topo-l3-box">
                      <div class="topo-box-hdr">
                        <span>L3 ${lIdx}</span>
                        <span class="topo-box-sub">${bSize} 核</span>
                      </div>
                      <div class="topo-cores-wrap">${renderCoreTilesHtml(startId, bSize)}</div>
                    </div>
                  `;
                })
                .join('')}</div>`;
            };

            // Flatten: if this socket has only 1 NUMA, don't wrap in an extra NUMA box
            if (takeNumas === 1) {
              const nIdx = numaOffset++;
              const nVcpus = numaSizes[nIdx] || 1;
              const clusterBadge = cur.clustersPerSocket > 0 ? `，${cur.clustersPerSocket} 簇` : '';
              return `
                <div class="topo-socket-box">
                  <div class="topo-box-hdr">
                    <span>插槽 ${sIdx}</span>
                    <span class="topo-box-sub" style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}${clusterBadge}</span>
                  </div>
                  ${renderNodeContent(nVcpus)}
                </div>
              `;
            }

            const socketNumasHtml = Array.from({ length: takeNumas }, () => {
              const nIdx = numaOffset++;
              const nVcpus = numaSizes[nIdx] || 1;
              return `
                <div class="topo-numa-box">
                  <div class="topo-box-hdr">
                    <span style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}</span>
                    <span class="topo-box-sub">${nVcpus} 核</span>
                  </div>
                  ${renderNodeContent(nVcpus)}
                </div>
              `;
            }).join('');

            const clusterBadge = cur.clustersPerSocket > 0 ? `，${cur.clustersPerSocket} 簇` : '';
            return `
              <div class="topo-socket-box">
                <div class="topo-box-hdr">
                  <span>插槽 ${sIdx}</span>
                  <span class="topo-box-sub">${takeNumas} NUMA${clusterBadge}</span>
                </div>
                <div class="topo-numa-grid">${socketNumasHtml}</div>
              </div>
            `;
          }).join('');
        };

        const getStageClass = () =>
          `topo-diagram-stage ${cur.socketCount === 1 ? 'is-single' : cur.socketCount === 2 ? 'is-two' : ''}`;

        const renderTopoSliderHtml = (kind, val, minVal, maxVal) => {
          const span = Math.max(1, maxVal - minVal);
          const ratio = maxVal <= minVal ? 0 : Math.max(0, Math.min(1, (val - minVal) / span));
          return `
            <div
              class="winui-energy-slider mode-grip thumb-slim-bar ${maxVal <= minVal ? 'is-disabled' : ''}"
              data-topo-slider="${kind}"
              style="--energy-ratio:${ratio.toFixed(4)};"
              role="slider"
              aria-valuemin="${minVal}"
              aria-valuemax="${maxVal}"
              aria-valuenow="${val}"
              tabindex="${maxVal <= minVal ? '-1' : '0'}"
            >
              <div class="winui-energy-track">
                <div class="winui-energy-fill">
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
                <div class="winui-energy-cells-overlay"></div>
              </div>
              <div class="winui-energy-thumb">
                <span class="thumb-grip"></span>
              </div>
            </div>
          `;
        };

        const advParts = [];
        if (cur.l3PerNode > 1) advParts.push(`${cur.l3PerNode} 组 L3`);
        if (cur.clustersPerSocket > 0) advParts.push(`${cur.clustersPerSocket} 簇`);
        if (cur.l3Ways > 0) advParts.push(`${cur.l3Ways} 路缓存`);
        const advSummary = advParts.length > 0 ? advParts.join('，') : '默认（无需调整）';

        host.innerHTML = `
          <div class="proc-group-stack" style="gap:8px;">
            <div class="isa-grid-2x2" style="gap:6px;">
              <div class="isa-card uniform-1row span-2">
                <div class="isa-card-row">
                  ${smtLabel}
                  <div class="isa-pill-track cols-3" style="width:310px;flex-shrink:0;">
                    ${smtPills}
                  </div>
                </div>
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${dynamicMemOn ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${socketLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoSocketValText" style="border:none;background:transparent;padding:0;">${cur.socketCount}</span>
                    <span class="energy-num-unit">路</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('socket', cur.socketCount, 1, maxTopoSockets)}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${dynamicMemOn ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${numaLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoNumaValText" style="border:none;background:transparent;padding:0;">${cur.numaCount}</span>
                    <span class="energy-num-unit">个</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('numa', cur.numaCount, 1, maxTopoNuma)}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card">
                <div class="energy-card-head">
                  ${l3CountLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoL3ValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3PerNode > 1 ? cur.l3PerNode : '自动'}</span>
                    <span class="energy-num-unit" id="topoL3UnitText">${cur.l3PerNode > 1 ? '组' : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, vpPerNode))}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card">
                <div class="energy-card-head">
                  ${clusterLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoClusterValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.clustersPerSocket > 0 ? cur.clustersPerSocket : '自动'}</span>
                    <span class="energy-num-unit" id="topoClusterUnitText">${cur.clustersPerSocket > 0 ? '簇' : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('cluster', cur.clustersPerSocket, 0, 8)}
              </div>

              <div class="isa-card uniform-1row span-2 ${cur.l3PerNode <= 1 ? 'is-disabled' : ''}" id="topoL3DistCard">
                <div class="isa-card-row">
                  ${l3DistLabel}
                  <div class="isa-pill-track cols-4" style="width:388px;flex-shrink:0;">
                    ${distPills}
                  </div>
                </div>
              </div>

              <div class="compute-energy-card is-top-right span-2 topo-slider-card">
                <div class="energy-card-head">
                  ${l3WaysLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoWaysValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3Ways > 0 ? cur.l3Ways : '默认'}</span>
                    <span class="energy-num-unit" id="topoWaysUnitText">${cur.l3Ways > 0 ? '路' : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('ways', Math.min(64, cur.l3Ways), 0, 64)}
              </div>
            </div>

            <div class="topo-canvas-card" style="gap:8px;padding:10px 12px;">
              <div class="topo-box-hdr">
                <span>预览</span>
                <span class="topo-box-sub">共 ${vcpu} 逻辑 CPU</span>
              </div>
              <div class="${getStageClass()}" id="topoDiagramStage">
                ${renderSocketsDiagramHtml()}
              </div>
            </div>
          </div>
        `;
        setPageTabsTrailingAction(
          `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">应用</button>`,
          null
        );

        host.querySelector('#topoAdvToggleBtn')?.addEventListener('click', () => {
          state.topoAdvancedOpen = !state.topoAdvancedOpen;
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });

        host.querySelectorAll('[data-topo-slider]').forEach((sliderEl) => {
          const kind = sliderEl.getAttribute('data-topo-slider');
          const minVal = Number(sliderEl.getAttribute('aria-valuemin') || '0');
          const maxVal = Number(sliderEl.getAttribute('aria-valuemax') || '1');
          if (maxVal <= minVal) return;

          const applyTopoVal = (nextVal) => {
            const curVpPerNode = Math.ceil(vcpu / cur.numaCount);
            if (kind === 'socket') {
              const clamped = Math.max(1, Math.min(maxTopoSockets, nextVal));
              cur.socketCount = snapToSteps(clamped, validNumaSteps.filter((n) => n <= maxTopoSockets));
              if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
              const validForSock = getAchievableCounts(cur.numaCount);
              if (!validForSock.includes(cur.socketCount)) {
                cur.numaCount = snapToSteps(cur.numaCount, validNumaSteps.filter((n) => getAchievableCounts(n).includes(cur.socketCount)));
              }
            } else if (kind === 'numa') {
              const clamped = Math.max(1, Math.min(maxTopoNuma, nextVal));
              cur.numaCount = snapToSteps(clamped, validNumaSteps.filter((n) => n <= maxTopoNuma));
              if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
            } else if (kind === 'l3') {
              const l3Steps = getAchievableCounts(curVpPerNode);
              const snappedL3 = snapToSteps(Math.max(1, Math.min(curVpPerNode, nextVal)), l3Steps);
              cur.l3PerNode = snappedL3 <= 1 ? 0 : snappedL3;
            } else if (kind === 'cluster') {
              cur.clustersPerSocket = Math.max(0, Math.min(8, nextVal));
            } else if (kind === 'ways') {
              cur.l3Ways = Math.max(0, Math.min(64, nextVal));
            }

            writeIntentToFields(cur);
            const updated = readIntentFromFields();
            cur.socketCount = updated.socketCount;
            cur.numaCount = updated.numaCount;
            cur.l3PerNode = updated.l3PerNode;
            cur.clustersPerSocket = updated.clustersPerSocket;
            cur.l3Ways = updated.l3Ways;
            cur.wmiMaxPerNuma = updated.wmiMaxPerNuma;
            cur.wmiMaxNumaPerSocket = updated.wmiMaxNumaPerSocket;
            cur.wmiMaxPerL3 = updated.wmiMaxPerL3;
            cur.wmiMaxCluster = updated.wmiMaxCluster;
            syncRightTopoPanel(updated);

            const updateSliderUi = (k, val, lo, hi) => {
              const el = host.querySelector(`[data-topo-slider="${k}"]`);
              if (!el) return;
              const span = Math.max(1, hi - lo);
              el.style.setProperty('--energy-ratio', Math.max(0, Math.min(1, (val - lo) / span)).toFixed(4));
              el.setAttribute('aria-valuenow', String(val));
              el.setAttribute('aria-valuemax', String(hi));
            };

            const nextVpPerNode = Math.ceil(vcpu / cur.numaCount);
            updateSliderUi('socket', cur.socketCount, 1, vcpu);
            updateSliderUi('numa', cur.numaCount, 1, vcpu);
            updateSliderUi('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, nextVpPerNode));
            updateSliderUi('cluster', cur.clustersPerSocket, 0, 8);
            updateSliderUi('ways', Math.min(64, cur.l3Ways), 0, 64);

            const setT = (id, val) => {
              const el = host.querySelector(`#${id}`);
              if (el) el.textContent = val;
            };
            setT('topoSocketValText', String(cur.socketCount));
            setT('topoNumaValText', String(cur.numaCount));
            setT('topoL3ValText', cur.l3PerNode > 1 ? String(cur.l3PerNode) : '自动');
            setT('topoL3UnitText', cur.l3PerNode > 1 ? '组' : '');
            setT('topoClusterValText', cur.clustersPerSocket > 0 ? String(cur.clustersPerSocket) : '自动');
            setT('topoClusterUnitText', cur.clustersPerSocket > 0 ? '簇' : '');
            setT('topoWaysValText', cur.l3Ways > 0 ? String(cur.l3Ways) : '默认');
            setT('topoWaysUnitText', cur.l3Ways > 0 ? '路' : '');

            const distCard = host.querySelector('#topoL3DistCard');
            if (distCard) {
              distCard.classList.toggle('is-disabled', cur.l3PerNode <= 1);
              distCard.querySelectorAll('[data-topo-dist]').forEach((b) => {
                b.disabled = cur.l3PerNode <= 1;
              });
            }

            const parts = [];
            if (cur.l3PerNode > 1) parts.push(`${cur.l3PerNode} 组 L3`);
            if (cur.clustersPerSocket > 0) parts.push(`${cur.clustersPerSocket} 簇`);
            if (cur.l3Ways > 0) parts.push(`${cur.l3Ways} 路缓存`);
            setT('topoAdvSummaryText', parts.length > 0 ? parts.join('，') : '默认（无需调整）');

            const stage = host.querySelector('#topoDiagramStage');
            if (stage) {
              stage.className = getStageClass();
              stage.innerHTML = renderSocketsDiagramHtml();
            }
            const dirty = isSecDirty();
            const rev = document.getElementById('procGroupRevertBtn');
            const app = document.getElementById('procGroupApplyBtn');
            if (rev) rev.disabled = !dirty;
            if (app) app.disabled = !dirty;
          };

          const updateFromClientX = (clientX) => {
            const rect = sliderEl.getBoundingClientRect();
            const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
            const liveMax = Number(sliderEl.getAttribute('aria-valuemax') || maxVal);
            applyTopoVal(Math.round(minVal + ratio * (liveMax - minVal)));
          };

          sliderEl.addEventListener('pointerdown', (e) => {
            e.preventDefault();
            sliderEl.classList.add('is-dragging');
            sliderEl.setPointerCapture(e.pointerId);
            updateFromClientX(e.clientX);
          });
          sliderEl.addEventListener('pointermove', (e) => {
            if (!sliderEl.classList.contains('is-dragging')) return;
            updateFromClientX(e.clientX);
          });
          const endDrag = (e) => {
            if (!sliderEl.classList.contains('is-dragging')) return;
            sliderEl.classList.remove('is-dragging');
            if (sliderEl.hasPointerCapture?.(e.pointerId)) {
              sliderEl.releasePointerCapture(e.pointerId);
            }
          };
          sliderEl.addEventListener('pointerup', endDrag);
          sliderEl.addEventListener('pointercancel', endDrag);
        });

        host.querySelectorAll('[data-topo-smt]').forEach((btn) => {
          btn.addEventListener('click', () => {
            cur.smt = btn.getAttribute('data-topo-smt');
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            bindSettingsHostControls(host);
          });
        });

        host.querySelectorAll('[data-topo-dist]').forEach((btn) => {
          btn.addEventListener('click', () => {
            if (cur.l3PerNode <= 1) return;
            cur.l3Dist = btn.getAttribute('data-topo-dist');
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            bindSettingsHostControls(host);
          });
        });

        host.querySelectorAll('[data-topo-step]').forEach((btn) => {
          btn.addEventListener('click', () => {
            const kind = btn.getAttribute('data-topo-step');
            const dir = Number(btn.getAttribute('data-dir'));
            if (kind === 'socket') {
              cur.socketCount = Math.max(1, Math.min(vcpu, cur.socketCount + dir));
              if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
            } else if (kind === 'numa') {
              cur.numaCount = Math.max(1, Math.min(vcpu, cur.numaCount + dir));
              if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
            } else if (kind === 'l3') {
              const nextL3 = cur.l3PerNode === 0 && dir > 0 ? 2 : cur.l3PerNode === 2 && dir < 0 ? 0 : cur.l3PerNode + dir;
              cur.l3PerNode = Math.max(0, Math.min(vpPerNode, nextL3));
            } else if (kind === 'cluster') {
              cur.clustersPerSocket = Math.max(0, Math.min(8, cur.clustersPerSocket + dir));
            } else if (kind === 'ways') {
              cur.l3Ways = Math.max(0, Math.min(1024, cur.l3Ways + dir));
            }
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            bindSettingsHostControls(host);
          });
        });

        host.querySelector('#topoWaysInput')?.addEventListener('change', (e) => {
          cur.l3Ways = Math.max(0, Math.min(1024, parseInt(e.target.value || '0', 10) || 0));
          writeIntentToFields(cur);
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });

        document.getElementById('procGroupRevertBtn')?.addEventListener('click', () => {
          sec.fields.forEach((f) => {
            f.value = f.savedValue;
          });
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });

        document.getElementById('procGroupApplyBtn')?.addEventListener('click', () => {
          const curVm = getVm();
          const changedKeys = [];
          const vals = {};
          sec.fields.forEach((f) => {
            if (f.value !== f.savedValue) {
              changedKeys.push(f.id);
              if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
              else if (f.kind === 'stepper') vals[f.id] = f.value === '' || f.value == null ? null : Number(f.value);
              else vals[f.id] = f.value === '' ? null : f.value;
            }
          });
          if (serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
            serverAdapter
              .saveProcessorSettings(curVm.id, vals, changedKeys)
              .then(() => {
                sec.fields.forEach((f) => { f.savedValue = f.value; });
                renderProcessorSection(host, sec);
                bindSettingsHostControls(host);
                showNotice('处理器配置已保存至宿主机');
              })
              .catch((err) => showNotice(err?.message || '保存处理器配置失败', 'error'));
            return;
          }
          sec.fields.forEach((f) => {
            f.savedValue = f.value;
          });
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
          showNotice('已应用');
        });
        return;
      }
    }

    // Section: 频率调节 — 显式区分「自动调频」vs「指定目标频率」
    if (sec.titleEnShort === 'Freq') {
      sec.fields.forEach((f) => {
        if (f.savedValue === undefined) f.savedValue = f.value;
      });
      const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
      const getF = (id) => sec.fields.find((f) => f.id === id);
      const minF = getF('PerfCpuFreqMinMhz');
      const capF = getF('PerfCpuFreqCapMhz');
      const desF = getF('PerfCpuFreqDesiredMhz');
      const eppF = getF('PerfCpuEnergyPerformancePreference');
      const winF = getF('PerfCpuAutonomousActivityWindow');
      const ignF = getF('PerfCpuIgnoreHostMaxFrequency');
      const isManualTarget = (parseInt(desF?.value || '0', 10) || 0) > 0;

      const FREQ_MIN_MHZ = 400;
      const FREQ_MAX_MHZ = 10000;
      const FREQ_STEP_MHZ = 100;
      const FREQ_STEPS = (FREQ_MAX_MHZ - FREQ_MIN_MHZ) / FREQ_STEP_MHZ; // 96 -> 97 values (400..10000)

      const freqToPos = (mhz, allowAuto) => {
        const n = parseInt(mhz || '0', 10) || 0;
        if (allowAuto) {
          if (n <= 0) return 0;
          const clamped = Math.max(FREQ_MIN_MHZ, Math.min(FREQ_MAX_MHZ, n));
          return 1 + Math.round((clamped - FREQ_MIN_MHZ) / FREQ_STEP_MHZ);
        }
        const clamped = Math.max(FREQ_MIN_MHZ, Math.min(FREQ_MAX_MHZ, n || FREQ_MIN_MHZ));
        return Math.round((clamped - FREQ_MIN_MHZ) / FREQ_STEP_MHZ);
      };

      const posToFreq = (pos, allowAuto) => {
        if (allowAuto) {
          if (pos <= 0) return 0;
          return FREQ_MIN_MHZ + (pos - 1) * FREQ_STEP_MHZ;
        }
        return FREQ_MIN_MHZ + pos * FREQ_STEP_MHZ;
      };

      const calcFreqInputWidthCh = (str) => {
        const visualLen = [...String(str || '自动')].reduce(
          (acc, ch) => acc + (/[\u4e00-\u9fff]/.test(ch) ? 2 : 1),
          0
        );
        return `${Math.max(2.6, visualLen + 0.6)}ch`;
      };

      const renderFreqSliderCard = (f, allowAuto = true) => {
        const maxPos = allowAuto ? FREQ_STEPS + 1 : FREQ_STEPS;
        const val = parseInt(f.value || '0', 10) || 0;
        const pos = freqToPos(val, allowAuto);
        const ratio = (pos / Math.max(1, maxPos)).toFixed(4);
        const dispVal = allowAuto && val <= 0 ? '' : String(val);
        const tipText = allowAuto && val <= 0 ? '自动（不限制）' : `${val} MHz`;
        return `
          <div class="energy-card compact-head-mode" data-freq-slider-card="${f.id}">
            <div class="energy-card-head">
              ${renderSettingLabelHtml(f.title, f.desc)}
              <div class="energy-val-inline">
                <input
                  type="text"
                  class="energy-num-input compact-num"
                  data-freq-slider-input="${f.id}"
                  data-allow-auto="${allowAuto ? '1' : '0'}"
                  value="${dispVal}"
                  placeholder="自动"
                  style="width:${calcFreqInputWidthCh(dispVal || '自动')};max-width:none;"
                />
                <span class="energy-num-unit" data-freq-unit="${f.id}" style="${allowAuto && val <= 0 ? 'display:none;' : ''}">MHz</span>
              </div>
            </div>
            <div
              class="winui-energy-slider mode-fader thumb-slim-bar"
              data-freq-slider="${f.id}"
              data-allow-auto="${allowAuto ? '1' : '0'}"
              style="--energy-ratio:${ratio};"
              role="slider"
              aria-valuemin="0"
              aria-valuemax="${maxPos}"
              aria-valuenow="${pos}"
              tabindex="0"
            >
              <div class="winui-energy-tooltip" data-freq-tooltip="${f.id}">${tipText}</div>
              <div class="winui-energy-track">
                <div class="winui-energy-fill">
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
                <div class="winui-energy-cells-overlay"></div>
              </div>
              <div class="winui-energy-thumb">
                <span class="thumb-grip"></span>
              </div>
            </div>
          </div>
        `;
      };

      const renderStepperCard = (f, span2 = false) => `
        <div class="isa-card uniform-1row ${span2 ? 'span-2' : ''}" data-freq-stepper="${f.id}">
          <div class="isa-card-row">
            ${renderSettingLabelHtml(f.title, f.desc)}
            <div class="isa-num-box">
              <button type="button" class="isa-num-step" data-step-dir="-1" title="减小">
                <span class="fi" style="font-size:12px;">&#xE738;</span>
              </button>
              <input type="text" class="isa-num-input" value="${escapeHtmlText(f.value)}" placeholder="${escapeHtmlText(f.placeholder || '')}" />
              <button type="button" class="isa-num-step" data-step-dir="1" title="增大">
                <span class="fi" style="font-size:12px;">&#xE710;</span>
              </button>
            </div>
          </div>
        </div>
      `;

      const modeLabel = renderSettingLabelHtml(
        '调频方式',
        '智能调频：随负载高低自动升降频（推荐）。\n固定频率：尽量稳定跑在指定的目标频率上。'
      );

      const eppVal = String(eppF.value ?? '');
      const eppPos = eppVal === '' ? 0 : 256 - Math.max(0, Math.min(255, parseInt(eppVal, 10) || 0));
      const formatEppLabel = (pos) => {
        if (pos <= 0) return '自动';
        if (pos === 1) return '节能优先';
        if (pos <= 85) return '偏节能';
        if (pos <= 171) return '均衡';
        if (pos < 256) return '偏性能';
        return '性能优先';
      };
      const eppRatio = (eppPos / 256).toFixed(4);

      host.innerHTML = `
        <div class="proc-group-stack">
          <div class="isa-grid-2x2">
            ${renderFreqSliderCard(minF, true)}
            ${renderFreqSliderCard(capF, true)}

            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row">
                ${modeLabel}
                <div class="isa-pill-track" style="width:310px;flex-shrink:0;">
                  <button type="button" class="isa-pill-btn ${!isManualTarget ? 'active' : ''}" data-freq-mode="auto">智能调频</button>
                  <button type="button" class="isa-pill-btn ${isManualTarget ? 'active' : ''}" data-freq-mode="manual">固定频率</button>
                </div>
              </div>
            </div>

            ${
              isManualTarget
                ? renderFreqSliderCard(desF, false)
                : `<div class="isa-card uniform-1row span-2">
                    <div class="isa-card-row">
                      ${renderSettingLabelHtml(eppF.title, eppF.desc)}
                      <div
                        class="winui-energy-slider mode-fader thumb-slim-bar"
                        id="freqEppSlider"
                        style="--energy-ratio:${eppRatio};width:310px;flex-shrink:0;"
                        role="slider"
                        aria-valuemin="0"
                        aria-valuemax="256"
                        aria-valuenow="${eppPos}"
                        tabindex="0"
                      >
                        <div class="winui-energy-tooltip" id="freqEppTooltip">${formatEppLabel(eppPos)}</div>
                        <div class="winui-energy-track">
                          <div class="winui-energy-fill">
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                            <span class="energy-bubble"></span>
                          </div>
                          <div class="winui-energy-cells-overlay"></div>
                        </div>
                        <div class="winui-energy-thumb">
                          <span class="thumb-grip"></span>
                        </div>
                      </div>
                    </div>
                  </div>
                  ${renderStepperCard(winF)}`
            }

            <div class="isa-card uniform-1row">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(ignF.title, ignF.desc)}
                <div class="winui-switch ${ignF.value ? 'on' : ''}" data-proc-field-id="${ignF.id}">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
          </div>
        </div>
      `;
      setPageTabsTrailingAction(
        `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">应用</button>`,
        null
      );

      const syncDirtyBtns = () => {
        const dirty = isSecDirty();
        const rev = document.getElementById('procGroupRevertBtn');
        const app = document.getElementById('procGroupApplyBtn');
        if (rev) rev.disabled = !dirty;
        if (app) app.disabled = !dirty;
      };

      host.querySelectorAll('[data-freq-slider]').forEach((sliderEl) => {
        const fid = sliderEl.getAttribute('data-freq-slider');
        const allowAuto = sliderEl.getAttribute('data-allow-auto') === '1';
        const fieldObj = getF(fid);
        if (!fieldObj) return;
        const maxPos = allowAuto ? FREQ_STEPS + 1 : FREQ_STEPS;
        const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
        let dragging = false;
        let grabOffsetPx = 0;

        const applyFreqMhz = (mhz, fromInput = false) => {
          const clean = Math.max(0, Math.min(20000, parseInt(mhz, 10) || 0));
          const finalVal = allowAuto ? clean : Math.max(FREQ_MIN_MHZ, clean);
          fieldObj.value = String(finalVal);
          const pos = freqToPos(finalVal, allowAuto);
          const ratio = (pos / Math.max(1, maxPos)).toFixed(4);
          sliderEl.style.setProperty('--energy-ratio', ratio);
          sliderEl.setAttribute('aria-valuenow', String(pos));

          const tip = host.querySelector(`[data-freq-tooltip="${fid}"]`);
          if (tip) tip.textContent = allowAuto && finalVal <= 0 ? '自动（不限制）' : `${finalVal} MHz`;

          const unitEl = host.querySelector(`[data-freq-unit="${fid}"]`);
          if (unitEl) unitEl.style.display = allowAuto && finalVal <= 0 ? 'none' : '';

          if (!fromInput) {
            const inp = host.querySelector(`[data-freq-slider-input="${fid}"]`);
            if (inp) {
              const disp = allowAuto && finalVal <= 0 ? '' : String(finalVal);
              inp.value = disp;
              inp.style.width = calcFreqInputWidthCh(disp || '自动');
            }
          }
          syncDirtyBtns();
        };

        const updateFromX = (clientX) => {
          const rect = sliderEl.getBoundingClientRect();
          const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
          const usableW = Math.max(1, rect.width - thumbW);
          const x = clientX - rect.left - grabOffsetPx;
          const r = Math.max(0, Math.min(1, x / usableW));
          const pos = Math.round(r * maxPos);
          applyFreqMhz(posToFreq(pos, allowAuto));
        };

        sliderEl.addEventListener('pointerdown', (e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          dragging = true;
          sliderEl.classList.add('is-dragging');
          const thumbRect = thumbEl?.getBoundingClientRect();
          if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
            grabOffsetPx = e.clientX - thumbRect.left;
          } else {
            grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
            updateFromX(e.clientX);
          }
          sliderEl.setPointerCapture(e.pointerId);
        });
        sliderEl.addEventListener('pointermove', (e) => {
          if (!dragging) return;
          updateFromX(e.clientX);
        });
        const endDrag = (e) => {
          if (!dragging) return;
          dragging = false;
          sliderEl.classList.remove('is-dragging');
          try {
            sliderEl.releasePointerCapture(e.pointerId);
          } catch {}
        };
        sliderEl.addEventListener('pointerup', endDrag);
        sliderEl.addEventListener('pointercancel', endDrag);

        const inp = host.querySelector(`[data-freq-slider-input="${fid}"]`);
        if (inp) {
          inp.addEventListener('input', () => {
            const raw = inp.value.replace(/[^\d]/g, '');
            inp.value = raw;
            inp.style.width = calcFreqInputWidthCh(raw || '自动');
            if (raw === '' && allowAuto) {
              applyFreqMhz(0, true);
              return;
            }
            const parsed = parseInt(raw, 10);
            if (!Number.isNaN(parsed)) {
              applyFreqMhz(parsed, true);
            }
          });
          inp.addEventListener('blur', () => {
            const val = parseInt(inp.value || '0', 10) || 0;
            applyFreqMhz(allowAuto ? val : Math.max(FREQ_MIN_MHZ, val), false);
          });
        }
      });

      const eppSlider = host.querySelector('#freqEppSlider');
      if (eppSlider) {
        const thumbEl = eppSlider.querySelector('.winui-energy-thumb');
        let dragging = false;
        let grabOffsetPx = 0;
        const applyEppPos = (pos) => {
          const clamped = Math.max(0, Math.min(256, pos));
          eppF.value = clamped <= 0 ? '' : String(256 - clamped);
          const ratio = (clamped / 256).toFixed(4);
          eppSlider.style.setProperty('--energy-ratio', ratio);
          eppSlider.setAttribute('aria-valuenow', String(clamped));
          const tip = host.querySelector('#freqEppTooltip');
          if (tip) tip.textContent = formatEppLabel(clamped);
          syncDirtyBtns();
        };
        const updateFromX = (clientX) => {
          const rect = eppSlider.getBoundingClientRect();
          const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
          const usableW = Math.max(1, rect.width - thumbW);
          const x = clientX - rect.left - grabOffsetPx;
          const r = Math.max(0, Math.min(1, x / usableW));
          applyEppPos(Math.round(r * 256));
        };
        eppSlider.addEventListener('pointerdown', (e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          dragging = true;
          eppSlider.classList.add('is-dragging');
          const thumbRect = thumbEl?.getBoundingClientRect();
          if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
            grabOffsetPx = e.clientX - thumbRect.left;
          } else {
            grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
            updateFromX(e.clientX);
          }
          eppSlider.setPointerCapture(e.pointerId);
        });
        eppSlider.addEventListener('pointermove', (e) => {
          if (!dragging) return;
          updateFromX(e.clientX);
        });
        const endDrag = (e) => {
          if (!dragging) return;
          dragging = false;
          eppSlider.classList.remove('is-dragging');
          try {
            eppSlider.releasePointerCapture(e.pointerId);
          } catch {}
        };
        eppSlider.addEventListener('pointerup', endDrag);
        eppSlider.addEventListener('pointercancel', endDrag);
      }

      host.querySelectorAll('[data-freq-mode]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const mode = btn.getAttribute('data-freq-mode');
          if (mode === 'auto') {
            if ((parseInt(desF.value || '0', 10) || 0) > 0) {
              state.lastDesiredFreqMhz = desF.value;
            }
            desF.value = '';
          } else {
            const minValNum = parseInt(minF.value || '0', 10) || 0;
            desF.value = state.lastDesiredFreqMhz || (minValNum > 0 ? String(minValNum) : '3500');
          }
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-freq-stepper]').forEach((card) => {
        const field = getF(card.getAttribute('data-freq-stepper'));
        const input = card.querySelector('.isa-num-input');
        input?.addEventListener('input', () => {
          field.value = input.value;
          syncDirtyBtns();
        });
        card.querySelectorAll('[data-step-dir]').forEach((btn) => {
          btn.addEventListener('click', () => {
            const dir = Number(btn.getAttribute('data-step-dir'));
            const curVal = parseInt(input.value || '0', 10) || 0;
            const step = field.id === 'PerfCpuEnergyPerformancePreference' ? 5 : field.id === 'PerfCpuAutonomousActivityWindow' ? 10 : 100;
            const minV = field.id === 'PerfCpuFreqDesiredMhz' ? 100 : (field.min ?? 0);
            const next = Math.max(minV, Math.min(field.max ?? 99999, curVal + dir * step));
            input.value = String(next);
            field.value = String(next);
            syncDirtyBtns();
          });
        });
      });

      host.querySelectorAll('[data-proc-field-id]').forEach((sw) => {
        sw.addEventListener('click', () => {
          setTimeout(syncDirtyBtns, 0);
        });
      });

      document.getElementById('procGroupRevertBtn')?.addEventListener('click', () => {
        sec.fields.forEach((f) => {
          f.value = f.savedValue;
        });
        renderProcessorSection(host, sec);
        bindSettingsHostControls(host);
      });

      document.getElementById('procGroupApplyBtn')?.addEventListener('click', () => {
        const minMhz = parseInt(minF?.value || '0', 10) || 0;
        const capMhz = parseInt(capF?.value || '0', 10) || 0;
        const desMhz = parseInt(desF?.value || '0', 10) || 0;
        if (minMhz > 0 && capMhz > 0 && minMhz > capMhz) {
          showNotice('最低频率不能高于最高频率', 'error');
          return;
        }
        if (desMhz > 0 && minMhz > 0 && desMhz < minMhz) {
          showNotice('目标频率不能低于最低频率', 'error');
          return;
        }
        if (desMhz > 0 && capMhz > 0 && desMhz > capMhz) {
          showNotice('目标频率不能高于最高频率', 'error');
          return;
        }
        const curVm = getVm();
        const changedKeys = [];
        const vals = {};
        sec.fields.forEach((f) => {
          if (f.value !== f.savedValue) {
            changedKeys.push(f.id);
            if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
            else if (f.kind === 'stepper') vals[f.id] = f.value === '' || f.value == null ? null : Number(f.value);
            else vals[f.id] = f.value === '' ? null : f.value;
          }
        });
        if (serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
          serverAdapter
            .saveProcessorSettings(curVm.id, vals, changedKeys)
            .then(() => {
              sec.fields.forEach((f) => { f.savedValue = f.value; });
              renderProcessorSection(host, sec);
              bindSettingsHostControls(host);
              showNotice('频率调节已保存至宿主机');
            })
            .catch((err) => showNotice(err?.message || '保存频率设置失败', 'error'));
          return;
        }
        sec.fields.forEach((f) => {
          f.savedValue = f.value;
        });
        renderProcessorSection(host, sec);
        bindSettingsHostControls(host);
        showNotice('已应用');
      });
      return;
    }

    // Standard processor field sections (Sections 4-9): Unified 68px single-row cards (破法 2)
    sec.fields.forEach((f) => {
      if (f.savedValue === undefined) f.savedValue = f.value;
    });
    const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
    const syncSecActionBtns = () => {
      const dirty = isSecDirty();
      const rev = document.getElementById('procGroupRevertBtn');
      const app = document.getElementById('procGroupApplyBtn');
      if (rev) rev.disabled = !dirty;
      if (app) app.disabled = !dirty;
    };

    const nonFullCount = sec.fields.filter((f) => f.kind !== 'choice').length;
    let halfIndex = 0;

    const buildTopologyPreviewHtml = () => {
      if (sec.titleEnShort !== 'Topology') return '';
      const countField = getProcessorField('Count');
      const vcpu = Math.max(1, parseInt(countField?.value || '8', 10) || 8);
      const smtVal = getProcessorField('SmtMode')?.value || 'Inherit';
      const maxPerNuma = Math.max(1, parseInt(getProcessorField('MaxProcessorsPerNumaNode')?.value || '16', 10) || 16);
      const maxNumaPerSocket = Math.max(1, parseInt(getProcessorField('MaxNumaNodesPerSocket')?.value || '1', 10) || 1);
      const maxPerL3Raw = parseInt(getProcessorField('MaxProcessorCountPerL3')?.value || '0', 10) || 0;

      const numaCount = Math.ceil(vcpu / maxPerNuma);
      const socketCount = Math.ceil(numaCount / maxNumaPerSocket);
      const vpPerNode = Math.ceil(vcpu / numaCount);
      const l3PerNode = maxPerL3Raw > 0 ? Math.ceil(vpPerNode / maxPerL3Raw) : 1;
      const totalL3 = numaCount * l3PerNode;
      const coreDesc =
        smtVal === 'SingleThread'
          ? `${vcpu} 核 ${vcpu} 线程`
          : smtVal === 'MultiThread'
          ? `${Math.max(1, Math.ceil(vcpu / 2))} 核 ${vcpu} 线程`
          : `${vcpu} vCPU（自动超线程）`;

      return `
        <div class="topo-preview-bar" id="topoPreviewBar">
          <span class="topo-preview-title">
            <span class="fi" style="font-size:14px;">&#xE950;</span>
            虚拟机拓扑预览
          </span>
          <div class="topo-preview-chips">
            <span class="topo-chip"><b>${socketCount}</b> 路插槽</span>
            <span class="topo-chip"><b>${numaCount}</b> 个 NUMA（每节点 <b>${vpPerNode}</b> 核）</span>
            <span class="topo-chip"><b>${totalL3}</b> 个 L3</span>
            <span class="topo-chip">${coreDesc}</span>
          </div>
        </div>
      `;
    };

    const syncTopologyPreview = () => {
      const bar = host.querySelector('#topoPreviewBar');
      if (!bar) return;
      const temp = document.createElement('div');
      temp.innerHTML = buildTopologyPreviewHtml();
      const next = temp.firstElementChild;
      if (next) bar.replaceWith(next);
    };

    const getFieldDisabledState = (f) => {
      if (f.disabled) return { disabled: true, tip: f.disabledTip || '' };
      if (sec.titleEnShort === 'PerfMon') {
        const pmuOn = Boolean(getProcessorField('EnablePerfmonPmu')?.value);
        if (!pmuOn && (f.id === 'EnablePerfmonPebs' || f.id === 'EnablePerfmonIpt')) {
          return { disabled: true, tip: '需先开启性能监控单元（PMU）' };
        }
      }
      if (sec.titleEnShort === 'Freq') {
        const desired = parseInt(getProcessorField('PerfCpuFreqDesiredMhz')?.value || '0', 10) || 0;
        if (desired > 0 && (f.id === 'PerfCpuEnergyPerformancePreference' || f.id === 'PerfCpuAutonomousActivityWindow')) {
          return { disabled: true, tip: '仅在期望频率为空或 0（自主调频）时生效' };
        }
      }
      if (sec.titleEnShort === 'Isolation') {
        const isoOn = Boolean(getProcessorField('HardwareIsolationExtensionsEnabled')?.value);
        if (!isoOn && f.id === 'MaxHwIsolatedGuests') {
          return { disabled: true, tip: '需先开启硬件隔离扩展' };
        }
      }
      return { disabled: false, tip: '' };
    };

    const cardsHtml = sec.fields
      .map((f, idx) => {
        const { disabled: isDis, tip: disTip } = getFieldDisabledState(f);
        const effectiveDesc =
          isDis && disTip ? `${f.desc ? `${f.desc} ` : ''}（当前不可用：${disTip}）` : f.desc;
        const labelHtml = renderSettingLabelHtml(f.title, effectiveDesc);
        const disClass = isDis ? 'is-arch-disabled' : '';
        const disTitle = isDis && disTip ? `title="${disTip}"` : '';
        if (f.kind === 'choice') {
          const colClass = f.options.length === 4 ? 'cols-4' : f.options.length === 3 ? 'cols-3' : '';
          const trackWidth = f.options.length === 4 ? 388 : 310;
          const pills = f.options
            .map(
              ([val, text]) =>
                `<button type="button" class="isa-pill-btn ${val === f.value ? 'active' : ''}" data-proc-pill-id="${f.id}" data-proc-pill-val="${val}" ${isDis ? 'disabled' : ''}>${text}</button>`
            )
            .join('');
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div class="isa-pill-track ${colClass}" style="width:${trackWidth}px;flex-shrink:0;">
                  ${pills}
                </div>
              </div>
            </div>
          `;
        }
        halfIndex += 1;
        const spanClass = f.span2 || nonFullCount === 1 ? 'span-2' : '';
        if (f.kind === 'toggle') {
          return `
            <div class="isa-card uniform-1row ${spanClass} ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div class="winui-switch ${f.value ? 'on' : ''}" data-proc-field-id="${f.id}">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
          `;
        }
        if (f.kind === 'string') {
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <input type="text" class="winui-textbox" style="width:310px;height:38px;flex-shrink:0;" value="${escapeHtmlText(f.value)}" ${isDis ? 'disabled' : ''} />
              </div>
            </div>
          `;
        }
        if (f.id === 'PhysicalAddressWidth') {
          const formatAddrSize = (b) => {
            if (b <= 0) return '';
            if (b < 30 || b > 56) return '无效位宽';
            if (b < 40) return `${2 ** (b - 30)} GB`;
            if (b < 50) return `${2 ** (b - 40)} TB`;
            return `${2 ** (b - 50)} PB`;
          };
          const addrVal = parseInt(f.value || '0', 10) || 0;
          const addrPos = addrVal <= 0 ? 0 : Math.max(1, Math.min(17, addrVal - 35));
          const addrRatio = (addrPos / 17).toFixed(4);
          const sizeStr = formatAddrSize(addrVal);
          const tipText = addrVal <= 0 ? '自动' : `${addrVal} 位（${sizeStr}）`;
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" data-addr-slider-card ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div
                  class="winui-energy-slider mode-fader thumb-slim-bar ${isDis ? 'is-disabled' : ''}"
                  id="procAddrWidthSlider"
                  style="--energy-ratio:${addrRatio};width:310px;flex-shrink:0;"
                  role="slider"
                  aria-valuemin="0"
                  aria-valuemax="17"
                  aria-valuenow="${addrPos}"
                  tabindex="${isDis ? '-1' : '0'}"
                >
                  <div class="winui-energy-tooltip" id="procAddrWidthTooltip">${tipText}</div>
                  <div class="winui-energy-track">
                    <div class="winui-energy-fill">
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                      <span class="energy-bubble"></span>
                    </div>
                    <div class="winui-energy-cells-overlay"></div>
                  </div>
                  <div class="winui-energy-thumb">
                    <span class="thumb-grip"></span>
                  </div>
                </div>
              </div>
            </div>
          `;
        }
        return `
          <div class="isa-card uniform-1row ${spanClass} ${disClass}" data-stepper-idx="${idx}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="isa-num-box">
                <button type="button" class="isa-num-step" data-step-dir="-1" title="减小" ${isDis ? 'disabled' : ''}>
                  <span class="fi" style="font-size:12px;">&#xE738;</span>
                </button>
                <input type="text" class="isa-num-input" value="${escapeHtmlText(f.value)}" placeholder="${escapeHtmlText(f.placeholder || '')}" ${isDis ? 'disabled' : ''} />
                <button type="button" class="isa-num-step" data-step-dir="1" title="增大" ${isDis ? 'disabled' : ''}>
                  <span class="fi" style="font-size:12px;">&#xE710;</span>
                </button>
              </div>
            </div>
          </div>
        `;
      })
      .join('');

    host.innerHTML = `
      <div class="proc-group-stack">
        ${buildTopologyPreviewHtml()}
        <div class="isa-grid-2x2">${cardsHtml}</div>
      </div>
    `;
    setPageTabsTrailingAction(
      `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">应用</button>`,
      null
    );

    host.querySelectorAll('[data-topo-uimode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.topologyUiMode = btn.getAttribute('data-topo-uimode');
        renderProcessorSection(host, sec);
        bindSettingsHostControls(host);
      });
    });

    host.querySelectorAll('[data-proc-pill-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const procField = getProcessorField(btn.getAttribute('data-proc-pill-id'));
        if (procField) {
          procField.value = btn.getAttribute('data-proc-pill-val');
          renderProcessorSection(host, sec);
          bindSettingsHostControls(host);
        }
      });
    });

    const addrSlider = host.querySelector('#procAddrWidthSlider');
    if (addrSlider) {
      const addrField = getProcessorField('PhysicalAddressWidth');
      const thumbEl = addrSlider.querySelector('.winui-energy-thumb');
      const addrTip = host.querySelector('#procAddrWidthTooltip');
      let dragging = false;
      let grabOffsetPx = 0;

      const formatAddrSize = (b) => {
        if (b <= 0) return '';
        if (b < 30 || b > 56) return '无效位宽';
        if (b < 40) return `${2 ** (b - 30)} GB`;
        if (b < 50) return `${2 ** (b - 40)} TB`;
        return `${2 ** (b - 50)} PB`;
      };

      const applyAddrBits = (bits) => {
        const clean = bits <= 0 ? 0 : Math.max(36, Math.min(52, parseInt(bits, 10) || 0));
        if (addrField) addrField.value = clean <= 0 ? '' : String(clean);
        const pos = clean <= 0 ? 0 : Math.max(1, Math.min(17, clean - 35));
        addrSlider.style.setProperty('--energy-ratio', (pos / 17).toFixed(4));
        addrSlider.setAttribute('aria-valuenow', String(pos));

        const sizeStr = formatAddrSize(clean);
        if (addrTip) addrTip.textContent = clean <= 0 ? '自动' : `${clean} 位（${sizeStr}）`;
        syncSecActionBtns();
      };

      const updateFromX = (clientX) => {
        const rect = addrSlider.getBoundingClientRect();
        const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
        const usableW = Math.max(1, rect.width - thumbW);
        const x = clientX - rect.left - grabOffsetPx;
        const r = Math.max(0, Math.min(1, x / usableW));
        const pos = Math.round(r * 17);
        applyAddrBits(pos <= 0 ? 0 : 35 + pos);
      };

      addrSlider.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || addrSlider.classList.contains('is-disabled')) return;
        e.preventDefault();
        dragging = true;
        addrSlider.classList.add('is-dragging');
        const thumbRect = thumbEl?.getBoundingClientRect();
        if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
          grabOffsetPx = e.clientX - thumbRect.left;
        } else {
          grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
          updateFromX(e.clientX);
        }
        addrSlider.setPointerCapture(e.pointerId);
      });
      addrSlider.addEventListener('pointermove', (e) => {
        if (!dragging) return;
        updateFromX(e.clientX);
      });
      const endDrag = (e) => {
        if (!dragging) return;
        dragging = false;
        addrSlider.classList.remove('is-dragging');
        try {
          addrSlider.releasePointerCapture(e.pointerId);
        } catch {}
      };
      addrSlider.addEventListener('pointerup', endDrag);
      addrSlider.addEventListener('pointercancel', endDrag);
    }

    host.querySelectorAll('[data-stepper-idx]').forEach((card) => {
      const idx = Number(card.getAttribute('data-stepper-idx'));
      const field = sec.fields[idx];
      const input = card.querySelector('.isa-num-input');
      input?.addEventListener('input', () => {
        field.value = input.value;
        syncSecActionBtns();
        syncTopologyPreview();
        if (field.id === 'PerfCpuFreqDesiredMhz') {
          const isLocked = (parseInt(field.value || '0', 10) || 0) > 0;
          ['PerfCpuEnergyPerformancePreference', 'PerfCpuAutonomousActivityWindow'].forEach((depId) => {
            const depInput = host.querySelector(`[data-stepper-idx] input`) && sec.fields.findIndex((sf) => sf.id === depId);
            if (depInput >= 0) {
              const depCard = host.querySelector(`[data-stepper-idx="${depInput}"]`);
              if (depCard) {
                depCard.classList.toggle('is-arch-disabled', isLocked);
                depCard.title = isLocked ? '仅在期望频率为空或 0（自主调频）时生效' : '';
                depCard.querySelectorAll('input, button[data-step-dir]').forEach((el) => {
                  el.disabled = isLocked;
                });
              }
            }
          });
        }
      });
      card.querySelectorAll('[data-step-dir]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const dir = Number(btn.getAttribute('data-step-dir'));
          const cur = parseInt(input.value || '0', 10) || 0;
          if (field.id === 'PhysicalAddressWidth' && dir < 0 && cur > 0 && cur <= (field.min ?? 36)) {
            input.value = '';
            field.value = '';
            updateAddrSpaceHint();
            syncSecActionBtns();
            return;
          }
          const step = field.max >= 1000 ? 100 : 1;
          const next = Math.max(field.min ?? 0, Math.min(field.max ?? 99999, cur + dir * step));
          input.value = String(next);
          field.value = String(next);
          updateAddrSpaceHint();
          if (field.id === 'PerfCpuFreqDesiredMhz') {
            renderProcessorSection(host, sec);
            bindSettingsHostControls(host);
            return;
          }
          syncSecActionBtns();
          syncTopologyPreview();
        });
      });
    });

    host.querySelectorAll('[data-proc-field-id]').forEach((sw) => {
      sw.addEventListener('click', () => {
        const fid = sw.getAttribute('data-proc-field-id');
        setTimeout(() => {
          if (fid === 'EnablePerfmonPmu' || fid === 'HardwareIsolationExtensionsEnabled') {
            renderProcessorSection(host, sec);
            bindSettingsHostControls(host);
          } else {
            syncSecActionBtns();
          }
        }, 0);
      });
    });

    document.getElementById('procGroupRevertBtn')?.addEventListener('click', () => {
      sec.fields.forEach((f) => {
        f.value = f.savedValue;
      });
      renderProcessorSection(host, sec);
      bindSettingsHostControls(host);
    });
    document.getElementById('procGroupApplyBtn')?.addEventListener('click', () => {
      const curVm = getVm();
      const changedKeys = [];
      const vals = {};
      sec.fields.forEach((f) => {
        if (f.value !== f.savedValue) {
          changedKeys.push(f.id);
          if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
          else if (f.kind === 'stepper') vals[f.id] = f.value === '' || f.value == null ? null : Number(f.value);
          else vals[f.id] = f.value === '' ? null : f.value;
        }
      });
      if (serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
        serverAdapter
          .saveProcessorSettings(curVm.id, vals, changedKeys)
          .then(() => {
            sec.fields.forEach((f) => { f.savedValue = f.value; });
            syncSecActionBtns();
            showNotice('处理器配置已保存至宿主机');
          })
          .catch((err) => showNotice(err?.message || '保存处理器配置失败', 'error'));
        return;
      }
      sec.fields.forEach((f) => {
        f.savedValue = f.value;
      });
      if (sec === PROCESSOR_SECTIONS[2] && curVm?.id) {
        const nextIsa = {
          nested: Boolean(getProcessorField('ExposeVirtualizationExtensions')?.value),
          legacyOs: Boolean(getProcessorField('CompatibilityForOlderOperatingSystemsEnabled')?.value),
          migrationEnabled: Boolean(getProcessorField('CompatibilityForMigrationEnabled')?.value),
          migrationMode: String(getProcessorField('CompatibilityForMigrationMode')?.value || 'MinimumFeatureSet'),
          cpuBrand: String(getProcessorField('CpuBrandString')?.value || '')
        };
        state.isaByVm[curVm.id] = { saved: { ...nextIsa }, draft: { ...nextIsa } };
      }
      syncSecActionBtns();
      showNotice('已应用');
    });
  }

  // Tab 2: 内存 (VmMemorySettingsView.cs lines 22-101)
  const fmtMemSliderMiB = (v, maxDec = 1) => {
    const gb = v / 1024;
    if (Number(gb.toFixed(maxDec)) <= 0) return `${v} MiB`;
    const gbText = v % 1024 === 0 ? String(gb) : gb.toFixed(maxDec).replace(/\.?0+$/, '');
    return `${v} MiB（${gbText} GB）`;
  };
  const MEM_SLIDER_META = {
    Startup: { min: 32, max: 65536, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Weight: {
      min: 0,
      max: 10000,
      step: 100,
      unit: '',
      fmt: (v) => {
        if (v === 5000) return '紧缺时均分内存（标准）';
        const mult = v / 5000;
        const multStr = mult < 1 ? mult.toFixed(2).replace(/\.?0+$/, '') : mult.toFixed(1).replace(/\.0$/, '');
        return v < 5000 ? `紧缺时少分内存（${multStr}x）` : `紧缺时多抢内存（${multStr}x）`;
      }
    },
    Minimum: { min: 32, max: 65536, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Maximum: { min: 32, max: 131072, step: 256, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Buffer: { min: 5, max: 2000, step: 5, unit: '%', fmt: (v) => `${v}%` },
    LowSizeMiB: { min: 128, max: 3584, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 2) },
    HighSizeMiB: { min: 512, max: 262656, step: 512, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    HighBaseMiB: { min: 4096, max: 262144, step: 1024, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    MaxMemoryBlocksPerNumaNode: { min: 32, max: 262144, step: 1024, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    SgxSize: { min: 2, max: 4096, step: 2, unit: 'MiB', fmt: (v) => v >= 1024 ? fmtMemSliderMiB(v, 1) : `${v} MiB` }
  };

  function renderMemorySection(host, sec) {
    sec.fields.forEach((f) => {
      if (f.savedValue === undefined) f.savedValue = f.value;
    });
    const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
    const syncSecActionBtns = () => {
      const dirty = isSecDirty();
      const rev = document.getElementById('memGroupRevertBtn');
      const app = document.getElementById('memGroupApplyBtn');
      if (rev) rev.disabled = !dirty;
      if (app) app.disabled = !dirty;
    };

    const isMemoryCompute = sec.titleEnShort === 'Memory';
    const dynEnabled = Boolean(getMemoryField('DynamicMemoryEnabled')?.value);
    const DYN_DEP_IDS = new Set(['Minimum', 'Maximum', 'Buffer']);
    const layoutMode = state.memComputeLayoutMode || '2-1-3';
    const dynOffMode = state.memDynamicOffMode || 'disable';

    const renderMemCard = (f, idx, forceNoSpan = false) => {
      const isTrackingDisabled = sec.titleEnShort === 'Extensions' && f.id === 'MemoryAccessTrackingPolicy' && getMemoryField('MemoryAccessTrackingState')?.value === '0';
      const isSgxDisabled = sec.titleEnShort === 'Security' && ['SgxLaunchControlMode', 'SgxSize', 'SgxLaunchControlDefault'].includes(f.id) && !getMemoryField('SgxEnabled')?.value;
      const isPhysicalBackingDisabled = sec.titleEnShort === 'Mapping'
        && ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].includes(f.id)
        && getMemoryField('BackingType')?.value === '0';
      const isDynDisabled = (isMemoryCompute && DYN_DEP_IDS.has(f.id) && !dynEnabled) || isTrackingDisabled || isSgxDisabled || isPhysicalBackingDisabled;
      const disReason = isTrackingDisabled
        ? '需要先启用“内存访问跟踪”'
        : isSgxDisabled
          ? '需要先启用“SGX”'
          : isPhysicalBackingDisabled
            ? '需要先改用“虚拟后备”内存'
            : isDynDisabled
              ? '需要先开启“动态内存”'
              : '';
      const labelHtml = renderSettingLabelHtml(f.title, f.desc, disReason);
      const disClass = isDynDisabled ? 'is-disabled' : '';
      const disTitle = disReason ? `title="${escapeHtmlText(disReason)}"` : '';
      if (f.kind === 'choice') {
        const colClass = f.options.length >= 4 ? 'cols-4' : 'cols-3';
        const maxVisualPx = Math.max(
          ...f.options.map(([, text]) =>
            [...text].reduce((sum, ch) => sum + (/[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef]/.test(ch) ? 14 : 8), 0)
          )
        );
        const trackWidth = f.trackWidth || (f.options.length >= 4
          ? Math.max(388, (maxVisualPx + 22) * f.options.length)
          : Math.max(340, (maxVisualPx + 22) * 3));
        const pills = f.options
          .map(([val, text]) => {
            const optDis = isDynDisabled || f.disabledOptions?.includes(val);
            const optTitle = isTrackingDisabled ? '需先启用访问跟踪' : isSgxDisabled ? '需先启用 SGX' : f.disabledOptions?.includes(val) ? '该选项暂不可手动选择' : '';
            return `<button type="button" class="isa-pill-btn ${val === f.value ? 'active' : ''}" data-mem-pill-id="${f.id}" data-mem-pill-val="${val}" ${optDis ? `disabled title="${optTitle}"` : ''}>${text}</button>`;
          })
          .join('');
        return `
          <div class="isa-card uniform-1row ${f.noSpan2 ? '' : 'span-2'} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="isa-pill-track ${colClass}" style="width:${trackWidth}px;flex-shrink:0;">
                ${pills}
              </div>
            </div>
          </div>
        `;
      }
      if (f.kind === 'string') {
        return `
          <div class="isa-card uniform-1row ${f.span2 && !forceNoSpan ? 'span-2' : ''} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <input type="text" class="winui-textbox" data-mem-string-id="${escapeHtmlText(f.id)}" style="width:310px;height:36px;flex-shrink:0;" value="${escapeHtmlText(f.value || '')}" placeholder="${escapeHtmlText(f.placeholder || '')}" ${isDynDisabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      }
      if (f.kind === 'toggle') {
        const spanClass = (isMemoryCompute || f.span2) && !forceNoSpan ? 'span-2' : '';
        return `
          <div class="isa-card uniform-1row ${spanClass} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="winui-switch ${f.value ? 'on' : ''}" data-mem-field-id="${f.id}" ${isDynDisabled ? 'data-mem-disabled="1"' : ''}>
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
        `;
      }
      const meta = MEM_SLIDER_META[f.id];
      if (meta) {
        const numVal = Math.max(meta.min, Math.min(meta.max, parseInt(f.value || '0', 10) || meta.min));
        const ratio = Math.max(0, Math.min(1, (numVal - meta.min) / Math.max(1, meta.max - meta.min)));
        const isDirty = f.value !== f.savedValue;
        const unitStr = f.unit ?? meta.unit ?? '';
        const spanClass = f.span2 && !forceNoSpan ? 'span-2' : '';
        return `
          <div class="energy-card compact-head-mode ${spanClass} ${isDirty ? 'is-dirty' : ''} ${disClass}" data-mem-slider-card="${f.id}" ${disTitle}>
            <div class="energy-card-head">
              ${labelHtml}
              <div class="energy-val-group">
                <div class="energy-val-inline">
                  <input
                    type="text"
                    class="energy-num-input compact-num"
                    data-mem-slider-input="${f.id}"
                    value="${numVal}"
                    style="width:${Math.max(1.8, String(numVal).length + 0.5)}ch;"
                    ${isDynDisabled ? 'disabled' : ''}
                  />
                  ${unitStr ? `<span class="energy-num-unit">${unitStr}</span>` : ''}
                </div>
              </div>
            </div>
            <div
              class="winui-energy-slider mode-fader thumb-slim-bar ${isDynDisabled ? 'is-disabled' : ''}"
              data-mem-slider="${f.id}"
              style="--energy-ratio:${ratio.toFixed(4)};"
              role="slider"
              aria-valuemin="${meta.min}"
              aria-valuemax="${meta.max}"
              aria-valuenow="${numVal}"
              tabindex="${isDynDisabled ? '-1' : '0'}"
            >
              <div class="winui-energy-tooltip" data-mem-tooltip="${f.id}">${meta.fmt(numVal)}</div>
              <div class="winui-energy-track">
                <div class="winui-energy-fill">
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
                <div class="winui-energy-cells-overlay"></div>
              </div>
              <div class="winui-energy-thumb">
                <span class="thumb-grip"></span>
              </div>
            </div>
          </div>
        `;
      }
      return `
        <div class="isa-card uniform-1row ${disClass}" data-mem-stepper-idx="${idx}" ${disTitle}>
          <div class="isa-card-row">
            ${labelHtml}
            <div class="isa-num-box">
              <button type="button" class="isa-num-step" data-step-dir="-1" title="减小" ${isDynDisabled ? 'disabled' : ''}>
                <span class="fi" style="font-size:12px;">&#xE738;</span>
              </button>
              <input type="text" class="isa-num-input" value="${escapeHtmlText(f.value)}" ${isDynDisabled ? 'disabled' : ''} />
              <button type="button" class="isa-num-step" data-step-dir="1" title="增大" ${isDynDisabled ? 'disabled' : ''}>
                <span class="fi" style="font-size:12px;">&#xE710;</span>
              </button>
            </div>
          </div>
        </div>
      `;
    };

    let bodyGridHtml = '';
    if (isMemoryCompute && layoutMode === '2-1-3') {
      const byId = Object.fromEntries(sec.fields.map((f, i) => [f.id, { f, i }]));
      const order = dynEnabled || dynOffMode !== 'hide'
        ? ['Startup', 'Weight', 'DynamicMemoryEnabled', 'Minimum', 'Maximum', 'Buffer']
        : ['Startup', 'Weight', 'DynamicMemoryEnabled'];
      bodyGridHtml = `<div class="isa-grid-2x2">${order
        .filter((id) => byId[id])
        .map((id) => renderMemCard(byId[id].f, byId[id].i))
        .join('')}</div>`;
    } else if (isMemoryCompute && layoutMode === '2x3') {
      const byId = Object.fromEntries(sec.fields.map((f, i) => [f.id, { f, i }]));
      const order = dynEnabled || dynOffMode !== 'hide'
        ? ['Startup', 'DynamicMemoryEnabled', 'Minimum', 'Maximum', 'Buffer', 'Weight']
        : ['Startup', 'DynamicMemoryEnabled', 'Weight'];
      bodyGridHtml = `<div class="isa-grid-2x2">${order
        .filter((id) => byId[id])
        .map((id) => renderMemCard(byId[id].f, byId[id].i, true))
        .join('')}</div>`;
    } else {
      bodyGridHtml = `<div class="isa-grid-2x2">${sec.fields.map((f, idx) => renderMemCard(f, idx)).join('')}</div>`;
    }

    host.innerHTML = `
      <div class="proc-group-stack">
        ${bodyGridHtml}
      </div>
    `;
    setPageTabsTrailingAction(
      `<button class="winui-btn" id="memGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">撤销</button><button class="winui-btn accent" id="memGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">应用</button>`,
      null
    );

    host.querySelectorAll('[data-mem-pill-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        const fid = btn.getAttribute('data-mem-pill-id');
        const field = getMemoryField(fid);
        if (!field) return;
        field.value = btn.getAttribute('data-mem-pill-val');
        if (fid === 'BackingType') {
          if (field.value === '0') {
            ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].forEach((id) => {
              const dep = getMemoryField(id);
              if (dep) dep.value = false;
            });
          } else if (field.value === '1') {
            const pageField = getMemoryField('BackingPageSize');
            if (pageField && pageField.value === '2') {
              pageField.value = '1';
              showNotice('虚拟后备不支持 1 GB 巨页，已同步切换为 2 MB 大页');
            }
          }
          renderMemorySection(host, sec);
          bindSettingsHostControls(host);
          return;
        }
        if (fid === 'BackingPageSize') {
          if (field.value === '2') {
            const backingField = getMemoryField('BackingType');
            if (backingField && backingField.value !== '0') {
              backingField.value = '0';
              ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].forEach((id) => {
                const dep = getMemoryField(id);
                if (dep) dep.value = false;
              });
              showNotice('1 GB 巨页需使用物理后备，已同步切换内存后备方式');
            }
          }
        }
        if (fid === 'MemoryAccessTrackingState') {
          renderMemorySection(host, sec);
          bindSettingsHostControls(host);
          return;
        }
        const track = btn.closest('.isa-pill-track');
        track?.querySelectorAll('.isa-pill-btn').forEach((p) => p.classList.toggle('active', p === btn));
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-field-id]').forEach((sw) => {
      sw.addEventListener('click', () => {
        if (sw.getAttribute('data-mem-disabled') === '1') return;
        const fid = sw.getAttribute('data-mem-field-id');
        const field = getMemoryField(fid);
        if (!field) return;
        field.value = !Boolean(field.value);
        if (fid === 'SgxEnabled' && field.value) {
          const sgxSize = getMemoryField('SgxSize');
          if (sgxSize && (parseInt(sgxSize.value || '0', 10) || 0) < 2) {
            sgxSize.value = '2';
          }
        }
        if (fid === 'DynamicMemoryEnabled' || fid === 'SgxEnabled') {
          renderMemorySection(host, sec);
          bindSettingsHostControls(host);
          return;
        }
        sw.classList.toggle('on', field.value);
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-string-id]').forEach((inp) => {
      const fid = inp.getAttribute('data-mem-string-id');
      inp.addEventListener('input', () => {
        const field = getMemoryField(fid);
        if (!field) return;
        field.value = inp.value;
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-stepper-idx]').forEach((card) => {
      const idx = Number(card.getAttribute('data-mem-stepper-idx'));
      const field = sec.fields[idx];
      const input = card.querySelector('.isa-num-input');
      if (!field || !input) return;
      input.addEventListener('input', () => {
        field.value = input.value;
        syncSecActionBtns();
      });
      card.querySelectorAll('[data-step-dir]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const dir = Number(btn.getAttribute('data-step-dir'));
          const cur = parseInt(input.value || '0', 10) || 0;
          const next = Math.max(field.min ?? 0, cur + dir * (field.step ?? 1));
          input.value = String(next);
          field.value = String(next);
          syncSecActionBtns();
        });
      });
    });

    const updateMemSliderVisual = (fid, rawVal, syncInput = true) => {
      const field = getMemoryField(fid);
      const meta = MEM_SLIDER_META[fid];
      if (!field || !meta) return;
      const clamped = Math.max(meta.min, Math.min(meta.max, parseInt(rawVal || '0', 10) || meta.min));
      field.value = String(clamped);
      const ratio = Math.max(0, Math.min(1, (clamped - meta.min) / Math.max(1, meta.max - meta.min)));
      const sliderEl = host.querySelector(`[data-mem-slider="${fid}"]`);
      if (sliderEl) {
        sliderEl.style.setProperty('--energy-ratio', ratio.toFixed(4));
        sliderEl.setAttribute('aria-valuenow', String(clamped));
      }
      const tipEl = host.querySelector(`[data-mem-tooltip="${fid}"]`);
      if (tipEl) tipEl.textContent = meta.fmt(clamped);
      if (syncInput) {
        const inpEl = host.querySelector(`[data-mem-slider-input="${fid}"]`);
        if (inpEl) {
          inpEl.value = String(clamped);
          inpEl.style.width = `${Math.max(1.8, String(clamped).length + 0.5)}ch`;
        }
      }
      const cardEl = host.querySelector(`[data-mem-slider-card="${fid}"]`);
      if (cardEl) cardEl.classList.toggle('is-dirty', field.value !== field.savedValue);
      syncSecActionBtns();
    };

    host.querySelectorAll('[data-mem-slider]').forEach((sliderEl) => {
      const fid = sliderEl.getAttribute('data-mem-slider');
      const meta = MEM_SLIDER_META[fid];
      if (!meta) return;
      const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
      let dragging = false;
      let grabOffsetPx = 0;

      const updateFromClientX = (clientX) => {
        const rect = sliderEl.getBoundingClientRect();
        const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
        const usableW = Math.max(1, rect.width - thumbW);
        const x = clientX - rect.left - grabOffsetPx;
        const r = Math.max(0, Math.min(1, x / usableW));
        const raw = meta.min + r * (meta.max - meta.min);
        const snapped = Math.round(raw / meta.step) * meta.step;
        updateMemSliderVisual(fid, Math.max(meta.min, Math.min(meta.max, snapped)), true);
      };

      sliderEl.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
        e.preventDefault();
        dragging = true;
        sliderEl.classList.add('is-dragging');
        const thumbRect = thumbEl?.getBoundingClientRect();
        if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
          grabOffsetPx = e.clientX - thumbRect.left;
        } else {
          grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
          updateFromClientX(e.clientX);
        }
        sliderEl.setPointerCapture(e.pointerId);
      });
      sliderEl.addEventListener('pointermove', (e) => {
        if (!dragging) return;
        updateFromClientX(e.clientX);
      });
      const endDrag = (e) => {
        if (!dragging) return;
        dragging = false;
        sliderEl.classList.remove('is-dragging');
        try {
          sliderEl.releasePointerCapture(e.pointerId);
        } catch {}
      };
      sliderEl.addEventListener('pointerup', endDrag);
      sliderEl.addEventListener('pointercancel', endDrag);
    });

    host.querySelectorAll('[data-mem-slider-input]').forEach((inp) => {
      const fid = inp.getAttribute('data-mem-slider-input');
      inp.addEventListener('input', () => {
        inp.style.width = `${Math.max(1.8, (inp.value || '0').length + 0.5)}ch`;
        const parsed = parseInt(inp.value.trim(), 10);
        if (!Number.isNaN(parsed)) {
          updateMemSliderVisual(fid, parsed, false);
        }
      });
      inp.addEventListener('change', () => {
        const parsed = parseInt(inp.value.trim(), 10);
        updateMemSliderVisual(fid, Number.isNaN(parsed) ? MEM_SLIDER_META[fid]?.min : parsed, true);
      });
    });

    document.getElementById('memGroupRevertBtn')?.addEventListener('click', () => {
      sec.fields.forEach((f) => {
        f.value = f.savedValue;
      });
      renderMemorySection(host, sec);
      bindSettingsHostControls(host);
    });
    document.getElementById('memGroupApplyBtn')?.addEventListener('click', () => {
      if (isMemoryCompute && Boolean(getMemoryField('DynamicMemoryEnabled')?.value)) {
        const startupVal = parseInt(getMemoryField('Startup')?.value || '0', 10) || 0;
        const minVal = parseInt(getMemoryField('Minimum')?.value || '0', 10) || 0;
        const maxVal = parseInt(getMemoryField('Maximum')?.value || '0', 10) || 0;
        if (minVal > startupVal) {
          showNotice('最小内存不能大于启动内存', 'error');
          return;
        }
        if (maxVal < startupVal) {
          showNotice('最大内存不能小于启动内存', 'error');
          return;
        }
      }
      const curVm = getVm();
      const changedKeys = [];
      const vals = {};
      sec.fields.forEach((f) => {
        if (f.value !== f.savedValue) {
          changedKeys.push(f.id);
          if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
          else if (f.kind === 'text') vals[f.id] = f.value === '' || f.value == null ? 0 : Number(f.value);
          else if (f.kind === 'choice') vals[f.id] = /^\d+$/.test(String(f.value)) ? Number(f.value) : f.value;
          else vals[f.id] = String(f.value || '');
        }
      });
      if (serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
        serverAdapter
          .saveMemorySettings(curVm.id, vals, changedKeys)
          .then(() => {
            sec.fields.forEach((f) => { f.savedValue = f.value; });
            saveMemorySectionFieldsToVm(curVm);
            if (typeof vals.Startup === 'number' && vals.Startup > 0) {
              curVm.memoryGb = Math.max(0.1, Math.round((vals.Startup / 1024) * 10) / 10);
              curVm.configText = formatVmSummaryConfigText(curVm);
              renderVmList();
              renderDashboardSummary();
            }
            host.querySelectorAll('.energy-card.is-dirty').forEach((el) => el.classList.remove('is-dirty'));
            syncSecActionBtns();
            showNotice('内存配置已保存至宿主机');
          })
          .catch((err) => showNotice(err?.message || '保存内存配置失败', 'error'));
        return;
      }
      sec.fields.forEach((f) => {
        f.savedValue = f.value;
      });
      saveMemorySectionFieldsToVm(curVm);
      if (curVm && !curVm._empty && sec === MEMORY_SECTIONS[0]) {
        const startupMib = Number(getMemoryField('Startup')?.savedValue || 0);
        if (startupMib > 0) {
          curVm.memoryGb = Math.max(0.1, Math.round((startupMib / 1024) * 10) / 10);
          curVm.usedMemoryGb = Math.min(curVm.usedMemoryGb || 0, curVm.memoryGb);
          curVm.configText = formatVmSummaryConfigText(curVm);
          renderVmList();
          renderDashboardSummary();
        }
      }
      host.querySelectorAll('.energy-card.is-dirty').forEach((el) => el.classList.remove('is-dirty'));
      syncSecActionBtns();
      showNotice('已应用');
    });
  }

  // Tab 3: 存储 (Mirrors GPU-PV Workbench Style & VmStorageSettingsView Capabilities)
  function renderStorageTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    const liveHost = isLive ? serverAdapter.state.liveHostSnapshot : null;
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderStorageWorkbench(host, {
        state,
        vm: getVm(),
        getVm,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        openHostFsPicker: isLive ? (opts) => openHostFsPicker({ client: serverAdapter.client, ...opts }) : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        defaultVhdPath: isLive ? liveHost?.saved?.defaultVhdPath || liveHost?.saved?.defaultVmPath || '' : '',
        HOST_PHYSICAL_DISKS: isLive ? liveHost?.disks || [] : HOST_PHYSICAL_DISKS,
        HOST_OPTICAL_DRIVES: isLive ? liveHost?.opticalDrives || [] : HOST_OPTICAL_DRIVES,
        INITIAL_STORAGE_ITEMS: isLive ? [] : INITIAL_STORAGE_ITEMS,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        renderDashboardSummary,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        onVmGenerationChange: (gen) => {
          const curVm = getVm();
          if (!curVm) return;
          curVm.generation = gen === 1 ? 1 : 2;
          curVm.gen = curVm.generation;
          renderVmList();
          renderDashboardSummary();
          notifyParentHostState();
        }
      });
    });
  }

  // Tab 4: 显卡 (GPU-PV Layout Candidates)
  function setPageTabsTrailingAction(html, onClick) {
    document.getElementById('vmPageTabsTrailing')?.remove();
    if (!html) return;
    const container = document.getElementById('vmPageTabsBar');
    if (!container) return;
    const slot = document.createElement('div');
    slot.id = 'vmPageTabsTrailing';
    slot.className = 'vm-pagetabs-trailing';
    slot.style.gap = '8px';
    slot.innerHTML = html;
    container.appendChild(slot);

    if (onClick) {
      const btn = slot.querySelector('button');
      btn?.addEventListener('click', (e) => {
        e.stopPropagation();
        onClick();
      });
    }
  }

  function renderGpuTab(host, renderToken = settingsRenderToken, deviceKind = 'gpu') {
    const isLive = serverAdapter.isLive;
    const liveHost = isLive ? serverAdapter.state.liveHostSnapshot : null;
    if (state._lastGpuWorkbenchKind && state._lastGpuWorkbenchKind !== deviceKind) {
      state.gpuMode = 'list';
    }
    state._lastGpuWorkbenchKind = deviceKind;
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderGpuWorkbench(host, {
        state,
        vm: getVm(),
        getVm,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        openHostFsPicker: isLive ? (opts) => openHostFsPicker({ client: serverAdapter.client, ...opts }) : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        deviceKind,
        HOST_GPUS: isLive ? liveHost?.gpus || [] : HOST_GPUS,
        INITIAL_GPU_PARTITIONS: isLive ? [] : INITIAL_GPU_PARTITIONS,
        INITIAL_GPU_ASSIGNMENTS: isLive ? [] : INITIAL_GPU_ASSIGNMENTS,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        renderDashboardSummary,
        renderVmList,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        notifyParentGpuState
      });
    });
  }

  // Tab 5: 网络 (VmNetworkSettingsView.cs — 3 Redesign Candidates + Legacy Reference)
  function renderNetworkTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    const liveHost = isLive ? serverAdapter.state.liveHostSnapshot : null;
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderNetworkWorkbench(host, {
        state,
        vm: getVm(),
        getVm,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        AVAILABLE_VSWITCHES: isLive ? liveHost?.switches || [] : undefined,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        renderDashboardSummary,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction,
        notifyParentNicState: () => {
          notifyParentHostState();
        }
      });
    });
  }

  // 高级 -> 引导顺序 (纯启动设备排序，单击设为首选 + 按住拖拽微调)
  function renderBootTab(host) {
    const flipReorder = (mutateFn) => {
      const before = new Map();
      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const r = el.getBoundingClientRect();
        before.set(el.dataset.bootId, { x: r.left, y: r.top });
      });

      mutateFn();
      renderBootTab(host);

      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const old = before.get(el.dataset.bootId);
        if (!old) return;
        const r = el.getBoundingClientRect();
        const dx = old.x - r.left;
        const dy = old.y - r.top;
        if (Math.abs(dx) > 0.5 || Math.abs(dy) > 0.5) {
          el.style.transition = 'none';
          el.style.transform = `translate(${dx}px, ${dy}px)`;
          el.getBoundingClientRect();
          el.style.transition = 'transform 280ms cubic-bezier(0.2, 0.85, 0.25, 1)';
          el.style.transform = '';
        }
      });
    };

    const vm = getVm();
    const persistBootOrder = (prevEntries) => {
      if (!serverAdapter.isLive || !vm || vm._empty) {
        showNotice('已应用');
        return;
      }
      serverAdapter
        .saveVmBootOrder(vm.id, state.bootEntries)
        .then(() => showNotice('启动顺序已保存'))
        .catch((err) => {
          state.bootEntries = prevEntries;
          renderBootTab(host);
          showNotice(err?.message || '保存启动顺序失败', 'error');
        });
    };

    if (!Array.isArray(state.bootEntries) || state.bootEntries.length === 0) {
      host.innerHTML = `
        <div class="boot-cascade-list">
          <div style="opacity:0.6;font-size:13px;padding:14px 16px;">暂无可配置启动设备</div>
        </div>
      `;
      return;
    }

    const bootLocked = (vm?.generation === 1 || vm?.gen === 1) && Boolean(vm?.running);
    const itemsHtml = state.bootEntries
      .map((b, idx) => {
        const isFirst = idx === 0;

        return `
          <div class="boot-cascade-row" data-boot-row="${idx}">
            <div class="boot-order-item${isFirst ? ' is-primary' : ''}${bootLocked ? ' is-locked' : ''}" data-boot-id="${escapeHtmlText(b.id)}" data-boot-idx="${idx}" ${bootLocked ? 'title="需要先关闭虚拟机"' : ''}>
              <span class="fi boot-order-icon">${b.glyph}</span>
              <div class="boot-order-text">
                <span class="boot-order-name">${escapeHtmlText(b.name)}</span>
                <span class="boot-order-desc">${escapeHtmlText(b.description)}</span>
              </div>
              <span class="fi boot-order-handle" aria-hidden="true">&#xE700;</span>
            </div>
          </div>
        `;
      })
      .join('');

    host.innerHTML = `
      <div class="boot-cascade-list">
        <div class="boot-order-group">${itemsHtml}</div>
      </div>
    `;

    if (bootLocked) return;

    host.querySelectorAll('[data-boot-idx]').forEach((card) => {
      const startIdx = Number(card.getAttribute('data-boot-idx'));
      card.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;

        const startY = e.clientY;
        let dragging = false;
        let currentIdx = startIdx;
        const rows = Array.from(host.querySelectorAll('[data-boot-row]'));
        const rects = rows.map((r) => r.getBoundingClientRect());
        const stride = rects.length > 1 ? rects[1].top - rects[0].top : rects[0].height + 10;
        const minDy = -startIdx * stride;
        const maxDy = (state.bootEntries.length - 1 - startIdx) * stride;

        const onMove = (ev) => {
          const rawDy = ev.clientY - startY;
          if (!dragging && Math.abs(rawDy) < 5) return;

          if (!dragging) {
            dragging = true;
            card.setPointerCapture(e.pointerId);
            card.classList.add('is-dragging');
            card.style.transition = 'none';
          }

          const dy = Math.max(minDy, Math.min(maxDy, rawDy));
          card.style.transform = `translateY(${dy}px) scale(1.012)`;
          const targetIdx = Math.max(0, Math.min(state.bootEntries.length - 1, startIdx + Math.round(dy / stride)));

          if (targetIdx !== currentIdx) {
            currentIdx = targetIdx;
            rows.forEach((row, i) => {
              if (i === startIdx) return;
              let shift = 0;
              if (startIdx < currentIdx && i > startIdx && i <= currentIdx) shift = -stride;
              else if (startIdx > currentIdx && i >= currentIdx && i < startIdx) shift = stride;
              const inner = row.querySelector('[data-boot-id]');
              if (inner) {
                inner.style.transition = 'transform 200ms cubic-bezier(0.2, 0.85, 0.25, 1)';
                inner.style.transform = shift ? `translateY(${shift}px)` : '';
              }
            });
          }
        };

        const onUp = () => {
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', onUp);
          window.removeEventListener('pointercancel', onUp);

          if (!dragging) {
            if (startIdx > 0) {
              const prevEntries = structuredClone(state.bootEntries);
              flipReorder(() => {
                const [moved] = state.bootEntries.splice(startIdx, 1);
                state.bootEntries.unshift(moved);
              });
              persistBootOrder(prevEntries);
            }
            return;
          }

          card.classList.remove('is-dragging');
          if (currentIdx !== startIdx) {
            const prevEntries = structuredClone(state.bootEntries);
            flipReorder(() => {
              const [moved] = state.bootEntries.splice(startIdx, 1);
              state.bootEntries.splice(currentIdx, 0, moved);
            });
            persistBootOrder(prevEntries);
          } else {
            card.style.transition = 'transform 180ms cubic-bezier(0.2, 0.85, 0.25, 1)';
            card.style.transform = '';
            rows.forEach((row, i) => {
              if (i !== startIdx) {
                const inner = row.querySelector('[data-boot-id]');
                if (inner) inner.style.transform = '';
              }
            });
          }
        };

        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', onUp);
        window.addEventListener('pointercancel', onUp);
      });
    });
  }

  // 设备 -> vTPM (虚拟可信平台模块 + 密钥保护器)
  function renderVtpmTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderVtpmWorkbench(host, {
        state,
        vm: getVm(),
        getVm,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        INITIAL_VTPM_BY_VM: isLive ? (state.vtpmByVm || {}) : INITIAL_VTPM_BY_VM,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  // 控制台 (VmConsoleSupportService + VmDisplaySettingsService)
  function renderConsoleTab(host) {
    if (host._consoleHostClickHandler) {
      host.removeEventListener('click', host._consoleHostClickHandler);
      host._consoleHostClickHandler = null;
    }

    const vm = getVm();
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const consoleLockedByShield = !isGen1 && Boolean(state.advSettings.shielding);
    const consoleOn = !consoleLockedByShield && Boolean(state.advSettings.consoleSupport);
    const enhancedBlockedReason = isGen1
      ? '第 1 代虚拟机仅支持基本会话，无法配置增强会话资源'
      : consoleLockedByShield
        ? '已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式'
        : !consoleOn
          ? '已关闭“启用控制台”，开启控制台后才可使用增强会话'
          : '';
    const enhancedLocked = Boolean(enhancedBlockedReason);
    const showExternal = state.showExtensionEntries && (serverAdapter.state.mode === 'demo' || serverAdapter.isLive);
    if (!showExternal && state.consoleSubTab === 'external') state.consoleSubTab = 'general';
    const consoleSubTab = state.consoleSubTab || 'general';
    const resPresets = [
      '默认',
      '3840 x 2160',
      '2560 x 1440',
      '1920 x 1200',
      '1920 x 1080',
      '1600 x 900',
      '1366 x 768',
      '1280 x 1024',
      '1280 x 720',
      '1024 x 768',
      '800 x 600'
    ];
    const resItems = resPresets
      .map(
        (r) =>
          `<button type="button" class="winui-combo-item ${state.advSettings.resolution === r ? 'is-selected' : ''}" data-console-res-preset="${escapeHtmlText(r)}" role="option" aria-selected="${state.advSettings.resolution === r}"><span>${escapeHtmlText(r)}</span></button>`
      )
      .join('');

    const consoleToggleLocked = isGen1 || consoleLockedByShield || Boolean(vm?.running);
    const resLocked = consoleLockedByShield || !consoleOn || Boolean(vm?.running);
    const basicBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${consoleToggleLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${renderSettingLabelHtml(
              '启用控制台',
              '关闭后会移除虚拟显示与键鼠，基本会话与增强会话将不可用，适合改用 RDP、SSH 或 GPU 直通串流',
              isGen1
                ? '仅支持第 2 代虚拟机'
                : consoleLockedByShield
                  ? '已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用'
                  : vm?.running
                    ? '需要先关闭虚拟机'
                    : '',
              isGen1 ? 'hard' : 'action'
            )}
            <div class="winui-switch ${consoleOn ? 'on' : ''}${consoleToggleLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleSupport"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('断开时锁屏', '关闭控制台连接窗口时，自动锁定虚拟机内的系统')}
            <div class="winui-switch ${state.advSettings.lockOnDisconnect ? 'on' : ''}" data-setting-key="lockOnDisconnect"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${resLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${renderSettingLabelHtml(
              '默认分辨率',
              '控制台使用基本会话时的默认窗口分辨率',
              consoleLockedByShield
                ? '已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台'
                : !consoleOn
                  ? '已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率'
                  : vm?.running
                    ? '需要先关闭虚拟机'
                    : ''
            )}
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              <div class="winui-combo" id="consoleResCombo">
                <div class="console-res-field">
                  <input
                    type="text"
                    class="winui-textbox console-res-input"
                    id="consoleResInput"
                    value="${!consoleOn ? '' : escapeHtmlText(state.advSettings.resolution || '默认')}"
                    placeholder="${!consoleOn ? '未启用控制台' : '默认 或 宽 x 高'}"
                    autocomplete="off"
                    ${resLocked ? 'disabled' : ''}
                  />
                  <button
                    type="button"
                    class="winui-btn console-res-preset-btn"
                    id="consoleResPresetBtn"
                    title="选择常用分辨率"
                    aria-haspopup="listbox"
                    aria-expanded="false"
                    ${resLocked ? 'disabled' : ''}
                  >
                    <span class="fi winui-combo-chevron" style="font-size:11px;">&#xE70D;</span>
                  </button>
                </div>
                <div class="winui-combo-flyout" id="consoleResFlyout" role="listbox" hidden>${resItems}</div>
              </div>
              <button class="winui-btn accent" id="consoleResApplyBtn" type="button" ${resLocked ? 'disabled' : ''}>应用</button>
            </div>
          </div>
        </div>
      </div>
    `;

    const enhancedNoticeHtml = enhancedBlockedReason
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status" style="margin-bottom:10px;">
          <span class="winui-floating-banner-badge is-warning"><span class="fi">&#xF13C;</span></span>
          <div class="winui-floating-banner-text">${escapeHtmlText(enhancedBlockedReason)}</div>
        </div>
      `
      : '';

    const enhancedBodyHtml = `
      ${enhancedNoticeHtml}
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${enhancedLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${renderSettingLabelHtml(
              '增强会话剪贴板共享',
              '允许在增强会话中与虚拟机同步剪贴板内容，修改将在下次连接或重连增强会话时生效',
              enhancedBlockedReason,
              isGen1 ? 'hard' : 'action'
            )}
            <div class="winui-switch ${!enhancedLocked && state.advSettings.consoleClipboard !== false ? 'on' : ''}${enhancedLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleClipboard"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
      </div>
    `;

    const vmAutoOpen = getVmAutoOpenConsole(vm);
    const vmDefaultMode = getVmDefaultConsoleMode(vm);
    const showExternalPref = Boolean(state.showExtensionEntries || vmDefaultMode === 'External');
    const generalBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${renderSettingLabelHtml(
              '默认控制台会话',
              '点击连接或自动打开控制台时默认使用的会话模式'
            )}
            <div class="isa-pill-track ${showExternalPref ? 'cols-3' : ''}" id="consoleDefaultSessionSeg" style="width:${showExternalPref ? 288 : 220}px;flex-shrink:0;" role="radiogroup" aria-label="默认控制台会话">
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpBasic' ? 'active' : ''}" data-console-val="RdpBasic">基本会话</button>
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpEnhanced' ? 'active' : ''}" data-console-val="RdpEnhanced">增强会话</button>
              ${showExternalPref ? `<button type="button" class="isa-pill-btn ${vmDefaultMode === 'External' ? 'active' : ''}" data-console-val="External">极致会话</button>` : ''}
            </div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('启动虚拟机后自动打开控制台', '')}
            <div class="winui-switch ${vmAutoOpen ? 'on' : ''}" id="consoleAutoOpenSwitch" data-custom-switch="true" role="switch" aria-label="启动虚拟机后自动打开控制台" aria-checked="${vmAutoOpen}" tabindex="0">
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    host.innerHTML = `
      <div style="padding:4px 24px 24px 24px;">
        <div class="st-pivot-track" role="tablist" style="margin-bottom:12px;">
          <button
            class="st-pivot-btn ${consoleSubTab === 'general' ? 'active' : ''}"
            data-console-subtab="general"
            id="consoleSubGeneralBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'general'}"
          >
            <span class="fi" style="font-size:15px;">&#xE713;</span>
            <span>${state.uiLang === 'en' ? 'General' : '通用'}</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'basic' ? 'active' : ''}"
            data-console-subtab="basic"
            id="consoleSubBasicBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'basic'}"
          >
            <span class="fi" style="font-size:15px;">&#xE7F4;</span>
            <span>基本会话</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'enhanced' ? 'active' : ''}"
            data-console-subtab="enhanced"
            id="consoleSubEnhancedBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'enhanced'}"
          >
            <span class="fi" style="font-size:15px;">&#xE839;</span>
            <span>增强会话</span>
          </button>
          ${showExternal ? `
          <button class="st-pivot-btn ${consoleSubTab === 'external' ? 'active' : ''}" data-console-subtab="external" type="button" role="tab"
            aria-selected="${consoleSubTab === 'external'}">
            <span class="fi" style="font-size:15px;">&#xEC4A;</span>
            <span>${state.uiLang === 'en' ? 'Extreme session' : '极致会话'}</span>
          </button>` : ''}
        </div>
        ${consoleSubTab === 'general' ? generalBodyHtml : consoleSubTab === 'external' ? '<div class="isa-grid-2x2" data-external-display></div>' : consoleSubTab === 'enhanced' ? enhancedBodyHtml : basicBodyHtml}
      </div>
    `;

    host.querySelectorAll('[data-console-subtab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        const nextSub = btn.dataset.consoleSubtab;
        if (state.consoleSubTab === nextSub) return;
        state.consoleSubTab = nextSub;
        host.scrollTop = 0;
        renderSettingsArea();
      });
    });

    if (showExternal && serverAdapter.isLive && vm?.running) {
      const extBtn = host.querySelector('[data-console-subtab="external"]');
      if (extBtn) {
        const token = settingsRenderToken;
        const origin = serverAdapter.client.baseUrl;
        const setExtAvailable = (ok) => {
          extBtn.disabled = !ok;
          extBtn.style.opacity = ok ? '' : '0.45';
          extBtn.title = ok ? '' : (state.uiLang === 'en' ? 'No available Extreme session extension service was detected.' : '未检测到可用的极致会话扩展服务');
        };
        setExtAvailable(false);
        serverAdapter.client.consoleDevices(vm.id, 'display', AbortSignal.timeout(5000))
          .then((list) => {
            if (token !== settingsRenderToken || !extBtn.isConnected || !serverAdapter.isLive || serverAdapter.client.baseUrl !== origin) return;
            setExtAvailable(Boolean(list));
          })
          .catch(() => {
            if (token !== settingsRenderToken || !extBtn.isConnected) return;
            setExtAvailable(false);
            if (state.consoleSubTab === 'external') {
              state.consoleSubTab = 'general';
              renderSettingsArea();
            }
          });
      }
    }

    if (consoleSubTab === 'general') {
      const autoSwitch = host.querySelector('#consoleAutoOpenSwitch');
      const toggleAutoOpen = () => {
        setVmAutoOpenConsole(vm?.id, !getVmAutoOpenConsole(vm));
        renderSettingsArea();
      };
      autoSwitch?.addEventListener('click', toggleAutoOpen);
      autoSwitch?.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggleAutoOpen();
        }
      });
      host.querySelectorAll('#consoleDefaultSessionSeg [data-console-val]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const nextMode = btn.getAttribute('data-console-val') || 'RdpBasic';
          setVmDefaultConsoleMode(vm?.id, nextMode);
          renderSettingsArea();
          consoleCtrl?.syncVmState?.();
          showNotice('已更新默认控制台会话', 'success');
        });
      });
      return;
    }

    if (consoleSubTab === 'external') {
      const grid = host.querySelector('[data-external-display]');
      if (serverAdapter.isLive) {
        renderExtensionDevice(grid, 'display', settingsRenderToken);
        return;
      }
      const en = state.uiLang === 'en';
      if (!vm.running) {
        const notice = document.createElement('div');
        notice.className = 'winui-floating-banner is-inline is-info span-2';
        notice.setAttribute('role', 'status');
        const msg = en
          ? 'Extreme session display and transfer settings are available while the virtual machine is running.'
          : '虚拟机运行时可调整极致会话显示与传输设置';
        notice.innerHTML = `<span class="winui-floating-banner-badge is-info"><span class="fi">&#xE946;</span></span><span>${escapeHtmlText(msg)}</span>`;
        grid.append(notice);
        return;
      }
      state.demoDisplayPreferences ??= new Map();
      const prefs = state.demoDisplayPreferences.get(vm.id) ?? { refresh: '60 Hz', transport: 'Auto' };
      state.demoDisplayPreferences.set(vm.id, prefs);
      function addChoice(label, key, choices) {
        const card = document.createElement('div');
        card.className = 'isa-card uniform-1row span-2';
        const row = document.createElement('label');
        row.className = 'isa-card-row';
        const title = document.createElement('span');
        title.className = 'setting-label-title';
        title.textContent = label;
        const select = document.createElement('select');
        select.className = 'isa-select';
        for (const [value, text] of choices) select.add(new Option(text, value));
        select.value = prefs[key];
        select.onchange = () => { prefs[key] = select.value; };
        row.append(title, select);
        card.append(row);
        grid.append(card);
      }
      addChoice(en ? 'Refresh rate' : '刷新率', 'refresh', [['60 Hz', '60 Hz'], ['144 Hz', '144 Hz']]);
      addChoice(en ? 'Transport mode' : '传输模式', 'transport', [['Auto', en ? 'Auto' : '自动'], ['CPU', 'CPU'], ['GPU', 'GPU']]);
      return;
    }
    if (consoleSubTab !== 'basic') return;

    const resCombo = host.querySelector('#consoleResCombo');
    const resInput = host.querySelector('#consoleResInput');
    const resPresetBtn = host.querySelector('#consoleResPresetBtn');
    const resFlyout = host.querySelector('#consoleResFlyout');

    const closeResFlyout = () => {
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      resFlyout.hidden = true;
      resCombo.classList.remove('is-open');
      resPresetBtn.setAttribute('aria-expanded', 'false');
    };

    const syncResPresetSelection = (val) => {
      resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
        const selected = item.getAttribute('data-console-res-preset') === val;
        item.classList.toggle('is-selected', selected);
        item.setAttribute('aria-selected', String(selected));
      });
    };

    const applyConsoleResolution = () => {
      if (!resInput) return;
      const raw = resInput.value.trim();
      if (!raw) {
        showNotice('请输入有效分辨率，如 1280 x 720', 'error');
        return;
      }
      if (raw === '默认') {
        if (serverAdapter.isLive && vm && !vm._empty) {
          serverAdapter
            .saveConsoleSetting(vm.id, 'resolution', '默认')
            .then(() => {
              state.advSettings.resolution = '默认';
              resInput.value = '默认';
              syncResPresetSelection('默认');
              closeResFlyout();
              showNotice('控制台分辨率已保存至宿主机');
            })
            .catch((err) => showNotice(err?.message || '保存控制台分辨率失败', 'error'));
          return;
        }
        state.advSettings.resolution = '默认';
        resInput.value = '默认';
        syncResPresetSelection('默认');
        closeResFlyout();
        showNotice('已应用');
        return;
      }
      const parts = raw.split(/[xX×*,\s]+/).filter(Boolean);
      const width = parts.length === 2 && /^\d+$/.test(parts[0]) ? Number(parts[0]) : NaN;
      const height = parts.length === 2 && /^\d+$/.test(parts[1]) ? Number(parts[1]) : NaN;
      if (!Number.isInteger(width) || !Number.isInteger(height)) {
        showNotice('请输入有效分辨率，如 1280 x 720', 'error');
        return;
      }
      if (width < 200 || width > 7680 || height < 200 || height > 4320) {
        showNotice('分辨率超出有效范围（宽 200 至 7680，高 200 至 4320）', 'error');
        return;
      }
      const normalized = `${width & ~1} x ${height & ~1}`;
      if (serverAdapter.isLive && vm && !vm._empty) {
        serverAdapter
          .saveConsoleSetting(vm.id, 'resolution', normalized)
          .then(() => {
            state.advSettings.resolution = normalized;
            resInput.value = normalized;
            syncResPresetSelection(normalized);
            closeResFlyout();
            showNotice('控制台分辨率已保存至宿主机');
          })
          .catch((err) => showNotice(err?.message || '保存控制台分辨率失败', 'error'));
        return;
      }
      state.advSettings.resolution = normalized;
      resInput.value = normalized;
      syncResPresetSelection(normalized);
      closeResFlyout();
      showNotice('已应用');
    };

    resPresetBtn?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      const nextOpen = resFlyout.hidden;
      if (nextOpen) {
        syncResPresetSelection(resInput?.value.trim() || '');
        const btnRect = resPresetBtn.getBoundingClientRect();
        const hostRect = host.getBoundingClientRect();
        resFlyout.classList.toggle('is-up', hostRect.bottom - btnRect.bottom < 220);
        resFlyout.hidden = false;
        resCombo.classList.add('is-open');
        resPresetBtn.setAttribute('aria-expanded', 'true');
      } else {
        closeResFlyout();
      }
    });

    resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
      item.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = item.getAttribute('data-console-res-preset') || '默认';
        if (resInput) {
          resInput.value = val;
          resInput.focus();
        }
        syncResPresetSelection(val);
        closeResFlyout();
      });
    });

    host._consoleHostClickHandler = (e) => {
      if (resFlyout && !resFlyout.hidden && !resCombo?.contains(e.target)) {
        closeResFlyout();
      }
    };
    host.addEventListener('click', host._consoleHostClickHandler);

    resInput?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        applyConsoleResolution();
      } else if (e.key === 'Escape') {
        closeResFlyout();
      }
    });

    host.querySelector('#consoleResApplyBtn')?.addEventListener('click', applyConsoleResolution);
  }

  // 电源 (VmPowerService)
  function renderPowerTab(host) {
    const vm = getVm();
    const isRunning = Boolean(vm?.running);
    host.innerHTML = `
      <div style="padding:4px 24px 24px 24px;">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2${isRunning ? ' is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                '允许休眠',
                '向虚拟机开放 ACPI 休眠（S4）能力，允许虚拟机系统启用休眠或 Windows 快速启动',
                isRunning ? '需要先关闭虚拟机' : ''
              )}
              <div class="winui-switch ${state.advSettings.hibernation ? 'on' : ''}${isRunning ? ' disabled is-locked' : ''}" data-setting-key="hibernation"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row span-2">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('重启时关机', '当虚拟机内部请求重启时，改为直接关机而不是重新启动')}
              <div class="winui-switch ${state.advSettings.turnOffOnRestart ? 'on' : ''}" data-setting-key="turnOffOnRestart"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row span-2">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('电池透传', '将宿主机电池电量与充电状态同步给虚拟机')}
              <div class="winui-switch ${state.advSettings.batteryPassthrough ? 'on' : ''}" data-setting-key="batteryPassthrough"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
        </div>
      </div>
    `;
  }

  // 串口 (VmSerialPortSettingsView.cs — 对齐设备工作台风格)
  function renderSerialTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    const curVm = getVm();
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderSerialWorkbench(host, {
        state,
        vm: curVm,
        getVm,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        INITIAL_SERIAL_PORTS: isLive ? (state.serialPortsByVm?.[curVm?.id] || []) : INITIAL_SERIAL_PORTS,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  // 高级 -> 安全 (安全启动、状态与迁移加密、受防护模式，全部来自 VmSecurityService)
  function renderSecurityTab(host) {
    const vm = getVm();
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = Boolean(vm?.running);
    const adv = state.advSettings;
    const canEditShield = !isGen1 && !isRunning;
    const canEditEnc = canEditShield && !adv.shielding;
    const sbLocked = !canEditEnc;
    const sbValue = !isGen1 && adv.secureBoot ? adv.secureBootTemplate : 'off';
    const encOn = !isGen1 && Boolean(adv.encryptState);
    const shieldOn = !isGen1 && Boolean(adv.shielding);

    const sbChoices = [
      { value: 'off', label: '关闭' },
      { value: 'Microsoft Windows', label: 'Windows' },
      { value: 'Microsoft UEFI 证书颁发机构', label: 'UEFI / CA' },
      { value: '受防护的开源 VM', label: '受防护的开源 VM' }
    ];
    const sbPillsHtml = sbChoices
      .map(
        (c) =>
          `<button type="button" class="isa-pill-btn${sbValue === c.value ? ' active' : ''}" data-security-sb-val="${c.value}" ${sbLocked ? 'disabled' : ''}>${c.label}</button>`
      )
      .join('');

    const sbDesc = '决定开机时允许启动哪些系统：Windows 选 Windows，Linux 或第三方签名系统选 UEFI / CA，PE、macOS 或未签名系统选关闭';
    const sbReason = isGen1
      ? '仅第 2 代虚拟机支持安全启动'
      : isRunning
        ? '需要先关闭虚拟机'
        : adv.shielding
          ? '已由受防护模式锁定，需先关闭受防护模式才能更改'
          : '';
    const encDesc = '加密保存状态、快照内存文件以及跨宿主机实时迁移数据，开启时会自动启用 vTPM 并签发宿主机密钥';
    const encReason = isGen1
      ? '仅第 2 代虚拟机支持状态与迁移加密'
      : isRunning
        ? '需要先关闭虚拟机'
        : adv.shielding
          ? '已由受防护模式锁定开启'
          : '';
    const shieldDesc = '企业级隔离模式，会强制锁定安全启动、vTPM 与状态加密，并禁用控制台画面与增强会话，仅能通过 RDP 或 SSH 远程连接，个人单机通常无需开启';
    const shieldReason = isGen1
      ? '仅第 2 代虚拟机支持受防护模式'
      : isRunning
        ? '需要先关闭虚拟机'
        : '';
    const secReasonTone = isGen1 ? 'hard' : 'action';

    host.innerHTML = `
      <div style="padding:4px 24px 24px 24px;">
        <div class="settings-section-title${sbLocked ? ' is-disabled' : ''}" style="margin-top:0;">
          ${renderSettingLabelHtml('安全启动', sbDesc, sbReason, secReasonTone)}
        </div>
        <div class="isa-pill-track cols-4">
          ${sbPillsHtml}
        </div>
        <div class="isa-grid-2x2" style="margin-top:14px;">
          <div class="isa-card uniform-1row${canEditEnc ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('状态与迁移加密', encDesc, encReason, secReasonTone)}
              <div class="winui-switch ${encOn ? 'on' : ''}${canEditEnc ? '' : ' disabled is-locked'}" data-security-key="encryptState" data-custom-switch="true"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row${canEditShield ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('受防护模式', shieldDesc, shieldReason, secReasonTone)}
              <div class="winui-switch ${shieldOn ? 'on' : ''}${canEditShield ? '' : ' disabled is-locked'}" data-security-key="shielding" data-custom-switch="true"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    host.querySelectorAll('[data-security-sb-val]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (sbLocked) return;
        const val = btn.getAttribute('data-security-sb-val');
        const prevSb = adv.secureBoot;
        const prevTpl = adv.secureBootTemplate;
        if (val === 'off') {
          adv.secureBoot = false;
        } else {
          adv.secureBoot = true;
          adv.secureBootTemplate = val;
        }
        renderSecurityTab(host);
        bindSettingsHostControls(host);
        if (serverAdapter.isLive && vm && !vm._empty) {
          try {
            if (val === 'off') {
              await serverAdapter.saveSecuritySetting(vm.id, 'secureBoot', false);
            } else {
              if (!prevSb) await serverAdapter.saveSecuritySetting(vm.id, 'secureBoot', true);
              await serverAdapter.saveSecuritySetting(vm.id, 'secureBootTemplate', val);
            }
            showNotice('安全启动设置已保存至宿主机');
          } catch (err) {
            adv.secureBoot = prevSb;
            adv.secureBootTemplate = prevTpl;
            renderSecurityTab(host);
            bindSettingsHostControls(host);
            showNotice(err?.message || '保存安全启动设置失败', 'error');
          }
          return;
        }
        showNotice('已应用');
      });
    });

    host.querySelectorAll('[data-security-key]').forEach((sw) => {
      sw.addEventListener('click', async () => {
        const key = sw.dataset.securityKey;
        if (key === 'encryptState') {
          if (!canEditEnc) return;
          const next = !adv.encryptState;
          if (serverAdapter.isLive && vm && !vm._empty) {
            try {
              await serverAdapter.saveSecuritySetting(vm.id, 'encryptState', next);
              renderSecurityTab(host);
              bindSettingsHostControls(host);
              showNotice('加密设置已保存至宿主机');
            } catch (err) {
              showNotice(err?.message || '保存加密设置失败', 'error');
            }
            return;
          }
          adv.encryptState = next;
          if (adv.encryptState) {
            adv.tpmEnabled = true;
            const mod = devicesMod || (await loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(state, vm, INITIAL_VTPM_BY_VM);
          }
        } else if (key === 'shielding') {
          if (!canEditShield) return;
          const next = !adv.shielding;
          if (serverAdapter.isLive && vm && !vm._empty) {
            try {
              await serverAdapter.saveSecuritySetting(vm.id, 'shielding', next);
              renderSecurityTab(host);
              bindSettingsHostControls(host);
              showNotice('受防护模式已保存至宿主机');
            } catch (err) {
              showNotice(err?.message || '保存受防护模式失败', 'error');
            }
            return;
          }
          adv.shielding = next;
          if (adv.shielding) {
            adv.secureBoot = true;
            adv.tpmEnabled = true;
            const mod = devicesMod || (await loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(state, vm, INITIAL_VTPM_BY_VM);
            adv.encryptState = true;
            adv.consoleSupport = false;
          }
        }
        if (state.navTarget === 'vm' && state.activeTabKey === 'advanced' && state.advancedSubKey === 'security') {
          renderSecurityTab(host);
          bindSettingsHostControls(host);
          showNotice('已应用');
        }
      });
    });
  }

  // 高级 -> 其他 (PCIe 设备引导 + 完整 SCSI 命令集)
  function renderCompatTab(host) {
    const vm = getVm();
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = Boolean(vm?.running);
    const adv = state.advSettings;
    const pcieCfg = ((state.pcieSettingsByVm ??= {})[vm.id] ??= { emulationEnabled: true, topology: '0', bootVpci: false });
    const canEditPcieBoot = !isGen1 && !isRunning;
    const bootVpciOn = !isGen1 && Boolean(pcieCfg.bootVpci);
    const isShielded = !isGen1 && Boolean(adv.shielding);
    const vbsOptOutOn = Boolean(adv.vbsOptOut);
    const fullScsiOn = Boolean(adv.fullScsi);
    const canEditFullScsi = isGen1 || fullScsiOn || (!isShielded && vbsOptOutOn);

    const bootVpciDesc = '允许第 2 代虚拟机在 UEFI 启动阶段加载直通 PCIe 设备的驱动并从中引导系统';
    const bootVpciReason = isGen1
      ? '仅第 2 代虚拟机支持通过 UEFI 加载 vPCI 驱动引导'
      : isRunning
        ? '需要先关闭虚拟机'
        : '';

    const fullScsiDesc = '仅对挂载到虚拟 SCSI 控制器的物理直通磁盘生效，对普通 VHDX 虚拟磁盘和 PCIe 设备直通无效。关闭命令过滤后，可供虚拟机读取 SMART 信息或使用阵列等存储管理工具，平时建议保持关闭。';
    const fullScsiReason = !canEditFullScsi
      ? isShielded
        ? '已在“高级 → 安全”开启受防护模式，需先关闭受防护模式并前往“设备 → vTPM”开启“禁用 VBS”'
        : isRunning
          ? '需先关闭虚拟机，再前往“设备 → vTPM”开启“禁用 VBS”后才能启用'
          : '需先前往“设备 → vTPM”开启“禁用 VBS”后才能启用'
      : '';

    host.innerHTML = `
      <div style="padding:4px 24px 24px 24px;">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2${canEditPcieBoot ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('PCIe 设备引导', bootVpciDesc, bootVpciReason, isGen1 ? 'hard' : 'action')}
              <div class="winui-switch ${bootVpciOn ? 'on' : ''}${canEditPcieBoot ? '' : ' disabled is-locked'}" data-compat-key="bootVpci" data-custom-switch="true"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row span-2${canEditFullScsi ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('启用完整 SCSI 命令集', fullScsiDesc, fullScsiReason)}
              <div class="winui-switch ${fullScsiOn ? 'on' : ''}${canEditFullScsi ? '' : ' disabled is-locked'}" data-compat-key="fullScsi" data-custom-switch="true"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row span-2${isRunning ? ' is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                '开机数字小键盘',
                '开机时默认开启 NumLock，避免连接控制台时同步关闭宿主机小键盘',
                isRunning ? '需要先关闭虚拟机' : ''
              )}
              <div class="winui-switch ${adv.numLock ? 'on' : ''}${isRunning ? ' disabled is-locked' : ''}" data-setting-key="numLock"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    host.querySelectorAll('[data-compat-key]').forEach((sw) => {
      sw.addEventListener('click', () => {
        const key = sw.dataset.compatKey;
        let nextVal = false;
        if (key === 'bootVpci') {
          if (!canEditPcieBoot) return;
          pcieCfg.bootVpci = !pcieCfg.bootVpci;
          nextVal = pcieCfg.bootVpci;
        } else if (key === 'fullScsi') {
          if (!canEditFullScsi) return;
          adv.fullScsi = !adv.fullScsi;
          nextVal = adv.fullScsi;
        }
        renderCompatTab(host);
        bindSettingsHostControls(host);
        if (serverAdapter.isLive && vm && !vm._empty) {
          serverAdapter
            .saveCompatSetting(vm.id, key, nextVal)
            .then(() => showNotice('兼容设置已保存至宿主机'))
            .catch((err) => {
              if (key === 'bootVpci') pcieCfg.bootVpci = !nextVal;
              else if (key === 'fullScsi') adv.fullScsi = !nextVal;
              renderCompatTab(host);
              bindSettingsHostControls(host);
              showNotice(err?.message || '保存兼容设置失败', 'error');
            });
          return;
        }
        showNotice('已应用');
      });
    });
  }

  // Tab 9: PCIe (对齐存储物理磁盘直通交互：单机列表 + 全局设备池)
  function renderPcieTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    const liveHost = isLive ? serverAdapter.state.liveHostSnapshot : null;
    const curVm = getVm();
    runLazyHostRender(host, renderToken, devicesMod, loadDevicesMod, (mod) => {
      mod.renderPcieWorkbench(host, {
        state,
        vm: curVm,
        getVm,
        vmItems: activeVms,
        isLive,
        serverAdapter: isLive ? serverAdapter : null,
        refreshVm: isLive ? (id) => serverAdapter.loadVmDetails(id, true) : null,
        HOST_PCIE_DEVICES: isLive ? liveHost?.pcieDevices || [] : HOST_PCIE_DEVICES,
        livePcieDevices: isLive ? (state.pcieDevicesByVm?.[curVm?.id] || []) : undefined,
        renderTitleFirstKvItemHtml,
        renderSettingLabelHtml,
        showNotice,
        onLayoutNeeded: layoutDynamicGrids,
        bindHostControls: bindSettingsHostControls,
        setPageTabsTrailingAction
      });
    });
  }

  function renderCheckpointsTab(host, renderToken = settingsRenderToken) {
    const isLive = serverAdapter.isLive;
    runLazyHostRender(
      host,
      renderToken,
      checkpointMod,
      loadCheckpointMod,
      (mod) => mod.renderCheckpointWorkbench(host, {
        state,
        isLive,
        initialNodes: isLive ? state.checkpointNodes : CHECKPOINT_NODES,
        onCheckpointAction: isLive ? (action, payload) => serverAdapter.executeCheckpointAction(getVm()?.id, action, payload) : null,
        onCheckpointError: (msg) => showNotice(msg, 'error')
      }),
      true
    );
  }

  // Switch between OverviewScroll and SettingsArea, and sync bottom workbench bar
  function renderActiveWorkspace() {
    if ((state.activeTabKey !== 'checkpoints' || state.navTarget !== 'vm') && state.checkpointFullscreen) {
      state.checkpointFullscreen = false;
      winEl.classList.remove('is-cp-fullscreen');
    }
    notifyParentHostState();
    setPageTabsTrailingAction('', null);
    const overviewScroll = document.getElementById('vmOverviewScroll');
    const settingsArea = document.getElementById('vmSettingsArea');
    const isOverview = state.activeTabKey === 'overview';
    if (overviewScroll && settingsArea) {
      overviewScroll.hidden = !isOverview;
      settingsArea.hidden = isOverview;
    }
    if (isOverview) {
      renderOverview();
    } else {
      renderSettingsArea();
    }
    requestAnimationFrame(layoutDynamicGrids);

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

    notifyParentGpuState();
  }

  function switchNavigationTarget(target) {
    state.navTarget = target;
    document.querySelectorAll('[data-nav-target]').forEach((item) => {
      item.classList.toggle('selected', item.getAttribute('data-nav-target') === target);
    });
    const minimalTitle = document.getElementById('minimalNavTitle');
    if (minimalTitle) {
      minimalTitle.textContent = target === 'host' ? '宿主机' : target === 'remote' ? '远程' : target === 'settings' ? '应用设置' : '虚拟机';
    }
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (navView) navView.classList.remove('minimal-open');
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
      if (target === 'settings') renderAppSettingsPage();
    }
    if (target !== 'host') {
      document.getElementById('winuiWindow')?.classList.remove('is-host-topo-fullscreen');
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
    syncTelemetryTarget();
    renderActiveWorkspace();
  }

  async function executePowerCommand(vm, actionName) {
    if (!vm || vm._empty) return;
    if (serverAdapter.isLive) {
      try {
        await serverAdapter.executeVmPower(vm.id, actionName);
        showNotice(`已提交电源指令：${vm.name}`);
      } catch (err) {
        showNotice(err?.message || '电源操作失败', 'error');
      }
      return;
    }
    if (actionName === 'Start') vm.running = true;
    else if (actionName === 'Stop' || actionName === 'TurnOff' || actionName === 'Save' || actionName === 'Suspend') vm.running = false;
    else vm.running = true;
    notifyParentHostState();
    renderVmList();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  function toggleVmPower() {
    const vm = getVm();
    if (!vm || vm._empty) return;
    const nextAction = !vm.running
      ? 'Start'
      : String(state.defaultPowerAction || 'Shutdown').toLowerCase() === 'save'
        ? 'Save'
        : 'Stop';
    void executePowerCommand(vm, nextAction);
  }

  // Bind Top-level UI Events
  document.getElementById('paneToggleBtn')?.addEventListener('click', () => {
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (!navView) return;
    if (navView.classList.contains('minimal')) {
      const open = navView.classList.toggle('minimal-open');
      if (backdrop) backdrop.hidden = !open;
    } else {
      navView.classList.toggle('compact');
      layoutDynamicGrids();
      setTimeout(layoutDynamicGrids, 180);
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) requestAnimationFrame(() => ensureSelectedTabVisible(bar));
    }
  });

  document.getElementById('navDrawerBackdrop')?.addEventListener('click', () => {
    const navView = document.getElementById('winuiNavView');
    const backdrop = document.getElementById('navDrawerBackdrop');
    if (navView) navView.classList.remove('minimal-open');
    if (backdrop) backdrop.hidden = true;
  });

  document.querySelectorAll('[data-nav-target]').forEach((item) => {
    item.addEventListener('click', () => {
      switchNavigationTarget(item.getAttribute('data-nav-target'));
    });
  });

  let vmAddCreateStepTimer = null;
  let vmAddCreateTickTimer = null;

  function clearVmAddCreationTimers() {
    if (vmAddCreateStepTimer !== null) {
      clearTimeout(vmAddCreateStepTimer);
      vmAddCreateStepTimer = null;
    }
    if (vmAddCreateTickTimer !== null) {
      clearInterval(vmAddCreateTickTimer);
      vmAddCreateTickTimer = null;
    }
  }

  function cancelVmAddCreation(resetStepTo) {
    clearVmAddCreationTimers();
    state.vmAddCreate.runToken += 1;
    state.vmAddCreate.status = 'idle';
    state.vmAddCreate.loopPreview = false;
    if (typeof cancelVmAddInstall === 'function' && (typeof resetStepTo !== 'number' || resetStepTo < 4)) {
      cancelVmAddInstall();
    }
    if (typeof resetStepTo === 'number') {
      state.vmAddStep = resetStepTo;
      if (resetStepTo < 3) {
        state.vmAddCompareAll = false;
        state.vmAddCompareFlowIcons = false;
      }
    }
  }

  let vmAddInstallTimers = [];
  let vmAddInstallTick = null;

  function releaseLiveCreationReceipt() {
    const handle = state.vmAddCreate?.liveCreationReceipt?.$handle;
    if (handle && serverAdapter?.releaseHandle) {
      void serverAdapter.releaseHandle(handle);
    }
    if (state.vmAddCreate) state.vmAddCreate.liveCreationReceipt = null;
  }

  function resolveSecureBootTemplateGuid(templateVal, templates = []) {
    const clean = String(templateVal || '').trim();
    if (!clean) return null;
    if (/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(clean)) {
      return clean;
    }
    const presetMap = {
      MicrosoftWindows: '1734c6e8-3154-4dda-ba5f-a874cc483422',
      MicrosoftUEFICertificateAuthority: '272e7447-90a4-4563-a4b9-8e4ab00526ce',
      OpenSourceShieldedVM: '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3'
    };
    const hit = (Array.isArray(templates) ? templates : []).find((t) => {
      const name = String(t?.Name ?? t?.name ?? '').toLowerCase();
      if (clean === 'MicrosoftWindows') return name.includes('microsoft windows');
      if (clean === 'MicrosoftUEFICertificateAuthority') return name.includes('uefi');
      if (clean === 'OpenSourceShieldedVM') return name.includes('shielded') || name.includes('open source') || name.includes('开源');
      return false;
    });
    const resolvedId = hit?.Id ?? hit?.id;
    return resolvedId ? String(resolvedId) : (presetMap[clean] || null);
  }

  function getLiveSwitchList() {
    const mapSwitches = state.vmAddLiveOptions?.switches;
    if (mapSwitches && typeof mapSwitches === 'object' && !Array.isArray(mapSwitches)) {
      const list = Object.entries(mapSwitches)
        .filter(([id]) => Boolean(id))
        .map(([id, name]) => ({ id: String(id), name: String(name || id) }));
      if (list.length > 0) return list;
    }
    const snapSwitches = serverAdapter.state?.liveHostSnapshot?.switches;
    if (Array.isArray(snapSwitches)) {
      return snapSwitches
        .filter((s) => Boolean(s?.id))
        .map((s) => ({ id: String(s.id), name: String(s.name || s.id) }));
    }
    return [];
  }

  function ensureLiveVmCreationOptions() {
    if (!serverAdapter.isLive) return;
    const archText = String(
      serverAdapter.state?.liveHostSnapshot?.sys?.arch ||
      serverAdapter.client?.serverInfo?.osArchitecture ||
      ''
    );
    state.vmAddHostArch = /arm64|aarch64/i.test(archText) ? 'arm64' : 'x64';

    const curUrl = serverAdapter.client?.baseUrl || '';
    if (
      state.vmAddLiveOptionsPending ||
      (state.vmAddLiveOptions && state.vmAddLiveOptionsUrl === curUrl)
    ) {
      return;
    }
    state.vmAddLiveOptionsPending = true;
    void (async () => {
      try {
        const raw = await serverAdapter.getVmCreationOptions();
        if (!serverAdapter.isLive || serverAdapter.client?.baseUrl !== curUrl) return;
        const versionsRaw = raw?.Versions ?? raw?.versions ?? [];
        const isoTypesRaw = raw?.IsolationTypes ?? raw?.isolationTypes ?? ['Disabled'];
        const switchesRaw = raw?.Switches ?? raw?.switches ?? {};
        state.vmAddLiveOptions = {
          defaultVmPath: String(raw?.DefaultVmPath ?? raw?.defaultVmPath ?? ''),
          defaultVhdPath: String(raw?.DefaultVhdPath ?? raw?.defaultVhdPath ?? ''),
          versions: Array.isArray(versionsRaw) ? versionsRaw.map(String) : [],
          isolationSupported: Boolean(raw?.IsolationSupported ?? raw?.isolationSupported),
          isolationTypes: Array.isArray(isoTypesRaw) && isoTypesRaw.length > 0 ? isoTypesRaw.map(String) : ['Disabled'],
          switches: switchesRaw
        };
        state.vmAddLiveOptionsUrl = curUrl;
        if (!serverAdapter.state.secureBootTemplates) {
          serverAdapter.client
            .call('M:ExHyperV.Services.VmSecurityService.GetSecureBootTemplatesAsync', {}, {})
            .then((tpls) => {
              if (Array.isArray(tpls) && tpls.length > 0) serverAdapter.state.secureBootTemplates = tpls;
            })
            .catch(() => {});
        }
        if (state.vmAddOpen) renderVmAddView();
      } catch {
        // Fallback smoothly to snapshot defaults.
      } finally {
        state.vmAddLiveOptionsPending = false;
      }
    })();
  }

  function triggerLiveInstallMediaProbe(isoPath, generation = 2) {
    if (!serverAdapter.isLive || !isoPath || !String(isoPath).toLowerCase().endsWith('.iso')) return;
    const targetGen = Number(generation) === 1 ? 1 : 2;
    const prev = state.vmAddLiveProbe;
    if (prev && prev.isoPath === isoPath && prev.generation === targetGen && (prev.probe || prev.pending)) return;
    state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: true, probe: null, error: '' };
    void serverAdapter
      .probeInstallMedia(isoPath, targetGen)
      .then((probe) => {
        if (state.vmAddLiveProbe?.isoPath === isoPath && state.vmAddLiveProbe?.generation === targetGen) {
          state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: false, probe, error: '' };
          if (state.vmAddOpen && (state.vmAddStep === 2 || state.vmAddStep === 4)) {
            renderVmAddView();
          }
        }
      })
      .catch((err) => {
        if (state.vmAddLiveProbe?.isoPath === isoPath && state.vmAddLiveProbe?.generation === targetGen) {
          state.vmAddLiveProbe = { isoPath, generation: targetGen, pending: false, probe: null, error: err?.message || '无法解析 ISO 安装介质' };
        }
      });
  }

  function canUnattendInstall(d) {
    if (!d || d.sourceKind !== 'iso') return false;
    if ((d.osType || '') !== 'Windows') return false;
    const hint = `${d.sourceFile || ''} ${d.name || ''}`;
    if (/winpe|\bxp\b|2003|2000|\b98\b/i.test(hint)) return false;
    if (serverAdapter?.isLive) {
      const p = state.vmAddLiveProbe;
      if (p && p.isoPath === d.isoPath && p.probe) {
        const isSupported = p.probe.IsSupported ?? p.probe.isSupported;
        if (isSupported === false) return false;
        const eds = p.probe.Editions ?? p.probe.editions ?? [];
        if (Array.isArray(eds) && !eds.some((e) => (e.IsCompatible ?? e.isCompatible) && !(e.RequiresKeyWarning ?? e.requiresKeyWarning))) {
          return false;
        }
      }
    }
    return true;
  }

  function getIsoUnattendOptions(d, multiLangDemo = false) {
    if (serverAdapter?.isLive && state.vmAddLiveProbe?.isoPath === d?.isoPath && state.vmAddLiveProbe?.probe) {
      const rawEds = state.vmAddLiveProbe.probe.Editions ?? state.vmAddLiveProbe.probe.editions ?? [];
      const usable = (Array.isArray(rawEds) ? rawEds : [])
        .filter((e) => (e.IsCompatible ?? e.isCompatible) && !(e.RequiresKeyWarning ?? e.requiresKeyWarning))
        .map((e) => {
          const langsRaw = e.Languages ?? e.languages ?? ['zh-CN'];
          const langs = (Array.isArray(langsRaw) && langsRaw.length > 0 ? langsRaw : ['zh-CN']).map((l) => ({
            value: String(l),
            label: String(l)
          }));
          return {
            value: String(e.Index ?? e.index ?? 1),
            label: String(e.DisplayName ?? e.displayName ?? `映像 ${e.Index ?? 1}`),
            languages: langs,
            isSingleLanguage: Boolean(e.IsLanguageLocked ?? e.isLanguageLocked ?? (langs.length <= 1)),
            requiresPassword: Boolean(e.RequiresPassword ?? e.requiresPassword),
            isServerCore: Boolean(e.IsServerCore ?? e.isServerCore)
          };
        });
      if (usable.length > 0) {
        const selectedEd = usable.find((e) => e.value === String(state.vmAddInstall?.edition || '')) || usable[0];
        return {
          editions: usable,
          languages: selectedEd.languages,
          isSingleLanguage: selectedEd.isSingleLanguage,
          selectedMeta: selectedEd
        };
      }
    }
    const hint = `${d?.sourceFile || ''} ${d?.name || ''}`.toLowerCase();
    const isServer = d?.osKey === 'ws' || /server|\bws20\d\d\b/i.test(hint);
    const isWin10 = !isServer && (d?.osKey === 'win10' || /win(dows)?[\s._-]*10|\b(10586|14\d\d\d|16299|17134|17763|18362|18363|1904\d)\b/i.test(hint));
    const editions = isServer
      ? [
          { value: 'Windows Server 2025 Standard (桌面体验)', label: 'Windows Server 2025 Standard (桌面体验)' },
          { value: 'Windows Server 2025 Datacenter (桌面体验)', label: 'Windows Server 2025 Datacenter (桌面体验)' },
          { value: 'Windows Server 2025 Standard', label: 'Windows Server 2025 Standard (核心模式)' }
        ]
      : isWin10
        ? [
            { value: 'Windows 10 专业版', label: 'Windows 10 专业版' },
            { value: 'Windows 10 家庭版', label: 'Windows 10 家庭版' },
            { value: 'Windows 10 教育版', label: 'Windows 10 教育版' },
            { value: 'Windows 10 企业版', label: 'Windows 10 企业版' }
          ]
        : [
            { value: 'Windows 11 专业版', label: 'Windows 11 专业版' },
            { value: 'Windows 11 家庭版', label: 'Windows 11 家庭版' },
            { value: 'Windows 11 教育版', label: 'Windows 11 教育版' },
            { value: 'Windows 11 企业版', label: 'Windows 11 企业版' }
          ];
    const defaultLang = /en[-_]?us|english/i.test(hint)
      ? { value: 'en-US', label: '英语 (美国)' }
      : { value: 'zh-CN', label: '简体中文 (中国)' };
    const multiLanguages = [
      defaultLang,
      defaultLang.value === 'zh-CN' ? { value: 'en-US', label: '英语 (美国)' } : { value: 'zh-CN', label: '简体中文 (中国)' },
      { value: 'ja-JP', label: '日语 (日本)' }
    ];
    return {
      editions,
      languages: multiLangDemo ? multiLanguages : [defaultLang],
      isSingleLanguage: !multiLangDemo
    };
  }

  function validateVmAddUnattend(ins, computerName, selectedMeta = null) {
    const user = String(ins?.username || '').trim();
    if (!user) return '请输入本地管理员用户名';
    if (/[\\/"[\]:|<>+=;,?*]/.test(user) || /\.$/.test(user)) {
      return '用户名包含 Windows 不支持的特殊字符，请修改后继续';
    }
    const vmCompName = String(computerName || '').trim();
    if (vmCompName && user.toLowerCase() === vmCompName.toLowerCase()) {
      return '用户名不能与虚拟机名称相同，请更换用户名以免首次引导失败';
    }
    if (user.length > 20) return 'Windows 本地用户名最多支持 20 个字符';
    const isServerEdition = selectedMeta
      ? Boolean(selectedMeta.requiresPassword)
      : /server/i.test(String(ins?.edition || ''));
    if (isServerEdition && !String(ins?.password || '').trim()) {
      return 'Windows Server 无人值守安装必须设置管理员密码';
    }
    return '';
  }

  function ensureVmAddInstallDefaults() {
    const d = state.vmAddDraft;
    const ins = state.vmAddInstall;
    const probeKey = state.vmAddLiveProbe?.isoPath === d?.isoPath && state.vmAddLiveProbe?.probe ? 'live' : 'demo';
    const srcKey = `${d.sourceKind || ''}|${d.sourceFile || ''}|${d.osKey || ''}|${ins.multiLangDemo ? 'multi' : 'single'}|${probeKey}`;
    const opts = getIsoUnattendOptions(d, ins.multiLangDemo);
    const sourceChanged = ins.sourceKey !== srcKey;
    if (sourceChanged) {
      ins.sourceKey = srcKey;
    }
    if (!opts.editions.some((e) => e.value === String(ins.edition || ''))) {
      ins.edition = opts.editions[0].value;
    }
    const refreshed = getIsoUnattendOptions(d, ins.multiLangDemo);
    if (refreshed.isSingleLanguage || !refreshed.languages.some((l) => l.value === ins.language)) {
      ins.language = refreshed.languages[0].value;
    }
    const targetName = String(state.vmAddCreate.actualName || d.name || 'NewVM').trim();
    if (!String(ins.username || '').trim() || (sourceChanged && ins.username === 'Admin' && targetName.toLowerCase() === 'admin')) {
      ins.username = targetName.toLowerCase() === 'admin' ? 'LocalUser' : 'Admin';
    }
    return refreshed;
  }

  function clearVmAddInstallTimers() {
    vmAddInstallTimers.forEach((id) => clearTimeout(id));
    vmAddInstallTimers = [];
    if (vmAddInstallTick) {
      clearInterval(vmAddInstallTick);
      vmAddInstallTick = null;
    }
  }

  function cancelVmAddInstall() {
    clearVmAddInstallTimers();
    state.vmAddInstall.runToken += 1;
    state.vmAddInstall.phase = 'config';
    state.vmAddInstall.loopPreview = false;
    state.vmAddInstall.progress = 0;
    state.vmAddInstall.stageText = '';
    state.vmAddInstall.errorMessage = '';
  }

  function getVmAddInstallLiveScene(progress, editionLabel) {
    const pct = Number(progress) || 0;
    if (pct < 28) {
      return {
        key: 'uefi',
        className: 'scene-uefi',
        html: '<div class="vm-install-live-uefi-line">Press any key to boot from CD or DVD.....</div>'
      };
    }
    if (pct < 44) {
      return {
        key: 'boot',
        className: 'scene-boot',
        html: '<div class="vm-install-live-boot-logo"><span></span><span></span><span></span><span></span></div><div class="vm-install-live-spinner"></div>'
      };
    }
    if (pct < 84) {
      const setupPct = Math.max(1, Math.min(99, Math.round(((pct - 44) / 40) * 100)));
      const label = editionLabel || 'Windows 11';
      return {
        key: 'setup',
        className: 'scene-setup',
        setupPct,
        html: `<div class="vm-install-live-spinner"></div><div class="vm-install-live-title">正在安装 ${escapeHtmlText(label)}</div><div class="vm-install-live-pct" data-install-setup-pct>${setupPct}% 已完成</div><div class="vm-install-live-sub">你的电脑将重启几次，请稍候</div>`
      };
    }
    return {
      key: 'oobe',
      className: 'scene-oobe',
      html: '<div class="vm-install-live-spinner"></div><div class="vm-install-live-title">正在为你做好准备</div><div class="vm-install-live-sub">请不要关闭你的电脑</div>'
    };
  }

  function isVmAddInstallLiveExpanded(ins) {
    return Boolean(ins && ins.phase === 'installing' && ins.livePreview && (Number(ins.progress) || 0) >= 14);
  }

  function syncVmAddStep4LiveDom() {
    const root = document.getElementById('vmAddView');
    if (!root || !state.vmAddOpen || state.vmAddStep !== 4) return;
    const ins = state.vmAddInstall;
    const ratio = ins.phase === 'done'
      ? 1
      : Math.max(0.03, Math.min(0.97, (ins.progress || 3) / 100));
    const targetName = state.vmAddCreate.actualName || state.vmAddDraft.name || 'NewVM';
    const subEl = root.querySelector('[data-install-sub]');
    if (subEl) subEl.textContent = ins.phase === 'done'
      ? `已完成 ${targetName} 系统安装`
      : ins.phase === 'error'
        ? '自动安装未完成'
        : (ins.stageText || '正在准备安装…');
    const alpha = ins.phase === 'done' ? '1' : (0.52 + ratio * 0.48).toFixed(3);
    root.querySelectorAll('[data-install-alpha]').forEach((el) => {
      el.style.setProperty('--create-alpha', alpha);
    });
    root.querySelectorAll('[data-install-energy]').forEach((el) => {
      el.style.setProperty('--energy-ratio', ratio.toFixed(4));
      el.classList.toggle('is-dragging', ins.phase === 'installing');
    });
    const expanded = isVmAddInstallLiveExpanded(ins);
    const stageEl = root.querySelector('[data-install-stage]');
    if (stageEl) stageEl.classList.toggle('is-live-expanded-stage', expanded);
    const monitorEl = document.getElementById('vmAddInstallMonitorPreview');
    if (monitorEl) {
      monitorEl.classList.toggle('is-live-expanded', expanded);
      monitorEl.title = expanded ? '点击打开完整控制台' : (ins.phase === 'installing' ? '点击展开实时画面' : '');
    }
    const feedEl = root.querySelector('[data-install-live-feed]');
    if (feedEl && ins.phase === 'installing') {
      const scene = getVmAddInstallLiveScene(ins.progress, ins.edition || targetName);
      if (feedEl.getAttribute('data-scene-key') !== scene.key) {
        feedEl.setAttribute('data-scene-key', scene.key);
        feedEl.className = `vm-install-live-feed ${scene.className}`;
        feedEl.innerHTML = scene.html;
      } else if (scene.key === 'setup') {
        const pctEl = feedEl.querySelector('[data-install-setup-pct]');
        if (pctEl) pctEl.textContent = `${scene.setupPct}% 已完成`;
      }
    }
  }

  function startVmAddInstallRun(opts = {}) {
    clearVmAddInstallTimers();
    const runToken = ++state.vmAddInstall.runToken;
    const ins = state.vmAddInstall;
    const optsData = ensureVmAddInstallDefaults();
    const editionLabel = optsData.editions.find((e) => e.value === ins.edition)?.label || optsData.editions[0].label;

    if (serverAdapter.isLive) {
      const targetId = state.vmAddCreate.createdVmId || state.selectedVmId;
      const targetName = state.vmAddCreate.actualName || state.vmAddDraft.name || 'NewVM';
      const receipt = state.vmAddCreate.liveCreationReceipt;
      ins.errorMessage = '';
      ins.phase = 'installing';
      ins.progress = 8;
      ins.stageText = '正在生成无人值守应答映像并冷启动虚拟机…';
      state.vmAddStep = 4;
      renderVmAddView();

      void (async () => {
        try {
          if (!receipt?.$handle) {
            throw new Error('缺少本次新建虚拟机的原始回执句柄，请直接开启控制台手动安装系统');
          }
          await serverAdapter.startUnattendedInstall({
            creation: receipt,
            isoPath: state.vmAddDraft.isoPath,
            generation: Number(state.vmAddDraft.generation) === 1 ? 1 : 2,
            imageIndex: Math.max(1, Number(ins.edition) || 1),
            language: ins.language || 'zh-CN',
            computerName: targetName,
            administrator: ins.username || 'Admin',
            password: ins.password || null,
            autoLogon: Boolean(ins.autoLogon),
            labConfig: Boolean(ins.bypassChecks),
            bypassNro: Boolean(ins.bypassChecks)
          });
          releaseLiveCreationReceipt();
          if (state.vmAddInstall.runToken !== runToken) return;
          ins.progress = 28;
          ins.stageText = `已启动虚拟机并进入 ${editionLabel} 安装流程…`;
          syncVmAddStep4LiveDom();

          const poll = async () => {
            if (state.vmAddInstall.runToken !== runToken || !serverAdapter.isLive || !targetId) return;
            try {
              const st = await serverAdapter.getUnattendedInstallStatus(targetId);
              if (state.vmAddInstall.runToken !== runToken) return;
              const phase = String(st?.Phase ?? st?.phase ?? 'WaitingForGuest');
              const errMsg = String(st?.Error ?? st?.error ?? '');
              if (phase === 'Completed' || phase === 'Exited') {
                clearVmAddInstallTimers();
                ins.phase = 'done';
                ins.progress = 100;
                ins.stageText = phase === 'Exited' ? '已退出自动安装并清理辅助介质' : '系统已准备就绪';
                if (state.vmAddOpen && state.vmAddStep === 4) renderVmAddView();
                return;
              }
              if (phase === 'OutcomeUnknown' || (errMsg && phase === 'CleanupPending')) {
                clearVmAddInstallTimers();
                ins.phase = 'error';
                ins.errorMessage = errMsg || '自动安装状态确认超时，可打开控制台继续查看';
                if (state.vmAddOpen && state.vmAddStep === 4) renderVmAddView();
                return;
              }
              if (phase === 'Preparing') {
                ins.progress = Math.max(ins.progress, 22);
                ins.stageText = '正在挂载无人值守应答介质并启动…';
              } else if (phase === 'WaitingForFirstManualLogon') {
                ins.progress = Math.max(ins.progress, 88);
                ins.stageText = '系统安装已接近完成，请打开控制台使用设置的账户首次登录';
              } else if (phase === 'CleanupPending') {
                ins.progress = Math.max(ins.progress, 94);
                ins.stageText = '正在弹出安装介质并清理临时应答文件…';
              } else {
                ins.progress = Math.min(82, Math.max(ins.progress + 2, 34));
                ins.stageText = `正在安装 ${editionLabel}，等待来宾系统首次完成配置…`;
              }
              syncVmAddStep4LiveDom();
              const nextT = setTimeout(() => void poll(), 2000);
              vmAddInstallTimers.push(nextT);
            } catch {
              const nextT = setTimeout(() => void poll(), 3000);
              vmAddInstallTimers.push(nextT);
            }
          };
          const firstT = setTimeout(() => void poll(), 1500);
          vmAddInstallTimers.push(firstT);
        } catch (err) {
          if (state.vmAddInstall.runToken !== runToken) return;
          clearVmAddInstallTimers();
          ins.phase = 'error';
          ins.progress = 35;
          ins.stageText = '自动安装未能启动';
          ins.errorMessage = err?.message || '启动无人值守安装失败，请打开控制台手动安装';
          renderVmAddView();
        }
      })();
      return;
    }

    if (state.vmAddCreate.status === 'success' && !state.vmAddCreate.createdVmId && state.vmAddCreate.pendingSnap) {
      const committedId = commitCreatedDemoVm(state.vmAddCreate.pendingSnap);
      state.vmAddCreate.createdVmId = committedId;
      state.vmAddCreate.pendingSnap = null;
      state.selectedVmId = committedId;
    }
    const targetId = state.vmAddCreate.createdVmId || state.selectedVmId;
    const vm = activeVms.find((item) => item.id === targetId) || null;
    const targetName = state.vmAddCreate.actualName || vm?.name || state.vmAddDraft.name || 'NewVM';
    const loopMode = typeof opts.loop === 'boolean' ? opts.loop : Boolean(ins.loopPreview);
    const instantMode = Boolean(opts.instant);
    const simError = Boolean(opts.error);

    ins.loopPreview = loopMode;
    ins.errorMessage = '';
    state.vmAddStep = 4;

    if (vm) {
      vm.running = true;
      vm.stateText = '正在运行';
      const storageList = Array.isArray(vm.storageItems) ? vm.storageItems : (vm.storageItems = []);
      const hasUnattend = storageList.some((item) => String(item.path || '').toLowerCase().includes('unattend.iso'));
      if (!hasUnattend) {
        const ctrlType = Number(vm.generation) === 1 ? 'IDE' : 'SCSI';
        storageList.push({
          id: `st-${vm.id}-unattend`,
          driveType: 'DvdDrive',
          diskType: 'Virtual',
          displayName: 'unattend.iso',
          sizeText: '1.2 MB',
          controllerType: ctrlType,
          controllerNumber: Number(vm.generation) === 1 ? 1 : 0,
          controllerLocation: Number(vm.generation) === 1 ? 1 : storageList.length,
          path: `${state.vmAddCreate.homeDir || `C:\\Hyper-V\\${targetName}`}\\unattend.iso`,
          hasIsoMedia: true,
          isPassthroughStale: false,
          expanded: false
        });
      }
      renderVmList();
      renderDashboardSummary();
    }

    if (instantMode) {
      ins.phase = 'done';
      ins.progress = 100;
      ins.stageText = '系统已准备就绪';
      renderVmAddView();
      return;
    }

    if (simError) {
      ins.phase = 'error';
      ins.progress = 45;
      ins.stageText = '自动安装未完成';
      ins.errorMessage = '虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置';
      renderVmAddView();
      return;
    }

    const stages = [
      { target: 15, duration: 1000, text: '正在生成无人值守应答映像…' },
      { target: 30, duration: 1300, text: '正在挂载辅助光驱并启动虚拟机…' },
      { target: 45, duration: 1400, text: '正在引导 Windows 安装程序…' },
      { target: 84, duration: 3400, text: `正在安装 ${editionLabel}…` },
      { target: 100, duration: 1800, text: '正在应用系统配置并完成首次登录…' }
    ];

    ins.phase = 'installing';
    ins.progress = 3;
    ins.stageText = stages[0].text;
    renderVmAddView();

    let stageIdx = 0;
    let stageStartPct = 3;
    let stageStartAt = performance.now();

    const advanceStage = () => {
      if (state.vmAddInstall.runToken !== runToken) return;
      const st = stages[stageIdx];
      ins.stageText = st.text;
      stageStartPct = ins.progress;
      stageStartAt = performance.now();

      const timer = setTimeout(() => {
        if (state.vmAddInstall.runToken !== runToken) return;
        if (simError && stageIdx === 2) {
          clearVmAddInstallTimers();
          ins.phase = 'error';
          ins.errorMessage = '虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置';
          renderVmAddView();
          return;
        }
        ins.progress = st.target;
        stageIdx += 1;
        if (stageIdx < stages.length) {
          advanceStage();
          syncVmAddStep4LiveDom();
          return;
        }
        clearVmAddInstallTimers();
        if (loopMode) {
          ins.progress = 100;
          syncVmAddStep4LiveDom();
          const restartTimer = setTimeout(() => {
            if (state.vmAddInstall.runToken !== runToken || !state.vmAddOpen || state.vmAddStep !== 4) return;
            startVmAddInstallRun({ loop: true });
          }, 900);
          vmAddInstallTimers.push(restartTimer);
          return;
        }
        ins.phase = 'done';
        ins.progress = 100;
        ins.stageText = '系统已准备就绪';
        if (state.vmAddOpen && state.vmAddStep === 4) {
          renderVmAddView();
        }
      }, st.duration);
      vmAddInstallTimers.push(timer);
    };

    vmAddInstallTick = setInterval(() => {
      if (state.vmAddInstall.runToken !== runToken || state.vmAddInstall.phase !== 'installing') return;
      const st = stages[Math.min(stageIdx, stages.length - 1)];
      if (!st) return;
      const frac = Math.min(1, (performance.now() - stageStartAt) / Math.max(120, st.duration));
      ins.progress = Math.max(ins.progress, stageStartPct + (st.target - stageStartPct) * frac);
      syncVmAddStep4LiveDom();
    }, 55);

    advanceStage();
  }

  function buildVmAddCreationStages(d, actualName, homeDir, diskPath, switchLabel) {
    const vmGen = Number(d.generation) === 1 ? 1 : 2;
    const isOpenHcl = vmGen === 2 && d.isolation === 'OpenHCL';
    const diskTypeLabel = d.diskType === 'Fixed' ? '固定' : '动态';
    const switchShort = d.switchName || '未连接';

    let storageDesc = '无磁盘';
    let storageRunning = '配置空存储槽位…';
    let storageDuration = 400;

    if (d.sourceKind === 'disk' && d.existingDiskPath) {
      if (d.createDiffDisk) {
        storageDesc = '差异磁盘';
        storageRunning = '正在创建差异磁盘…';
        storageDuration = 950;
      } else {
        storageDesc = '原地挂载';
        storageRunning = '正在挂载现有磁盘…';
        storageDuration = 700;
      }
    } else if (d.sourceKind === 'empty' && d.diskMode === 'empty') {
      storageDesc = '暂不添加磁盘';
      storageRunning = '正在完成存储配置…';
      storageDuration = 360;
    } else if (d.sourceKind === 'iso') {
      storageDesc = `${d.diskSizeGb || 64} GB ${diskTypeLabel} / ISO`;
      storageRunning = d.diskType === 'Fixed' ? `正在预分配 ${d.diskSizeGb || 64} GB 固定磁盘…` : '正在创建磁盘并挂载 ISO…';
      storageDuration = d.diskType === 'Fixed' ? 2150 : 1200;
    } else {
      storageDesc = `${d.diskSizeGb || 64} GB ${diskTypeLabel}`;
      storageRunning = d.diskType === 'Fixed' ? `正在预分配 ${d.diskSizeGb || 64} GB 固定磁盘…` : `正在创建 ${d.diskSizeGb || 64} GB 磁盘…`;
      storageDuration = d.diskType === 'Fixed' ? 1950 : 950;
    }

    const stages = [
      {
        key: 'reserve',
        title: '分配目录',
        runningText: '正在预留目录…',
        desc: actualName,
        durationMs: 450,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'define',
        title: '注册配置',
        runningText: '正在写入虚拟机配置…',
        desc: `第 ${vmGen} 代 / ${d.version || '12.3'}${isOpenHcl ? ' / OpenHCL' : ''}`,
        durationMs: isOpenHcl ? 660 : 520,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'compute',
        title: '硬件网络',
        runningText: '正在应用 CPU、内存与网卡…',
        desc: `${d.cpuCount || 4} 核 / ${d.memoryGb || 8} GB / ${switchShort}`,
        durationMs: 600,
        state: 'pending',
        elapsedMs: 0
      },
      {
        key: 'storage',
        title: '存储介质',
        runningText: storageRunning,
        desc: storageDesc,
        durationMs: storageDuration,
        state: 'pending',
        elapsedMs: 0
      }
    ];

    const hasSecurityStage =
      vmGen === 2 &&
      (Boolean(d.secureBoot) || Boolean(d.tpm) || (d.isolation && d.isolation !== 'Disabled'));

    if (hasSecurityStage) {
      const secParts = [];
      if (d.secureBoot) secParts.push('安全启动');
      if (d.tpm) secParts.push('TPM');
      if (d.isolation && d.isolation !== 'Disabled') secParts.push(d.isolation);
      stages.push({
        key: 'security',
        title: '安全保护',
        runningText: d.tpm ? '正在生成 TPM 密钥保护…' : '正在配置安全启动…',
        desc: secParts.join(' / '),
        durationMs: d.tpm ? 1260 : 580,
        state: 'pending',
        elapsedMs: 0
      });
    }

    return stages;
  }

  function syncVmAddStep3LiveDom() {
    const c = state.vmAddCreate;
    if (state.vmAddStep !== 3) return;
    const ratio = Math.max(0.03, Math.min(1, (c.progress || 3) / 100));
    const pct = Math.max(3, Math.min(100, c.progress || 3));

    document.querySelectorAll('[data-create-energy]').forEach((el) => {
      el.style.setProperty('--energy-ratio', ratio.toFixed(4));
    });
    const alphaVal = (0.52 + ratio * 0.48).toFixed(3);
    document.querySelectorAll('[data-create-alpha]').forEach((el) => {
      el.style.setProperty('--create-alpha', alphaVal);
    });
    document.querySelectorAll('[data-create-bar]').forEach((el) => {
      el.style.width = `${pct.toFixed(1)}%`;
    });
    document.querySelectorAll('[data-create-ring]').forEach((circle) => {
      const circ = 194.78;
      circle.style.strokeDashoffset = (circ * (1 - ratio)).toFixed(2);
    });
    const stages = c.stages || [];
    const doneCount = stages.filter((s) => s.state === 'done').length;
    const activeIdx = stages.findIndex((s) => s.state === 'running');
    const curStepNum = activeIdx >= 0 ? activeIdx + 1 : Math.min(stages.length, doneCount + 1);
    document.querySelectorAll('[data-create-frac]').forEach((el) => {
      if (stages.length > 0) el.textContent = `${curStepNum} / ${stages.length}`;
    });
    document.querySelectorAll('[data-create-rail]').forEach((rail) => {
      const denom = Math.max(1, stages.length - 1);
      const frac = activeIdx >= 0 ? activeIdx / denom : doneCount / denom;
      rail.style.width = `${Math.max(0, Math.min(100, frac * 100)).toFixed(1)}%`;
    });

    const activeStage = stages.find((s) => s.state === 'running');
    if (activeStage) {
      document.querySelectorAll('[data-create-sub]').forEach((el) => {
        el.textContent = activeStage.runningText;
      });
    }
  }

  function patchVmAddStageRowsDom() {
    const c = state.vmAddCreate;
    c.stages.forEach((stage) => {
      document.querySelectorAll(`[data-create-stage="${stage.key}"]`).forEach((node) => {
        const baseCls = node.getAttribute('data-stage-base-class') || 'vm-add-create-step';
        node.className = `${baseCls} is-${stage.state}`;
        const iconHost = node.querySelector('.vm-add-create-step-icon');
        if (iconHost) {
          iconHost.innerHTML = stage.state === 'done'
            ? '<span class="fi" style="color:#3ccb5f;">&#xEC61;</span>'
            : stage.state === 'running'
              ? '<span class="vm-add-stage-ring"></span>'
              : stage.state === 'error'
                ? '<span class="fi" style="color:#f87171;">&#xEA39;</span>'
                : '<span class="fi" style="opacity:0.45;">&#xEA3A;</span>';
        }
      });
    });
  }

  function commitCreatedDemoVm(snap) {
    const d = snap.draft;
    const vmId = `demo-${Date.now().toString(16)}`;
    const vmName = snap.actualName;
    const vmGen = snap.vmGen;
    const cores = snap.cores;
    const memoryGb = snap.memoryGb;
    const osType = snap.osType;
    const ctrlType = vmGen === 1 ? 'IDE' : 'SCSI';
    const newStorageItems = [];

    if (d.diskMode === 'existing' && d.existingDiskPath) {
      const extName = d.existingDiskPath.split(/[\\/]/).pop() || `${vmName}.vhdx`;
      const diffExt = /\.vhd$/i.test(d.existingDiskPath) ? '.vhd' : '.vhdx';
      const diffFileName = `${vmName}${diffExt}`;
      newStorageItems.push({
        id: `st-${vmId}-0`,
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: d.createDiffDisk ? 'Differencing' : 'Dynamic',
        vhdFormat: d.createDiffDisk ? '差异' : '动态扩展',
        diffDepth: d.createDiffDisk ? 1 : 0,
        parentPath: d.createDiffDisk ? d.existingDiskPath : '',
        displayName: d.createDiffDisk ? diffFileName : extName,
        sizeText: d.createDiffDisk ? '4 MB' : '24.0 GB',
        capacityText: `${d.diskSizeGb || 128} GB`,
        controllerType: ctrlType,
        controllerNumber: 0,
        controllerLocation: 0,
        path: d.createDiffDisk ? `${snap.homeDir}\\Virtual Hard Disks\\${diffFileName}` : d.existingDiskPath,
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      });
    } else if (d.diskMode !== 'empty') {
      const diskPath = snap.diskPath || `${snap.homeDir}\\Virtual Hard Disks\\${vmName}.vhdx`;
      newStorageItems.push({
        id: `st-${vmId}-0`,
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: d.diskType === 'Fixed' ? 'Fixed' : 'Dynamic',
        vhdFormat: d.diskType === 'Fixed' ? '固定大小' : '动态扩展',
        displayName: `${vmName}.vhdx`,
        sizeText: d.diskType === 'Fixed' ? `${d.diskSizeGb || 128} GB` : '4.0 MB',
        capacityText: `${d.diskSizeGb || 128} GB`,
        controllerType: ctrlType,
        controllerNumber: 0,
        controllerLocation: 0,
        path: diskPath,
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      });
    }

    if (d.isoPath || d.diskMode === 'iso') {
      const isoPath = d.isoPath || '';
      newStorageItems.push({
        id: `st-${vmId}-dvd`,
        driveType: 'DvdDrive',
        diskType: isoPath ? 'Virtual' : 'Empty',
        displayName: isoPath ? (isoPath.split(/[\\/]/).pop() || '安装介质.iso') : '光驱',
        sizeText: isoPath ? '5.4 GB' : '',
        controllerType: ctrlType,
        controllerNumber: vmGen === 1 ? 1 : 0,
        controllerLocation: vmGen === 1 ? 0 : newStorageItems.length,
        path: isoPath,
        hasIsoMedia: Boolean(isoPath),
        isPassthroughStale: false,
        expanded: false
      });
    }

    const newVm = {
      id: vmId,
      name: vmName,
      osImage: `/ui-design/os/${osType}.svg`,
      running: false,
      stateText: '已关机',
      uptime: '00:00:00',
      liveUptime: '00:00:08',
      cores,
      memoryGb,
      usedMemoryGb: 0,
      generation: vmGen,
      gen: vmGen,
      versionText: `版本 ${d.version || '12.3'}`,
      generationText: vmGen === 1 ? '第 1 代' : '',
      osText: osType,
      gpuText: '',
      ipWhenRunning: '172.24.118.140',
      ipv6WhenRunning: 'fe80::215:5dff:fe01:9001',
      gpus: [],
      storageItems: newStorageItems,
      disks: [],
      adapters: [
        {
          key: `net-${vmId}-0`,
          title: '网络适配器',
          subtitle: d.switchName || '未连接',
          mac: '00155D019001'
        }
      ]
    };

    state.gpuAssignmentsByVm[vmId] = [];
    state.pcieDevicesByVm[vmId] = [];
    const demoSbTemplate = d.secureBootTemplate === 'MicrosoftUEFICertificateAuthority'
      ? 'Microsoft UEFI 证书颁发机构'
      : d.secureBootTemplate === 'OpenSourceShieldedVM'
        ? '受防护的开源 VM'
        : 'Microsoft Windows';
    state.advSettingsByVm[vmId] = {
      ...structuredClone(demoSnapshots.advSettings),
      secureBoot: vmGen === 2 && Boolean(d.secureBoot),
      secureBootTemplate: demoSbTemplate,
      tpmEnabled: vmGen === 2 && Boolean(d.tpm)
    };
    state.vtpmByVm[vmId] = {
      kpConfigured: vmGen === 2 && Boolean(d.tpm),
      hasPreviousKey: false,
      boundHost: vmGen === 2 && d.tpm ? '当前宿主 (Saniye)' : '',
      authorizedHosts: [],
      signingThumbprint: '',
      guestStateFile: `${snap.homeDir}\\Virtual Machines\\${vmId}.vmgs`
    };
    const memMap = ensureMemoryStateForVm(newVm);
    if (memMap) {
      const startupMiB = Math.max(32, Math.round(memoryGb * 1024));
      const isDynMem = Boolean(d.dynamicMemory);
      const minTargetMiB = osType === 'Windows' ? Math.min(startupMiB, 2048) : Math.min(startupMiB, 512);
      const minMiB = isDynMem ? minTargetMiB : startupMiB;
      const maxMiB = isDynMem ? 1048576 : startupMiB;
      memMap.DynamicMemoryEnabled = { value: isDynMem, savedValue: isDynMem };
      memMap.Startup = { value: String(startupMiB), savedValue: String(startupMiB) };
      memMap.Minimum = { value: String(minMiB), savedValue: String(minMiB) };
      memMap.Maximum = { value: String(maxMiB), savedValue: String(maxMiB) };
      memMap.Buffer = { value: '20', savedValue: '20' };
      memMap.Weight = { value: '5000', savedValue: '5000' };
    }
    state.checkpointEnabledByVm[vmId] = d.snapshotsEnabled !== false;
    const initIsa = {
      nested: Boolean(d.nestedVirtualization),
      legacyOs: false,
      migrationEnabled: false,
      migrationMode: 'MinimumFeatureSet',
      cpuBrand: ''
    };
    state.isaByVm[vmId] = { saved: { ...initIsa }, draft: { ...initIsa } };
    activeVms.unshift(newVm);
    return vmId;
  }

  function startVmAddCreationRun(requestedOutcome, opts = {}) {
    clearVmAddCreationTimers();
    releaseLiveCreationReceipt();
    const runToken = ++state.vmAddCreate.runToken;
    const d = structuredClone(state.vmAddDraft);
    const requestedName = (d.name || '').trim() || 'NewVM';
    const baseRoot = (d.path || '').trim() || resolveAppDefaultVmPath();
    const vmGen = Number(d.generation) === 1 ? 1 : 2;
    const cores = Math.max(1, Number(d.cpuCount) || 4);
    const memoryGb = Math.max(0.5, Number(d.memoryGb) || 8);
    const osType = d.osType || (d.osKey === 'linux' ? 'Linux' : d.osKey === 'other' ? 'Other' : 'Windows');
    const switchLabel = d.switchName || '未连接网络适配器';

    if (serverAdapter.isLive) {
      const cleanRoot = baseRoot.replace(/[\\/]+$/, '');
      const homeDir = `${cleanRoot}\\${requestedName}`;
      const diskModeInt = d.diskMode === 'existing' ? 1 : d.diskMode === 'empty' ? 2 : 0;
      const diskPath = diskModeInt === 1
        ? (d.createDiffDisk ? `${homeDir}\\Virtual Hard Disks\\${requestedName}.vhdx` : (d.existingDiskPath || ''))
        : diskModeInt === 0
          ? `${homeDir}\\Virtual Hard Disks\\${requestedName}.vhdx`
          : '';
      const stages = buildVmAddCreationStages(d, requestedName, homeDir, diskPath, switchLabel);
      if (stages[0]) stages[0].state = 'running';

      const c = state.vmAddCreate;
      c.status = 'creating';
      c.startedAt = performance.now();
      c.elapsedMs = 0;
      c.progress = 4;
      c.createdVmId = '';
      c.actualName = requestedName;
      c.nameAdjusted = false;
      c.homeDir = homeDir;
      c.diskPath = diskPath;
      c.switchLabel = switchLabel;
      c.stages = stages;
      c.failedStageTitle = '';
      c.errorMessage = '';
      c.errorHint = '';
      c.rollbackSummary = '';
      c.retainedPaths = [];
      c.pendingSnap = null;
      state.vmAddStep = 3;
      renderVmAddView();

      const stageOrderMap = {
        ReservingDirectory: 'reserve',
        WritingConfiguration: 'define',
        ApplyingHardware: 'compute',
        CreatingDisk: 'storage',
        AttachingMedia: 'media',
        ConfiguringSecurity: 'security'
      };
      const applyLiveCreationProgress = (evs) => {
        if (state.vmAddCreate.runToken !== runToken || c.status !== 'creating') return;
        const lastEv = evs?.[evs.length - 1];
        const arg = lastEv?.arguments?.[0];
        if (!arg) return;
        const rawStage = String(arg.Stage ?? arg.stage ?? '');
        const pctVal = Number(arg.Percentage ?? arg.percentage);
        const mappedKey = stageOrderMap[rawStage];
        if (mappedKey) {
          const targetIdx = stages.findIndex((s) => s.key === mappedKey);
          if (targetIdx >= 0) {
            stages.forEach((s, idx) => {
              if (idx < targetIdx) s.state = 'done';
              else if (idx === targetIdx) s.state = 'running';
              else s.state = 'pending';
            });
            patchVmAddStageRowsDom();
          }
        }
        if (Number.isFinite(pctVal)) {
          c.progress = Math.max(c.progress, Math.min(98, pctVal));
        }
        c.elapsedMs = performance.now() - c.startedAt;
        syncVmAddStep3LiveDom();
      };

      void (async () => {
        try {
          const memoryMiB = Math.max(32, Math.round(memoryGb * 1024));
          const sbGuid = d.secureBoot && vmGen === 2 && d.secureBootTemplate
            ? resolveSecureBootTemplateGuid(d.secureBootTemplate, serverAdapter.state.secureBootTemplates)
            : null;
          const params = {
            Name: requestedName,
            Path: baseRoot,
            StoreNewDisksWithVm: true,
            Version: String(d.version || '12.3'),
            Generation: vmGen,
            ProcessorCount: cores,
            MemoryMiB: memoryMiB,
            MinimumMemoryMiB: d.dynamicMemory ? Math.min(memoryMiB, osType === 'Windows' ? 2048 : 512) : null,
            EnableDynamicMemory: Boolean(d.dynamicMemory),
            EnableSecureBoot: vmGen === 2 && Boolean(d.secureBoot),
            SecureBootTemplateId: sbGuid,
            EnableTpm: vmGen === 2 && Boolean(d.tpm),
            IsolationType: vmGen === 2 ? String(d.isolation || 'Disabled') : 'Disabled',
            OpenHclIgvmPath: vmGen === 2 && d.isolation === 'OpenHCL' ? String(d.igvmPath || '').trim() : '',
            DiskMode: diskModeInt,
            DiskSizeGiB: Math.max(1, Math.round(Number(d.diskSizeGb) || 64)),
            UseFixedDisk: d.diskType === 'Fixed',
            VhdPath: diskModeInt === 1 ? String(d.existingDiskPath || '').trim() : '',
            CreateDifferencingDisk: diskModeInt === 1 && Boolean(d.createDiffDisk),
            DifferencingDiskRoot: '',
            IsoPath: String(d.isoPath || '').trim(),
            SwitchId: d.switchId || null
          };

          const preErr = await serverAdapter.validateVmCreation(params).catch(() => null);
          if (state.vmAddCreate.runToken !== runToken) return;
          if (typeof preErr === 'string' && preErr.trim()) {
            throw new Error(preErr.trim());
          }

          const res = await serverAdapter.createVm(params, applyLiveCreationProgress);
          if (state.vmAddCreate.runToken !== runToken) {
            if (res?.$handle) void serverAdapter.releaseHandle(res.$handle);
            return;
          }

          const createdId = String(res?.VmId ?? res?.vmId ?? '');
          const actualName = String(res?.ActualName ?? res?.actualName ?? requestedName);
          const actualDir = String(res?.ConfigurationDirectory ?? res?.configurationDirectory ?? homeDir);
          const actualDisk = String(res?.DiskPath ?? res?.diskPath ?? diskPath);

          if (createdId) {
            if (osType) {
              await serverAdapter.setVmOsType(createdId, osType).catch(() => {});
            }
            if (d.nestedVirtualization) {
              await serverAdapter.saveProcessorSettings(createdId, { ExposeVirtualizationExtensions: true }).catch(() => {});
            }
            if (d.snapshotsEnabled === false) {
              await serverAdapter.executeCheckpointAction(createdId, 'setEnabled', { enabled: false }).catch(() => {});
            }
            await serverAdapter.loadVmDetails(createdId, true).catch(() => {});
            state.selectedVmId = createdId;
          }

          stages.forEach((s) => {
            s.state = 'done';
          });
          c.status = 'success';
          c.progress = 100;
          c.elapsedMs = performance.now() - c.startedAt;
          c.createdVmId = createdId;
          c.actualName = actualName;
          c.nameAdjusted = Boolean(res?.NameAdjusted ?? res?.nameAdjusted);
          c.homeDir = actualDir;
          c.diskPath = actualDisk;
          c.liveCreationReceipt = res;
          if (res?.Notice ?? res?.notice) {
            showNotice(res.Notice ?? res.notice, 'info');
          }
          renderVmList();
          renderDashboardSummary();
          renderVmAddView();
        } catch (err) {
          if (state.vmAddCreate.runToken !== runToken) return;
          const failStage = stages.find((s) => s.state === 'running') || stages[0];
          if (failStage) failStage.state = 'error';
          c.status = 'error';
          c.elapsedMs = performance.now() - c.startedAt;
          c.failedStageTitle = failStage?.title || '创建虚拟机';
          c.errorMessage = err?.message || '创建虚拟机失败';
          c.errorHint = '已按宿主机规则中止或回滚，请调整配置后重试';
          renderVmAddView();
        }
      })();
      return;
    }

    const outcome = requestedOutcome || state.vmAddCreate.simOutcome || 'success';
    const loopMode = typeof opts.loop === 'boolean' ? opts.loop : Boolean(state.vmAddCreate.loopPreview);
    const instantMode = Boolean(opts.instant);
    state.vmAddCreate.simOutcome = outcome;
    state.vmAddCreate.loopPreview = loopMode;

    const existingNames = new Set(activeVms.map((v) => String(v.name || '').toLowerCase()));
    let actualName = requestedName;
    let nameAdjusted = false;
    if (outcome === 'name-conflict' || existingNames.has(actualName.toLowerCase())) {
      let idx = 2;
      while (existingNames.has(`${requestedName} (${idx})`.toLowerCase())) {
        idx += 1;
      }
      actualName = `${requestedName} (${idx})`;
      nameAdjusted = true;
    }

    const cleanRoot = baseRoot.replace(/[\\/]+$/, '');
    const homeDir = `${cleanRoot}\\${actualName}`;
    let diskPath = '';
    if (d.diskMode === 'existing' && d.existingDiskPath) {
      if (d.createDiffDisk) {
        const diffExt = /\.vhd$/i.test(d.existingDiskPath) ? '.vhd' : '.vhdx';
        diskPath = `${homeDir}\\Virtual Hard Disks\\${actualName}${diffExt}`;
      } else {
        diskPath = d.existingDiskPath;
      }
    } else if (d.diskMode !== 'empty') {
      diskPath = `${homeDir}\\Virtual Hard Disks\\${actualName}.vhdx`;
    }

    const stages = buildVmAddCreationStages(d, actualName, homeDir, diskPath, switchLabel);
    if (outcome === 'tpm-error' && !stages.some((s) => s.key === 'security')) {
      stages.push({
        key: 'security',
        title: '安全保护',
        runningText: '校验安全策略…',
        desc: '安全策略检验',
        durationMs: 740,
        state: 'pending',
        elapsedMs: 0
      });
    }

    const preflightBadOpenHcl = vmGen === 2 && d.isolation === 'OpenHCL' && !String(d.igvmPath || '').trim();
    if (nameAdjusted && stages[0]) {
      stages[0].desc = `避让为 ${actualName}`;
    }

    const c = state.vmAddCreate;
    c.status = 'creating';
    c.startedAt = performance.now();
    c.elapsedMs = 0;
    c.progress = 3;
    c.createdVmId = '';
    c.actualName = actualName;
    c.nameAdjusted = nameAdjusted;
    c.homeDir = homeDir;
    c.diskPath = diskPath;
    c.switchLabel = switchLabel;
    c.stages = stages;
    c.failedStageTitle = '';
    c.errorMessage = '';
    c.errorHint = '';
    c.rollbackSummary = '';
    c.retainedPaths = [];

    const applyStageFailure = (stage) => {
      c.status = 'error';
      c.elapsedMs = performance.now() - c.startedAt;
      c.failedStageTitle = stage.title;
      stage.state = 'error';
      if (preflightBadOpenHcl) {
        c.errorMessage = 'OpenHCL 模式需选择 .bin 或 .igvm 固件文件';
        c.errorHint = '已拦截创建，未写入任何文件';
        c.rollbackSummary = '';
        c.retainedPaths = [];
      } else if (outcome === 'disk-error') {
        c.errorMessage = d.diskMode === 'existing'
          ? '磁盘准备失败（0x80070020）：原盘被占用或空间不足'
          : `磁盘创建失败（0x80070070）：可用空间不足（${d.diskSizeGb || 64} GB）`;
        c.errorHint = '已回滚并清理临时目录';
        c.rollbackSummary = '';
        c.retainedPaths = [];
      } else {
        c.errorMessage = 'TPM 密钥保护初始化失败（0x80070005）：权限不足或服务超时';
        c.errorHint = '已注销配置，保留目录供核查';
        c.rollbackSummary = '';
        c.retainedPaths = [homeDir];
      }
    };

    const snap = { draft: d, actualName, homeDir, diskPath, vmGen, cores, memoryGb, osType };
    c.pendingSnap = snap;

    if (instantMode) {
      if (outcome === 'disk-error' || outcome === 'tpm-error' || preflightBadOpenHcl) {
        const failKey = preflightBadOpenHcl ? 'reserve' : outcome === 'disk-error' ? 'storage' : 'security';
        const failIdx = Math.max(0, stages.findIndex((s) => s.key === failKey));
        stages.forEach((s, idx) => {
          if (idx < failIdx) {
            s.state = 'done';
            s.elapsedMs = s.durationMs;
          } else if (idx === failIdx) {
            s.elapsedMs = 400;
            applyStageFailure(s);
          } else {
            s.state = 'pending';
          }
        });
        c.progress = Math.round(((failIdx + 0.4) / Math.max(1, stages.length)) * 100);
      } else {
        stages.forEach((s) => {
          s.state = 'done';
          s.elapsedMs = s.durationMs;
        });
        c.status = 'success';
        c.progress = 100;
      }
      state.vmAddStep = 3;
      renderVmAddView();
      return;
    }

    state.vmAddStep = 3;
    renderVmAddView();

    const totalBudgetMs = stages.reduce((sum, s) => sum + s.durationMs, 0) || 1;
    let activeIdx = 0;
    let activeStageStartAt = performance.now();

    const startStageAt = (idx) => {
      if (state.vmAddCreate.runToken !== runToken || !state.vmAddOpen) return;
      activeIdx = idx;
      activeStageStartAt = performance.now();
      const stage = stages[idx];
      stage.state = 'running';
      patchVmAddStageRowsDom();
      syncVmAddStep3LiveDom();

      let stepDelay = stage.durationMs;
      let shouldFailHere = false;
      if (preflightBadOpenHcl && stage.key === 'reserve') {
        shouldFailHere = true;
        stepDelay = 360;
      } else if (outcome === 'disk-error' && stage.key === 'storage') {
        shouldFailHere = true;
        stepDelay = Math.min(1150, Math.max(760, stage.durationMs));
      } else if (outcome === 'tpm-error' && stage.key === 'security') {
        shouldFailHere = true;
        stepDelay = Math.min(980, Math.max(680, stage.durationMs));
      }

      vmAddCreateStepTimer = setTimeout(() => {
        if (state.vmAddCreate.runToken !== runToken || !state.vmAddOpen) return;
        const stageElapsed = Math.max(120, performance.now() - activeStageStartAt);
        stage.elapsedMs = stageElapsed;

        if (shouldFailHere) {
          clearVmAddCreationTimers();
          applyStageFailure(stage);
          renderVmAddView();
          return;
        }

        stage.state = 'done';
        patchVmAddStageRowsDom();

        if (idx + 1 < stages.length) {
          startStageAt(idx + 1);
          return;
        }

        clearVmAddCreationTimers();
        c.status = 'success';
        c.progress = 100;
        c.elapsedMs = performance.now() - c.startedAt;
        if (loopMode) {
          renderVmAddView();
          vmAddCreateStepTimer = setTimeout(() => {
            if (state.vmAddCreate.runToken !== runToken || !state.vmAddOpen || !c.loopPreview) return;
            startVmAddCreationRun(outcome, { loop: true });
          }, 950);
          return;
        }
        const newVmId = commitCreatedDemoVm(snap);
        c.createdVmId = newVmId;
        state.selectedVmId = newVmId;
        renderVmList();
        renderDashboardSummary();
        renderVmAddView();
      }, stepDelay);
    };

    vmAddCreateTickTimer = setInterval(() => {
      if (state.vmAddCreate.runToken !== runToken || c.status !== 'creating') {
        clearVmAddCreationTimers();
        return;
      }
      const now = performance.now();
      c.elapsedMs = now - c.startedAt;
      const doneBudget = stages.slice(0, activeIdx).reduce((sum, s) => sum + s.durationMs, 0);
      const curStage = stages[activeIdx];
      const curBudget = curStage ? curStage.durationMs : 1;
      const curRatio = Math.min(0.92, Math.max(0, (now - activeStageStartAt) / curBudget));
      const smoothFrac = (doneBudget + curBudget * curRatio) / totalBudgetMs;
      c.progress = Math.max(c.progress, Math.min(97, 3 + smoothFrac * 94));
      syncVmAddStep3LiveDom();
    }, 65);

    startStageAt(0);
  }

  function syncVmAddVisibility() {
    const dash = document.getElementById('vmDashboardBorder');
    const addView = document.getElementById('vmAddView');
    const emptyView = document.getElementById('vmEmptyView');
    const addBtn = document.getElementById('vmAddBtn');
    const isEmpty = activeVms.length === 0;
    if (dash) dash.hidden = state.vmAddOpen || isEmpty;
    if (addView) addView.hidden = !state.vmAddOpen;
    if (emptyView) emptyView.hidden = state.vmAddOpen || !isEmpty;
    if (addBtn) addBtn.classList.toggle('active', state.vmAddOpen);
    notifyParentHostState();
  }

  function renderVmAddView() {
    const root = document.getElementById('vmAddView');
    if (!root) return;
    const isBasic = state.vmAddLevel === 'basic';
    const d = state.vmAddDraft;
    if (serverAdapter.isLive) {
      ensureLiveVmCreationOptions();
    }
    const liveSwitchList = serverAdapter.isLive ? getLiveSwitchList() : [
      { id: 'Default Switch', name: 'Default Switch' },
      { id: 'External Switch', name: 'External Switch' }
    ];
    if (serverAdapter.isLive && d._switchInitUrl !== (serverAdapter.client?.baseUrl || '')) {
      d._switchInitUrl = serverAdapter.client?.baseUrl || '';
      const defSw = liveSwitchList.find((s) => s.name === 'Default Switch') || liveSwitchList[0] || null;
      d.switchId = defSw ? defSw.id : '';
      d.switchName = defSw ? defSw.name : '';
    }
    const hostCpuMax = serverAdapter.isLive ? Math.max(1, state.hostLogicalCores || serverAdapter.state?.liveHostSnapshot?.sys?.threads || 12) : 12;
    const hostMemMaxGb = serverAdapter.isLive && serverAdapter.state?.liveHostSnapshot?.sys?.memoryGb
      ? Math.max(4, Math.floor(serverAdapter.state.liveHostSnapshot.sys.memoryGb))
      : 32;
    d.cpuCount = Math.max(1, Math.min(hostCpuMax, Number(d.cpuCount) || 4));
    d.memoryGb = Math.max(1, Math.min(hostMemMaxGb, Number(d.memoryGb) || 4));
    const versionOptions = serverAdapter.isLive && state.vmAddLiveOptions?.versions?.length
      ? [...state.vmAddLiveOptions.versions].sort((a, b) => parseFloat(b) - parseFloat(a))
      : ['12.3', '12.0', '11.0', '10.0'];
    if (versionOptions.length > 0 && !versionOptions.includes(String(d.version || ''))) {
      d.version = versionOptions[0];
    }
    const isolationOptions = serverAdapter.isLive && state.vmAddLiveOptions?.isolationTypes?.length
      ? Array.from(new Set(['Disabled', ...state.vmAddLiveOptions.isolationTypes]))
      : ['Disabled', 'TrustedLaunch', 'VBS', 'SNP', 'TDX', 'RME', 'OpenHCL'];
    if (!isolationOptions.includes(d.isolation)) {
      d.isolation = 'Disabled';
    }

    const osIconMap = {
      win11: '/ui-design/os/Windows.svg',
      win10: '/ui-design/os/Windows.svg',
      linux: '/ui-design/os/Linux.svg',
      other: '/ui-design/os/Other.svg'
    };

    const probeIsoFileAsync = async (file) => {
      if (!file || typeof file.slice !== 'function') return { valid: true, volId: '' };
      if (file.size < 36864) return { valid: false, reason: '文件过小，不是有效的系统 ISO 镜像。' };
      try {
        const pvdBuf = new Uint8Array(await file.slice(0x8000, 0x8000 + 2048).arrayBuffer());
        const isIso9660 = pvdBuf.length >= 6 && pvdBuf[0] === 1 && pvdBuf[1] === 0x43 && pvdBuf[2] === 0x44 && pvdBuf[3] === 0x30 && pvdBuf[4] === 0x30 && pvdBuf[5] === 0x31;
        let volId = '';
        if (isIso9660) {
          volId = new TextDecoder('ascii').decode(pvdBuf.slice(40, 72)).trim();
        }
        let hasUdf = false;
        if (file.size >= 257 * 2048) {
          const udfBuf = new Uint8Array(await file.slice(256 * 2048, 256 * 2048 + 16).arrayBuffer());
          hasUdf = udfBuf.length >= 2 && udfBuf[0] === 2 && udfBuf[1] === 0;
        }
        if (!isIso9660 && !hasUdf) {
          return { valid: false, reason: '未检测到 ISO9660 或 UDF 文件系统头，该 ISO 无效。' };
        }
        return { valid: true, volId };
      } catch {
        return { valid: true, volId: '' };
      }
    };

    const parseSourceFile = async (fileOrName) => {
      const isFileObj = fileOrName && typeof fileOrName === 'object' && 'name' in fileOrName;
      const clean = String(isFileObj ? (fileOrName.path || fileOrName.name || '') : fileOrName || '').trim();
      const base = clean.split(/[\\/]/).filter(Boolean).pop() || clean;
      const lower = base.toLowerCase();
      if (!clean) return false;
      if (serverAdapter.isLive && isFileObj && !fileOrName.path) {
        state.vmAddError = '网页端连接模式无法直接读取本地拖入文件的宿主机路径，请点击虚线框通过宿主机文件浏览器选择';
        return false;
      }
      state.vmAddError = '';

      const applyMediaOsPreset = (lowerText, fallbackName) => {
        d.dynamicMemory = false;
        d.diskType = 'Dynamic';
        if (/win(dows)?[\s._-]*11|\b(22000|223\d\d|224\d\d|226\d\d|25\d\d\d|26\d\d\d|29\d\d\d)\b|25h2|26h1|26h2|24h2/i.test(lowerText)) {
          d.osKey = 'win11';
          d.osType = 'Windows';
          d.name = 'Windows 11';
          d.generation = 2;
          d.secureBoot = true;
          d.secureBootTemplate = 'MicrosoftWindows';
          d.tpm = true;
          d.memoryGb = 8;
          d.cpuCount = 4;
          d.diskSizeGb = 64;
        } else if (
          /win(dows)?[\s._-]*server|\bws20\d\d\b/i.test(lowerText) ||
          (/server/i.test(lowerText) && !/linux/i.test(lowerText) && !OS_TYPES.some((t) => t !== 'Windows' && lowerText.includes(t.toLowerCase())))
        ) {
          d.osKey = 'win11';
          d.osType = 'Windows';
          d.name = 'Windows Server';
          d.generation = 2;
          d.secureBoot = true;
          d.secureBootTemplate = 'MicrosoftWindows';
          d.tpm = false;
          d.memoryGb = 8;
          d.cpuCount = 4;
          d.diskSizeGb = 64;
        } else if (/winpe/i.test(lowerText)) {
          d.osKey = 'win10';
          d.osType = 'Windows';
          d.name = 'Windows PE';
          d.generation = 2;
          d.secureBoot = false;
          d.tpm = false;
          d.memoryGb = 4;
          d.cpuCount = 2;
          d.diskSizeGb = 32;
        } else if (/win(dows)?[\s._-]*10|\b(10586|14\d\d\d|16299|17134|17763|18362|18363|1904\d|21286|21390)\b/i.test(lowerText)) {
          d.osKey = 'win10';
          d.osType = 'Windows';
          d.name = 'Windows 10';
          d.generation = 2;
          d.secureBoot = true;
          d.secureBootTemplate = 'MicrosoftWindows';
          d.tpm = false;
          d.memoryGb = 4;
          d.cpuCount = 4;
          d.diskSizeGb = 64;
        } else {
          const matchedOs = OS_TYPES.find((t) => lowerText.includes(t.toLowerCase()));
          if (matchedOs || /linux/i.test(lowerText)) {
            const osName = matchedOs || 'Linux';
            d.osKey = osName === 'Ubuntu' ? 'ubuntu' : osName === 'Windows' ? 'win11' : 'linux';
            d.osType = osName;
            d.name = osName;
            d.generation = 2;
            d.secureBoot = true;
            d.secureBootTemplate = osName === 'Windows' ? 'MicrosoftWindows' : 'MicrosoftUEFICertificateAuthority';
            d.tpm = osName === 'Windows';
            d.memoryGb = osName === 'Windows' ? 8 : 4;
            d.cpuCount = 4;
            d.diskSizeGb = osName === 'Windows' ? 64 : 40;
          } else {
            d.osKey = 'other';
            d.osType = 'Linux';
            d.name = fallbackName || 'NewVM';
            d.generation = 2;
            d.secureBoot = false;
            d.tpm = false;
            d.memoryGb = 4;
            d.cpuCount = 2;
            d.diskSizeGb = 64;
          }
        }
      };

      if (lower.endsWith('.iso')) {
        if (lower.includes('invalid') || lower.includes('corrupt')) {
          state.vmAddError = '无法识别该镜像，未检测到有效的操作系统引导信息，请更换有效的系统 ISO。';
          return false;
        }
        if (isFileObj) {
          const probe = await probeIsoFileAsync(fileOrName);
          if (!probe.valid) {
            state.vmAddError = probe.reason || '无法识别该镜像，请更换有效的系统 ISO。';
            return false;
          }
        }
        d.sourceKind = 'iso';
        d.sourceFile = clean;
        d.diskMode = 'iso';
        d.isoPath = clean;
        d.existingDiskPath = '';
        d.createDiffDisk = false;
        applyMediaOsPreset(lower, base.replace(/\.iso$/i, '') || 'NewVM');
        if (serverAdapter.isLive) {
          triggerLiveInstallMediaProbe(clean, d.generation);
        }
        state.vmAddStep = 2;
        state.vmAddConfigExpanded = false;
        return true;
      }

      if (lower.endsWith('.vhdx') || lower.endsWith('.vhd')) {
        d.sourceKind = 'disk';
        d.sourceFile = clean;
        d.diskMode = 'existing';
        d.existingDiskPath = clean;
        d.isoPath = '';
        state.vmAddLiveProbe = null;
        d.createDiffDisk = false;
        applyMediaOsPreset(lower, base.replace(/\.(vhdx|vhd)$/i, '') || 'DiskVM');
        if (lower.endsWith('.vhd') && state.vmAddHostArch !== 'arm64' && /win(dows)?[\s._-]*7|vista|xp|2008|legacy/i.test(lower)) {
          d.generation = 1;
          d.secureBoot = false;
          d.tpm = false;
          d.isolation = 'Disabled';
          d.igvmPath = '';
        }
        state.vmAddStep = 2;
        state.vmAddConfigExpanded = false;
        return true;
      }

      state.vmAddError = '请选择单个 .iso、.vhd 或 .vhdx 文件';
      return false;
    };

    const sourcePlanText = () => {
      if (d.sourceKind === 'disk') {
        return d.createDiffDisk
          ? '已识别为虚拟硬盘，将以差异磁盘方式挂载（保留原盘不变）'
          : '已识别为虚拟硬盘，将直接作为系统盘挂载';
      }
      if (d.sourceKind === 'esd') {
        return `已识别为系统映像，将自动新建 ${d.diskSizeGb} GB 虚拟硬盘并展开安装与引导`;
      }
      if (d.sourceKind === 'empty') {
        return `空虚拟机模式，将新建 ${d.diskSizeGb} GB 空白虚拟硬盘，稍后自行安装系统`;
      }
      const sysDesc = d.osKey === 'win11' ? '，已自动开启安全启动与虚拟 TPM'
        : d.osKey === 'linux' ? '，已自动适配 Linux 兼容引导'
        : '';
      return `已识别为 ISO 安装镜像，将新建 ${d.diskSizeGb} GB 虚拟硬盘并从该镜像启动${sysDesc}`;
    };

    const step = state.vmAddStep || 1;
    const isStep1Done = step > 1;
    const isSkipped = isStep1Done && d.sourceKind === 'empty';

    const dropVariant = state.vmAddDropVariant || 'pair';
    const dropVisualHtml = dropVariant === 'stack'
      ? `
        <div class="vm-add-dropzone-stack" aria-hidden="true">
          <div class="vm-add-stack-card back"><span class="fi">&#xE958;</span></div>
          <div class="vm-add-stack-card front"><span class="fi">&#xEDA2;</span></div>
        </div>
      `
      : `
        <div class="vm-add-dropzone-pair" aria-hidden="true">
          <div class="vm-add-pair-card"><span class="fi">&#xE958;</span></div>
          <div class="vm-add-pair-card"><span class="fi">&#xEDA2;</span></div>
        </div>
      `;

    const step1Status = step === 1 ? 'active' : (isSkipped ? 'skipped' : 'done');
    const step2Status = step === 2 ? 'active' : step > 2 ? 'done' : 'pending';

    const step1BodyHtml = step === 1 ? `
      <div class="vm-add-step-body is-fill">
        <div class="vm-add-dropzone ${dropVariant === 'frameless' ? 'is-frameless' : ''}" data-vm-dropzone title="${serverAdapter.isLive ? '点击浏览宿主机上的 .iso / .vhd / .vhdx 文件' : '点击选择或将安装媒介拖到这里'}">
          <input type="file" id="vmAddFileInput" accept=".iso,.vhdx,.vhd" hidden />
          ${dropVisualHtml}
          <div class="vm-add-dropzone-title">${serverAdapter.isLive ? '浏览宿主机 .iso、.vhd、.vhdx 文件' : '支持 .iso、.vhd、.vhdx'}</div>
        </div>
      </div>
    ` : '';

    const renderEnergyCard = (id, title, glyphHtml, min, max, val, unit, disabled = false, readonlyHtml = '', opts = {}) => {
      const ratio = max <= min ? 0 : Math.max(0, Math.min(1, (val - min) / (max - min)));
      const previewOnly = Boolean(opts.previewOnly);
      const barStyleClass = opts.barClass || 'is-step2-thick';
      const iconStyle = opts.iconStyle || 'none'; // 'none' | 'soft' | 'box'
      const layoutMode = opts.layout || 'card'; // 'card' | 'row'
      const headGlyphHtml = iconStyle === 'box'
        ? glyphHtml
        : iconStyle === 'soft'
          ? glyphHtml.replace('vm-add-card-glyph', 'vm-add-card-glyph is-soft')
          : '';
      const sliderAttr = previewOnly ? 'data-preview-slider' : `data-vm-bar-slider="${id}"`;
      const sliderHtml = `
        <div class="winui-energy-slider mode-fader thumb-slim-bar ${barStyleClass} ${disabled ? 'is-disabled' : ''}" ${sliderAttr}
             style="--energy-ratio:${disabled ? '0.0000' : ratio.toFixed(4)};${disabled || previewOnly ? 'pointer-events:none;' : ''}"
             role="slider" aria-valuemin="${min}" aria-valuemax="${max}" aria-valuenow="${val}" aria-disabled="${disabled ? 'true' : 'false'}" tabindex="${disabled || previewOnly ? '-1' : '0'}">
          <div class="winui-energy-track">
            <div class="winui-energy-fill">
              <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
              <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
              <span class="energy-bubble"></span>
            </div>
            <div class="winui-energy-cells-overlay"></div>
          </div>
          <div class="winui-energy-thumb"><span class="thumb-grip"></span></div>
        </div>
      `;
      const valHtml = disabled
        ? readonlyHtml
        : previewOnly
          ? `<span class="vm-add-step2-preview-num">${val}</span><span class="energy-num-unit">${unit}</span>`
          : `<input type="text" class="energy-num-input compact-num" data-vm-energy-input="${id}" value="${val}" style="width:${Math.max(2, String(val).length + 0.5)}ch;max-width:none;" /><span class="energy-num-unit">${unit}</span>`;

      if (layoutMode === 'row') {
        return `
          <div class="energy-card vm-add-row-card ${disabled ? 'is-disabled' : ''}">
            <div class="vm-add-row-title">
              ${headGlyphHtml}
              <span class="setting-label">${title}</span>
            </div>
            <div class="vm-add-row-slider">${sliderHtml}</div>
            <div class="energy-val-inline vm-add-row-val">${valHtml}</div>
          </div>
        `;
      }

      return `
        <div class="energy-card compact-head-mode vm-add-step2-card ${disabled ? 'is-disabled' : ''}">
          <div class="energy-card-head">
            <div class="vm-add-card-title-group">
              ${headGlyphHtml}
              <span class="setting-label">${title}</span>
            </div>
            <div class="energy-val-inline">${valHtml}</div>
          </div>
          ${sliderHtml}
        </div>
      `;
    };

    const renderSwitch = (id, isOn, disabled = false) => `
      <button type="button" class="winui-switch ${isOn ? 'on' : ''} ${disabled ? 'disabled' : ''}" id="${id}"
              style="background:transparent;border:none;padding:0;" ${disabled ? 'disabled' : ''}>
        <span class="winui-switch-track"><span class="winui-switch-thumb"></span></span>
      </button>
    `;

    if (!d.manualPathEdited) {
      d.path = resolveAppDefaultVmPath();
    }

    const normalizeVmAddConstraints = () => {
      if (state.vmAddHostArch === 'arm64' && d.generation === 1) {
        d.generation = 2;
      }
      if (d.nestedVirtualization) {
        d.dynamicMemory = false;
      }
      if (d.generation !== 2) {
        d.secureBoot = false;
        d.tpm = false;
        d.isolation = 'Disabled';
        d.igvmPath = '';
        return;
      }
      if (d.isolation === 'TrustedLaunch') {
        d.secureBoot = true;
        d.tpm = true;
      } else if (['VBS', 'SNP', 'TDX', 'RME'].includes(d.isolation)) {
        d.tpm = true;
      }
      if (d.isolation === 'OpenHCL' && parseFloat(d.version || '0') < 12.0) {
        d.version = '12.3';
      }
    };
    normalizeVmAddConstraints();

    const currentOsType = d.osType || 'Windows';
    const isExistingDisk = d.sourceKind === 'disk';
    const isDiskEmpty = d.sourceKind === 'empty' && d.diskMode === 'empty';
    const isDiskDisabled = isExistingDisk || isDiskEmpty;
    const diskReadonlyHtml = isExistingDisk
      ? `<span class="vm-add-readonly-tag">继承</span>`
      : `<span class="vm-add-readonly-tag">暂不添加磁盘</span>`;
    const hasManagedDiskFile =
      d.sourceKind === 'iso' ||
      (d.sourceKind === 'disk' && d.createDiffDisk) ||
      (d.sourceKind === 'empty' && d.diskMode === 'new');
    const pathDescText = hasManagedDiskFile
      ? '虚拟机配置文件与虚拟硬盘将统一保存在此文件夹内'
      : isExistingDisk
        ? '仅保存虚拟机配置文件，现有原盘保持原路径不变'
        : '仅保存虚拟机配置文件，暂不创建虚拟硬盘';
    const isGen2 = d.generation === 2;
    const isSbLockedByIsolation = isGen2 && d.isolation === 'TrustedLaunch';
    const isTpmLockedByIsolation = isGen2 && ['TrustedLaunch', 'VBS', 'SNP', 'TDX', 'RME'].includes(d.isolation);
    const genInfoDesc = '第 2 代支持 UEFI、安全启动与虚拟 TPM（支持挂载 .vhd 与 .vhdx），传统 BIOS 系统可使用第 1 代';
    const genInfoReason = state.vmAddHostArch === 'arm64' ? '当前 ARM64 宿主机仅支持第 2 代 UEFI 虚拟机' : '';
    const verInfoDesc = '决定虚拟机支持的新特性范围与可迁移兼容的宿主机版本';
    const verInfoReason = isGen2 && d.isolation === 'OpenHCL'
      ? '当前已选 OpenHCL 隔离模式，需要 12.0 及以上 Hyper-V 配置版本'
      : '';
    const dynMemDesc = d.dynamicMemory
      ? '已开启动态内存（与嵌套虚拟化互斥），以所选容量启动并在空闲时向下回收（Windows 保底 2 GB，其他系统 512 MB，上限 1 TB，缓冲 20%）'
      : '关闭时固定分配所选内存容量，开启后将自动关闭嵌套虚拟化并按负载动态调整（Windows 保底 2 GB，其他系统 512 MB，上限 1 TB）';
    const nestedInfoDesc = '允许在虚拟机内部继续运行 WSL2、Docker 或嵌套虚拟机，与动态内存互斥（开启后将自动关闭动态内存）';
    const snapshotsInfoDesc = '允许随时保存和恢复虚拟机当前运行状态，关闭后可避免后台自动生成快照（进行 GPU 或 PCIe 直通建议关闭）';
    const sbInfoDesc = '通过 UEFI 固件校验引导程序签名以防止未授权系统加载';
    const sbInfoReason = !isGen2
      ? '仅第 2 代虚拟机支持 UEFI 安全启动，已自动关闭'
      : isSbLockedByIsolation
        ? '已由 TrustedLaunch 硬件隔离锁定开启'
        : '';
    const sbTplInfoDesc = '随顶部系统选择自动联动默认证书模板，也可手动切换为其他模板';
    const sbTplInfoReason = !isGen2
      ? '仅第 2 代虚拟机支持配置安全启动模板'
      : !d.secureBoot
        ? '需要先开启“安全启动”'
        : '';
    const tpmInfoDesc = '为来宾系统提供硬件级可信平台模块（如 Windows 11 与 BitLocker 所需）';
    const tpmInfoReason = !isGen2
      ? '仅第 2 代虚拟机支持虚拟 TPM，已自动关闭'
      : isTpmLockedByIsolation
        ? `已由 ${d.isolation} 硬件隔离锁定开启`
        : '';
    const isolationDescMap = {
      Disabled: '标准虚拟化模式，不启用额外硬件隔离',
      TrustedLaunch: '开启安全启动与虚拟 TPM 的受信任启动保护',
      VBS: '基于虚拟化的安全隔离并锁定开启虚拟 TPM',
      SNP: 'AMD SEV-SNP 机密计算硬件内存加密隔离',
      TDX: 'Intel TDX 机密计算硬件信任域隔离',
      RME: 'ARM64 CCA / Realm 机密计算硬件隔离',
      OpenHCL: '使用独立 IGVM 固件加载准虚拟化环境'
    };
    const isolationDesc = isolationDescMap[d.isolation] || '为虚拟机启用受信任启动、VBS 或机密计算硬件隔离保护';
    const isolationReason = !isGen2 ? '仅第 2 代虚拟机支持硬件安全隔离' : '';

    const step2AdvPanelHtml = state.vmAddConfigExpanded ? `
      <div class="vm-add-adv-panel" id="vmAddAdvPanel">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2">
            <div class="isa-card-row vm-add-adv-path-row">
              ${renderSettingLabelHtml('存放位置', pathDescText)}
              <div class="vm-add-input-row vm-add-adv-path-input">
                <input type="text" class="winui-textbox" id="vmAddPath" value="${escapeHtmlText(d.path)}" style="flex:1;min-width:0;height:32px;" />
                <button type="button" class="winui-btn" id="vmAddPickPath" style="height:32px;">浏览</button>
              </div>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('虚拟机代数', genInfoDesc, genInfoReason, 'hard')}
              <div class="isa-pill-track">
                <button type="button" class="isa-pill-btn ${isGen2 ? 'active' : ''}" data-vm-gen="2">第 2 代</button>
                <button type="button" class="isa-pill-btn ${d.generation === 1 ? 'active' : ''}" data-vm-gen="1" ${state.vmAddHostArch === 'arm64' ? 'disabled' : ''}>第 1 代</button>
              </div>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('Hyper-V 配置版本', verInfoDesc, verInfoReason)}
              <select class="winui-select" id="vmAddVersionSelect">
                ${versionOptions.map((v) => {
                  const verBlocked = isGen2 && d.isolation === 'OpenHCL' && parseFloat(v) < 12.0;
                  return `<option value="${escapeHtmlText(v)}" ${d.version === v ? 'selected' : ''} ${verBlocked ? 'disabled' : ''}>${escapeHtmlText(v)}</option>`;
                }).join('')}
              </select>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('嵌套虚拟化', nestedInfoDesc)}
              ${renderSwitch('vmAddNestedSwitch', Boolean(d.nestedVirtualization))}
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('动态内存', dynMemDesc)}
              ${renderSwitch('vmAddDynMemSwitch', d.dynamicMemory)}
            </div>
          </div>
          ${d.sourceKind === 'disk' ? `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row">
                ${renderSettingLabelHtml('差异磁盘', '开启后将新建独立差异盘写入变更，保持原始虚拟硬盘文件不变')}
                ${renderSwitch('vmAddDiffSwitch', d.createDiffDisk)}
              </div>
            </div>
          ` : d.sourceKind === 'empty' ? `
            <div class="isa-card uniform-1row ${d.diskMode !== 'new' ? 'span-2' : ''}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml('虚拟磁盘', '选择立即创建空白虚拟硬盘，或先只创建虚拟机配置文件')}
                <select class="winui-select" id="vmAddEmptyDiskSelect">
                  <option value="new" ${d.diskMode === 'new' ? 'selected' : ''}>新建空白磁盘</option>
                  <option value="empty" ${d.diskMode === 'empty' ? 'selected' : ''}>暂不添加磁盘</option>
                </select>
              </div>
            </div>
            ${d.diskMode === 'new' ? `
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('磁盘类型', '动态扩展按实际写入占用空间，固定大小创建时即全额预分配体积')}
                  <div class="isa-pill-track">
                    <button type="button" class="isa-pill-btn ${d.diskType !== 'Fixed' ? 'active' : ''}" data-vm-disk-type="Dynamic">动态扩展</button>
                    <button type="button" class="isa-pill-btn ${d.diskType === 'Fixed' ? 'active' : ''}" data-vm-disk-type="Fixed">固定大小</button>
                  </div>
                </div>
              </div>
            ` : ''}
          ` : `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row">
                ${renderSettingLabelHtml('磁盘类型', '动态扩展按实际写入占用空间，固定大小创建时即全额预分配体积')}
                <div class="isa-pill-track">
                  <button type="button" class="isa-pill-btn ${d.diskType !== 'Fixed' ? 'active' : ''}" data-vm-disk-type="Dynamic">动态扩展</button>
                  <button type="button" class="isa-pill-btn ${d.diskType === 'Fixed' ? 'active' : ''}" data-vm-disk-type="Fixed">固定大小</button>
                </div>
              </div>
            </div>
          `}
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('虚拟交换机', '选择新虚拟机网络适配器连接的虚拟交换机，选择未连接时仍会创建未插线网卡')}
              <select class="winui-select" id="vmAddSwitchSelect">
                ${liveSwitchList.map((sw) => {
                  const sel = serverAdapter.isLive ? d.switchId === sw.id : d.switchName === sw.name;
                  return `<option value="${escapeHtmlText(sw.id)}" ${sel ? 'selected' : ''}>${escapeHtmlText(sw.name)}</option>`;
                }).join('')}
                <option value="" ${(serverAdapter.isLive ? !d.switchId : !d.switchName) ? 'selected' : ''}>未连接</option>
              </select>
            </div>
          </div>
          <div class="isa-card uniform-1row">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('快照', snapshotsInfoDesc)}
              ${renderSwitch('vmAddSnapshotsSwitch', d.snapshotsEnabled !== false)}
            </div>
          </div>
          <div class="isa-card uniform-1row ${!isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('安全启动', sbInfoDesc, sbInfoReason, !isGen2 ? 'hard' : 'action')}
              ${renderSwitch('vmAddSbSwitch', d.secureBoot && isGen2, !isGen2 || isSbLockedByIsolation)}
            </div>
          </div>
          <div class="isa-card uniform-1row ${!d.secureBoot || !isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('安全启动模板', sbTplInfoDesc, sbTplInfoReason, !isGen2 ? 'hard' : 'action')}
              <select class="winui-select" id="vmAddSbTemplateSelect" ${!d.secureBoot || !isGen2 ? 'disabled' : ''}>
                <option value="" ${!d.secureBootTemplate ? 'selected' : ''}>宿主机默认</option>
                <option value="MicrosoftWindows" ${d.secureBootTemplate === 'MicrosoftWindows' ? 'selected' : ''}>Microsoft Windows</option>
                <option value="MicrosoftUEFICertificateAuthority" ${d.secureBootTemplate === 'MicrosoftUEFICertificateAuthority' ? 'selected' : ''}>Microsoft UEFI 证书颁发机构</option>
                <option value="OpenSourceShieldedVM" ${d.secureBootTemplate === 'OpenSourceShieldedVM' ? 'selected' : ''}>受防护的开源 VM</option>
              </select>
            </div>
          </div>
          <div class="isa-card uniform-1row ${!isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('虚拟 TPM', tpmInfoDesc, tpmInfoReason, !isGen2 ? 'hard' : 'action')}
              ${renderSwitch('vmAddTpmSwitch', d.tpm && isGen2, !isGen2 || isTpmLockedByIsolation)}
            </div>
          </div>
          <div class="isa-card uniform-1row ${!isGen2 ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('硬件隔离模式', isolationDesc, isolationReason, 'hard')}
              <select class="winui-select" id="vmAddIsolationSelect" ${!isGen2 ? 'disabled' : ''}>
                ${isolationOptions.map((mode) => {
                  const label = mode === 'Disabled' ? '关闭' : mode;
                  return `<option value="${escapeHtmlText(mode)}" ${d.isolation === mode ? 'selected' : ''}>${escapeHtmlText(label)}</option>`;
                }).join('')}
              </select>
            </div>
          </div>
          ${isGen2 && d.isolation === 'OpenHCL' ? `
            <div class="isa-card uniform-1row span-2">
              <div class="isa-card-row vm-add-adv-path-row">
                ${renderSettingLabelHtml('OpenHCL IGVM 固件', '指定用于加载准虚拟化 UEFI 的 .bin 或 .igvm 固件映像')}
                <div class="vm-add-input-row vm-add-adv-path-input">
                  <input type="text" class="winui-textbox" id="vmAddIgvmPath" value="${escapeHtmlText(d.igvmPath || '')}" placeholder="选择 .bin / .igvm 固件文件" style="flex:1;min-width:0;height:32px;" />
                  <button type="button" class="winui-btn" id="vmAddPickIgvm" style="height:32px;">浏览</button>
                </div>
              </div>
            </div>
          ` : ''}
        </div>
      </div>
    ` : '';

    const advSummaryChips = [
      `第 ${d.generation || 2} 代`,
      d.switchName || '未连接网络',
      isGen2 && d.secureBoot ? '安全启动' : '安全启动关',
      isGen2 && d.tpm ? '虚拟 TPM' : ''
    ].filter(Boolean).join(' / ');

    const step2BodyHtml = step === 2 ? `
      <div class="vm-add-step-body">
        <div class="vm-add-cfg-stack">
          <div class="isa-grid-2x2">
            <div class="energy-card compact-head-mode vm-add-step2-card vm-add-name-card">
              <div class="energy-card-head">
                <div class="vm-add-card-title-group">
                  <span class="setting-label">虚拟机名称</span>
                </div>
                <button type="button" class="vm-add-os-chip" id="vmAddIconBtn" title="选择系统图标">
                  <img id="vmAddOsImg" src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
                  <span id="vmAddOsLabel">${escapeHtmlText(currentOsType)}</span>
                  <span class="fi vm-add-os-caret">&#xE70D;</span>
                </button>
              </div>
              <input type="text" class="winui-textbox vm-add-card-input" id="vmAddName" value="${escapeHtmlText(d.name)}" placeholder="输入虚拟机名称" />
              <div class="os-picker-flyout" id="vmAddOsFlyout" hidden>
                <div class="os-picker-search-wrap">
                  <span class="fi os-picker-search-icon">&#xE721;</span>
                  <input type="text" class="os-picker-search" id="vmAddOsSearch" placeholder="搜索系统…" autocomplete="off" />
                </div>
                <div class="os-picker-grid" id="vmAddOsGrid"></div>
              </div>
            </div>
            ${renderEnergyCard('cpu', 'CPU 数量', '', 1, hostCpuMax, d.cpuCount, '核')}
            ${renderEnergyCard('mem', '内存容量', '', 1, hostMemMaxGb, d.memoryGb, 'GB')}
            ${renderEnergyCard('disk', '磁盘容量', '', 20, 512, d.diskSizeGb, 'GB', isDiskDisabled, diskReadonlyHtml)}
          </div>
          <button type="button" class="vm-add-adv-expander ${state.vmAddConfigExpanded ? 'is-open' : ''}" id="vmAddToggleAdv">
            <span class="vm-add-adv-expander-main">
              <span class="vm-add-adv-expander-title">${state.vmAddConfigExpanded ? '更少设置' : '更多设置'}</span>
            </span>
            <span class="fi vm-add-adv-expander-chevron">&#xE70D;</span>
          </button>
          ${step2AdvPanelHtml}
        </div>
      </div>
    ` : '';

    const c = state.vmAddCreate;
    const hasStep4 = canUnattendInstall(d);
    const step3Status = step < 3
      ? 'pending'
      : step > 3 || c.status === 'success'
        ? 'done'
        : c.status === 'error'
          ? 'error'
          : 'creating';
    const step3HeaderActionsHtml = step !== 3
      ? ''
      : c.status === 'success'
        ? hasStep4
          ? `
            <div class="vm-add-step-actions">
              <button type="button" class="vm-add-btn-sm" id="vmAddCreateDoneBtn">完成</button>
              <button type="button" class="winui-btn accent" id="vmAddCreateNextStep4Btn">下一步</button>
            </div>
          `
          : `
            <div class="vm-add-step-actions">
              <button type="button" class="winui-btn accent" id="vmAddCreateDoneBtn">完成</button>
            </div>
          `
        : c.status === 'error'
          ? `
            <div class="vm-add-step-actions">
              <button type="button" class="vm-add-btn-sm" id="vmAddCreateBackBtn">返回修改</button>
              <button type="button" class="winui-btn accent" id="vmAddCreateRetryBtn">重新尝试</button>
            </div>
          `
          : '';

    const activeCreateStage = (c.stages || []).find((s) => s.state === 'running');
    const createTitleText = c.status === 'success'
      ? `已创建 ${escapeHtmlText(c.actualName || d.name || 'NewVM')}`
      : c.status === 'error'
        ? '创建虚拟机失败'
        : (activeCreateStage?.runningText || '正在准备创建…');
    const createSubText = c.status === 'error'
      ? (c.errorHint || '请返回修改配置后重试')
      : '';
    const createRatio = c.status === 'success'
      ? 1
      : Math.max(0.03, Math.min(0.97, (c.progress || 3) / 100));
    const createPctNum = Math.max(3, Math.min(100, createRatio * 100));
    const stagesList = c.stages || [];
    const doneStageCount = stagesList.filter((s) => s.state === 'done').length;
    const activeStageIdx = stagesList.findIndex((s) => s.state === 'running');
    const curStepNum = activeStageIdx >= 0 ? activeStageIdx + 1 : Math.min(stagesList.length, doneStageCount + 1);
    const railPct = stagesList.length > 1
      ? Math.max(0, Math.min(100, ((activeStageIdx >= 0 ? activeStageIdx : doneStageCount) / (stagesList.length - 1)) * 100))
      : 100;

    const flowConnectorHtml = c.status === 'success'
      ? '<span class="vm-add-create-flow-status vm-add-flow-conn"><span class="fi" style="color:#3ccb5f;">&#xEC61;</span></span>'
      : c.status === 'error'
        ? '<span class="vm-add-create-flow-status vm-add-flow-conn"><span class="fi" style="color:#f87171;">&#xEA39;</span></span>'
        : '<span class="vm-add-create-chevrons vm-add-flow-conn" aria-hidden="true"><span class="fi">&#xE76C;</span><span class="fi">&#xE76C;</span><span class="fi">&#xE76C;</span></span>';

    const sourceGlyphHtml = d.sourceKind === 'iso'
      ? '<span class="fi">&#xE958;</span>'
      : d.sourceKind === 'disk'
        ? '<span class="fi">&#xEDA2;</span>'
        : '<span class="fi">&#xE713;</span>';

    const createAlpha = c.status === 'success' ? '1' : (0.52 + createRatio * 0.48).toFixed(3);
    const renderFlowVisualHtml = (modeKey) => {
      const m = modeKey || state.vmAddFlowIconMode || 'screen-inside';
      const statusCls = c.status === 'success' ? 'is-done' : c.status === 'creating' ? 'is-creating' : '';
      const vmMonitorHtml = `
        <div class="vm-monitor-preview is-vm-add" data-create-alpha style="--create-alpha:${createAlpha};">
          <div class="vm-monitor-screen">
            <div class="vm-monitor-inner">
              <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
            </div>
          </div>
          <div class="vm-monitor-neck"></div>
          <div class="vm-monitor-base"></div>
        </div>
      `;
      if (m === 'stack-fusion') {
        if (c.status === 'success') return vmMonitorHtml;
        return `
          <div class="vm-add-create-stack ${statusCls}" data-create-alpha style="--create-alpha:${createAlpha};">
            <div class="vm-add-stack-card back">${sourceGlyphHtml}</div>
            <div class="vm-add-stack-card front"><img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" /></div>
          </div>
        `;
      }
      if (m === 'media-to-os' || m === 'merge-to-os') {
        const mergedCls = m === 'merge-to-os' && c.status === 'success' ? 'is-merged' : '';
        return `
          <div class="vm-add-create-flow ${mergedCls}">
            <div class="vm-add-pair-card vm-add-source-card">${sourceGlyphHtml}</div>
            ${flowConnectorHtml}
            <div class="vm-add-pair-card vm-add-target-card" data-create-alpha style="--create-alpha:${createAlpha};">
              <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
            </div>
          </div>
        `;
      }
      return vmMonitorHtml;
    };

    const renderStageGlyph = (stageState) => (
      stageState === 'done'
        ? '<span class="fi" style="color:#3ccb5f;">&#xEC61;</span>'
        : stageState === 'running'
          ? '<span class="vm-add-stage-ring"></span>'
          : stageState === 'error'
            ? '<span class="fi" style="color:#f87171;">&#xEA39;</span>'
            : '<span class="fi" style="opacity:0.45;">&#xEA3A;</span>'
    );

    const inlineStagesHtml = stagesList.map((stage) => `
      <span class="vm-add-create-step is-${stage.state}" data-stage-base-class="vm-add-create-step" data-create-stage="${stage.key}">
        <span class="vm-add-create-step-icon">${renderStageGlyph(stage.state)}</span>
        <span>${escapeHtmlText(stage.title)}</span>
      </span>
    `).join('');

    const energyProgressBarHtml = (extraClass = '') => `
      <div class="winui-energy-slider mode-fader is-create-progress ${c.status === 'creating' ? 'is-dragging' : ''} ${extraClass}"
           data-create-energy style="--energy-ratio:${createRatio.toFixed(4)};">
        <div class="winui-energy-track">
          <div class="winui-energy-fill" ${c.status === 'error' ? 'style="background:#f87171;"' : ''}>
            <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
            <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
          </div>
        </div>
      </div>
    `;

    const renderStep3CandidateHtml = (variantKey, flowModeOverride) => {
      if (variantKey === 'ring-focus') {
        const circ = 194.78;
        const offset = (circ * (1 - createRatio)).toFixed(2);
        const ringStatusCls = c.status === 'success' ? 'is-success' : c.status === 'error' ? 'is-error' : '';
        return `
          <div class="vm-add-create-panel">
            <div class="vm-add-ring-wrap">
              <svg class="vm-add-ring-svg" viewBox="0 0 76 76" aria-hidden="true">
                <circle class="vm-add-ring-track" cx="38" cy="38" r="31"></circle>
                <circle class="vm-add-ring-fill ${ringStatusCls}" cx="38" cy="38" r="31" data-create-ring
                        stroke-dasharray="${circ}" stroke-dashoffset="${offset}"></circle>
              </svg>
              <div class="vm-add-ring-center">
                <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
              </div>
            </div>
            <div class="vm-add-dropzone-title" data-create-sub>${createTitleText}</div>
            ${createSubText ? `<div class="vm-add-dropzone-sub">${escapeHtmlText(createSubText)}</div>` : ''}
          </div>
        `;
      }
      if (variantKey === 'win11-line') {
        return `
          <div class="vm-add-create-panel is-frameless">
            <img class="vm-add-create-os-lg" src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
            <div class="vm-add-dropzone-title" data-create-sub>${createTitleText}</div>
            ${createSubText ? `<div class="vm-add-dropzone-sub">${escapeHtmlText(createSubText)}</div>` : ''}
            ${c.status === 'creating' ? `
              <div class="vm-add-win11-line">
                <div class="vm-add-win11-line-fill is-indet" data-create-bar style="width:${createPctNum.toFixed(1)}%;"></div>
              </div>
            ` : ''}
          </div>
        `;
      }
      if (variantKey === 'horizontal-stepper') {
        const nodesHtml = stagesList.map((stage) => `
          <div class="vm-add-stepper-node vm-add-create-step is-${stage.state}" data-stage-base-class="vm-add-stepper-node vm-add-create-step" data-create-stage="${stage.key}">
            <div class="vm-add-stepper-circle vm-add-create-step-icon">${renderStageGlyph(stage.state)}</div>
            <span class="vm-add-stepper-label">${escapeHtmlText(stage.title)}</span>
          </div>
        `).join('');
        return `
          <div class="vm-add-create-panel">
            <div class="vm-add-split-top" style="gap:10px;">
              <div class="vm-add-pair-card is-sm">
                <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
              </div>
              <div class="vm-add-dropzone-title">${createTitleText}</div>
            </div>
            <div class="vm-add-stepper-track">
              <div class="vm-add-stepper-rail-bg">
                <div class="vm-add-stepper-rail-fill" data-create-rail style="width:${railPct.toFixed(1)}%;"></div>
              </div>
              <div class="vm-add-stepper-nodes">${nodesHtml}</div>
            </div>
            <div class="vm-add-dropzone-sub" data-create-sub>${escapeHtmlText(createSubText)}</div>
          </div>
        `;
      }
      if (variantKey === 'split-card') {
        const fracLabel = c.status === 'success'
          ? '已完成'
          : c.status === 'error'
            ? '已中止'
            : `${curStepNum} / ${stagesList.length}`;
        return `
          <div class="vm-add-split-card">
            <div class="vm-add-split-top">
              <div class="vm-add-pair-card is-sm">
                <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
              </div>
              <div class="vm-add-split-copy">
                <div class="vm-add-split-title">${createTitleText}</div>
                <div class="vm-add-split-sub" data-create-sub>${escapeHtmlText(createSubText)}</div>
              </div>
              <div class="vm-add-split-frac" data-create-frac>${fracLabel}</div>
            </div>
            ${energyProgressBarHtml('is-wide')}
            ${c.status !== 'success' ? `
              <div class="vm-add-create-steps-inline" style="justify-content:flex-start;margin-top:0;">${inlineStagesHtml}</div>
            ` : ''}
          </div>
        `;
      }
      if (variantKey === 'bento-summary') {
        const bentoTilesHtml = stagesList.map((stage, idx) => {
          const spanCls = stagesList.length % 2 === 1 && idx === stagesList.length - 1 ? ' span-2' : '';
          const baseCls = `isa-card uniform-1row vm-add-isa-step${spanCls}`;
          return `
            <div class="${baseCls} is-${stage.state}" data-stage-base-class="${baseCls}" data-create-stage="${stage.key}">
              <div class="isa-card-row">
                <div style="display:flex;align-items:center;gap:8px;min-width:0;">
                  <span class="vm-add-create-step-icon">${renderStageGlyph(stage.state)}</span>
                  <span class="setting-label-title">${escapeHtmlText(stage.title)}</span>
                </div>
                <span class="vm-add-bento-tile-tag" title="${escapeHtmlText(stage.desc)}">${escapeHtmlText(stage.desc)}</span>
              </div>
            </div>
          `;
        }).join('');
        return `
          <div class="vm-add-bento-top">
            <div class="vm-add-split-card" style="padding:16px 18px;gap:12px;">
              <div class="vm-add-split-top">
                <div class="vm-add-pair-card is-sm">
                  <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
                </div>
                <div class="vm-add-split-copy">
                  <div class="vm-add-split-title">${createTitleText}</div>
                  <div class="vm-add-split-sub" data-create-sub>${escapeHtmlText(createSubText)}</div>
                </div>
              </div>
              ${energyProgressBarHtml('is-wide')}
            </div>
            <div class="isa-grid-2x2">${bentoTilesHtml}</div>
          </div>
        `;
      }
      if (variantKey === 'stage-console') {
        const consoleRowsHtml = stagesList.map((stage) => `
          <div class="vm-add-console-row vm-add-create-step is-${stage.state}" data-stage-base-class="vm-add-console-row vm-add-create-step" data-create-stage="${stage.key}">
            <span class="vm-add-create-step-icon">${renderStageGlyph(stage.state)}</span>
            <span>${escapeHtmlText(stage.title)}</span>
            <span class="vm-add-console-row-val">${escapeHtmlText(stage.desc)}</span>
          </div>
        `).join('');
        return `
          <div class="vm-add-console-card">
            <div class="vm-add-console-toptrack">
              <div class="vm-add-win11-line-fill ${c.status === 'creating' ? 'is-indet' : ''}" data-create-bar
                   style="width:${createPctNum.toFixed(1)}%;${c.status === 'success' ? 'background:#3ccb5f;' : c.status === 'error' ? 'background:#f87171;' : ''}"></div>
            </div>
            <div class="vm-add-console-head">
              <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
              <div class="vm-add-split-copy">
                <div class="vm-add-split-title">${createTitleText}</div>
                <div class="vm-add-split-sub" data-create-sub>${escapeHtmlText(createSubText)}</div>
              </div>
            </div>
            <div class="vm-add-console-rows">${consoleRowsHtml}</div>
          </div>
        `;
      }
      return `
        <div class="vm-add-create-panel">
          ${renderFlowVisualHtml(flowModeOverride)}
          <div class="vm-add-dropzone-title" data-create-sub>${createTitleText}</div>
          ${createSubText ? `<div class="vm-add-dropzone-sub">${escapeHtmlText(createSubText)}</div>` : ''}
          ${energyProgressBarHtml()}
        </div>
      `;
    };

    const progressVariant = state.vmAddProgressVariant || 'flow-energy';
    const variantChips = [
      { key: 'flow-energy', label: '1 双卡传输' },
      { key: 'ring-focus', label: '2 圆环中心' },
      { key: 'win11-line', label: '3 极简微线' },
      { key: 'horizontal-stepper', label: '4 横向节点' },
      { key: 'split-card', label: '5 双列进度卡' },
      { key: 'bento-summary', label: '6 规格网格' },
      { key: 'stage-console', label: '7 轻量清单流' }
    ];
    const simChips = [
      { key: 'success', label: '单次走完' },
      { key: 'name-conflict', label: '同名避让' },
      { key: 'disk-error', label: '磁盘报错' },
      { key: 'tpm-error', label: '安全报错' }
    ];

    const step3CompareToolbarHtml = `
      <div class="vm-add-compare-toolbar">
        <button type="button" class="vm-add-demo-chip" id="vmAddLoopToggleBtn"
                style="${c.loopPreview && c.status === 'creating' ? 'border-color:var(--VmAccentBrush);color:var(--TextFillColorPrimaryBrush);' : ''}">循环进行中</button>
        <button type="button" class="vm-add-demo-chip" id="vmAddInstantDoneBtn"
                style="${!c.loopPreview && c.status === 'success' ? 'border-color:var(--VmAccentBrush);color:var(--TextFillColorPrimaryBrush);' : ''}">已完成态</button>
        ${simChips.map((chip) => `
          <button type="button" class="vm-add-demo-chip" data-vmadd-sim="${chip.key}"
                  style="${c.simOutcome === chip.key && (c.status === 'error' || !c.loopPreview) ? 'border-color:var(--VmAccentBrush);color:var(--TextFillColorPrimaryBrush);' : ''}">${chip.label}</button>
        `).join('')}
        <button type="button" class="vm-add-demo-chip" id="vmAddToggleCompareBtn"
                style="${state.vmAddCompareAll ? 'border-color:var(--VmAccentBrush);color:var(--TextFillColorPrimaryBrush);' : ''}">
          ${state.vmAddCompareAll ? '返回单卡' : '7款样式对比'}
        </button>
      </div>
    `;

    const step3MainHtml = renderStep3CandidateHtml(progressVariant, 'screen-inside');

    const step3BodyHtml = step === 3 ? `
      <div class="vm-add-step-body is-fill">
        ${step3MainHtml}
      </div>
    ` : '';

    const ins = state.vmAddInstall;
    const unattendOpts = hasStep4 ? ensureVmAddInstallDefaults() : null;
    const unattendCompName = String(c.actualName || d.name || 'NewVM').trim();
    const unattendErr = hasStep4 ? validateVmAddUnattend(ins, unattendCompName) : '';
    const step4Status = !hasStep4 || step < 4
      ? 'pending'
      : ins.phase === 'done'
        ? 'done'
        : ins.phase === 'error'
          ? 'error'
          : ins.phase === 'installing'
            ? 'creating'
            : 'active';
    const step4HeaderActionsHtml = !hasStep4 || step !== 4
      ? ''
      : ins.phase === 'config'
        ? `
          <div class="vm-add-step-actions">
            <button type="button" class="vm-add-btn-sm" id="vmAddUnattendSkipBtn">完成</button>
            <button type="button" class="winui-btn accent" id="vmAddUnattendStartBtn" ${unattendErr ? 'disabled' : ''}>开始安装</button>
          </div>
        `
        : ins.phase === 'installing'
          ? `
            <div class="vm-add-step-actions">
              <button type="button" class="vm-add-btn-sm" id="vmAddInstallConsoleBtn">连接</button>
              <button type="button" class="winui-btn accent" id="vmAddInstallBgBtn">后台继续</button>
            </div>
          `
          : ins.phase === 'done'
            ? `
              <div class="vm-add-step-actions">
                <button type="button" class="vm-add-btn-sm" id="vmAddInstallConsoleBtn">连接</button>
                <button type="button" class="winui-btn accent" id="vmAddInstallDoneBtn">完成</button>
              </div>
            `
            : `
              <div class="vm-add-step-actions">
                <button type="button" class="winui-btn accent" id="vmAddInstallDoneBtn">完成</button>
              </div>
            `;

    const installRatio = ins.phase === 'done'
      ? 1
      : Math.max(0.03, Math.min(0.97, (ins.progress || 3) / 100));
    const installAlpha = ins.phase === 'done' ? '1' : (0.52 + installRatio * 0.48).toFixed(3);
    const installTitleText = ins.phase === 'done'
      ? `已完成 ${escapeHtmlText(unattendCompName)} 系统安装`
      : ins.phase === 'error'
        ? '自动安装未完成'
        : (ins.stageText || '正在准备安装…');
    const installLiveExpanded = isVmAddInstallLiveExpanded(ins);
    const installLiveScene = getVmAddInstallLiveScene(ins.progress, ins.edition || unattendCompName);

    const step4BodyHtml = hasStep4 && step === 4 ? `
      <div class="vm-add-step-body ${ins.phase === 'config' ? '' : 'is-fill'}">
        ${ins.phase === 'config' ? `
          <div class="vm-add-adv-panel">
            <div class="isa-grid-2x2">
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('系统版本')}
                  <select class="winui-select" id="vmAddUnattendEdition">
                    ${unattendOpts.editions.map((opt) => `<option value="${escapeHtmlText(opt.value)}" ${ins.edition === opt.value ? 'selected' : ''}>${escapeHtmlText(opt.label)}</option>`).join('')}
                  </select>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('界面语言')}
                  <select class="winui-select" id="vmAddUnattendLang" ${unattendOpts.isSingleLanguage ? 'disabled' : ''}>
                    ${unattendOpts.languages.map((lang) => `<option value="${escapeHtmlText(lang.value)}" ${ins.language === lang.value ? 'selected' : ''}>${escapeHtmlText(lang.label)}</option>`).join('')}
                  </select>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('用户名')}
                  <input type="text" class="winui-textbox vm-add-unattend-input" id="vmAddUnattendUser" value="${escapeHtmlText(ins.username)}" placeholder="输入本地用户名" autocomplete="off" />
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('登录密码')}
                  <div class="vm-add-unattend-pass-wrap">
                    <input type="${ins.showPassword ? 'text' : 'password'}" class="winui-textbox vm-add-unattend-input has-toggle" id="vmAddUnattendPass" value="${escapeHtmlText(ins.password || '')}" placeholder="留空则免密登录" autocomplete="new-password" />
                    <button type="button" class="vm-add-pass-eye" id="vmAddUnattendPassToggle" title="${ins.showPassword ? '隐藏密码' : '显示密码'}">
                      <span class="fi">${ins.showPassword ? '&#xED1A;' : '&#xE7B3;'}</span>
                    </button>
                  </div>
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('跳过硬件检查与 OOBE', '跳过 TPM、安全启动与内存等硬件检查，并在 OOBE 首次设置中跳过强制联网与在线账户要求，离线完成安装')}
                  ${renderSwitch('vmAddUnattendBypass', ins.bypassChecks)}
                </div>
              </div>
              <div class="isa-card uniform-1row">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml(
                    /核心模式|core/i.test(String(ins.edition || '')) ? '首次自动登录' : '自动登录桌面',
                    /核心模式|core/i.test(String(ins.edition || '')) ? '首次配置完成后自动登录系统控制台' : '首次配置完成后自动跳过锁屏并进入桌面'
                  )}
                  ${renderSwitch('vmAddUnattendAutoLogon', ins.autoLogon)}
                </div>
              </div>
            </div>
          </div>
        ` : `
          <div class="vm-add-create-panel is-install-stage ${installLiveExpanded ? 'is-live-expanded-stage' : ''}" data-install-stage>
            ${ins.phase === 'installing' ? `
              <button type="button" class="vm-install-mode-toggle" id="vmAddInstallLiveToggleBtn"
                      title="${ins.livePreview ? '切换为简约图标' : '展开实时画面'}">
                <span class="fi">${ins.livePreview ? '&#xED1A;' : '&#xE7B3;'}</span>
                <span>${ins.livePreview ? '简约图标' : '实时画面'}</span>
              </button>
            ` : ''}
            <div class="vm-monitor-preview is-vm-add ${ins.phase === 'installing' ? 'is-live-toggleable' : ''} ${installLiveExpanded ? 'is-live-expanded' : ''}"
                 id="vmAddInstallMonitorPreview"
                 title="${installLiveExpanded ? '点击打开完整控制台' : (ins.phase === 'installing' ? '点击展开实时画面' : '')}"
                 data-install-alpha style="--create-alpha:${installAlpha};">
              <div class="vm-monitor-screen">
                <div class="vm-monitor-inner">
                  <img src="/ui-design/os/${escapeHtmlText(currentOsType)}.svg" alt="" />
                  <div class="vm-install-live-feed ${installLiveScene.className}" data-install-live-feed data-scene-key="${installLiveScene.key}">
                    ${installLiveScene.html}
                  </div>
                  <div class="vm-install-live-hover-cta"><span class="fi" style="font-size:12px;">&#xE8A7;</span><span>打开完整控制台</span></div>
                </div>
              </div>
              <div class="vm-monitor-neck"></div>
              <div class="vm-monitor-base"></div>
            </div>
            <div class="vm-add-dropzone-title" data-install-sub>${installTitleText}</div>
            <div class="winui-energy-slider mode-fader is-create-progress ${ins.phase === 'installing' ? 'is-dragging' : ''}"
                 data-install-energy style="--energy-ratio:${installRatio.toFixed(4)};">
              <div class="winui-energy-track">
                <div class="winui-energy-fill" ${ins.phase === 'error' ? 'style="background:#f87171;"' : ''}>
                  <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                  <span class="energy-bubble"></span><span class="energy-bubble"></span><span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
              </div>
            </div>
          </div>
        `}
      </div>
    ` : '';

    const stepperBadgeHtml = (num, status) => {
      if (status === 'skipped') return '<span class="fi" style="font-size:14px;color:var(--TextFillColorTertiaryBrush);">&#xE738;</span>';
      if (status === 'done') return '<span class="winui-floating-toast-badge" style="width:16px;height:16px;"><span class="fi" style="font-size:9px;">&#xE73E;</span></span>';
      if (status === 'creating') return '<span class="vm-add-step-ring" aria-hidden="true"></span>';
      if (status === 'error') return '<span class="winui-floating-banner-badge" style="width:16px;height:16px;"><span class="fi" style="font-size:9px;">&#xE711;</span></span>';
      return `<span class="vm-add-step-num-badge ${status === 'active' ? 'is-active' : ''}">${num}</span>`;
    };
    const crumbClassFor = (status) => (status === 'error'
      ? 'is-error'
      : status === 'active' || status === 'creating'
        ? 'is-active'
        : status === 'done' || status === 'skipped'
          ? 'is-done'
          : 'is-pending');
    const step1CanClick = step === 2;
    const step2CanClick = step === 3 && c.status === 'error';
    const activeHeaderActionsHtml = step === 1
      ? '<button type="button" class="winui-btn accent" data-vm-skip>跳过</button>'
      : step === 2
        ? `
          <button type="button" class="vm-add-btn-sm" id="vmAddBackStep1Btn">返回</button>
          <button type="button" class="winui-btn accent" id="vmAddSubmit">下一步</button>
        `
        : step === 3
          ? step3HeaderActionsHtml
          : step4HeaderActionsHtml;
    const topStepperBarHtml = `
      <div class="vm-add-stepper-bar">
        <div class="vm-add-stepper-crumbs">
          ${step1CanClick ? `
            <button type="button" class="vm-add-stepper-crumb ${crumbClassFor(step1Status)}" data-vmadd-back-step1 title="返回重选媒介">
              ${stepperBadgeHtml(1, step1Status)}
              <span>准备安装媒介</span>
            </button>
          ` : `
            <span class="vm-add-stepper-crumb ${crumbClassFor(step1Status)}">
              ${stepperBadgeHtml(1, step1Status)}
              <span>准备安装媒介</span>
            </span>
          `}
          <span class="fi vm-add-stepper-sep">&#xE76C;</span>
          ${step2CanClick ? `
            <button type="button" class="vm-add-stepper-crumb ${crumbClassFor(step2Status)}" data-vmadd-back-step2 title="返回修改配置">
              ${stepperBadgeHtml(2, step2Status)}
              <span>配置虚拟机</span>
            </button>
          ` : `
            <span class="vm-add-stepper-crumb ${crumbClassFor(step2Status)}">
              ${stepperBadgeHtml(2, step2Status)}
              <span>配置虚拟机</span>
            </span>
          `}
          <span class="fi vm-add-stepper-sep">&#xE76C;</span>
          <span class="vm-add-stepper-crumb ${crumbClassFor(step3Status)}">
            ${stepperBadgeHtml(3, step3Status)}
            <span>创建虚拟机</span>
          </span>
          ${hasStep4 ? `
            <span class="fi vm-add-stepper-sep">&#xE76C;</span>
            <span class="vm-add-stepper-crumb ${crumbClassFor(step4Status)}">
              ${stepperBadgeHtml(4, step4Status)}
              <span>安装系统</span>
            </span>
          ` : ''}
        </div>
        ${activeHeaderActionsHtml ? `<div class="vm-add-stepper-actions">${activeHeaderActionsHtml}</div>` : ''}
      </div>
    `;

    const wizardBottomNotice = step === 1 && state.vmAddError
      ? { severity: 'warning', text: state.vmAddError }
      : step === 3 && c.status === 'error'
        ? { severity: 'error', text: c.errorMessage || '创建虚拟机失败' }
        : step === 4 && hasStep4 && ins.phase === 'config' && unattendErr
          ? { severity: 'warning', text: unattendErr }
          : step === 4 && hasStep4 && ins.phase === 'error'
            ? { severity: 'error', text: ins.errorMessage || '自动安装未完成' }
            : null;

    const basicBody = `
      <div class="vm-add-scroll">
        <div class="vm-add-workflow is-wizard-fill" style="padding-bottom:12px;">
          ${topStepperBarHtml}
          ${step1BodyHtml}
          ${step2BodyHtml}
          ${step3BodyHtml}
          ${step4BodyHtml}
        </div>
      </div>
      <div class="winui-floating-banner ${wizardBottomNotice?.severity === 'warning' ? 'is-warning' : 'is-error'}" id="vmAddUnattendErrorBanner" ${wizardBottomNotice ? '' : 'hidden'}>
        <span class="winui-floating-banner-badge"><span class="fi">${wizardBottomNotice?.severity === 'warning' ? '&#xE7BA;' : '&#xE711;'}</span></span>
        <span class="winui-floating-banner-text" id="vmAddUnattendErrorText">${wizardBottomNotice ? escapeHtmlText(wizardBottomNotice.text) : ''}</span>
        <div class="winui-floating-banner-actions">
          <button type="button" class="winui-floating-banner-close" onclick="this.closest('.winui-floating-banner').hidden=true" title="关闭">
            <span class="fi" style="font-size:11px;">&#xE711;</span>
          </button>
        </div>
      </div>
    `;

    const advancedBody = `
      <div class="vm-add-scroll">
        <div class="vm-add-container">
          <div class="vm-add-card">
            <div class="vm-add-card-title">基本信息</div>
            <div class="vm-add-basic-meta">
              <div class="vm-add-field">
                <span class="vm-add-label">名称</span>
                <input type="text" class="vm-add-input" id="vmAddName" value="${escapeHtmlText(d.name)}" />
              </div>
              <div class="vm-add-field">
                <span class="vm-add-label">批量创建数量</span>
                <input type="number" class="vm-add-input" id="vmAddQty" min="1" max="16" value="${d.quantity}" style="width:110px;" />
              </div>
            </div>
            <div class="vm-add-field">
              <span class="vm-add-label">配置存放位置</span>
              <div class="vm-add-input-row">
                <input type="text" class="vm-add-input" id="vmAddPath" value="${escapeHtmlText(d.path)}" />
                <button type="button" class="vm-add-btn-sm" id="vmAddPickPath">浏览…</button>
              </div>
            </div>
            <label class="vm-add-radio">
              <input type="checkbox" id="vmAddSameDir" ${d.storeDisksWithVm ? 'checked' : ''} />
              将新建虚拟磁盘存放在虚拟机同一目录内
            </label>
            ${d.storeDisksWithVm ? '' : `
              <div class="vm-add-input-row">
                <input type="text" class="vm-add-input" id="vmAddSepDiskPath" value="${escapeHtmlText(d.separateDiskPath)}" />
                <button type="button" class="vm-add-btn-sm" id="vmAddPickSepDisk">浏览…</button>
              </div>
            `}
          </div>

          <div class="vm-add-card">
            <div class="vm-add-card-title">安装来源与存储</div>
            <div class="vm-add-radios">
              <label class="vm-add-radio"><input type="radio" name="vmAddDiskMode" value="iso" ${d.diskMode === 'iso' ? 'checked' : ''} />从 ISO 镜像安装</label>
              <label class="vm-add-radio"><input type="radio" name="vmAddDiskMode" value="existing" ${d.diskMode === 'existing' ? 'checked' : ''} />使用已有虚拟磁盘</label>
              <label class="vm-add-radio"><input type="radio" name="vmAddDiskMode" value="empty" ${d.diskMode === 'empty' ? 'checked' : ''} />暂不附加磁盘</label>
            </div>
            ${d.diskMode === 'iso' ? `
              <div class="vm-add-field">
                <div class="vm-add-input-row">
                  <input type="text" class="vm-add-input" id="vmAddIsoPath" value="${escapeHtmlText(d.isoPath)}" placeholder="选择 .iso 安装镜像文件（可选）" />
                  <button type="button" class="vm-add-btn-sm" id="vmAddPickIso">选择 ISO…</button>
                </div>
                <a class="vm-add-link" href="/" target="_blank" rel="noopener noreferrer">还没有镜像？前往系统图鉴下载 ↗</a>
              </div>
              <div class="vm-add-field">
                <span class="vm-add-label">新建虚拟磁盘容量 (GB)</span>
                <div class="vm-add-input-row">
                  <input type="number" class="vm-add-input" id="vmAddDiskSize" min="8" max="65536" value="${d.diskSizeGb}" style="width:120px;flex:none;" />
                  ${[64, 128, 256, 512].map((gb) => `<button type="button" class="cpu-affinity-quick-btn ${d.diskSizeGb === gb ? 'active' : ''}" data-disk-gb="${gb}">${gb} GB</button>`).join('')}
                </div>
              </div>
            ` : d.diskMode === 'existing' ? `
              <div class="vm-add-field">
                <div class="vm-add-input-row">
                  <input type="text" class="vm-add-input" id="vmAddExistingDisk" value="${escapeHtmlText(d.existingDiskPath)}" placeholder="选择 .vhdx / .vhd 虚拟磁盘文件" />
                  <button type="button" class="vm-add-btn-sm" id="vmAddPickDisk">选择磁盘…</button>
                </div>
                <label class="vm-add-radio" style="margin-top:4px;">
                  <input type="checkbox" id="vmAddDiffDisk" ${d.createDiffDisk ? 'checked' : ''} />
                  基于此盘创建差异磁盘（不修改原盘）
                </label>
              </div>
            ` : `<div class="vm-add-hint">将创建不含虚拟磁盘的空虚拟机，创建后可在“设备 / 存储”中添加</div>`}
          </div>

          <div class="vm-add-card">
            <div class="vm-add-card-title">计算与网络</div>
            <div class="vm-add-field">
              <div class="vm-add-slider-head">
                <span class="vm-add-label">处理器核心数</span>
                <span class="vm-add-slider-val" id="vmAddCpuVal">${d.cpuCount} 核（宿主机共 12 核）</span>
              </div>
              <input type="range" class="vm-add-slider" id="vmAddCpuSlider" min="1" max="12" value="${d.cpuCount}" />
            </div>
            <div class="vm-add-field">
              <div class="vm-add-slider-head">
                <span class="vm-add-label">启动内存</span>
                <span class="vm-add-slider-val" id="vmAddMemVal">${d.memoryGb} GB</span>
              </div>
              <input type="range" class="vm-add-slider" id="vmAddMemSlider" min="1" max="32" value="${d.memoryGb}" />
            </div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">动态内存</div>
                <div class="vm-add-inline-sub">允许 Hyper-V 按来宾实际负载动态分配内存</div>
              </div>
              <input type="checkbox" id="vmAddDynMem" ${d.dynamicMemory ? 'checked' : ''} />
            </div>
            <div class="vm-add-field">
              <span class="vm-add-label">虚拟交换机</span>
              <select class="vm-add-select" id="vmAddSwitch">
                <option value="Default Switch" ${d.switchName === 'Default Switch' ? 'selected' : ''}>Default Switch</option>
                <option value="External-LAN" ${d.switchName === 'External-LAN' ? 'selected' : ''}>External-LAN</option>
                <option value="" ${d.switchName === '' ? 'selected' : ''}>不连接虚拟交换机</option>
              </select>
            </div>
          </div>

          <div class="vm-add-card">
            <div class="vm-add-card-title">固件与安全隔离</div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">虚拟机代数</div>
                <div class="vm-add-inline-sub">第 2 代支持 UEFI、安全启动与虚拟 TPM</div>
              </div>
              <div class="vm-add-radios">
                <label class="vm-add-radio"><input type="radio" name="vmAddGen" value="2" ${d.generation === 2 ? 'checked' : ''} />第 2 代</label>
                <label class="vm-add-radio"><input type="radio" name="vmAddGen" value="1" ${d.generation === 1 ? 'checked' : ''} />第 1 代</label>
              </div>
            </div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">Hyper-V 配置版本</div>
                <div class="vm-add-inline-sub">默认使用宿主机支持的最新稳定版本</div>
              </div>
              <select class="vm-add-select" id="vmAddVer" style="width:120px;">
                <option value="12.3" ${d.version === '12.3' ? 'selected' : ''}>12.3</option>
                <option value="11.0" ${d.version === '11.0' ? 'selected' : ''}>11.0</option>
                <option value="10.0" ${d.version === '10.0' ? 'selected' : ''}>10.0</option>
              </select>
            </div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">安全启动 (Secure Boot)</div>
                <div class="vm-add-inline-sub">Windows 11 建议保持开启</div>
              </div>
              <input type="checkbox" id="vmAddSecureBoot" ${d.secureBoot ? 'checked' : ''} />
            </div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">虚拟 TPM</div>
                <div class="vm-add-inline-sub">Windows 11 与 BitLocker 所需</div>
              </div>
              <input type="checkbox" id="vmAddTpm" ${d.tpm ? 'checked' : ''} />
            </div>
            <div class="vm-add-inline-row">
              <div>
                <div class="vm-add-inline-title">硬件隔离模式</div>
                <div class="vm-add-inline-sub">机密计算或 VBS 隔离要求宿主机硬件支持</div>
              </div>
              <select class="vm-add-select" id="vmAddIsolation" style="width:160px;">
                <option value="Disabled" ${d.isolation === 'Disabled' ? 'selected' : ''}>Disabled</option>
                <option value="TrustedLaunch" ${d.isolation === 'TrustedLaunch' ? 'selected' : ''}>TrustedLaunch</option>
                <option value="VBS" ${d.isolation === 'VBS' ? 'selected' : ''}>VBS</option>
              </select>
            </div>
          </div>
        </div>
      </div>
    `;

    const prevInnerScroll = root.querySelector('.vm-add-scroll')?.scrollTop || 0;
    const prevRootScroll = root.scrollTop || 0;
    const sameStep = root.dataset.vmAddStep === String(state.vmAddStep || 1);

    root.innerHTML = `
      <div style="display:flex;flex-direction:column;flex:1;min-height:0;">
        ${basicBody}
      </div>
    `;

    root.dataset.vmAddStep = String(state.vmAddStep || 1);
    const nextInner = root.querySelector('.vm-add-scroll');
    if (nextInner) nextInner.scrollTop = sameStep ? prevInnerScroll : 0;
    root.scrollTop = sameStep ? prevRootScroll : 0;

    root.querySelectorAll('[data-add-level]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.vmAddLevel = btn.getAttribute('data-add-level') || 'basic';
        renderVmAddView();
      });
    });

    const closeAdd = () => {
      cancelVmAddCreation();
      state.vmAddOpen = false;
      syncVmAddVisibility();
    };
    document.getElementById('vmAddCloseBtn')?.addEventListener('click', closeAdd);
    document.getElementById('vmAddCancel')?.addEventListener('click', closeAdd);

    document.getElementById('vmBasicBrowseBtn')?.addEventListener('click', async () => {
      if (serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: serverAdapter.client,
          title: '选择安装媒介（.iso / .vhd / .vhdx）',
          mode: 'file',
          ext: '.iso,.vhd,.vhdx',
          initialPath: d.path || resolveAppDefaultVmPath()
        });
        if (!picked) return;
        await parseSourceFile(picked);
        renderVmAddView();
        return;
      }
      await parseSourceFile('D:\\ISOs\\Win11_24H2_ARM64.iso');
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-skip]').forEach((btn) => {
      btn.addEventListener('click', () => {
        cancelVmAddCreation();
        d.sourceKind = 'empty';
        d.sourceFile = '';
        d.diskMode = 'new';
        d.isoPath = '';
        d.existingDiskPath = '';
        state.vmAddLiveProbe = null;
        d.osKey = 'win11';
        d.osType = 'Windows';
        d.name = 'NewVM';
        d.generation = 2;
        d.secureBoot = true;
        d.secureBootTemplate = getRecommendedSecureBootTemplate('Windows');
        d.tpm = true;
        d.isolation = 'Disabled';
        d.igvmPath = '';
        d.memoryGb = 4;
        d.cpuCount = 4;
        d.diskSizeGb = 128;
        d.dynamicMemory = true;
        d.nestedVirtualization = false;
        d.snapshotsEnabled = true;
        d.diskType = 'Dynamic';
        d.createDiffDisk = false;
        d.startAfterCreate = true;
        state.vmAddError = '';
        state.vmAddStep = 2;
        state.vmAddConfigExpanded = false;
        renderVmAddView();
      });
    });
    document.getElementById('vmAddBackStep1Btn')?.addEventListener('click', () => {
      cancelVmAddCreation(1);
      state.vmAddError = '';
      renderVmAddView();
    });
    root.querySelectorAll('[data-vmadd-back-step1]').forEach((btn) => {
      btn.addEventListener('click', () => {
        cancelVmAddCreation(1);
        state.vmAddError = '';
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-vmadd-back-step2]').forEach((btn) => {
      btn.addEventListener('click', () => {
        cancelVmAddCreation(2);
        renderVmAddView();
      });
    });
    document.getElementById('vmAddToggleAdv')?.addEventListener('click', () => {
      state.vmAddConfigExpanded = !state.vmAddConfigExpanded;
      renderVmAddView();
    });
    const bindBarSlider = (id, min, max, stepSize, onVal) => {
      const el = root.querySelector(`[data-vm-bar-slider="${id}"]`);
      const inputEl = root.querySelector(`[data-vm-energy-input="${id}"]`);
      if (!el) return;
      const syncUi = (val) => {
        const clamped = Math.max(min, Math.min(max, Math.round(val / stepSize) * stepSize));
        const ratio = (clamped - min) / (max - min);
        el.style.setProperty('--energy-ratio', ratio.toFixed(4));
        el.setAttribute('aria-valuenow', String(clamped));
        if (inputEl && document.activeElement !== inputEl) {
          inputEl.value = String(clamped);
          inputEl.style.width = `${Math.max(2, String(clamped).length + 0.5)}ch`;
        }
        onVal(clamped);
      };
      const updateFromClientX = (clientX) => {
        const rect = el.getBoundingClientRect();
        const pad = 7;
        const usable = Math.max(1, rect.width - pad * 2);
        const ratio = Math.max(0, Math.min(1, (clientX - rect.left - pad) / usable));
        syncUi(min + ratio * (max - min));
      };
      el.addEventListener('pointerdown', (e) => {
        e.preventDefault();
        el.setPointerCapture(e.pointerId);
        el.classList.add('is-dragging');
        updateFromClientX(e.clientX);
        const onMove = (ev) => updateFromClientX(ev.clientX);
        const onUp = () => {
          el.classList.remove('is-dragging');
          el.removeEventListener('pointermove', onMove);
          el.removeEventListener('pointerup', onUp);
          el.removeEventListener('pointercancel', onUp);
        };
        el.addEventListener('pointermove', onMove);
        el.addEventListener('pointerup', onUp);
        el.addEventListener('pointercancel', onUp);
      });
      inputEl?.addEventListener('change', () => {
        const parsed = parseInt(inputEl.value, 10);
        if (!Number.isNaN(parsed)) syncUi(parsed);
      });
    };
    bindBarSlider('cpu', 1, hostCpuMax, 1, (v) => { d.cpuCount = v; });
    bindBarSlider('mem', 1, hostMemMaxGb, 1, (v) => { d.memoryGb = v; });
    bindBarSlider('disk', 20, 512, 4, (v) => { d.diskSizeGb = v; });
    document.getElementById('vmAddDynMemSwitch')?.addEventListener('click', () => {
      d.dynamicMemory = !d.dynamicMemory;
      if (d.dynamicMemory) d.nestedVirtualization = false;
      renderVmAddView();
    });
    document.getElementById('vmAddNestedSwitch')?.addEventListener('click', () => {
      d.nestedVirtualization = !d.nestedVirtualization;
      if (d.nestedVirtualization) d.dynamicMemory = false;
      renderVmAddView();
    });
    document.getElementById('vmAddSnapshotsSwitch')?.addEventListener('click', (e) => {
      d.snapshotsEnabled = !d.snapshotsEnabled;
      e.currentTarget.classList.toggle('on', d.snapshotsEnabled);
    });
    document.getElementById('vmAddDiffSwitch')?.addEventListener('click', () => {
      d.createDiffDisk = !d.createDiffDisk;
      renderVmAddView();
    });
    document.getElementById('vmAddEmptyDiskSelect')?.addEventListener('change', (e) => {
      d.diskMode = e.target.value;
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-disk-type]').forEach((btn) => {
      btn.addEventListener('click', () => {
        d.diskType = btn.getAttribute('data-vm-disk-type') || 'Dynamic';
        root.querySelectorAll('[data-vm-disk-type]').forEach((b) => {
          b.classList.toggle('active', b.getAttribute('data-vm-disk-type') === d.diskType);
        });
      });
    });
    document.getElementById('vmAddSwitchSelect')?.addEventListener('change', (e) => {
      const val = e.target.value;
      if (serverAdapter.isLive) {
        d.switchId = val;
        const matched = liveSwitchList.find((s) => s.id === val);
        d.switchName = matched ? matched.name : '';
      } else {
        d.switchName = val;
      }
    });
    document.getElementById('vmAddVersionSelect')?.addEventListener('change', (e) => {
      d.version = e.target.value;
      if (isGen2 && d.isolation === 'OpenHCL' && parseFloat(d.version || '0') < 12.0) {
        d.version = versionOptions[0] || '12.3';
        e.target.value = d.version;
      }
    });
    document.getElementById('vmAddSbTemplateSelect')?.addEventListener('change', (e) => {
      d.secureBootTemplate = e.target.value;
    });
    document.getElementById('vmAddIsolationSelect')?.addEventListener('change', (e) => {
      d.isolation = e.target.value;
      normalizeVmAddConstraints();
      renderVmAddView();
    });
    document.getElementById('vmAddIgvmPath')?.addEventListener('input', (e) => {
      d.igvmPath = e.target.value;
    });
    document.getElementById('vmAddPickIgvm')?.addEventListener('click', async () => {
      if (serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: serverAdapter.client,
          title: '选择 OpenHCL IGVM 固件文件',
          mode: 'file',
          ext: '.bin,.igvm',
          initialPath: d.igvmPath || 'C:\\Windows\\System32'
        });
        if (!picked) return;
        d.igvmPath = picked;
        renderVmAddView();
        return;
      }
      d.igvmPath = 'C:\\Windows\\System32\\openhcl.igvm';
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-gen]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextGen = Number(btn.getAttribute('data-vm-gen')) || 2;
        if (state.vmAddHostArch === 'arm64' && nextGen === 1) return;
        d.generation = nextGen;
        normalizeVmAddConstraints();
        if (serverAdapter.isLive && d.sourceKind === 'iso' && d.isoPath) {
          triggerLiveInstallMediaProbe(d.isoPath, d.generation);
        }
        renderVmAddView();
      });
    });
    document.getElementById('vmAddSbSwitch')?.addEventListener('click', () => {
      if (!isGen2 || isSbLockedByIsolation) return;
      d.secureBoot = !d.secureBoot;
      renderVmAddView();
    });
    document.getElementById('vmAddTpmSwitch')?.addEventListener('click', () => {
      if (!isGen2 || isTpmLockedByIsolation) return;
      d.tpm = !d.tpm;
      renderVmAddView();
    });
    const fileInput = document.getElementById('vmAddFileInput');
    fileInput?.addEventListener('change', async () => {
      const file = fileInput.files?.[0];
      if (!file) return;
      await parseSourceFile(file);
      renderVmAddView();
    });
    root.querySelectorAll('[data-vm-dropzone]').forEach((dropzone) => {
      dropzone.addEventListener('click', async (e) => {
        if (e.target === fileInput) return;
        if (serverAdapter.isLive) {
          const picked = await openHostFsPicker({
            client: serverAdapter.client,
            title: '选择安装媒介（.iso / .vhd / .vhdx）',
            mode: 'file',
            ext: '.iso,.vhd,.vhdx',
            initialPath: d.path || resolveAppDefaultVmPath()
          });
          if (!picked) return;
          await parseSourceFile(picked);
          renderVmAddView();
          return;
        }
        fileInput?.click();
      });
      dropzone.addEventListener('dragover', (e) => {
        e.preventDefault();
        dropzone.classList.add('dragover');
      });
      dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragover'));
      dropzone.addEventListener('drop', async (e) => {
        e.preventDefault();
        dropzone.classList.remove('dragover');
        const files = e.dataTransfer?.files;
        if (!files || files.length === 0) return;
        if (files.length > 1) {
          state.vmAddError = '一次仅支持拖入单个镜像或虚拟磁盘文件。';
          renderVmAddView();
          return;
        }
        await parseSourceFile(files[0]);
        renderVmAddView();
      });
    });

    document.getElementById('vmAddName')?.addEventListener('input', (e) => { d.name = e.target.value; });

    const vmAddOsFlyout = document.getElementById('vmAddOsFlyout');
    const vmAddOsSearch = document.getElementById('vmAddOsSearch');
    const vmAddOsGrid = document.getElementById('vmAddOsGrid');
    const renderVmAddOsGrid = (query = '') => {
      if (!vmAddOsGrid) return;
      const cur = (d.osType || 'Windows').toLowerCase();
      const q = query.trim().toLowerCase();
      const list = q ? OS_TYPES.filter((n) => n.toLowerCase().includes(q)) : OS_TYPES;
      if (list.length === 0) {
        vmAddOsGrid.innerHTML = '<div class="os-picker-empty">未找到匹配的系统</div>';
        return;
      }
      vmAddOsGrid.innerHTML = list.map((name) => {
        const selected = name.toLowerCase() === cur ? ' selected' : '';
        return `<button type="button" class="os-picker-item${selected}" data-vmadd-pick-os="${name}" title="${name}">
          <img class="os-picker-item-img" src="/ui-design/os/${name}.svg" alt="" />
          <span class="os-picker-item-label">${name}</span>
        </button>`;
      }).join('');
      vmAddOsGrid.querySelectorAll('[data-vmadd-pick-os]').forEach((btn) => {
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          const picked = btn.getAttribute('data-vmadd-pick-os');
          if (!picked) return;
          d.osType = picked;
          d.secureBootTemplate = getRecommendedSecureBootTemplate(picked);
          const img = document.getElementById('vmAddOsImg');
          const lbl = document.getElementById('vmAddOsLabel');
          const tplSelect = document.getElementById('vmAddSbTemplateSelect');
          if (img) img.src = `/ui-design/os/${picked}.svg`;
          if (lbl) lbl.textContent = picked;
          if (tplSelect) tplSelect.value = d.secureBootTemplate;
          if (vmAddOsFlyout) vmAddOsFlyout.hidden = true;
        });
      });
    };
    const positionVmAddOsFlyout = () => {
      const iconBtn = document.getElementById('vmAddIconBtn');
      if (!vmAddOsFlyout || !iconBtn || vmAddOsFlyout.hidden) return;
      const btnRect = iconBtn.getBoundingClientRect();
      const cardRect = iconBtn.closest('.vm-add-name-card')?.getBoundingClientRect() || btnRect;
      const flyoutW = Math.min(440, Math.max(260, window.innerWidth - 24));
      const left = Math.max(12, Math.min(cardRect.left, window.innerWidth - flyoutW - 12));
      const availBelow = Math.floor(window.innerHeight - btnRect.bottom - 18);
      const availAbove = Math.floor(btnRect.top - 18);
      const openUp = availBelow < 220 && availAbove > availBelow;
      const availH = openUp ? availAbove : availBelow;
      const gridMaxH = Math.max(140, Math.min(336, availH - 76));
      vmAddOsFlyout.style.width = `${flyoutW}px`;
      vmAddOsFlyout.style.left = `${Math.round(left)}px`;
      vmAddOsFlyout.style.right = 'auto';
      if (vmAddOsGrid) vmAddOsGrid.style.maxHeight = `${gridMaxH}px`;
      if (openUp) {
        vmAddOsFlyout.style.top = 'auto';
        vmAddOsFlyout.style.bottom = `${Math.round(window.innerHeight - btnRect.top + 6)}px`;
      } else {
        vmAddOsFlyout.style.bottom = 'auto';
        vmAddOsFlyout.style.top = `${Math.round(btnRect.bottom + 6)}px`;
      }
    };
    const toggleVmAddOsPicker = (e) => {
      e.stopPropagation();
      if (!vmAddOsFlyout) return;
      const willOpen = vmAddOsFlyout.hidden;
      vmAddOsFlyout.hidden = !willOpen;
      if (willOpen) {
        if (vmAddOsSearch) vmAddOsSearch.value = '';
        renderVmAddOsGrid('');
        positionVmAddOsFlyout();
        vmAddOsSearch?.focus();
      }
    };
    document.getElementById('vmAddIconBtn')?.addEventListener('click', toggleVmAddOsPicker);
    vmAddOsFlyout?.addEventListener('click', (e) => e.stopPropagation());
    vmAddOsSearch?.addEventListener('input', () => renderVmAddOsGrid(vmAddOsSearch.value));
    vmAddOsSearch?.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && vmAddOsFlyout) vmAddOsFlyout.hidden = true;
    });
    if (vmAddOsFlyout) {
      root.querySelector('.vm-add-scroll')?.addEventListener('scroll', () => {
        if (!vmAddOsFlyout.hidden) positionVmAddOsFlyout();
      }, { passive: true });
    }
    if (root.dataset.vmAddOutsideBound !== '1') {
      root.dataset.vmAddOutsideBound = '1';
      document.addEventListener('click', (e) => {
        const flyout = document.getElementById('vmAddOsFlyout');
        if (flyout && !flyout.hidden && !e.target?.closest?.('#vmAddOsFlyout, #vmAddIconBtn')) {
          flyout.hidden = true;
        }
      });
    }
    document.getElementById('vmAddPath')?.addEventListener('input', (e) => {
      d.path = e.target.value;
      d.manualPathEdited = true;
    });
    document.getElementById('vmAddPickPath')?.addEventListener('click', async () => {
      if (serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: serverAdapter.client,
          title: '选择虚拟机存放位置',
          mode: 'dir',
          initialPath: d.path || resolveAppDefaultVmPath()
        });
        if (!picked) return;
        d.path = picked;
        d.manualPathEdited = true;
        renderVmAddView();
        return;
      }
      const idx = UNIFIED_VM_PATH_FALLBACKS.indexOf(d.path);
      d.path = UNIFIED_VM_PATH_FALLBACKS[(idx + 1) % UNIFIED_VM_PATH_FALLBACKS.length];
      d.manualPathEdited = true;
      renderVmAddView();
    });

    root.querySelectorAll('input[name="vmAddDiskMode"]').forEach((r) => {
      r.addEventListener('change', (e) => {
        d.diskMode = e.target.value;
        renderVmAddView();
      });
    });
    document.getElementById('vmAddIsoPath')?.addEventListener('input', (e) => { d.isoPath = e.target.value; });
    document.getElementById('vmAddPickIso')?.addEventListener('click', () => {
      d.isoPath = 'D:\\ISOs\\Win11_24H2_Chinese_Simplified_arm64.iso';
      renderVmAddView();
    });
    document.getElementById('vmAddDiskSize')?.addEventListener('input', (e) => {
      d.diskSizeGb = Math.max(8, Number(e.target.value) || 128);
    });
    root.querySelectorAll('[data-disk-gb]').forEach((btn) => {
      btn.addEventListener('click', () => {
        d.diskSizeGb = Number(btn.getAttribute('data-disk-gb')) || 128;
        renderVmAddView();
      });
    });
    document.getElementById('vmAddExistingDisk')?.addEventListener('input', (e) => { d.existingDiskPath = e.target.value; });
    document.getElementById('vmAddPickDisk')?.addEventListener('click', () => {
      d.existingDiskPath = 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx';
      renderVmAddView();
    });
    document.getElementById('vmAddDiffDisk')?.addEventListener('change', (e) => { d.createDiffDisk = e.target.checked; });

    document.getElementById('vmAddCpuSlider')?.addEventListener('input', (e) => {
      d.cpuCount = Number(e.target.value) || 4;
      const el = document.getElementById('vmAddCpuVal');
      if (el) el.textContent = `${d.cpuCount} 核（宿主机共 12 核）`;
    });
    document.getElementById('vmAddMemSlider')?.addEventListener('input', (e) => {
      d.memoryGb = Number(e.target.value) || 8;
      const el = document.getElementById('vmAddMemVal');
      if (el) el.textContent = `${d.memoryGb} GB`;
    });
    document.getElementById('vmAddSwitch')?.addEventListener('change', (e) => { d.switchName = e.target.value; });
    document.getElementById('vmAddQty')?.addEventListener('input', (e) => { d.quantity = Math.max(1, Number(e.target.value) || 1); });
    root.querySelectorAll('input[name="vmAddGen"]').forEach((r) => {
      r.addEventListener('change', (e) => { d.generation = Number(e.target.value) || 2; });
    });
    document.getElementById('vmAddVer')?.addEventListener('change', (e) => { d.version = e.target.value; });
    document.getElementById('vmAddSecureBoot')?.addEventListener('change', (e) => { d.secureBoot = e.target.checked; });
    document.getElementById('vmAddTpm')?.addEventListener('change', (e) => { d.tpm = e.target.checked; });
    document.getElementById('vmAddDynMem')?.addEventListener('change', (e) => { d.dynamicMemory = e.target.checked; });
    document.getElementById('vmAddIsolation')?.addEventListener('change', (e) => { d.isolation = e.target.value; });
    document.getElementById('vmAddSameDir')?.addEventListener('change', (e) => {
      d.storeDisksWithVm = e.target.checked;
      renderVmAddView();
    });
    document.getElementById('vmAddStartAfter')?.addEventListener('change', (e) => { d.startAfterCreate = e.target.checked; });

    document.getElementById('vmAddSubmit')?.addEventListener('click', () => {
      state.vmAddCompareAll = false;
      state.vmAddCompareFlowIcons = false;
      startVmAddCreationRun(state.vmAddCreate.simOutcome || 'success', { loop: false });
    });

    document.getElementById('vmAddCreateBackBtn')?.addEventListener('click', () => {
      cancelVmAddCreation(2);
      renderVmAddView();
    });
    document.getElementById('vmAddCreateRetryBtn')?.addEventListener('click', () => {
      startVmAddCreationRun(state.vmAddCreate.simOutcome || 'success', { loop: false });
    });
    const closeWizardToVm = ({ keepInstalling = false } = {}) => {
      if (!serverAdapter.isLive && state.vmAddCreate.status === 'success' && !state.vmAddCreate.createdVmId && state.vmAddCreate.pendingSnap) {
        const committedId = commitCreatedDemoVm(state.vmAddCreate.pendingSnap);
        state.vmAddCreate.createdVmId = committedId;
        state.vmAddCreate.pendingSnap = null;
        state.selectedVmId = committedId;
      }
      const targetId = state.vmAddCreate.createdVmId || state.selectedVmId;
      const vm = activeVms.find((item) => item.id === targetId) || activeVms[0];
      clearVmAddCreationTimers();
      if (!keepInstalling) {
        clearVmAddInstallTimers();
        if (serverAdapter.isLive && targetId && state.vmAddStep === 4 && state.vmAddInstall.phase === 'installing') {
          void serverAdapter.exitUnattendedInstall(targetId).catch(() => {});
        }
        releaseLiveCreationReceipt();
        state.vmAddInstall.phase = 'config';
        state.vmAddInstall.loopPreview = false;
        state.vmAddInstall.progress = 0;
        state.vmAddInstall.stageText = '';
        state.vmAddInstall.errorMessage = '';
      }
      if (vm) {
        state.selectedVmId = vm.id;
        if (serverAdapter.isLive) void safeLoadVmDetails(vm.id);
        else activateDemoVm(vm.id);
      }
      state.activeTabKey = 'overview';
      state.vmAddOpen = false;
      state.vmAddStep = 1;
      state.vmAddCompareAll = false;
      state.vmAddCompareFlowIcons = false;
      state.vmAddCreate.loopPreview = false;
      state.vmAddCreate.status = 'idle';
      state.vmAddCreate.pendingSnap = null;
      syncVmAddVisibility();
      renderVmList();
      renderDashboardSummary();
      renderActiveWorkspace();
    };

    document.getElementById('vmAddCreateDoneBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddCreateNextStep4Btn')?.addEventListener('click', () => {
      clearVmAddCreationTimers();
      if (!serverAdapter.isLive && state.vmAddCreate.status === 'success' && !state.vmAddCreate.createdVmId && state.vmAddCreate.pendingSnap) {
        const committedId = commitCreatedDemoVm(state.vmAddCreate.pendingSnap);
        state.vmAddCreate.createdVmId = committedId;
        state.vmAddCreate.pendingSnap = null;
        state.selectedVmId = committedId;
        renderVmList();
        renderDashboardSummary();
      }
      if (serverAdapter.isLive && d.isoPath) {
        triggerLiveInstallMediaProbe(d.isoPath, d.generation);
      }
      ensureVmAddInstallDefaults();
      state.vmAddInstall.phase = 'config';
      state.vmAddInstall.loopPreview = false;
      state.vmAddInstall.progress = 0;
      state.vmAddInstall.stageText = '';
      state.vmAddInstall.errorMessage = '';
      state.vmAddStep = 4;
      renderVmAddView();
    });

    const syncVmAddUnattendValidationUi = () => {
      const msg = validateVmAddUnattend(state.vmAddInstall, state.vmAddCreate.actualName || d.name || 'NewVM', unattendOpts?.selectedMeta || null);
      const banner = document.getElementById('vmAddUnattendErrorBanner');
      const errText = document.getElementById('vmAddUnattendErrorText');
      const startBtn = document.getElementById('vmAddUnattendStartBtn');
      if (banner) banner.hidden = !msg;
      if (errText) errText.textContent = msg;
      if (startBtn) startBtn.disabled = Boolean(msg);
      return msg;
    };

    document.getElementById('vmAddUnattendEdition')?.addEventListener('change', (e) => {
      state.vmAddInstall.edition = e.target.value;
      if (serverAdapter.isLive) renderVmAddView();
      else syncVmAddUnattendValidationUi();
    });
    document.getElementById('vmAddUnattendLang')?.addEventListener('change', (e) => {
      state.vmAddInstall.language = e.target.value;
    });
    document.getElementById('vmAddUnattendUser')?.addEventListener('input', (e) => {
      state.vmAddInstall.username = e.target.value;
      syncVmAddUnattendValidationUi();
    });
    document.getElementById('vmAddUnattendPass')?.addEventListener('input', (e) => {
      state.vmAddInstall.password = e.target.value;
    });
    document.getElementById('vmAddUnattendPassToggle')?.addEventListener('click', () => {
      const nextShow = !state.vmAddInstall.showPassword;
      state.vmAddInstall.showPassword = nextShow;
      const passEl = document.getElementById('vmAddUnattendPass');
      const toggleBtn = document.getElementById('vmAddUnattendPassToggle');
      if (passEl) {
        passEl.type = nextShow ? 'text' : 'password';
        passEl.focus();
      }
      if (toggleBtn) {
        toggleBtn.title = nextShow ? '隐藏密码' : '显示密码';
        const iconSpan = toggleBtn.querySelector('.fi');
        if (iconSpan) iconSpan.innerHTML = nextShow ? '&#xED1A;' : '&#xE7B3;';
      }
    });
    document.getElementById('vmAddUnattendBypass')?.addEventListener('click', () => {
      state.vmAddInstall.bypassChecks = !state.vmAddInstall.bypassChecks;
      renderVmAddView();
    });
    document.getElementById('vmAddUnattendAutoLogon')?.addEventListener('click', () => {
      state.vmAddInstall.autoLogon = !state.vmAddInstall.autoLogon;
      renderVmAddView();
    });
    document.getElementById('vmAddUnattendSkipBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddUnattendStartBtn')?.addEventListener('click', () => {
      if (syncVmAddUnattendValidationUi()) return;
      startVmAddInstallRun({ loop: false });
    });
    document.getElementById('vmAddInstallBgBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: true });
    });
    document.getElementById('vmAddInstallDoneBtn')?.addEventListener('click', () => {
      closeWizardToVm({ keepInstalling: false });
    });
    document.getElementById('vmAddInstallBackCfgBtn')?.addEventListener('click', () => {
      cancelVmAddInstall();
      renderVmAddView();
    });
    document.getElementById('vmAddInstallBackToCfgChip')?.addEventListener('click', () => {
      cancelVmAddInstall();
      renderVmAddView();
    });
    document.getElementById('vmAddInstallRetryBtn')?.addEventListener('click', () => {
      startVmAddInstallRun({ loop: false });
    });
    document.getElementById('vmAddInstallLiveToggleBtn')?.addEventListener('click', () => {
      state.vmAddInstall.livePreview = !state.vmAddInstall.livePreview;
      try { localStorage.setItem('exhyperv.wow.installLivePreview', state.vmAddInstall.livePreview ? '1' : '0'); } catch {}
      const btn = document.getElementById('vmAddInstallLiveToggleBtn');
      if (btn) {
        btn.title = state.vmAddInstall.livePreview ? '切换为简约图标' : '展开实时画面';
        btn.innerHTML = `<span class="fi">${state.vmAddInstall.livePreview ? '&#xED1A;' : '&#xE7B3;'}</span><span>${state.vmAddInstall.livePreview ? '简约图标' : '实时画面'}</span>`;
      }
      syncVmAddStep4LiveDom();
    });
    document.getElementById('vmAddInstallMonitorPreview')?.addEventListener('click', () => {
      const insNow = state.vmAddInstall;
      if (insNow.phase !== 'installing') return;
      if (isVmAddInstallLiveExpanded(insNow)) {
        document.getElementById('vmAddInstallConsoleBtn')?.click();
      } else {
        insNow.livePreview = true;
        try { localStorage.setItem('exhyperv.wow.installLivePreview', '1'); } catch {}
        const btn = document.getElementById('vmAddInstallLiveToggleBtn');
        if (btn) {
          btn.title = '切换为简约图标';
          btn.innerHTML = '<span class="fi">&#xED1A;</span><span>简约图标</span>';
        }
        syncVmAddStep4LiveDom();
      }
    });
    document.getElementById('vmAddInstallConsoleBtn')?.addEventListener('click', () => {
      const targetId = state.vmAddCreate.createdVmId || state.selectedVmId;
      const vm = activeVms.find((item) => item.id === targetId) || activeVms[0];
      if (serverAdapter.isLive) {
        if (vm) {
          state.selectedVmId = vm.id;
          renderVmList();
          renderDashboardSummary();
        }
        void openVmConsole(preferredConsoleMode());
        return;
      }
      if (vm) {
        vm.running = true;
        state.selectedVmId = vm.id;
        activateDemoVm(vm.id);
        renderVmList();
        renderDashboardSummary();
      }
      document.getElementById('vmConnectBtn')?.click();
    });
    document.getElementById('vmAddToggleCompareBtn')?.addEventListener('click', () => {
      state.vmAddCompareAll = !state.vmAddCompareAll;
      if (state.vmAddCompareAll) state.vmAddCompareFlowIcons = false;
      if (state.vmAddCompareAll && state.vmAddCreate.status !== 'creating') {
        startVmAddCreationRun('success', { loop: true });
        return;
      }
      renderVmAddView();
    });
    document.getElementById('vmAddToggleFlowCompareBtn')?.addEventListener('click', () => {
      state.vmAddCompareFlowIcons = !state.vmAddCompareFlowIcons;
      if (state.vmAddCompareFlowIcons) {
        state.vmAddCompareAll = false;
        state.vmAddProgressVariant = 'flow-energy';
      }
      if (state.vmAddCompareFlowIcons && state.vmAddCreate.status !== 'creating') {
        startVmAddCreationRun('success', { loop: true });
        return;
      }
      renderVmAddView();
    });
    document.getElementById('vmAddLoopToggleBtn')?.addEventListener('click', () => {
      const outcome = state.vmAddCreate.simOutcome === 'name-conflict' ? 'name-conflict' : 'success';
      startVmAddCreationRun(outcome, { loop: true });
    });
    document.getElementById('vmAddInstantDoneBtn')?.addEventListener('click', () => {
      startVmAddCreationRun(state.vmAddCreate.simOutcome === 'name-conflict' ? 'name-conflict' : 'success', { loop: false, instant: true });
    });
    root.querySelectorAll('[data-vmadd-progress-variant]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextVar = btn.getAttribute('data-vmadd-progress-variant') || 'flow-energy';
        state.vmAddProgressVariant = nextVar;
        if (state.vmAddCreate.status !== 'creating') {
          startVmAddCreationRun('success', { loop: true });
          return;
        }
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-vmadd-flow-mode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextMode = btn.getAttribute('data-vmadd-flow-mode') || 'screen-inside';
        state.vmAddFlowIconMode = nextMode;
        state.vmAddProgressVariant = 'flow-energy';
        if (state.vmAddCreate.status !== 'creating') {
          startVmAddCreationRun('success', { loop: true });
          return;
        }
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-pick-progress-variant]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextVar = btn.getAttribute('data-pick-progress-variant') || 'flow-energy';
        state.vmAddProgressVariant = nextVar;
        state.vmAddCompareAll = false;
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-pick-flow-mode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextMode = btn.getAttribute('data-pick-flow-mode') || 'screen-inside';
        state.vmAddFlowIconMode = nextMode;
        state.vmAddProgressVariant = 'flow-energy';
        state.vmAddCompareFlowIcons = false;
        renderVmAddView();
      });
    });
    root.querySelectorAll('[data-vmadd-sim]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const mode = btn.getAttribute('data-vmadd-sim') || 'success';
        state.vmAddCreate.simOutcome = mode;
        startVmAddCreationRun(mode, { loop: false });
      });
    });
  }

  document.getElementById('vmAddBtn')?.addEventListener('click', () => {
    state.vmAddOpen = !state.vmAddOpen;
    if (!state.vmAddOpen) {
      if (state.vmAddCreate.status === 'creating' || state.vmAddCreate.status === 'success' || state.vmAddStep >= 3) {
        cancelVmAddCreation(1);
      } else {
        clearVmAddCreationTimers();
        clearVmAddInstallTimers();
      }
      releaseLiveCreationReceipt();
    } else {
      if (serverAdapter.isLive) {
        ensureLiveVmCreationOptions();
      }
      if (state.vmAddStep >= 3 && state.vmAddCreate.status !== 'creating' && state.vmAddInstall.phase !== 'installing') {
        cancelVmAddCreation(1);
      }
      if (!state.vmAddDraft.manualPathEdited) {
        state.vmAddDraft.path = resolveAppDefaultVmPath();
      }
      renderVmAddView();
    }
    syncVmAddVisibility();
  });

  document.getElementById('vmSearchBox')?.addEventListener('input', (e) => {
    state.searchQuery = e.target.value;
    renderVmList();
  });

  document.getElementById('vmPowerMainBtn')?.addEventListener('click', toggleVmPower);
  document.getElementById('vmConnectBtn')?.addEventListener('click', () => openVmConsole(preferredConsoleMode()));
  async function openVmConsole(mode) {
    const vm = getVm();
    if (!vm || vm._empty) return;
    let liveConn = null;
    if (serverAdapter.isLive) {
      try {
        if (!state.advSettingsByVm[vm.id]) {
          await serverAdapter.loadVmDetails(vm.id);
          applyVmDetailToState(vm.id);
        }
        liveConn = { serverUrl: serverAdapter.client.baseUrl };
      } catch (err) {
        showNotice(err?.message || '申请控制台访问票据失败', 'error');
        return;
      }
    }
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
        serverMode: liveConn ? 'live' : 'demo',
        serverUrl: liveConn?.serverUrl || '',
        mode,
        wsTicket: '',
        availableVms: activeVms.map((item) => ({
          id: item.id,
          name: item.name,
          running: Boolean(item.running),
          osIcon: item.osIcon || 'Windows.svg',
          generation: item.generation ?? item.gen ?? 2
        }))
      });
      return;
    }
    const ctrl = await loadConsoleCtrl();
    ctrl.openTab({ ...vm, mode, serverMode: serverAdapter.state.mode }, state.advSettingsByVm[vm.id] || state.advSettings);
  }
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
      const vm = getVm();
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
    renderOverview();
  });
  document.getElementById('metricMemCard')?.addEventListener('click', () => {
    state.selectedResource = 'mem';
    renderOverview();
  });

  document.getElementById('vmNoticeCloseBtn')?.addEventListener('click', () => {
    const banner = document.getElementById('vmNoticeBanner');
    if (banner) banner.hidden = true;
  });

  document.getElementById('vmNoticeDetailsBtn')?.addEventListener('click', () => {
    const modal = document.getElementById('vmNoticeDetailsModal');
    const bodyEl = document.getElementById('vmNoticeDetailsText');
    const copyBtn = document.getElementById('vmNoticeCopyAllBtn');
    if (!modal || !bodyEl || !lastNoticeFullText) return;
    bodyEl.textContent = lastNoticeFullText;
    if (copyBtn) copyBtn.textContent = '复制全文';
    modal.hidden = false;
  });

  const closeNoticeModal = () => {
    const modal = document.getElementById('vmNoticeDetailsModal');
    if (modal) modal.hidden = true;
  };
  document.getElementById('vmNoticeModalCloseBtn')?.addEventListener('click', closeNoticeModal);
  document.getElementById('vmNoticeDetailsModal')?.addEventListener('click', (e) => {
    if (e.target.id === 'vmNoticeDetailsModal') closeNoticeModal();
  });
  document.getElementById('vmNoticeCopyAllBtn')?.addEventListener('click', async () => {
    if (!lastNoticeFullText) return;
    try {
      await navigator.clipboard?.writeText(lastNoticeFullText);
    } catch {}
    const copyBtn = document.getElementById('vmNoticeCopyAllBtn');
    if (copyBtn) {
      copyBtn.textContent = '已复制';
      if (noticeCopyResetTimer) clearTimeout(noticeCopyResetTimer);
      noticeCopyResetTimer = setTimeout(() => {
        copyBtn.textContent = '复制全文';
      }, 1600);
    }
  });

  // SettingsPage.xaml top-tabs + single-column cards
  const APP_SETTINGS_SUBNAV = [
    { key: 'appearance', title: '外观', glyph: '&#xE790;' },
    { key: 'startup', title: '系统', glyph: '&#xE770;' },
    { key: 'extensions', title: '扩展', glyph: '&#xE74C;' },
    { key: 'diagnostics', title: '日志', glyph: '&#xE9D9;' },
    { key: 'about', title: '关于', glyph: '&#xE946;' }
  ];

  const APP_SETTINGS_SWATCHES = [
    ['蓝色', '#4CC2FF'],
    ['紫色', '#B69CFF'],
    ['粉色', '#F39BC1'],
    ['橙色', '#FFB36B'],
    ['黄色', '#F2D66D'],
    ['绿色', '#7BDCB5'],
    ['青色', '#64D8E4']
  ];

  function applyThemeFromMode(mode) {
    state.themeMode = mode;
    const prefersLight = typeof window !== 'undefined' && window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches;
    const resolved = mode === 'light' ? 'light' : mode === 'dark' ? 'dark' : prefersLight ? 'light' : 'dark';
    winEl.setAttribute('data-theme', resolved);
    applyAccentVariables();
    if (state.navTarget === 'settings') renderAppSettingsPage();
    if (state.navTarget === 'host' && hostMod) hostMod.renderHostPage();
    if (state.activeTabKey === 'overview') renderOverview();
    notifyParentHostState();
  }

  function buildAppSettingsControlsHtml() {
    const langLabels = { system: '跟随系统', 'zh-CN': '简体中文', en: 'English' };
    const langOptionsHtml = Object.entries(langLabels)
      .map(([val, label]) => {
        const sel = state.language === val;
        return `<button type="button" class="winui-combo-item ${sel ? 'is-selected' : ''}" data-lang-val="${val}" role="option" aria-selected="${sel}"><span>${label}</span></button>`;
      })
      .join('');

    const isPreset = APP_SETTINGS_SWATCHES.some(([, hex]) => hex.toUpperCase() === state.accentHex.toUpperCase());
    const swatchesHtml =
      APP_SETTINGS_SWATCHES.map(([name, hex]) => {
        const active = hex.toUpperCase() === state.accentHex.toUpperCase();
        return `
        <button type="button" class="app-settings-swatch-btn ${active ? 'is-selected' : ''}" data-swatch-hex="${hex}" title="${name}" aria-label="${name}" style="background:${hex};">
          <span class="fi swatch-check" style="font-size:14px;color:#000;visibility:${active ? 'visible' : 'hidden'};">&#xE73E;</span>
        </button>
      `;
      }).join('') +
      `<button type="button" class="app-settings-swatch-btn ${isPreset ? 'app-settings-swatch-custom' : 'is-selected'}" id="settingsCustomColorBtn" title="自定义颜色" aria-label="自定义颜色" ${isPreset ? '' : `style="background:${state.accentHex};"`}>
        <span class="fi" style="font-size:14px;color:${isPreset ? '#fff' : getContrastOnColor(state.accentHex)};text-shadow:${isPreset ? '0 1px 2px rgba(0,0,0,0.45)' : 'none'};">&#xE790;</span>
      </button>`;

    const themeLabels = { default: '跟随系统', light: '浅色', dark: '深色' };
    const themeOptionsHtml = Object.entries(themeLabels)
      .map(([val, label]) => {
        const sel = state.themeMode === val;
        return `<button type="button" class="winui-combo-item ${sel ? 'is-selected' : ''}" data-theme-val="${val}" role="option" aria-selected="${sel}"><span>${label}</span></button>`;
      })
      .join('');

    const themeCtrl = `
      <div class="winui-combo" id="settingsThemeCombo">
        <button type="button" class="winui-combo-trigger" id="settingsThemeTrigger" aria-haspopup="listbox" aria-expanded="false">
          <span id="settingsThemeText">${themeLabels[state.themeMode] || '深色'}</span>
          <span class="fi winui-combo-chevron">&#xE70D;</span>
        </button>
        <div class="winui-combo-flyout" id="settingsThemeFlyout" role="listbox" hidden>${themeOptionsHtml}</div>
      </div>`;

    const langCtrl = `
      <div class="winui-combo" id="settingsLangCombo">
        <button type="button" class="winui-combo-trigger" id="settingsLangTrigger" aria-haspopup="listbox" aria-expanded="false">
          <span id="settingsLangText">${langLabels[state.language] || '跟随系统'}</span>
          <span class="fi winui-combo-chevron">&#xE70D;</span>
        </button>
        <div class="winui-combo-flyout" id="settingsLangFlyout" role="listbox" hidden>${langOptionsHtml}</div>
      </div>`;

    const accentToggleCtrl = `
      <div class="winui-switch ${state.useThemeAccentForHeader ? 'on' : ''}" id="settingsAccentSwitch" role="switch" aria-checked="${state.useThemeAccentForHeader}" tabindex="0">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
      </div>`;

    const paletteInner = `
      <div class="app-settings-swatches">${swatchesHtml}</div>
      <div class="app-settings-row-ctrl">
        <div class="app-settings-accent-chip" id="settingsAccentChip">
          <span class="app-settings-accent-dot" id="settingsAccentChipDot" style="background:${state.useThemeAccentForHeader ? state.accentHex : 'var(--TextFillColorTertiaryBrush)'};"></span>
          <span id="settingsColorValueText">${state.useThemeAccentForHeader ? state.accentHex : '中性灰'}</span>
        </div>
      </div>`;

    const switchHtml = (id, on, disabled = false, label = '') => `
      <div class="winui-switch ${on ? 'on' : ''} ${disabled ? 'disabled' : ''}" id="${id}" role="switch" ${label ? `aria-label="${label}"` : ''} aria-checked="${on}" tabindex="${disabled ? -1 : 0}">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
      </div>`;

    const autoStartCtrl = `
      <div class="isa-pill-track cols-3" id="settingsAutoStartSeg" style="width:264px;flex-shrink:0;" role="radiogroup" aria-label="开机自启动">
        <button type="button" class="isa-pill-btn ${state.autoStartMode === 'off' ? 'active' : ''}" data-autostart-val="off">关闭</button>
        <button type="button" class="isa-pill-btn ${state.autoStartMode === 'normal' ? 'active' : ''}" data-autostart-val="normal">正常启动</button>
        <button type="button" class="isa-pill-btn ${state.autoStartMode === 'silent' ? 'active' : ''}" data-autostart-val="silent">静默启动</button>
      </div>`;

    const closeBehaviorCtrl = `
      <div class="isa-pill-track" id="settingsCloseBehaviorSeg" style="width:220px;flex-shrink:0;" role="radiogroup" aria-label="关闭主窗口时">
        <button type="button" class="isa-pill-btn ${state.closeBehavior === 'exit' ? 'active' : ''}" data-close-val="exit">退出应用</button>
        <button type="button" class="isa-pill-btn ${state.closeBehavior === 'tray' ? 'active' : ''}" data-close-val="tray">最小化到托盘</button>
      </div>`;

    const defaultPowerCtrl = `
      <div class="isa-pill-track" id="settingsDefaultPowerSeg" style="width:196px;flex-shrink:0;" role="radiogroup" aria-label="运行中电源主按钮默认操作">
        <button type="button" class="isa-pill-btn ${state.defaultPowerAction === 'Shutdown' ? 'active' : ''}" data-power-val="Shutdown">正常关机</button>
        <button type="button" class="isa-pill-btn ${state.defaultPowerAction === 'Save' ? 'active' : ''}" data-power-val="Save">保存状态</button>
      </div>`;

    const diagBtnsCtrl = `
      <div class="app-settings-row-ctrl">
        <button type="button" class="winui-btn" id="settingsExportLogsBtn">导出</button>
        <button type="button" class="winui-btn" id="settingsOpenLogsBtn">打开目录</button>
        <button type="button" class="winui-btn" id="settingsClearLogsBtn">清空</button>
      </div>`;

    const githubSvg = '<svg class="about-github-svg" viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M12 2C6.477 2 2 6.484 2 12.017c0 4.425 2.865 8.18 6.839 9.504.5.092.682-.217.682-.483 0-.237-.008-.868-.013-1.703-2.782.605-3.369-1.343-3.369-1.343-.454-1.158-1.11-1.466-1.11-1.466-.908-.62.069-.608.069-.608 1.003.07 1.53 1.032 1.53 1.032.892 1.53 2.341 1.088 2.91.832.092-.647.35-1.088.636-1.338-2.22-.253-4.555-1.113-4.555-4.951 0-1.093.39-1.988 1.029-2.688-.103-.253-.446-1.272.098-2.65 0 0 .84-.27 2.75 1.026A9.564 9.564 0 0 1 12 6.844a9.59 9.59 0 0 1 2.504.337c1.909-1.296 2.747-1.027 2.747-1.027.546 1.379.202 2.398.1 2.651.64.7 1.028 1.595 1.028 2.688 0 3.848-2.339 4.695-4.566 4.943.359.309.678.92.678 1.855 0 1.338-.012 2.419-.012 2.747 0 .268.18.58.688.482A10.02 10.02 0 0 0 22 12.017C22 6.484 17.522 2 12 2Z"/></svg>';

    const aboutLinks = [
      { title: '官网文档', href: 'https://exhyperv.com', icon: '<span class="fi about-glass-badge-icon is-tone-blue">&#xE8A7;</span>' },
      { title: 'GitHub', href: 'https://github.com/Justsenger/ExHyperV', icon: githubSvg },
      { title: '问题反馈', href: 'https://github.com/Justsenger/ExHyperV/issues', icon: '<span class="fi about-glass-badge-icon is-tone-amber">&#xE71B;</span>' },
      { title: '赞助支持', href: 'https://afdian.com/a/saniye', icon: '<span class="fi about-glass-badge-icon is-tone-heart">&#xEB52;</span>' }
    ];

    const aboutHtml = `
      <div class="about-open-stage is-grand">
        <div class="about-open-hero is-clean">
          <div class="about-open-logo-wrap">
            <div class="about-open-logo-glow" aria-hidden="true"></div>
            <img class="about-open-logo is-grand" src="/ui-design/app-icon.webp" alt="ExHyperV" draggable="false" />
          </div>
          <div class="app-settings-about-title-row">
            <span class="app-settings-about-name is-grand">ExHyperV</span>
            <button type="button" class="app-settings-about-ver about-ver-copy" id="settingsCopyVersionBtn" title="点击复制版本号">2.0.0-Alpha</button>
          </div>
        </div>
        <div class="about-open-panel is-w480">
          <div class="about-update-bar is-pill is-grand">
            <div class="about-update-bar-left">
              <span class="about-update-bar-title">启动时自动检查更新</span>
              ${switchHtml('settingsAutoUpdateSwitch', state.autoCheckUpdate)}
            </div>
            <button type="button" class="winui-btn accent about-primary-btn is-pill" id="settingsCheckUpdateBtn">
              <span class="fi" style="font-size:13px;">&#xE72C;</span>
              <span>检查更新</span>
            </button>
          </div>
        </div>
        <div class="about-badge-glass-row">
          ${aboutLinks.map((item) => `
            <a class="about-glass-badge" href="${item.href}" target="_blank" rel="noopener noreferrer">
              ${item.icon}
              <span class="about-glass-badge-label">${item.title}</span>
            </a>`).join('')}
        </div>
      </div>`;

    return { themeCtrl, langCtrl, accentToggleCtrl, paletteInner, switchHtml, autoStartCtrl, closeBehaviorCtrl, defaultPowerCtrl, diagBtnsCtrl, aboutHtml };
  }

  function renderAppSettingsPage() {
    const root = document.getElementById('pageSettings');
    if (!root) return;

    const prevScroll = root.querySelector('.app-settings-body')?.scrollTop || 0;
    const c = buildAppSettingsControlsHtml();

    const rowCard = (title, desc, ctrl, extraClass = '', idAttr = '', disabledReason = '') => `
      <div class="isa-card uniform-1row ${extraClass}" ${idAttr ? `id="${idAttr}"` : ''}>
        <div class="isa-card-row">
          ${renderSettingLabelHtml(title, desc, disabledReason)}
          ${ctrl}
        </div>
      </div>`;

    if (!APP_SETTINGS_SUBNAV.some((s) => s.key === state.appSettingsSub)) {
      state.appSettingsSub = 'appearance';
    }
    const navItemsHtml = APP_SETTINGS_SUBNAV.map(
      (s) => `
        <button type="button" class="subnav-btn ${state.appSettingsSub === s.key ? 'selected' : ''}" data-app-sub="${s.key}">
          <span class="fi subnav-icon">${s.glyph}</span>
          <span>${s.title}</span>
        </button>`
    ).join('');

    let bodyHtml = '';
    if (state.appSettingsSub === 'appearance') {
      bodyHtml = `
        ${rowCard('显示语言', '更改界面显示语言，切换后立即生效', c.langCtrl)}
        ${rowCard('应用主题', '选择界面的深色或浅色外观，或跟随系统设置', c.themeCtrl)}
        <div class="isa-card">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('主题色', '展开的监控卡片使用主题色，关闭后使用灰色')}
            ${c.accentToggleCtrl}
          </div>
          <div class="isa-card-row app-settings-palette-inline ${state.useThemeAccentForHeader ? '' : 'is-disabled'}" id="settingsPaletteRow">
            ${c.paletteInner}
          </div>
        </div>`;
    } else if (state.appSettingsSub === 'startup') {
      bodyHtml = `
        ${rowCard('开机自启动', '登录 Windows 时自动启动 ExHyperV，可选择显示主窗口或静默进入托盘。Windows 可能会请求管理员授权。', c.autoStartCtrl)}
        ${rowCard('关闭主窗口时', '选择关闭主窗口后直接退出应用，或最小化到系统托盘继续运行', c.closeBehaviorCtrl)}`;
    } else if (state.appSettingsSub === 'extensions') {
      const extension = serverAdapter.isLive
        ? serverAdapter.client.serverInfo?.extensionSummary?.find(item => item.backendId === 'External')
        : null;
      const demo = serverAdapter.state.mode === 'demo';
      const rawHost = extension?.host?.rawCode;
      const serviceStatus = demo
        ? '未连接'
        : !serverAdapter.isLive
          ? '未连接'
          : rawHost === 6
            ? '已就绪'
            : rawHost === 5
              ? '版本不兼容'
              : rawHost === 3
                ? '访问被拒绝'
                : '未连接';
      const statusRow = (label, value) => `<div class="isa-card-row">
        <span class="setting-label-title">${label}</span><span class="app-settings-about-kv-val">${value}</span>
      </div>`;
      bodyHtml = `
        ${rowCard('显示功能', '统一显示或隐藏扩展的视频输出、视频输入、双向音频、交互控制和 USB 直通入口', c.switchHtml('settingsShowExtensionsSwitch', state.showExtensionEntries, false, '显示功能'))}
        <section class="isa-card" aria-label="扩展服务状态">
          ${statusRow('扩展服务', serviceStatus)}
        </section>`;
    } else if (state.appSettingsSub === 'diagnostics') {
      bodyHtml = `
        ${rowCard('运行日志', '在本地记录操作日志与异常信息，滚动日志最多占用 12 MiB', c.switchHtml('settingsLoggingSwitch', state.loggingEnabled))}
        ${rowCard('详细日志', '额外记录常规监控采样，用于排查性能或采样异常', c.switchHtml('settingsVerboseSwitch', state.verboseDiagnostics, !state.loggingEnabled), state.loggingEnabled ? '' : 'is-disabled', 'settingsVerboseRow', state.loggingEnabled ? '' : '需要先开启“运行日志”')}
        ${rowCard('日志管理', '可以打开日志目录、导出脱敏的 ZIP 诊断包，或清空已保留的运行日志', c.diagBtnsCtrl)}
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('配置与数据目录', '打开保存当前用户 ExHyperV 配置和数据的目录')}
            <div class="app-settings-row-ctrl">
              <span class="app-settings-about-kv-val">%LocalAppData%\\ExHyperV</span>
              <button type="button" class="winui-btn" id="settingsOpenDataDirBtn">打开目录</button>
            </div>
          </div>
        </div>`;
    } else {
      bodyHtml = c.aboutHtml;
    }

    root.innerHTML = `
      <div class="app-settings-shell">
        <div class="app-settings-nav-pane">
          <div class="settings-subnav">${navItemsHtml}</div>
        </div>
        <div class="app-settings-body">
          <div class="app-settings-stack">${bodyHtml}</div>
        </div>
      </div>`;

    root.querySelectorAll('[data-app-sub]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.appSettingsSub = btn.getAttribute('data-app-sub') || 'appearance';
        renderAppSettingsPage();
      });
    });

    const scroller = root.querySelector('.app-settings-body');
    if (scroller) scroller.scrollTop = prevScroll;

    bindAppSettingsEvents(root);
  }

  function bindAppSettingsEvents(root) {
    const themeCombo = root.querySelector('#settingsThemeCombo');
    const themeTrigger = root.querySelector('#settingsThemeTrigger');
    const themeFlyout = root.querySelector('#settingsThemeFlyout');
    const langCombo = root.querySelector('#settingsLangCombo');
    const langTrigger = root.querySelector('#settingsLangTrigger');
    const langFlyout = root.querySelector('#settingsLangFlyout');

    themeTrigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!themeFlyout || !themeCombo) return;
      if (langFlyout && langCombo && langTrigger) {
        langFlyout.hidden = true;
        langCombo.classList.remove('is-open');
        langTrigger.setAttribute('aria-expanded', 'false');
      }
      const willOpen = themeFlyout.hidden;
      themeFlyout.hidden = !willOpen;
      themeCombo.classList.toggle('is-open', willOpen);
      themeTrigger.setAttribute('aria-expanded', String(willOpen));
    });
    root.querySelectorAll('#settingsThemeFlyout [data-theme-val]').forEach((item) => {
      item.addEventListener('click', () => {
        const next = item.getAttribute('data-theme-val') || 'dark';
        if (themeFlyout && themeCombo && themeTrigger) {
          themeFlyout.hidden = true;
          themeCombo.classList.remove('is-open');
          themeTrigger.setAttribute('aria-expanded', 'false');
        }
        applyThemeFromMode(next);
      });
    });

    langTrigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!langFlyout || !langCombo) return;
      if (themeFlyout && themeCombo && themeTrigger) {
        themeFlyout.hidden = true;
        themeCombo.classList.remove('is-open');
        themeTrigger.setAttribute('aria-expanded', 'false');
      }
      const willOpen = langFlyout.hidden;
      langFlyout.hidden = !willOpen;
      langCombo.classList.toggle('is-open', willOpen);
      langTrigger.setAttribute('aria-expanded', String(willOpen));
    });
    root.querySelectorAll('#settingsLangFlyout [data-lang-val]').forEach((item) => {
      item.addEventListener('click', () => {
        const next = item.getAttribute('data-lang-val') || 'system';
        if (langFlyout && langCombo && langTrigger) {
          langFlyout.hidden = true;
          langCombo.classList.remove('is-open');
          langTrigger.setAttribute('aria-expanded', 'false');
        }
        if (state.language === next) return;
        state.language = next;
        renderAppSettingsPage();
        showNotice('界面语言已切换', 'success');
      });
    });

    root.querySelectorAll('#settingsAutoStartSeg [data-autostart-val]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.autoStartMode = btn.getAttribute('data-autostart-val') || 'off';
        renderAppSettingsPage();
      });
    });

    root.querySelectorAll('#settingsCloseBehaviorSeg [data-close-val]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.closeBehavior = btn.getAttribute('data-close-val') || 'exit';
        renderAppSettingsPage();
      });
    });

    root.querySelector('#settingsAccentSwitch')?.addEventListener('click', () => {
      state.useThemeAccentForHeader = !state.useThemeAccentForHeader;
      applyAccentVariables();
      renderAppSettingsPage();
      if (state.activeTabKey === 'overview') renderOverview();
    });

    root.querySelectorAll('[data-swatch-hex]').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.accentHex = btn.getAttribute('data-swatch-hex') || '#4CC2FF';
        applyAccentVariables();
        renderAppSettingsPage();
        if (state.activeTabKey === 'overview') renderOverview();
      });
    });

    root.querySelector('#settingsAccentChip')?.addEventListener('click', async () => {
      if (!state.useThemeAccentForHeader) return;
      try {
        await navigator.clipboard?.writeText(state.accentHex);
      } catch {}
      showNotice(`已复制颜色代码 ${state.accentHex}`, 'success');
    });

    root.querySelector('#settingsCustomColorBtn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      const flyout = document.getElementById('settingsColorFlyout');
      if (!flyout) return;
      const willOpen = flyout.hidden;
      if (willOpen) {
        openColorPickerFlyout(e.currentTarget);
      } else {
        flyout.hidden = true;
      }
    });

    const bindToggle = (id, getVal, setVal) => {
      const el = root.querySelector(`#${id}`);
      if (!el) return;
      const toggle = () => {
        if (el.classList.contains('disabled')) return;
        setVal(!getVal());
        renderAppSettingsPage();
      };
      el.addEventListener('click', toggle);
      el.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggle();
        }
      });
    };

    bindToggle('settingsShowExtensionsSwitch', () => state.showExtensionEntries, (v) => {
      state.showExtensionEntries = v;
      renderPageTabs();
      if (state.activeTabKey === 'devices' || state.activeTabKey === 'advanced') renderActiveWorkspace();
      try { localStorage.setItem('exhyperv.extensions.showEntries', v ? '1' : '0'); } catch {}
      if (!v) {
        if (state.defaultConsoleMode === 'External') {
          state.defaultConsoleMode = 'RdpBasic';
          try { localStorage.setItem('exhyperv.console.defaultBackend', 'RdpBasic'); } catch {}
        }
        if (state.vmConsolePrefs && typeof state.vmConsolePrefs === 'object') {
          let changed = false;
          Object.keys(state.vmConsolePrefs).forEach((vmId) => {
            if (state.vmConsolePrefs[vmId]?.defaultConsoleMode === 'External') {
              state.vmConsolePrefs[vmId] = { ...state.vmConsolePrefs[vmId], defaultConsoleMode: 'RdpBasic' };
              changed = true;
            }
          });
          if (changed) persistVmConsolePrefs();
        }
      }
      consoleCtrl?.syncVmState?.();
    });
    bindToggle('settingsAutoUpdateSwitch', () => state.autoCheckUpdate, (v) => { state.autoCheckUpdate = v; });
    bindToggle('settingsLoggingSwitch', () => state.loggingEnabled, (v) => {
      state.loggingEnabled = v;
      if (!v) state.verboseDiagnostics = false;
    });
    bindToggle('settingsVerboseSwitch', () => state.verboseDiagnostics, (v) => { state.verboseDiagnostics = v; });

    root.querySelector('#settingsExportLogsBtn')?.addEventListener('click', () => {
      showNotice('诊断包已保存', 'success');
    });
    root.querySelector('#settingsOpenLogsBtn')?.addEventListener('click', () => {
      showNotice('已打开日志目录 %LocalAppData%\\ExHyperV\\Logs', 'success');
    });
    root.querySelector('#settingsOpenDataDirBtn')?.addEventListener('click', () => {
      showNotice('已打开配置目录 %LocalAppData%\\ExHyperV', 'success');
    });
    root.querySelector('#settingsCheckUpdateBtn')?.addEventListener('click', () => {
      showNotice('当前版本为 2.0.0-Alpha，暂无更新的稳定版本', 'success');
    });
    root.querySelector('#settingsCopyVersionBtn')?.addEventListener('click', async () => {
      try {
        await navigator.clipboard?.writeText('ExHyperV 2.0.0-Alpha');
      } catch {}
      showNotice('已复制版本信息', 'success');
    });
    root.querySelector('#settingsClearLogsBtn')?.addEventListener('click', () => {
      const modal = document.getElementById('settingsClearLogsModal');
      if (modal) modal.hidden = false;
    });
  }

  const clearLogsModal = document.getElementById('settingsClearLogsModal');
  const closeClearLogsModal = () => {
    if (clearLogsModal) clearLogsModal.hidden = true;
  };
  document.getElementById('settingsClearLogsCancelBtn')?.addEventListener('click', closeClearLogsModal);
  clearLogsModal?.addEventListener('click', (e) => {
    if (e.target === clearLogsModal) closeClearLogsModal();
  });
  document.getElementById('settingsClearLogsConfirmBtn')?.addEventListener('click', () => {
    closeClearLogsModal();
    showNotice('运行日志已清空', 'success');
  });

  const cpFlyout = document.getElementById('settingsColorFlyout');
  const cpSv = document.getElementById('settingsCpSv');
  const cpThumb = document.getElementById('settingsCpThumb');
  const cpHue = document.getElementById('settingsCpHue');
  const cpPreview = document.getElementById('settingsCpPreview');
  const cpHexInput = document.getElementById('settingsCpHexInput');
  let cpH = 200;
  let cpS = 0.7;
  let cpV = 1.0;

  const hexToHsv = (hex) => {
    const m = /^#?([0-9a-f]{6})$/i.exec(String(hex || '').trim());
    if (!m) return [200, 0.7, 1];
    const n = parseInt(m[1], 16);
    const r = ((n >> 16) & 255) / 255;
    const g = ((n >> 8) & 255) / 255;
    const b = (n & 255) / 255;
    const max = Math.max(r, g, b);
    const min = Math.min(r, g, b);
    const d = max - min;
    let h = 0;
    if (d !== 0) {
      if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) * 60;
      else if (max === g) h = ((b - r) / d + 2) * 60;
      else h = ((r - g) / d + 4) * 60;
    }
    return [Math.round(h), max === 0 ? 0 : d / max, max];
  };

  const hsvToHex = (h, s, v) => {
    const c = v * s;
    const x = c * (1 - Math.abs(((h / 60) % 2) - 1));
    const m = v - c;
    let r = 0, g = 0, b = 0;
    if (h < 60) [r, g, b] = [c, x, 0];
    else if (h < 120) [r, g, b] = [x, c, 0];
    else if (h < 180) [r, g, b] = [0, c, x];
    else if (h < 240) [r, g, b] = [0, x, c];
    else if (h < 300) [r, g, b] = [x, 0, c];
    else [r, g, b] = [c, 0, x];
    const toByte = (u) => Math.round((u + m) * 255).toString(16).padStart(2, '0').toUpperCase();
    return `#${toByte(r)}${toByte(g)}${toByte(b)}`;
  };

  const syncColorPickerUi = (updateHexField = true) => {
    const hex = hsvToHex(cpH, cpS, cpV);
    if (cpSv) cpSv.style.backgroundColor = `hsl(${cpH}, 100%, 50%)`;
    if (cpThumb) {
      cpThumb.style.left = `${cpS * 100}%`;
      cpThumb.style.top = `${(1 - cpV) * 100}%`;
    }
    if (cpHue) cpHue.value = String(cpH);
    if (cpPreview) cpPreview.style.background = hex;
    if (updateHexField && cpHexInput) cpHexInput.value = hex;
  };

  function openColorPickerFlyout(anchorEl) {
    if (!cpFlyout || !anchorEl) return;
    [cpH, cpS, cpV] = hexToHsv(state.accentHex);
    syncColorPickerUi(true);
    cpFlyout.hidden = false;
    const winRect = winEl.getBoundingClientRect();
    const btnRect = anchorEl.getBoundingClientRect();
    const flyW = cpFlyout.offsetWidth || 264;
    const flyH = cpFlyout.offsetHeight || 290;
    const left = Math.max(12, Math.min(winRect.width - flyW - 12, btnRect.left - winRect.left - 8));
    const spaceBelow = winRect.bottom - btnRect.bottom;
    const top = spaceBelow >= flyH + 16
      ? btnRect.bottom - winRect.top + 8
      : Math.max(12, btnRect.top - winRect.top - flyH - 8);
    cpFlyout.style.left = `${left}px`;
    cpFlyout.style.top = `${top}px`;
  }

  if (cpSv) {
    let draggingSv = false;
    const pickSv = (e) => {
      const rect = cpSv.getBoundingClientRect();
      if (!rect.width || !rect.height) return;
      cpS = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      cpV = Math.max(0, Math.min(1, 1 - (e.clientY - rect.top) / rect.height));
      syncColorPickerUi(true);
    };
    cpSv.addEventListener('pointerdown', (e) => {
      draggingSv = true;
      cpSv.setPointerCapture(e.pointerId);
      pickSv(e);
    });
    cpSv.addEventListener('pointermove', (e) => {
      if (draggingSv) pickSv(e);
    });
    cpSv.addEventListener('pointerup', (e) => {
      if (!draggingSv) return;
      draggingSv = false;
      cpSv.releasePointerCapture(e.pointerId);
    });
  }

  cpHue?.addEventListener('input', (e) => {
    cpH = Number(e.target.value) || 0;
    syncColorPickerUi(true);
  });

  cpHexInput?.addEventListener('input', (e) => {
    const val = String(e.target.value || '').trim();
    if (/^#[0-9a-f]{6}$/i.test(val)) {
      [cpH, cpS, cpV] = hexToHsv(val);
      syncColorPickerUi(false);
    }
  });

  document.getElementById('settingsCpCancelBtn')?.addEventListener('click', () => {
    if (cpFlyout) cpFlyout.hidden = true;
  });

  document.getElementById('settingsCpApplyBtn')?.addEventListener('click', () => {
    const hex = hsvToHex(cpH, cpS, cpV);
    if (cpFlyout) cpFlyout.hidden = true;
    state.accentHex = hex;
    applyAccentVariables();
    renderAppSettingsPage();
    if (state.activeTabKey === 'overview') renderOverview();
  });

  winEl.addEventListener('click', (e) => {
    const themeCombo = document.getElementById('settingsThemeCombo');
    const themeTrigger = document.getElementById('settingsThemeTrigger');
    const themeFlyout = document.getElementById('settingsThemeFlyout');
    if (themeFlyout && !themeFlyout.hidden && !e.target.closest('#settingsThemeCombo')) {
      themeFlyout.hidden = true;
      themeCombo?.classList.remove('is-open');
      themeTrigger?.setAttribute('aria-expanded', 'false');
    }
    const langCombo = document.getElementById('settingsLangCombo');
    const langTrigger = document.getElementById('settingsLangTrigger');
    const langFlyout = document.getElementById('settingsLangFlyout');
    if (langFlyout && !langFlyout.hidden && !e.target.closest('#settingsLangCombo')) {
      langFlyout.hidden = true;
      langCombo?.classList.remove('is-open');
      langTrigger?.setAttribute('aria-expanded', 'false');
    }
    if (cpFlyout && !cpFlyout.hidden && !e.target.closest('#settingsColorFlyout') && !e.target.closest('#settingsCustomColorBtn')) {
      cpFlyout.hidden = true;
    }
  });

  renderAppSettingsPage();

  // Global click handler for SettingInfoButton Flyout & PowerFlyout dismissal
  winEl.addEventListener('click', (e) => {
    const infoBtn = e.target.closest('[data-info-desc]');
    const flyout = document.getElementById('settingInfoFlyout');
    if (infoBtn && flyout) {
      e.stopPropagation();
      openSettingInfoFlyout(infoBtn, infoBtn.getAttribute('data-info-desc') || '');
      return;
    }
    if (flyout && !flyout.hidden && !e.target.closest('#settingInfoFlyout')) {
      flyout.hidden = true;
    }
    const powerFlyout = document.getElementById('vmPowerFlyout');
    if (powerFlyout && !powerFlyout.hidden && !e.target.closest('#vmPowerWrap')) {
      powerFlyout.hidden = true;
    }
  });

  // Window Dragging, Maximize/Restore, and Edge/Corner Resizing
  let winOffsetX = 0;
  let winOffsetY = 0;
  let isDraggingWin = false;
  let dragStartX = 0;
  let dragStartY = 0;

  const titleBar = document.getElementById('winuiTitleBar');
  const maxBtn = document.getElementById('winMaximizeBtn');
  const maxIcon = document.getElementById('winMaximizeIcon');

  function toggleMaximize() {
    const isMax = winEl.classList.toggle('maximized');
    if (maxIcon) maxIcon.innerHTML = isMax ? '&#xE923;' : '&#xE922;';
    document.body.style.overflow = isMax ? 'hidden' : '';
    requestAnimationFrame(() => {
      layoutDynamicGrids();
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) ensureSelectedTabVisible(bar);
    });
  }

  maxBtn?.addEventListener('click', toggleMaximize);
  titleBar?.addEventListener('dblclick', (e) => {
    if (e.target.closest('.caption-buttons')) return;
    toggleMaximize();
  });

  titleBar?.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || e.target.closest('.caption-buttons') || winEl.classList.contains('maximized')) return;
    isDraggingWin = true;
    dragStartX = e.clientX - winOffsetX;
    dragStartY = e.clientY - winOffsetY;
    titleBar.setPointerCapture(e.pointerId);
  });

  titleBar?.addEventListener('pointermove', (e) => {
    if (!isDraggingWin) return;
    winOffsetX = e.clientX - dragStartX;
    winOffsetY = e.clientY - dragStartY;
    winEl.style.transform = `translate3d(${winOffsetX}px, ${winOffsetY}px, 0)`;
  });

  titleBar?.addEventListener('pointerup', (e) => {
    if (!isDraggingWin) return;
    isDraggingWin = false;
    titleBar.releasePointerCapture(e.pointerId);
  });

  // 8-Way Window Resizing (Top / Bottom / Left / Right / 4 Corners)
  // dirX: -1 (left), 0 (none), 1 (right)
  // dirY: -1 (top),  0 (none), 1 (bottom)
  function bindResize(handleId, dirX, dirY) {
    const handle = document.getElementById(handleId);
    if (!handle) return;
    let resizing = false;
    let startX = 0;
    let startY = 0;
    let startW = 0;
    let startH = 0;
    let startOffX = 0;
    let startOffY = 0;

    handle.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || winEl.classList.contains('maximized')) return;
      e.preventDefault();
      e.stopPropagation();
      resizing = true;
      startX = e.clientX;
      startY = e.clientY;
      const rect = winEl.getBoundingClientRect();
      startW = rect.width;
      startH = rect.height;
      startOffX = winOffsetX;
      startOffY = winOffsetY;
      handle.setPointerCapture(e.pointerId);
    });

    handle.addEventListener('pointermove', (e) => {
      if (!resizing) return;
      if (dirX !== 0) {
        const rawW = startW + dirX * (e.clientX - startX);
        const nextW = Math.max(520, Math.min(2400, rawW));
        const deltaW = nextW - startW;
        winEl.style.maxWidth = 'none';
        winEl.style.width = `${nextW}px`;
        // Parent is horizontally centered (align-items: center), so shift by half deltaW to anchor opposite edge
        winOffsetX = startOffX + (dirX * deltaW) / 2;
      }
      if (dirY !== 0) {
        const rawH = startH + dirY * (e.clientY - startY);
        const nextH = Math.max(400, Math.min(2000, rawH));
        const deltaH = nextH - startH;
        winEl.style.height = `${nextH}px`;
        // Parent is top-aligned in column flex, so resizing from top shifts Y by -deltaH to anchor bottom edge
        if (dirY === -1) {
          winOffsetY = startOffY - deltaH;
        }
      }
      winEl.style.transform = `translate3d(${winOffsetX}px, ${winOffsetY}px, 0)`;
      layoutDynamicGrids();
      const bar = document.getElementById('vmPageTabsBar');
      if (bar) ensureSelectedTabVisible(bar);
    });

    handle.addEventListener('pointerup', (e) => {
      if (!resizing) return;
      resizing = false;
      handle.releasePointerCapture(e.pointerId);
    });
  }

  bindResize('winResizeT', 0, -1);
  bindResize('winResizeB', 0, 1);
  bindResize('winResizeL', -1, 0);
  bindResize('winResizeR', 1, 0);
  bindResize('winResizeTL', -1, -1);
  bindResize('winResizeTR', 1, -1);
  bindResize('winResizeBL', -1, 1);
  bindResize('winResizeBR', 1, 1);

  function focusOverviewDevice(kind = 'mem', idx = 0) {
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    state.activeTabKey = 'overview';
    state.tcSelected = { kind, idx };
    renderPageTabs();
    renderActiveWorkspace();
  }

  if (typeof ResizeObserver !== 'undefined') {
    const ro = new ResizeObserver(() => {
      layoutDynamicGrids();
    });
    ro.observe(winEl);
    const aHost = document.getElementById('vmOverviewAltHost');
    if (aHost) ro.observe(aHost);
    const rBox = document.getElementById('resourceDetailsBox');
    if (rBox) ro.observe(rBox);
    const sHost = document.getElementById('vmSettingsHost');
    if (sHost) ro.observe(sHost);
  }

  function emitHostAppEvent(channel, payload) {
    try {
      if (window.__WOW_APP_CLIENT__ && typeof window.__WOW_APP_CLIENT__.emitAppEvent === 'function') {
        window.__WOW_APP_CLIENT__.emitAppEvent(channel, payload);
        return;
      }
      if (window.parent === window) return;
      window.parent.postMessage(
        {
          protocol: 'win11-app/v1',
          type: 'w11:app-event',
          channel,
          payload
        },
        window.location.origin
      );
    } catch {
      // ignore
    }
  }

  function notifyParentGpuState() {
    if (window.parent === window && !window.__WOW_APP_CLIENT__) return;
    const vm = getVm();
    const assigns = state.gpuAssignmentsByVm[vm.id] || [];
    let status = 'single';
    if (assigns.length === 0) status = 'empty';
    else if (assigns.length >= 2) status = 'dual';
    emitHostAppEvent('exhyperv:gpu-sync', {
      activeTabKey: state.activeTabKey,
      deviceSubKey: state.deviceSubKey,
      variant: state.gpuVariant || 'tiles',
      addPlacement: state.gpuAddPlacement || 'list-bottom-row',
      addBtnStyle: state.gpuAddBtnStyle || 'secondary-icon-text',
      iconStyle: state.gpuIconStyle || 'vector',
      driverMismatch: Boolean(state.gpuDriverMismatch),
      updateIcon: state.gpuUpdateIcon || 'upgrade-base',
      updateColor: state.gpuUpdateColor || 'white',
      status,
      mode: state.gpuMode || 'list'
    });
  }

  const VALID_STORAGE_ADD_VARIANTS = new Set(['pivot-2x3', 'pivot-3x2', 'matrix-card']);
  const VALID_DISK_CAP_LAYOUTS = new Set(['header-edge-6', 'header-edge-8', 'header-edge', 'bar-only', 'bar-pct']);
  const VALID_NIC_VARIANTS = new Set(['unified', 'inline-converged', 'pill-tabs', 'legacy']);
  const VALID_NIC_MODES = new Set(['list', 'add', 'policy']);
  const VALID_NIC_HOST_SWITCHES = new Set(['one', 'many', 'none']);
  const VALID_NIC_VM_ENVS = new Set(['gen1-off', 'gen2-off', 'gen1-on']);
  const VALID_NIC_SCENARIOS = new Set(['single', 'multi', 'empty']);
  const VALID_NIC_ADV_LABELS = new Set(['策略']);
  const VALID_NIC_ADV_ICONS = new Set(['E9E9', 'F8A6', 'E9D5', 'E71C', 'E90F', 'E713']);

  const VALID_CHECKPOINT_CANDIDATES = new Set([
    'a-vm-desktop',
    'a-console-shell',
    'c-brand-matte',
    'c-iso-chain'
  ]);

  const VALID_VM_SCREEN_MODES = new Set(['hover', 'click', 'overview']);

  function getHostPanelSyncState() {
    const vm = getVm();
    const uiTheme = winEl.getAttribute('data-theme') === 'light' ? 'light' : 'dark';
    return {
      ...(hostMod ? hostMod.getHostOverviewCandidate() : DEFAULT_HOST_OVERVIEW_CANDIDATE),
      isHostNetTopo: false,
      uiTheme,
      checkpointCandidate: state.checkpointCandidate || 'c-brand-matte',
      storageAddVariant: state.storageAddVariant || 'pivot-2x3',
      storageVmGen: String(Number(vm?.generation) === 1 ? 1 : 2),
      diskCapLayout: state.diskCapLayout || 'header-edge-6',
      vmCandidatePanel: null,
      vmScreenPreviewMode: state.vmScreenPreviewMode || 'hover',
      nicVariant: state.nicVariant || 'unified',
      nicMode: state.nicMode || 'list',
      nicHostSwitches: state.nicHostSwitches || 'one',
      nicVmEnv: Number(vm?.generation) === 1 ? (vm?.running ? 'gen1-on' : 'gen1-off') : 'gen2-off',
      nicScenario: state.nicScenario || 'single',
      nicPower: vm?.running ? 'on' : 'off',
      nicAdvLabel: state.nicAdvLabel || '策略',
      nicAdvIcon: state.nicAdvIcon || 'E71C'
    };
  }

  function notifyParentHostState() {
    emitHostAppEvent('exhyperv:host-sync', getHostPanelSyncState());
  }

  function focusStorageAddTab() {
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    state.activeTabKey = 'devices';
    state.deviceSubKey = 'storage';
    state.storageMode = 'add';
    renderPageTabs();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  function focusNetworkSettingsTab() {
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    state.activeTabKey = 'devices';
    state.deviceSubKey = 'network';
    renderPageTabs();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  function focusCheckpointsTab() {
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    state.activeTabKey = 'checkpoints';
    renderPageTabs();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  function applyVmListPreset(presetKey) {
    const makeVm = (id, name, running, osType = 'Windows', gen = 2) => {
      const tpl = VM_ITEMS[0] ? JSON.parse(JSON.stringify(VM_ITEMS[0])) : { cores: 4, memoryGb: 4 };
      return { ...tpl, id, name, running, osType, generation: gen };
    };

    vmGroupsState.length = 0;
    if (presetKey === 'flat-5') {
      activeVms = [
        makeVm('vm-1', 'Windows 11 Dev', true, 'Windows'),
        makeVm('vm-2', 'Ubuntu 24.04 LTS', true, 'Linux'),
        makeVm('vm-3', 'Debian Server', false, 'Linux'),
        makeVm('vm-4', 'Windows 10 Test', false, 'Windows'),
        makeVm('vm-5', 'OpenWrt Router', true, 'Linux')
      ];
    } else if (presetKey === 'single-group') {
      activeVms = [
        ...VM_ITEMS.map((v) => JSON.parse(JSON.stringify(v))),
        makeVm('vm-extra-1', 'Ubuntu-API', true, 'Linux')
      ];
      vmGroupsState.push({
        id: 'grp-dev',
        name: '开发环境',
        collapsed: false,
        vmIds: [activeVms[1]?.id, 'vm-extra-1'].filter(Boolean)
      });
    } else if (presetKey === 'multi-group') {
      activeVms = [
        makeVm('vm-p1', 'Gateway-Prod', true, 'Linux'),
        makeVm('vm-p2', 'SQL-Primary', true, 'Windows'),
        makeVm('vm-t1', 'Win11-Insider', true, 'Windows'),
        makeVm('vm-t2', 'Fedora-Workstation', false, 'Linux'),
        makeVm('vm-a1', 'Win7-Legacy', false, 'Windows', 1),
        makeVm('vm-a2', 'CentOS-Old', false, 'Linux'),
        makeVm('vm-u1', 'Playground', false, 'Windows')
      ];
      vmGroupsState.push(
        { id: 'grp-prod', name: '生产环境', collapsed: false, vmIds: ['vm-p1', 'vm-p2'] },
        { id: 'grp-test', name: '测试实验', collapsed: false, vmIds: ['vm-t1', 'vm-t2'] },
        { id: 'grp-arch', name: '归档镜像', collapsed: true, vmIds: ['vm-a1', 'vm-a2'] }
      );
    } else if (presetKey === 'dense-12') {
      activeVms = Array.from({ length: 12 }, (_, idx) =>
        makeVm(`vm-d${idx + 1}`, idx % 2 === 0 ? `Win11-Node-${idx + 1}` : `Linux-Worker-${idx + 1}`, idx < 5, idx % 2 === 0 ? 'Windows' : 'Linux')
      );
      vmGroupsState.push(
        { id: 'grp-cluster-a', name: '集群节点 A', collapsed: false, vmIds: ['vm-d1', 'vm-d2', 'vm-d3', 'vm-d4'] },
        { id: 'grp-cluster-b', name: '集群节点 B', collapsed: false, vmIds: ['vm-d5', 'vm-d6', 'vm-d7', 'vm-d8'] }
      );
    } else if (presetKey === 'long-names') {
      activeVms = [
        makeVm('vm-l1', 'Production-Kubernetes-ControlPlane-Node-01-ARM64', true, 'Linux'),
        makeVm('vm-l2', 'Windows-11-Enterprise-24H2-Evaluation-Sandbox', false, 'Windows'),
        makeVm('vm-l3', 'Standalone-Test-VM', false, 'Other')
      ];
      vmGroupsState.push(
        { id: 'grp-long', name: '超长分组名称示例用于验证侧边栏宽度省略效果', collapsed: false, vmIds: ['vm-l1', 'vm-l2'] },
        { id: 'grp-empty', name: '空白分组示例', collapsed: false, vmIds: [] }
      );
    } else if (presetKey === 'empty') {
      activeVms = [];
    }

    state.vmAddOpen = false;
    syncVmAddVisibility();
    state.selectedVmId = activeVms[0]?.id || null;
    if (!serverAdapter.isLive) {
      hydrateDemoVms(activeVms);
      if (state.selectedVmId) activateDemoVm(state.selectedVmId);
    }
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    renderVmList();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  async function applyHostCandidatePayload(payload) {
    if (!payload || typeof payload !== 'object') return;
    if (typeof payload.vmListPreset === 'string') {
      applyVmListPreset(payload.vmListPreset);
    }
    if (typeof payload.vmGroupBadge === 'string') {
      vmGroupBadgeMode = payload.vmGroupBadge;
      renderVmList();
    }
    const {
      vmListPreset,
      vmGroupBadge,
      vmScreenPreviewMode,
      vmScreenDemoPower,
      vmScreenTrigger,
      checkpointCandidate,
      checkpointShowThumbs,
      storageAddVariant,
      storageVmGen,
      diskCapLayout,
      nicVariant,
      nicMode,
      nicHostSwitches,
      nicVmEnv,
      nicScenario,
      nicPower,
      nicAdvLabel,
      nicAdvIcon,
      ...hostPayload
    } = payload;

    const vm = getVm();
    let handledVmScreen = false;
    const ensureDemoVmRunning = () => {
      if (!vm || vm._empty) return false;
      if (vm.running) return true;
      if (serverAdapter.isLive) {
        void toggleVmPower();
        return false;
      }
      vm.running = true;
      vm.stateText = '运行中';
      vm.uptime = vm.liveUptime || '00:18:42';
      renderVmList();
      return true;
    };

    if (typeof vmScreenPreviewMode === 'string' && VALID_VM_SCREEN_MODES.has(vmScreenPreviewMode)) {
      state.vmScreenPreviewMode = vmScreenPreviewMode;
      state.vmScreenPreviewOpen = false;
      setVmScreenHoverOpen(false);
      setVmScreenLightboxOpen(false);
      handledVmScreen = true;
    }
    if (vmScreenDemoPower === 'start' || vmScreenDemoPower === 'stop') {
      if (vm && !vm._empty) {
        if (serverAdapter.isLive) {
          if ((vmScreenDemoPower === 'start') !== Boolean(vm.running)) {
            void toggleVmPower();
          }
        } else {
          vm.running = vmScreenDemoPower === 'start';
          vm.stateText = vm.running ? '运行中' : '已关机';
          vm.uptime = vm.running ? (vm.liveUptime || '00:18:42') : '00:00:00';
          if (!vm.running) {
            state.vmScreenPreviewOpen = false;
            setVmScreenHoverOpen(false);
            setVmScreenLightboxOpen(false);
          }
          renderVmList();
        }
      }
      handledVmScreen = true;
    }
    if (vmScreenTrigger === 'refresh') {
      state.vmScreenRefreshSeq += 1;
      if (serverAdapter.isLive && vm?.running) {
        void requestLiveVmScreenshot(vm, true);
      }
      handledVmScreen = true;
    } else if (vmScreenTrigger === 'open') {
      if (ensureDemoVmRunning()) {
        renderDashboardSummary();
        if (state.vmScreenPreviewMode === 'hover') {
          setVmScreenHoverOpen(true);
        } else if (state.vmScreenPreviewMode === 'click') {
          setVmScreenLightboxOpen(true);
        }
      }
      handledVmScreen = true;
    }

    let handledCheckpoint = false;
    if (typeof checkpointCandidate === 'string' && VALID_CHECKPOINT_CANDIDATES.has(checkpointCandidate)) {
      state.checkpointCandidate = checkpointCandidate;
      state.checkpointConfirmAction = null;
      handledCheckpoint = true;
    }
    if (checkpointShowThumbs === 'on' || checkpointShowThumbs === 'off') {
      state.checkpointShowThumbs = checkpointShowThumbs === 'on';
      handledCheckpoint = true;
    }

    let handledNic = false;
    const needsDevicesReset =
      vm &&
      ((nicMode === 'policy' && state.nicScenario === 'empty') ||
        (typeof nicScenario === 'string' && VALID_NIC_SCENARIOS.has(nicScenario)) ||
        (state.nicScenario === 'empty' &&
          ((typeof nicAdvLabel === 'string' && VALID_NIC_ADV_LABELS.has(nicAdvLabel)) ||
            (typeof nicAdvIcon === 'string' && VALID_NIC_ADV_ICONS.has(nicAdvIcon)))));
    const activeDevicesMod = needsDevicesReset ? devicesMod || (await loadDevicesMod()) : devicesMod;

    if (typeof nicVariant === 'string' && VALID_NIC_VARIANTS.has(nicVariant)) {
      state.nicVariant = nicVariant;
      if (nicVariant !== 'unified' && (state.nicMode === 'policy' || state.nicMode === 'add')) {
        state.nicMode = 'list';
      }
      handledNic = true;
    }
    if (typeof nicMode === 'string' && VALID_NIC_MODES.has(nicMode)) {
      if (nicMode === 'policy' && state.nicScenario === 'empty' && vm) {
        state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(state, vm, 'single');
      }
      if (nicMode === 'policy' || nicMode === 'add') {
        state.nicVariant = 'unified';
      }
      state.nicMode = nicMode;
      handledNic = true;
    }
    if (typeof nicHostSwitches === 'string' && VALID_NIC_HOST_SWITCHES.has(nicHostSwitches)) {
      state.nicHostSwitches = nicHostSwitches;
      state.nicMode = 'add';
      handledNic = true;
    }
    if (typeof nicVmEnv === 'string' && VALID_NIC_VM_ENVS.has(nicVmEnv)) {
      state.nicVmEnv = nicVmEnv;
      if (vm) {
        vm.generation = nicVmEnv === 'gen2-off' ? 2 : 1;
        vm.gen = vm.generation;
        vm.running = nicVmEnv === 'gen1-on';
      }
      renderVmList();
      handledNic = true;
    }
    if (typeof nicScenario === 'string' && VALID_NIC_SCENARIOS.has(nicScenario)) {
      state.nicScenario = nicScenario;
      if (vm) activeDevicesMod.resetNetworkAdaptersForScenario(state, vm, nicScenario);
      handledNic = true;
    }
    if (typeof nicPower === 'string' && (nicPower === 'on' || nicPower === 'off')) {
      if (vm) vm.running = nicPower === 'on';
      renderVmList();
      handledNic = true;
    }
    if (typeof nicAdvLabel === 'string' && VALID_NIC_ADV_LABELS.has(nicAdvLabel)) {
      state.nicAdvLabel = nicAdvLabel;
      if (state.nicScenario === 'empty' && vm) {
        state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(state, vm, 'single');
      }
      state.nicVariant = 'unified';
      state.nicMode = 'policy';
      state.nicPolicyTab = 'security';
      handledNic = true;
    }
    if (typeof nicAdvIcon === 'string' && VALID_NIC_ADV_ICONS.has(nicAdvIcon)) {
      state.nicAdvIcon = nicAdvIcon;
      if (state.nicScenario === 'empty' && vm) {
        state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(state, vm, 'single');
      }
      state.nicVariant = 'unified';
      state.nicMode = 'policy';
      state.nicPolicyTab = 'security';
      handledNic = true;
    }

    if (handledVmScreen) {
      if (state.navTarget !== 'vm') switchNavigationTarget('vm');
      state.vmAddOpen = false;
      state.activeTabKey = 'overview';
      syncVmAddVisibility();
      renderPageTabs();
      renderDashboardSummary();
      renderActiveWorkspace();
      if (vmScreenTrigger === 'open' && state.vmScreenPreviewMode === 'overview') {
        requestAnimationFrame(() => {
          document.getElementById('vmOverviewScreenCard')?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        });
      }
    } else if (handledCheckpoint) {
      focusCheckpointsTab();
    } else if (handledNic) {
      focusNetworkSettingsTab();
    } else if (typeof storageAddVariant === 'string' && VALID_STORAGE_ADD_VARIANTS.has(storageAddVariant)) {
      state.storageAddVariant = storageAddVariant;
      focusStorageAddTab();
    } else if (storageVmGen === '1' || storageVmGen === '2') {
      if (vm) {
        vm.generation = Number(storageVmGen);
        vm.gen = vm.generation;
      }
      renderVmList();
      focusStorageAddTab();
    } else if (typeof diskCapLayout === 'string' && VALID_DISK_CAP_LAYOUTS.has(diskCapLayout)) {
      state.diskCapLayout = diskCapLayout;
      const curIdx = state.tcSelected?.kind === 'disk' ? state.tcSelected.idx : 0;
      focusOverviewDevice('disk', curIdx);
    }

    if (Object.keys(hostPayload).length > 0) {
      if (Object.keys(hostPayload).length === 1 && typeof hostPayload.topoViewportRightInset === 'number') {
        if (state.navTarget === 'host') {
          const activeHostMod = hostMod || (await loadHostMod());
          activeHostMod.setHostOverviewCandidate({ topoViewportRightInset: hostPayload.topoViewportRightInset });
        }
        return;
      }
      if (hostPayload.uiTheme === 'dark' || hostPayload.uiTheme === 'light') {
        applyThemeFromMode(hostPayload.uiTheme);
        if (Object.keys(hostPayload).length === 1) {
          notifyParentHostState();
          return;
        }
      }
      if (state.navTarget !== 'host') switchNavigationTarget('host');
      const activeHostMod = hostMod || (await loadHostMod());
      activeHostMod.setHostOverviewCandidate(hostPayload);
    }
    notifyParentHostState();
  }

  function applyGpuCandidateData(data) {
    if (!data || typeof data !== 'object') return;
    const vm = getVm();
    if (state.navTarget !== 'vm') switchNavigationTarget('vm');
    state.activeTabKey = 'devices';
    state.deviceSubKey = 'gpu';

    if (data.variant) {
      state.gpuVariant = data.variant;
      if (!data.mode) state.gpuMode = 'list';
    }
    if (data.addPlacement) {
      state.gpuAddPlacement = data.addPlacement;
      if (!data.mode) state.gpuMode = 'list';
    }
    if (data.addBtnStyle) {
      state.gpuAddBtnStyle = data.addBtnStyle;
      if (!data.mode) state.gpuMode = 'list';
    }
    if (data.iconStyle) {
      state.gpuIconStyle = data.iconStyle;
    }
    if (typeof data.driverMismatch === 'boolean') {
      state.gpuDriverMismatch = data.driverMismatch;
    }
    if (data.updateIcon) {
      state.gpuUpdateIcon = data.updateIcon;
    }
    if (data.updateColor) {
      state.gpuUpdateColor = data.updateColor;
    }
    if (data.status) {
      const s = data.status;
      if (s === 'empty') {
        state.gpuAssignmentsByVm[vm.id] = [];
      } else if (s === 'single') {
        state.gpuAssignmentsByVm[vm.id] = INITIAL_GPU_ASSIGNMENTS[0] ? [structuredClone(INITIAL_GPU_ASSIGNMENTS[0])] : [];
      } else {
        state.gpuAssignmentsByVm[vm.id] = structuredClone(INITIAL_GPU_ASSIGNMENTS);
      }
      if (!data.mode) state.gpuMode = 'list';
    }
    if (data.mode) {
      state.gpuMode = data.mode;
      if (data.mode === 'deploy') {
        if ((state.gpuAssignmentsByVm[vm.id] || []).length === 0) {
          state.gpuAssignmentsByVm[vm.id] = structuredClone(INITIAL_GPU_ASSIGNMENTS);
        }
        state.gpuDeployMode = 'add-with-drivers';
        state.gpuDeployTargetOs = null;
        state.gpuDeployProgressPhase = null;
        state.gpuDeployDecision = vm.running ? 'PowerOff' : 'SelectPartition';
      }
    }

    renderPageTabs();
    renderDashboardSummary();
    renderActiveWorkspace();
  }

  function syncParentStateAll() {
    notifyParentGpuState();
    notifyParentHostState();
  }

  window.addEventListener('exhyperv:wow-init', syncParentStateAll);
  if (window.__WOW_APP_READY__) {
    syncParentStateAll();
  }

  window.addEventListener('exhyperv:wow-message', (event) => {
    const msg = event.detail;
    if (!msg || typeof msg !== 'object') return;
    if ((msg.channel === 'exhyperv:console-power' || msg.channel === 'exhyperv:console-need-ticket') && msg.from !== 'host') return;
    if (msg.channel === 'exhyperv:host-candidate') {
      applyHostCandidatePayload(msg.payload);
    } else if (msg.channel === 'exhyperv:gpu-candidate') {
      applyGpuCandidateData(msg.payload);
    } else if (msg.channel === 'exhyperv:console-power' && msg.payload && typeof msg.payload === 'object') {
      const targetVm = activeVms.find((v) => v.id === msg.payload.id) || getVm();
      if (serverAdapter.isLive && msg.payload.action && targetVm && !targetVm._empty) {
        Promise.resolve(executePowerCommand(targetVm, msg.payload.action))
          .then(() => {
            if (msg.payload.requestId) {
              emitHostAppEvent('exhyperv:console-power-reply', {
                cid: msg.payload.cid,
                requestId: msg.payload.requestId,
                ok: true,
                running: Boolean(targetVm.running)
              });
            }
          })
          .catch((err) => {
            if (msg.payload.requestId) {
              emitHostAppEvent('exhyperv:console-power-reply', {
                cid: msg.payload.cid,
                requestId: msg.payload.requestId,
                ok: false,
                error: err?.message || '虚拟机电源操作失败'
              });
            }
          });
        return;
      }
      if (msg.payload.requestId) {
        emitHostAppEvent('exhyperv:console-power-reply', {
          cid: msg.payload.cid,
          requestId: msg.payload.requestId,
          ok: true,
          mode: 'demo'
        });
      }
      if (targetVm && typeof msg.payload.running === 'boolean') {
        targetVm.running = msg.payload.running;
        notifyParentHostState();
        renderVmList();
        renderDashboardSummary();
        renderActiveWorkspace();
      }
    } else if (msg.channel === 'exhyperv:console-need-ticket' && msg.payload && typeof msg.payload === 'object') {
      if (serverAdapter.isLive) {
        serverAdapter
          .issueConsoleTicket(msg.payload.vmId, msg.payload.mode, msg.payload.watchOnly === true, msg.payload.ceiling)
          .then((conn) => {
            emitHostAppEvent('exhyperv:console-ticket-reply', {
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
            emitHostAppEvent('exhyperv:console-ticket-reply', {
              cid: msg.payload.cid,
              requestId: msg.payload.requestId,
              serverMode: 'error',
              error: err?.message || '获取控制台连接票据失败'
            });
          });
      } else {
        emitHostAppEvent('exhyperv:console-ticket-reply', {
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
      applyHostCandidatePayload(raw.payload);
      return;
    }

    if (
      raw.protocol === 'win11-app/v1' &&
      raw.type === 'w11:app-message' &&
      raw.channel === 'exhyperv:gpu-candidate'
    ) {
      applyGpuCandidateData(raw.payload);
    } else if (raw.type === 'exhyperv-gpu-candidate') {
      applyGpuCandidateData(raw);
    }
  });

  // Initial render
  hydrateDemoVms(activeVms);
  activateDemoVm(state.selectedVmId);
  ensureDemoMemoryRangeActive(getVm());
  applyAccentVariables();
  renderVmList();
  renderDashboardSummary();
  renderPageTabs();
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
      applyHostCandidatePayload(previewPayload);
    }
  } catch {}
  if (window.location?.hash === '#settings/extensions') {
    state.appSettingsSub = 'extensions';
    switchNavigationTarget('settings');
  }
}
