/* Parent WoW shell state sync, overview focus helpers, and candidate presets. */
import { t, tk } from '../i18n.js';
import { INITIAL_GPU_ASSIGNMENTS, VM_ITEMS } from '../ui-design-data.js';

export function createShellSync(appCtx) {
  function focusOverviewDevice(kind = 'mem', idx = 0) {
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.state.activeTabKey = 'overview';
    appCtx.state.tcSelected = { kind, idx };
    appCtx.renderPageTabs();
    appCtx.renderActiveWorkspace();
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
    const vm = appCtx.getVm();
    const assigns = appCtx.state.gpuAssignmentsByVm[vm.id] || [];
    let status = 'single';
    if (assigns.length === 0) status = 'empty';
    else if (assigns.length >= 2) status = 'dual';
    emitHostAppEvent('exhyperv:gpu-sync', {
      activeTabKey: appCtx.state.activeTabKey,
      deviceSubKey: appCtx.state.deviceSubKey,
      variant: appCtx.state.gpuVariant || 'tiles',
      addPlacement: appCtx.state.gpuAddPlacement || 'list-bottom-row',
      addBtnStyle: appCtx.state.gpuAddBtnStyle || 'secondary-icon-text',
      iconStyle: appCtx.state.gpuIconStyle || 'vector',
      driverMismatch: Boolean(appCtx.state.gpuDriverMismatch),
      updateIcon: appCtx.state.gpuUpdateIcon || 'upgrade-base',
      updateColor: appCtx.state.gpuUpdateColor || 'white',
      status,
      mode: appCtx.state.gpuMode || 'list'
    });
  }

  const VALID_STORAGE_ADD_VARIANTS = new Set(['pivot-2x3', 'pivot-3x2', 'matrix-card']);

  const VALID_DISK_CAP_LAYOUTS = new Set(['header-edge-6', 'header-edge-8', 'header-edge', 'bar-only', 'bar-pct']);

  const VALID_NIC_VARIANTS = new Set(['unified', 'inline-converged', 'pill-tabs', 'legacy']);

  const VALID_NIC_MODES = new Set(['list', 'add', 'policy']);

  const VALID_NIC_HOST_SWITCHES = new Set(['one', 'many', 'none']);

  const VALID_NIC_VM_ENVS = new Set(['gen1-off', 'gen2-off', 'gen1-on']);

  const VALID_NIC_SCENARIOS = new Set(['single', 'multi', 'empty']);

  const VALID_NIC_ADV_LABELS = new Set([tk('策略')]);

  const VALID_NIC_ADV_ICONS = new Set(['E9E9', 'F8A6', 'E9D5', 'E71C', 'E90F', 'E713']);

  const VALID_CHECKPOINT_CANDIDATES = new Set([
    'a-vm-desktop',
    'a-console-shell',
    'c-brand-matte',
    'c-iso-chain'
  ]);

  const VALID_VM_SCREEN_MODES = new Set(['hover', 'click', 'overview']);

  function getHostPanelSyncState() {
    const vm = appCtx.getVm();
    const uiTheme = appCtx.winEl.getAttribute('data-theme') === 'light' ? 'light' : 'dark';
    return {
      ...(appCtx.hostMod ? appCtx.hostMod.getHostOverviewCandidate() : appCtx.DEFAULT_HOST_OVERVIEW_CANDIDATE),
      isHostNetTopo: false,
      uiTheme,
      checkpointCandidate: appCtx.state.checkpointCandidate || 'c-brand-matte',
      storageAddVariant: appCtx.state.storageAddVariant || 'pivot-2x3',
      storageVmGen: String(Number(vm?.generation) === 1 ? 1 : 2),
      diskCapLayout: appCtx.state.diskCapLayout || 'header-edge-6',
      vmCandidatePanel: null,
      vmScreenPreviewMode: appCtx.state.vmScreenPreviewMode || 'hover',
      nicVariant: appCtx.state.nicVariant || 'unified',
      nicMode: appCtx.state.nicMode || 'list',
      nicHostSwitches: appCtx.state.nicHostSwitches || 'one',
      nicVmEnv: Number(vm?.generation) === 1 ? (vm?.running ? 'gen1-on' : 'gen1-off') : 'gen2-off',
      nicScenario: appCtx.state.nicScenario || 'single',
      nicPower: vm?.running ? 'on' : 'off',
      nicAdvLabel: appCtx.state.nicAdvLabel || t('策略'),
      nicAdvIcon: appCtx.state.nicAdvIcon || 'E71C'
    };
  }

  function notifyParentHostState() {
    emitHostAppEvent('exhyperv:host-sync', getHostPanelSyncState());
  }

  function focusStorageAddTab() {
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.state.activeTabKey = 'devices';
    appCtx.state.deviceSubKey = 'storage';
    appCtx.state.storageMode = 'add';
    appCtx.renderPageTabs();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  }

  function focusNetworkSettingsTab() {
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.state.activeTabKey = 'devices';
    appCtx.state.deviceSubKey = 'network';
    appCtx.renderPageTabs();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  }

  function focusCheckpointsTab() {
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.state.activeTabKey = 'checkpoints';
    appCtx.renderPageTabs();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  }

  function applyVmListPreset(presetKey) {
    const makeVm = (id, name, running, osType = 'Windows', gen = 2) => {
      const tpl = VM_ITEMS[0] ? JSON.parse(JSON.stringify(VM_ITEMS[0])) : { cores: 4, memoryGb: 4 };
      return { ...tpl, id, name, running, osType, generation: gen };
    };

    appCtx.vmGroupsState.length = 0;
    if (presetKey === 'flat-5') {
      appCtx.activeVms = [
        makeVm('vm-1', 'Windows 11 Dev', true, 'Windows'),
        makeVm('vm-2', 'Ubuntu 24.04 LTS', true, 'Linux'),
        makeVm('vm-3', 'Debian Server', false, 'Linux'),
        makeVm('vm-4', 'Windows 10 Test', false, 'Windows'),
        makeVm('vm-5', 'OpenWrt Router', true, 'Linux')
      ];
    } else if (presetKey === 'single-group') {
      appCtx.activeVms = [
        ...VM_ITEMS.map((v) => JSON.parse(JSON.stringify(v))),
        makeVm('vm-extra-1', 'Ubuntu-API', true, 'Linux')
      ];
      appCtx.vmGroupsState.push({
        id: 'grp-dev',
        name: t('开发环境'),
        collapsed: false,
        vmIds: [appCtx.activeVms[1]?.id, 'vm-extra-1'].filter(Boolean)
      });
    } else if (presetKey === 'multi-group') {
      appCtx.activeVms = [
        makeVm('vm-p1', 'Gateway-Prod', true, 'Linux'),
        makeVm('vm-p2', 'SQL-Primary', true, 'Windows'),
        makeVm('vm-t1', 'Win11-Insider', true, 'Windows'),
        makeVm('vm-t2', 'Fedora-Workstation', false, 'Linux'),
        makeVm('vm-a1', 'Win7-Legacy', false, 'Windows', 1),
        makeVm('vm-a2', 'CentOS-Old', false, 'Linux'),
        makeVm('vm-u1', 'Playground', false, 'Windows')
      ];
      appCtx.vmGroupsState.push(
        { id: 'grp-prod', name: t('生产环境'), collapsed: false, vmIds: ['vm-p1', 'vm-p2'] },
        { id: 'grp-test', name: t('测试实验'), collapsed: false, vmIds: ['vm-t1', 'vm-t2'] },
        { id: 'grp-arch', name: t('归档镜像'), collapsed: true, vmIds: ['vm-a1', 'vm-a2'] }
      );
    } else if (presetKey === 'dense-12') {
      appCtx.activeVms = Array.from({ length: 12 }, (_, idx) =>
        makeVm(`vm-d${idx + 1}`, idx % 2 === 0 ? `Win11-Node-${idx + 1}` : `Linux-Worker-${idx + 1}`, idx < 5, idx % 2 === 0 ? 'Windows' : 'Linux')
      );
      appCtx.vmGroupsState.push(
        { id: 'grp-cluster-a', name: t('集群节点 A'), collapsed: false, vmIds: ['vm-d1', 'vm-d2', 'vm-d3', 'vm-d4'] },
        { id: 'grp-cluster-b', name: t('集群节点 B'), collapsed: false, vmIds: ['vm-d5', 'vm-d6', 'vm-d7', 'vm-d8'] }
      );
    } else if (presetKey === 'long-names') {
      appCtx.activeVms = [
        makeVm('vm-l1', 'Production-Kubernetes-ControlPlane-Node-01-ARM64', true, 'Linux'),
        makeVm('vm-l2', 'Windows-11-Enterprise-24H2-Evaluation-Sandbox', false, 'Windows'),
        makeVm('vm-l3', 'Standalone-Test-VM', false, 'Other')
      ];
      appCtx.vmGroupsState.push(
        { id: 'grp-long', name: t('超长分组名称示例用于验证侧边栏宽度省略效果'), collapsed: false, vmIds: ['vm-l1', 'vm-l2'] },
        { id: 'grp-empty', name: t('空白分组示例'), collapsed: false, vmIds: [] }
      );
    } else if (presetKey === 'empty') {
      appCtx.activeVms = [];
    }

    appCtx.state.vmAddOpen = false;
    appCtx.syncVmAddVisibility();
    appCtx.state.selectedVmId = appCtx.activeVms[0]?.id || null;
    if (!appCtx.serverAdapter.isLive) {
      appCtx.hydrateDemoVms(appCtx.activeVms);
      if (appCtx.state.selectedVmId) appCtx.activateDemoVm(appCtx.state.selectedVmId);
    }
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.renderVmList();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  }

  async function applyHostCandidatePayload(payload) {
    if (!payload || typeof payload !== 'object') return;
    if (typeof payload.vmListPreset === 'string') {
      applyVmListPreset(payload.vmListPreset);
    }
    if (typeof payload.vmGroupBadge === 'string') {
      appCtx.vmGroupBadgeMode = payload.vmGroupBadge;
      appCtx.renderVmList();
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

    const vm = appCtx.getVm();
    let handledVmScreen = false;
    const ensureDemoVmRunning = () => {
      if (!vm || vm._empty) return false;
      if (vm.running) return true;
      if (appCtx.serverAdapter.isLive) {
        void appCtx.toggleVmPower();
        return false;
      }
      vm.running = true;
      vm.stateText = tk('运行中');
      vm.uptime = vm.liveUptime || '00:18:42';
      appCtx.renderVmList();
      return true;
    };

    if (typeof vmScreenPreviewMode === 'string' && VALID_VM_SCREEN_MODES.has(vmScreenPreviewMode)) {
      appCtx.state.vmScreenPreviewMode = vmScreenPreviewMode;
      appCtx.state.vmScreenPreviewOpen = false;
      appCtx.setVmScreenHoverOpen(false);
      appCtx.setVmScreenLightboxOpen(false);
      handledVmScreen = true;
    }
    if (vmScreenDemoPower === 'start' || vmScreenDemoPower === 'stop') {
      if (vm && !vm._empty) {
        if (appCtx.serverAdapter.isLive) {
          if ((vmScreenDemoPower === 'start') !== Boolean(vm.running)) {
            void appCtx.toggleVmPower();
          }
        } else {
          vm.running = vmScreenDemoPower === 'start';
          vm.stateText = vm.running ? tk('运行中') : tk('已关机');
          vm.uptime = vm.running ? (vm.liveUptime || '00:18:42') : '00:00:00';
          if (!vm.running) {
            appCtx.state.vmScreenPreviewOpen = false;
            appCtx.setVmScreenHoverOpen(false);
            appCtx.setVmScreenLightboxOpen(false);
          }
          appCtx.renderVmList();
        }
      }
      handledVmScreen = true;
    }
    if (vmScreenTrigger === 'refresh') {
      appCtx.state.vmScreenRefreshSeq += 1;
      if (appCtx.serverAdapter.isLive && vm?.running) {
        void appCtx.requestLiveVmScreenshot(vm, true);
      }
      handledVmScreen = true;
    } else if (vmScreenTrigger === 'open') {
      if (ensureDemoVmRunning()) {
        appCtx.renderDashboardSummary();
        if (appCtx.state.vmScreenPreviewMode === 'hover') {
          appCtx.setVmScreenHoverOpen(true);
        } else if (appCtx.state.vmScreenPreviewMode === 'click') {
          appCtx.setVmScreenLightboxOpen(true);
        }
      }
      handledVmScreen = true;
    }

    let handledCheckpoint = false;
    if (typeof checkpointCandidate === 'string' && VALID_CHECKPOINT_CANDIDATES.has(checkpointCandidate)) {
      appCtx.state.checkpointCandidate = checkpointCandidate;
      appCtx.state.checkpointConfirmAction = null;
      handledCheckpoint = true;
    }
    if (checkpointShowThumbs === 'on' || checkpointShowThumbs === 'off') {
      appCtx.state.checkpointShowThumbs = checkpointShowThumbs === 'on';
      handledCheckpoint = true;
    }

    let handledNic = false;
    const needsDevicesReset =
      vm &&
      ((nicMode === 'policy' && appCtx.state.nicScenario === 'empty') ||
        (typeof nicScenario === 'string' && VALID_NIC_SCENARIOS.has(nicScenario)) ||
        (appCtx.state.nicScenario === 'empty' &&
          ((typeof nicAdvLabel === 'string' && VALID_NIC_ADV_LABELS.has(nicAdvLabel)) ||
            (typeof nicAdvIcon === 'string' && VALID_NIC_ADV_ICONS.has(nicAdvIcon)))));
    const activeDevicesMod = needsDevicesReset ? appCtx.devicesMod || (await appCtx.loadDevicesMod()) : appCtx.devicesMod;

    if (typeof nicVariant === 'string' && VALID_NIC_VARIANTS.has(nicVariant)) {
      appCtx.state.nicVariant = nicVariant;
      if (nicVariant !== 'unified' && (appCtx.state.nicMode === 'policy' || appCtx.state.nicMode === 'add')) {
        appCtx.state.nicMode = 'list';
      }
      handledNic = true;
    }
    if (typeof nicMode === 'string' && VALID_NIC_MODES.has(nicMode)) {
      if (nicMode === 'policy' && appCtx.state.nicScenario === 'empty' && vm) {
        appCtx.state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(appCtx.state, vm, 'single');
      }
      if (nicMode === 'policy' || nicMode === 'add') {
        appCtx.state.nicVariant = 'unified';
      }
      appCtx.state.nicMode = nicMode;
      handledNic = true;
    }
    if (typeof nicHostSwitches === 'string' && VALID_NIC_HOST_SWITCHES.has(nicHostSwitches)) {
      appCtx.state.nicHostSwitches = nicHostSwitches;
      appCtx.state.nicMode = 'add';
      handledNic = true;
    }
    if (typeof nicVmEnv === 'string' && VALID_NIC_VM_ENVS.has(nicVmEnv)) {
      appCtx.state.nicVmEnv = nicVmEnv;
      if (vm) {
        vm.generation = nicVmEnv === 'gen2-off' ? 2 : 1;
        vm.gen = vm.generation;
        vm.running = nicVmEnv === 'gen1-on';
      }
      appCtx.renderVmList();
      handledNic = true;
    }
    if (typeof nicScenario === 'string' && VALID_NIC_SCENARIOS.has(nicScenario)) {
      appCtx.state.nicScenario = nicScenario;
      if (vm) activeDevicesMod.resetNetworkAdaptersForScenario(appCtx.state, vm, nicScenario);
      handledNic = true;
    }
    if (typeof nicPower === 'string' && (nicPower === 'on' || nicPower === 'off')) {
      if (vm) vm.running = nicPower === 'on';
      appCtx.renderVmList();
      handledNic = true;
    }
    if (typeof nicAdvLabel === 'string' && VALID_NIC_ADV_LABELS.has(nicAdvLabel)) {
      appCtx.state.nicAdvLabel = nicAdvLabel;
      if (appCtx.state.nicScenario === 'empty' && vm) {
        appCtx.state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(appCtx.state, vm, 'single');
      }
      appCtx.state.nicVariant = 'unified';
      appCtx.state.nicMode = 'policy';
      appCtx.state.nicPolicyTab = 'security';
      handledNic = true;
    }
    if (typeof nicAdvIcon === 'string' && VALID_NIC_ADV_ICONS.has(nicAdvIcon)) {
      appCtx.state.nicAdvIcon = nicAdvIcon;
      if (appCtx.state.nicScenario === 'empty' && vm) {
        appCtx.state.nicScenario = 'single';
        activeDevicesMod.resetNetworkAdaptersForScenario(appCtx.state, vm, 'single');
      }
      appCtx.state.nicVariant = 'unified';
      appCtx.state.nicMode = 'policy';
      appCtx.state.nicPolicyTab = 'security';
      handledNic = true;
    }

    if (handledVmScreen) {
      if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
      appCtx.state.vmAddOpen = false;
      appCtx.state.activeTabKey = 'overview';
      appCtx.syncVmAddVisibility();
      appCtx.renderPageTabs();
      appCtx.renderDashboardSummary();
      appCtx.renderActiveWorkspace();
      if (vmScreenTrigger === 'open' && appCtx.state.vmScreenPreviewMode === 'overview') {
        requestAnimationFrame(() => {
          document.getElementById('vmOverviewScreenCard')?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        });
      }
    } else if (handledCheckpoint) {
      focusCheckpointsTab();
    } else if (handledNic) {
      focusNetworkSettingsTab();
    } else if (typeof storageAddVariant === 'string' && VALID_STORAGE_ADD_VARIANTS.has(storageAddVariant)) {
      appCtx.state.storageAddVariant = storageAddVariant;
      focusStorageAddTab();
    } else if (storageVmGen === '1' || storageVmGen === '2') {
      if (vm) {
        vm.generation = Number(storageVmGen);
        vm.gen = vm.generation;
      }
      appCtx.renderVmList();
      focusStorageAddTab();
    } else if (typeof diskCapLayout === 'string' && VALID_DISK_CAP_LAYOUTS.has(diskCapLayout)) {
      appCtx.state.diskCapLayout = diskCapLayout;
      const curIdx = appCtx.state.tcSelected?.kind === 'disk' ? appCtx.state.tcSelected.idx : 0;
      focusOverviewDevice('disk', curIdx);
    }

    if (Object.keys(hostPayload).length > 0) {
      if (Object.keys(hostPayload).length === 1 && typeof hostPayload.topoViewportRightInset === 'number') {
        if (appCtx.state.navTarget === 'host') {
          const activeHostMod = appCtx.hostMod || (await appCtx.loadHostMod());
          activeHostMod.setHostOverviewCandidate({ topoViewportRightInset: hostPayload.topoViewportRightInset });
        }
        return;
      }
      if (hostPayload.uiTheme === 'dark' || hostPayload.uiTheme === 'light') {
        appCtx.applyThemeFromMode(hostPayload.uiTheme);
        if (Object.keys(hostPayload).length === 1) {
          notifyParentHostState();
          return;
        }
      }
      if (appCtx.state.navTarget !== 'host') appCtx.switchNavigationTarget('host');
      const activeHostMod = appCtx.hostMod || (await appCtx.loadHostMod());
      activeHostMod.setHostOverviewCandidate(hostPayload);
    }
    notifyParentHostState();
  }

  function applyGpuCandidateData(data) {
    if (!data || typeof data !== 'object') return;
    const vm = appCtx.getVm();
    if (appCtx.state.navTarget !== 'vm') appCtx.switchNavigationTarget('vm');
    appCtx.state.activeTabKey = 'devices';
    appCtx.state.deviceSubKey = 'gpu';

    if (data.variant) {
      appCtx.state.gpuVariant = data.variant;
      if (!data.mode) appCtx.state.gpuMode = 'list';
    }
    if (data.addPlacement) {
      appCtx.state.gpuAddPlacement = data.addPlacement;
      if (!data.mode) appCtx.state.gpuMode = 'list';
    }
    if (data.addBtnStyle) {
      appCtx.state.gpuAddBtnStyle = data.addBtnStyle;
      if (!data.mode) appCtx.state.gpuMode = 'list';
    }
    if (data.iconStyle) {
      appCtx.state.gpuIconStyle = data.iconStyle;
    }
    if (typeof data.driverMismatch === 'boolean') {
      appCtx.state.gpuDriverMismatch = data.driverMismatch;
    }
    if (data.updateIcon) {
      appCtx.state.gpuUpdateIcon = data.updateIcon;
    }
    if (data.updateColor) {
      appCtx.state.gpuUpdateColor = data.updateColor;
    }
    if (data.status) {
      const s = data.status;
      if (s === 'empty') {
        appCtx.state.gpuAssignmentsByVm[vm.id] = [];
      } else if (s === 'single') {
        appCtx.state.gpuAssignmentsByVm[vm.id] = INITIAL_GPU_ASSIGNMENTS[0] ? [structuredClone(INITIAL_GPU_ASSIGNMENTS[0])] : [];
      } else {
        appCtx.state.gpuAssignmentsByVm[vm.id] = structuredClone(INITIAL_GPU_ASSIGNMENTS);
      }
      if (!data.mode) appCtx.state.gpuMode = 'list';
    }
    if (data.mode) {
      appCtx.state.gpuMode = data.mode;
      if (data.mode === 'deploy') {
        if ((appCtx.state.gpuAssignmentsByVm[vm.id] || []).length === 0) {
          appCtx.state.gpuAssignmentsByVm[vm.id] = structuredClone(INITIAL_GPU_ASSIGNMENTS);
        }
        appCtx.state.gpuDeployMode = 'add-with-drivers';
        appCtx.state.gpuDeployTargetOs = null;
        appCtx.state.gpuDeployProgressPhase = null;
        appCtx.state.gpuDeployDecision = vm.running ? 'PowerOff' : 'SelectPartition';
      }
    }

    appCtx.renderPageTabs();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  }

  Object.assign(appCtx, {
    applyGpuCandidateData,
    applyHostCandidatePayload,
    emitHostAppEvent,
    notifyParentGpuState,
    notifyParentHostState
  });

  function mount() {
    if (typeof ResizeObserver !== 'undefined') {
      const ro = new ResizeObserver(() => {
        appCtx.layoutDynamicGrids();
      });
      ro.observe(appCtx.winEl);
      const aHost = document.getElementById('vmOverviewAltHost');
      if (aHost) ro.observe(aHost);
      const rBox = document.getElementById('resourceDetailsBox');
      if (rBox) ro.observe(rBox);
      const sHost = document.getElementById('vmSettingsHost');
      if (sHost) ro.observe(sHost);
    }
  }

  return { mount };
}
