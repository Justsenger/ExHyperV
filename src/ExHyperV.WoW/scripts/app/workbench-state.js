import { getLangPreference, isEnglish, tk } from '../i18n.js';
import {
  CHECKPOINT_NODES,
  HOST_GPUS,
  INITIAL_BOOT_ENTRIES,
  INITIAL_GPU_ASSIGNMENTS,
  INITIAL_GPU_PARTITIONS,
  INITIAL_PCIE_DEVICES,
  INITIAL_SERIAL_PORTS,
  INITIAL_STORAGE_ITEMS,
  INITIAL_VTPM_BY_VM
} from '../ui-design-data.js';

export function createWorkbenchState({ initialSelectedVmId, fixtureTransport, resolveAppDefaultVmPath, activeFixturePresetId }) {
  return {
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
}
