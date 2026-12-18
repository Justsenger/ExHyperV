import { t, tf } from '../i18n.js';
import { resolveVmRoot } from '../vm-storage-defaults.js';
import { formatNoticePayload, noticeDurationMs, scheduleNoticeDismiss } from '../notice-modal.js';
import {
  CARD_CONTENT_CANDIDATES,
  CARD_STYLE_CANDIDATES,
  CPU_DETAIL_STYLES,
  DEMO_HOST_SNAPSHOT,
  HIGHLIGHT_STYLES,
  HOST_COLOR_ORDER_MODES,
  HOST_COLOR_SCHEMES,
  HOST_SYS,
  TOPOLOGY_CARD_STYLES,
  TOPOLOGY_CHROME_MODES,
  TOPOLOGY_EDGE_MODES,
  TOPOLOGY_LAYOUT_MODES,
  buildActiveFocusSet,
  esc,
  getHostColorOrderMode,
  getHostColorSchemeKey,
  getMockVmName,
  getHostUiThemeMode,
  hostRuntime,
  hostState,
  isMacPoolDirty,
  resolveHostWindowTheme,
  resolveInitialUnifiedVmPath,
  toSelectionSet
} from './state.js';
import { HOST_STORAGE_PRESETS, STORAGE_SPEED_IDLE_MODES, STORAGE_SPEED_MODES, STORAGE_STYLE_CANDIDATES } from './storage.js';
import { normalizeMockGpuCount } from './memory-gpu.js';
import { SWITCH_SCENARIO_CANDIDATES, applySwitchScenarioPreset } from './switch-helpers.js';
import {
  NET_STRESS_PRESETS,
  clampNetStressCount,
  resetHostTopoLayoutOrder,
  resolveNetStressPresetKey,
  syncHostMockNetworkStress
} from './network-topology.js';
import { syncHostTopoViewport } from './network-overview.js';
import { getHostTabs, renderBodyByActiveTab } from './tabs.js';

let lastReportedTopoFullscreen = false;

export function syncHostCpuGridColumns(page) {
  if (!page || typeof page.querySelectorAll !== 'function') return;
  const grids = page.querySelectorAll('.host-cpu-subgrid');
  if (!grids || !grids.length) return;
  const fallbackStage =
    page.querySelector?.('.host-share-stage.is-cpu-stage') ||
    page.querySelector?.('.host-led-stage') ||
    page.querySelector?.('.host-share-stage');
  grids.forEach((grid) => {
    const stage = grid.closest?.('.host-share-stage, .host-led-stage') || fallbackStage;
    const section = grid.closest?.('.host-cpu-section');
    const width = Number(stage?.clientWidth || section?.clientWidth || grid.clientWidth || 0);
    if (!(width > 0)) return;
    const cols = width < 500 ? 'is-cols-2' : width < 660 ? 'is-cols-3' : 'is-cols-4';
    grid.classList?.remove('is-cols-2', 'is-cols-3', 'is-cols-4');
    grid.classList?.add(cols);
  });
}

export function isHostNetworkTopologyActive() {
  return hostState.activeTab === 'overview' && hostState.overviewResource === 'net';
}

const HOST_MOCK_PRESETS = {
  'desktop-std': { threads: '12', gpuCount: '1', numaCount: '1', vmCount: '2' },
  'workstation-dual': { threads: '24', gpuCount: '2', numaCount: '2', vmCount: '4' },
  'quad-multi-vm': { threads: '32', gpuCount: '4', numaCount: '2', vmCount: '6' },
  'dense-6gpu': { threads: '64', gpuCount: '6', numaCount: '4', vmCount: '8' },
  'cluster-8gpu': { threads: '128', gpuCount: '8', numaCount: '4', vmCount: '12' },
  'heavy-20vm': { threads: '96', gpuCount: '4', numaCount: '2', vmCount: '20' }
};

const HOST_CPU_PROFILES = {
  '1p-1n-12t': { sockets: '1', numaCount: '1', threads: '12' },
  '1p-2n-32t': { sockets: '1', numaCount: '2', threads: '32' },
  '2p-2n-32t': { sockets: '2', numaCount: '2', threads: '32' },
  '2p-4n-64t': { sockets: '2', numaCount: '4', threads: '64' },
  '2p-8n-128t': { sockets: '2', numaCount: '8', threads: '128' }
};

const CPU_LAYOUT_CANDIDATES = ['bars'];

const CPU_MOCK_THREAD_OPTIONS = [4, 8, 12, 16, 24, 32, 64, 128];

const CPU_MOCK_NUMA_OPTIONS = [1, 2, 4, 8];

export function getHostOverviewCandidate() {
  const curThreads = String(hostState.mockThreads || '12');
  const curGpuCount = String(normalizeMockGpuCount(hostState.mockGpuCount, 4));
  const curSocketCount = String(hostState.mockSocketCount || '1');
  const curNumaCount = String(hostState.mockNumaCount || '1');
  const curVmCount = String(hostState.mockVmCount || '2');
  const curCpuLayout = CPU_LAYOUT_CANDIDATES.includes(hostState.cpuLayoutMode) ? hostState.cpuLayoutMode : 'bars';
  const cpuProfile = Object.entries(HOST_CPU_PROFILES).find(
    ([, p]) => p.sockets === curSocketCount && p.numaCount === curNumaCount && p.threads === curThreads
  )?.[0] || 'custom';
  const mockPreset = Object.entries(HOST_MOCK_PRESETS).find(
    ([, p]) => p.threads === curThreads && p.gpuCount === curGpuCount && p.numaCount === curNumaCount && p.vmCount === curVmCount
  )?.[0] || 'custom';
  return {
    cardStyle: hostState.cardStyle,
    cardContent: hostState.cardContent,
    cpuDetailStyle: hostState.cpuDetailStyle,
    cpuLayoutMode: curCpuLayout,
    cpuProfile,
    highlightStyle: hostState.highlightStyle || 'elevated-card',
    legendPlacement: hostState.legendPlacement || 'right',
    topoLayout: 'host-center',
    netStressPreset: resolveNetStressPresetKey(),
    mockNetDirectCount: String(clampNetStressCount(hostState.mockNetDirectCount, 0, 10, 3)),
    mockNetBridgeCount: String(clampNetStressCount(hostState.mockNetBridgeCount, 0, 4, 1)),
    mockNetNatCount: String(clampNetStressCount(hostState.mockNetNatCount, 0, 4, 1)),
    mockNetIsoCount: String(clampNetStressCount(hostState.mockNetIsoCount, 0, 4, 1)),
    mockNetVmCount: String(clampNetStressCount(hostState.mockNetVmCount, 0, 12, 3)),
    topoCardStyle: hostState.topoCardStyle || 'fluent-unified',
    topoEdgeMode: TOPOLOGY_EDGE_MODES.includes(hostState.topoEdgeMode) ? hostState.topoEdgeMode : 'consumer-color',
    topoChrome: TOPOLOGY_CHROME_MODES.includes(hostState.topoChrome) ? hostState.topoChrome : 'subtle-frame',
    mockThreads: curThreads,
    mockGpuCount: curGpuCount,
    mockSocketCount: curSocketCount,
    mockNumaCount: curNumaCount,
    mockVmCount: curVmCount,
    mockPreset,
    mockStoragePreset: HOST_STORAGE_PRESETS[hostState.mockStoragePreset] ? hostState.mockStoragePreset : 'default',
    storageStyle: STORAGE_STYLE_CANDIDATES.includes(hostState.storageStyle) ? hostState.storageStyle : 'capacity-hero',
    storageSpeed: STORAGE_SPEED_MODES.includes(hostState.storageSpeed) ? hostState.storageSpeed : 'off',
    storageSpeedIdle: STORAGE_SPEED_IDLE_MODES.includes(hostState.storageSpeedIdle) ? hostState.storageSpeedIdle : 'hide-idle',
    colorScheme: getHostColorSchemeKey(),
    colorOrder: getHostColorOrderMode(),
    overviewResource: hostState.overviewResource || 'env',
    switchScenario: SWITCH_SCENARIO_CANDIDATES.includes(hostState.switchScenario) ? hostState.switchScenario : 'standard',
    uiTheme: getHostUiThemeMode()
  };
}

export function setHostOverviewCandidate(payloadOrPlacement) {
  if (typeof payloadOrPlacement === 'string') {
    if (CARD_STYLE_CANDIDATES.includes(payloadOrPlacement)) {
      hostState.cardStyle = payloadOrPlacement;
    } else if (TOPOLOGY_CARD_STYLES.includes(payloadOrPlacement)) {
      hostState.topoCardStyle = payloadOrPlacement;
      hostState.topoAutoFit = true;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    } else if (CPU_DETAIL_STYLES.includes(payloadOrPlacement)) {
      hostState.cpuDetailStyle = payloadOrPlacement;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'cpu';
    } else if (CPU_LAYOUT_CANDIDATES.includes(payloadOrPlacement)) {
      hostState.cpuLayoutMode = payloadOrPlacement;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'cpu';
    }
  } else if (payloadOrPlacement && typeof payloadOrPlacement === 'object') {
    if (TOPOLOGY_CARD_STYLES.includes(payloadOrPlacement.topoCardStyle)) {
      hostState.topoCardStyle = payloadOrPlacement.topoCardStyle;
      hostState.topoAutoFit = true;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    }
    if (TOPOLOGY_EDGE_MODES.includes(payloadOrPlacement.topoEdgeMode)) {
      hostState.topoEdgeMode = payloadOrPlacement.topoEdgeMode;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    }
    if (TOPOLOGY_CHROME_MODES.includes(payloadOrPlacement.topoChrome)) {
      hostState.topoChrome = payloadOrPlacement.topoChrome;
      hostState.topoAutoFit = true;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    }
    if (TOPOLOGY_LAYOUT_MODES.includes(payloadOrPlacement.topoLayout)) {
      hostState.topoLayout = payloadOrPlacement.topoLayout;
      hostState.topoAutoFit = true;
      hostState.selectedTopoNode = null;
      hostState.hoveredTopoNode = null;
      hostState.suppressedHoverTopoNode = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    }
    if (typeof payloadOrPlacement.topoViewportRightInset === 'number' && Number.isFinite(payloadOrPlacement.topoViewportRightInset)) {
      hostState.topoRightInset = Math.max(0, Math.round(payloadOrPlacement.topoViewportRightInset));
      if (Object.keys(payloadOrPlacement).length === 1) {
        const page = typeof document !== 'undefined' ? document.getElementById('pageHost') : null;
        if (page && isHostNetworkTopologyActive()) {
          hostState.topoAutoFit = true;
          syncHostTopoViewport(page, true);
        }
        return;
      }
    }
    let netStressChanged = false;
    if (payloadOrPlacement.netStressPreset && NET_STRESS_PRESETS[payloadOrPlacement.netStressPreset]) {
      const p = NET_STRESS_PRESETS[payloadOrPlacement.netStressPreset];
      hostState.mockNetDirectCount = String(p.direct);
      hostState.mockNetBridgeCount = String(p.bridge);
      hostState.mockNetNatCount = String(p.nat);
      hostState.mockNetIsoCount = String(p.iso);
      hostState.mockNetVmCount = String(p.vm);
      netStressChanged = true;
    }
    if (payloadOrPlacement.mockNetDirectCount !== undefined) {
      hostState.mockNetDirectCount = String(clampNetStressCount(payloadOrPlacement.mockNetDirectCount, 0, 10, 3));
      netStressChanged = true;
    }
    if (payloadOrPlacement.mockNetBridgeCount !== undefined) {
      hostState.mockNetBridgeCount = String(clampNetStressCount(payloadOrPlacement.mockNetBridgeCount, 0, 4, 1));
      netStressChanged = true;
    }
    if (payloadOrPlacement.mockNetNatCount !== undefined) {
      hostState.mockNetNatCount = String(clampNetStressCount(payloadOrPlacement.mockNetNatCount, 0, 4, 1));
      netStressChanged = true;
    }
    if (payloadOrPlacement.mockNetIsoCount !== undefined) {
      hostState.mockNetIsoCount = String(clampNetStressCount(payloadOrPlacement.mockNetIsoCount, 0, 4, 1));
      netStressChanged = true;
    }
    if (payloadOrPlacement.mockNetVmCount !== undefined) {
      hostState.mockNetVmCount = String(clampNetStressCount(payloadOrPlacement.mockNetVmCount, 0, 12, 3));
      netStressChanged = true;
    }
    if (netStressChanged) {
      resetHostTopoLayoutOrder();
      syncHostMockNetworkStress();
      hostState.selectedTopoNode = null;
      hostState.hoveredTopoNode = null;
      hostState.suppressedHoverTopoNode = null;
      hostState.topoAutoFit = true;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'net';
    }
    if (CARD_STYLE_CANDIDATES.includes(payloadOrPlacement.cardStyle)) {
      hostState.cardStyle = payloadOrPlacement.cardStyle;
    }
    if (CARD_CONTENT_CANDIDATES.includes(payloadOrPlacement.cardContent)) {
      hostState.cardContent = payloadOrPlacement.cardContent;
    }
    if (CPU_DETAIL_STYLES.includes(payloadOrPlacement.cpuDetailStyle)) {
      hostState.cpuDetailStyle = payloadOrPlacement.cpuDetailStyle;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'cpu';
    }
    if (CPU_LAYOUT_CANDIDATES.includes(payloadOrPlacement.cpuLayoutMode)) {
      hostState.cpuLayoutMode = 'bars';
      hostState.selectedLedLp = null;
      hostState.hoveredLedLp = null;
      hostState.activeTab = 'overview';
      if (hostState.overviewResource !== 'cpu' && hostState.overviewResource !== 'mem') {
        hostState.overviewResource = 'cpu';
      }
    }
    if (payloadOrPlacement.cpuProfile && HOST_CPU_PROFILES[payloadOrPlacement.cpuProfile]) {
      const prof = HOST_CPU_PROFILES[payloadOrPlacement.cpuProfile];
      hostState.mockSocketCount = prof.sockets;
      hostState.mockNumaCount = prof.numaCount;
      hostState.mockThreads = prof.threads;
      hostState.selectedLedLp = null;
      hostState.hoveredLedLp = null;
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      hostState.hoveredMemSeg = null;
      hostState.activeTab = 'overview';
      if (hostState.overviewResource !== 'cpu' && hostState.overviewResource !== 'mem') {
        hostState.overviewResource = 'cpu';
      }
    }
    if (payloadOrPlacement.legendPlacement === 'right' || payloadOrPlacement.legendPlacement === 'bottom') {
      hostState.legendPlacement = payloadOrPlacement.legendPlacement;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'cpu';
    }
    if (HIGHLIGHT_STYLES.includes(payloadOrPlacement.highlightStyle)) {
      hostState.highlightStyle = payloadOrPlacement.highlightStyle;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'cpu';
      if ((!hostState.selectedLedVms || hostState.selectedLedVms.length === 0) && !hostState.hoveredLedVm) {
        hostState.selectedLedVms = [getMockVmName(0)];
      }
    }
    if (payloadOrPlacement.mockPreset && HOST_MOCK_PRESETS[payloadOrPlacement.mockPreset]) {
      const p = HOST_MOCK_PRESETS[payloadOrPlacement.mockPreset];
      hostState.mockThreads = p.threads;
      hostState.mockGpuCount = p.gpuCount;
      hostState.mockNumaCount = p.numaCount;
      hostState.mockSocketCount = Number(p.numaCount) >= 2 ? '2' : '1';
      hostState.mockVmCount = p.vmCount;
      hostState.selectedLedLp = null;
      hostState.selectedLedVms = [];
      hostState.hoveredLedVm = null;
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.selectedGpuEngine = null;
      hostState.hoveredGpuEngine = null;
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      hostState.hoveredMemSeg = null;
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      hostState.activeTab = 'overview';
      if (!['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
        hostState.overviewResource = 'gpu';
      }
    }
    if (payloadOrPlacement.mockGpuCount !== undefined && payloadOrPlacement.mockGpuCount !== null && payloadOrPlacement.mockGpuCount !== '') {
      hostState.mockGpuCount = String(normalizeMockGpuCount(payloadOrPlacement.mockGpuCount, 4));
      hostState.gpuEngineSlots = [];
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.selectedGpuEngine = null;
      hostState.hoveredGpuEngine = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'gpu';
    }
    if (payloadOrPlacement.mockSocketCount) {
      const sockets = Math.max(1, Math.min(2, Number(payloadOrPlacement.mockSocketCount) || 1));
      hostState.mockSocketCount = String(sockets);
      const curNuma = Math.max(sockets, Number(hostState.mockNumaCount) || 1);
      const nextNuma = CPU_MOCK_NUMA_OPTIONS.find((n) => n >= curNuma) || 8;
      hostState.mockNumaCount = String(nextNuma);
      if ((Number(hostState.mockThreads) || 0) < nextNuma) {
        hostState.mockThreads = String(CPU_MOCK_THREAD_OPTIONS.find((t) => t >= nextNuma) || 128);
      }
      hostState.selectedLedLp = null;
      hostState.hoveredLedLp = null;
      hostState.activeTab = 'overview';
      if (hostState.overviewResource !== 'cpu' && hostState.overviewResource !== 'mem') {
        hostState.overviewResource = 'cpu';
      }
    }
    if (payloadOrPlacement.mockNumaCount) {
      const nextNuma = Math.max(1, Math.min(8, Number(payloadOrPlacement.mockNumaCount) || 1));
      hostState.mockNumaCount = String(nextNuma);
      if ((Number(hostState.mockSocketCount) || 1) > nextNuma) {
        hostState.mockSocketCount = String(nextNuma >= 2 ? 2 : 1);
      }
      if ((Number(hostState.mockThreads) || 0) < nextNuma) {
        hostState.mockThreads = String(CPU_MOCK_THREAD_OPTIONS.find((t) => t >= nextNuma) || 128);
      }
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      hostState.hoveredMemSeg = null;
      hostState.selectedLedLp = null;
      hostState.hoveredLedLp = null;
      hostState.activeTab = 'overview';
      if (hostState.overviewResource !== 'cpu' && hostState.overviewResource !== 'mem') {
        hostState.overviewResource = 'cpu';
      }
    }
    if (payloadOrPlacement.mockThreads) {
      const nextThreads = Math.max(1, Number(payloadOrPlacement.mockThreads) || 12);
      hostState.mockThreads = String(nextThreads);
      const curNuma = Math.max(1, Math.min(8, Number(hostState.mockNumaCount) || 1));
      if (curNuma > nextThreads) {
        const clampedNuma = [...CPU_MOCK_NUMA_OPTIONS].reverse().find((n) => n <= nextThreads) || 1;
        hostState.mockNumaCount = String(clampedNuma);
        if ((Number(hostState.mockSocketCount) || 1) > clampedNuma) {
          hostState.mockSocketCount = String(clampedNuma >= 2 ? 2 : 1);
        }
      }
      hostState.selectedLedLp = null;
      hostState.hoveredLedLp = null;
      hostState.activeTab = 'overview';
      if (hostState.overviewResource !== 'cpu' && hostState.overviewResource !== 'mem') {
        hostState.overviewResource = 'cpu';
      }
    }
    if (payloadOrPlacement.mockStoragePreset && HOST_STORAGE_PRESETS[payloadOrPlacement.mockStoragePreset]) {
      const spKey = payloadOrPlacement.mockStoragePreset;
      const sp = HOST_STORAGE_PRESETS[spKey];
      hostState.mockStoragePreset = spKey;
      if (payloadOrPlacement.mockVmCount === undefined) {
        hostState.mockVmCount = String(sp.defaultVmCount ?? '2');
      }
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      hostState.hoveredStorageSeg = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'storage';
    }
    if (STORAGE_STYLE_CANDIDATES.includes(payloadOrPlacement.storageStyle)) {
      hostState.storageStyle = payloadOrPlacement.storageStyle;
      hostState.hoveredStorageSeg = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'storage';
    }
    if (STORAGE_SPEED_MODES.includes(payloadOrPlacement.storageSpeed)) {
      hostState.storageSpeed = payloadOrPlacement.storageSpeed;
      hostState.storageStyle = 'capacity-hero';
      hostState.hoveredStorageSeg = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'storage';
    }
    if (STORAGE_SPEED_IDLE_MODES.includes(payloadOrPlacement.storageSpeedIdle)) {
      hostState.storageSpeedIdle = payloadOrPlacement.storageSpeedIdle;
      hostState.hoveredStorageSeg = null;
      hostState.activeTab = 'overview';
      hostState.overviewResource = 'storage';
    }
    if (payloadOrPlacement.colorScheme && HOST_COLOR_SCHEMES[payloadOrPlacement.colorScheme]) {
      hostState.colorScheme = payloadOrPlacement.colorScheme;
      hostState.activeTab = 'overview';
      if (!['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
        hostState.overviewResource = 'storage';
      }
    }
    if (payloadOrPlacement.colorOrder && HOST_COLOR_ORDER_MODES.includes(payloadOrPlacement.colorOrder)) {
      hostState.colorOrder = payloadOrPlacement.colorOrder;
      hostState.activeTab = 'overview';
      if (!['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
        hostState.overviewResource = 'storage';
      }
    }
    if (['env', 'cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(payloadOrPlacement.overviewResource)) {
      hostState.activeTab = 'overview';
      hostState.overviewResource = payloadOrPlacement.overviewResource;
      hostState.selectedGpuKeys = [];
      hostState.selectedGpuEngine = null;
      if (hostState.overviewResource !== 'net') hostState.topoFullscreen = false;
      else hostState.topoAutoFit = true;
    }
    if (SWITCH_SCENARIO_CANDIDATES.includes(payloadOrPlacement.switchScenario)) {
      applySwitchScenarioPreset(payloadOrPlacement.switchScenario);
      hostState.activeTab = 'switches';
      hostState.topoFullscreen = false;
    }
    if (payloadOrPlacement.uiTheme === 'dark' || payloadOrPlacement.uiTheme === 'light') {
      hostState.activeTab = 'overview';
      if (!['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
        hostState.overviewResource = 'storage';
      }
    }
    if (payloadOrPlacement.mockVmCount !== undefined && payloadOrPlacement.mockVmCount !== null && payloadOrPlacement.mockVmCount !== '') {
      const nextVmStr = String(Math.max(0, Number(payloadOrPlacement.mockVmCount) || 0));
      hostState.mockVmCount = nextVmStr;
      if (hostState.mockStoragePreset === 'host-only' && Number(nextVmStr) > 0 && !payloadOrPlacement.mockStoragePreset) {
        hostState.mockStoragePreset = 'default';
      }
      hostState.selectedLedVms = [];
      hostState.hoveredLedVm = null;
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      hostState.activeTab = 'overview';
      if (!['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
        hostState.overviewResource = 'storage';
      }
    }
  } else {
    return;
  }

  renderHostPage();
}

let hostNoticeTimer = null;

function buildHostNoticeHtml() {
  clearTimeout(hostNoticeTimer);
  hostNoticeTimer = null;
  if (!hostState.notice) return '';
  const sev = hostState.notice.severity || 'info';
  const formatted = formatNoticePayload(hostState.notice);
  const iconMap = { warning: '&#xF13C;', info: '&#xE946;', error: '&#xE711;', success: '&#xE73E;' };
  return `
    <div class="winui-floating-banner is-${sev}" role="status" id="hostNoticeBanner">
      <span class="winui-floating-banner-badge"><span class="fi">${iconMap[sev] || '&#xE946;'}</span></span>
      <span class="winui-floating-banner-text">${esc(formatted.summary)}</span>
      <div class="winui-floating-banner-actions">
        <button type="button" class="winui-btn winui-floating-banner-details" id="hostNoticeDetailsBtn" hidden>${t('查看详情')}</button>
        <button type="button" class="winui-floating-banner-close" id="hostNoticeCloseBtn" title="${t('关闭')}">
          <span class="fi" style="font-size:11px;">&#xE711;</span>
        </button>
      </div>
    </div>
  `;
}

export function renderHostAndNetworkPages() {
  const pageHost = typeof document !== 'undefined' ? document.getElementById('pageHost') : null;
  if (pageHost && !pageHost.hidden) renderHostPage();
}

export function renderHostPage({ enteringHost = false } = {}) {
  const page = document.getElementById('pageHost');
  if (!page) return;

  const scrollSelectors = ['.tc-left-rail', '.tc-right-card', '.tc-canvas-body', '.vm-overview-scroll', '.settings-host-scroll', '.host-flat-scroll', '.host-sw-list-scroll', '.host-sw-detail-scroll', '.host-topo-drawer-body', '.host-led-legend', '.host-led-vm-scroll', '.host-led-tile-grid', '.host-share-stage', '.host-gpu-stage'];
  const focusedNode = document.activeElement?.getAttribute?.('data-topo-node');
  const savedScrolls = scrollSelectors.map((sel) => {
    const el = page.querySelector?.(sel);
    return el ? { sel, top: el.scrollTop, left: el.scrollLeft } : null;
  });

  if (enteringHost || hostState.activeTab !== 'overview' || hostState.overviewResource !== 'gpu' || hostState.isLive) {
    hostState.gpuEngineSlots = [];
  }
  const isTopoActive = hostState.activeTab === 'overview' && hostState.overviewResource === 'net';
  const isTopoFullscreen = Boolean(hostState.topoFullscreen) && isTopoActive;
  if (!isTopoActive) {
    hostState.topoFullscreen = false;
  }
  const winEl = typeof document !== 'undefined' ? document.getElementById('winuiWindow') : null;
  if (winEl && typeof winEl.classList?.toggle === 'function') {
    winEl.classList.toggle('is-host-topo-fullscreen', isTopoFullscreen);
    if (isTopoFullscreen || lastReportedTopoFullscreen) {
      winEl.classList.toggle('is-shell-immersive', isTopoFullscreen);
    }
  }
  if (isTopoFullscreen !== lastReportedTopoFullscreen) {
    lastReportedTopoFullscreen = isTopoFullscreen;
    hostRuntime.onHostFullscreenChangeCallback?.(isTopoFullscreen);
  }


  const tabs = getHostTabs();
  if (!tabs.some((t) => t.key === hostState.activeTab)) {
    hostState.activeTab = tabs[0].key;
  }

  const tabsHtml = tabs
    .map(
      (t) => `
      <button type="button" class="vm-tab-btn ${hostState.activeTab === t.key ? 'selected' : ''}" data-host-tab="${t.key}">
        <span class="fi" style="font-size:15px;">${t.icon}</span>
        <span>${esc(t.label)}</span>
      </button>
    `
    )
    .join('');

  page.innerHTML = `
    <div class="vm-pagetabs host-pagetabs">${tabsHtml}</div>
    ${renderBodyByActiveTab()}
    ${buildHostNoticeHtml()}
  `;

  const notice = hostState.notice;
  const banner = document.getElementById('hostNoticeBanner');
  if (banner && notice) {
    notice._expiresAt ??= Date.now() + noticeDurationMs(notice.severity || 'info');
    hostNoticeTimer = scheduleNoticeDismiss(banner, notice.severity || 'info', formatNoticePayload(notice).hasDetails, () => {
      if (hostState.notice !== notice) return;
      hostState.notice = null;
      banner.hidden = true;
    }, notice._expiresAt);
  }

  if (focusedNode) (/** @type {HTMLElement} */ (page.querySelector(`[data-topo-node="${CSS.escape(focusedNode)}"]`)))?.focus({ preventScroll: true });
  savedScrolls.forEach((entry) => {
    if (!entry) return;
    const el = page.querySelector?.(entry.sel);
    if (el) {
      el.scrollTop = entry.top;
      el.scrollLeft = entry.left;
    }
  });

  if (hostRuntime.onHostRenderCallback) {
    requestAnimationFrame(() => hostRuntime.onHostRenderCallback());
  }
  syncHostLedTooltip(page);
  if (hostState.activeTab === 'overview' && hostState.overviewResource === 'cpu') {
    syncHostCpuGridColumns(page);
    if (typeof requestAnimationFrame === 'function') {
      requestAnimationFrame(() => syncHostCpuGridColumns(page));
    }
  }
  if (isTopoActive) {
    syncHostTopoViewport(page);
    if (typeof requestAnimationFrame === 'function') {
      requestAnimationFrame(() => syncHostTopoViewport(page));
    }
  }
}

function getHostLedTooltipEl() {
  if (typeof document === 'undefined' || typeof document.createElement !== 'function' || !document.body) return null;
  let tip = document.getElementById('hostLedTooltip');
  if (!tip) {
    tip = document.createElement('div');
    tip.id = 'hostLedTooltip';
    tip.className = 'host-led-tooltip';
    tip.hidden = true;
    document.body.appendChild(tip);
  }
  tip.setAttribute('data-theme', resolveHostWindowTheme());
  return tip;
}

function renderLedTooltipRowsHtml(slices, activeKeys = null, labelProp = 'name', emptyText = t('空闲')) {
  if (!slices.length) return `<div class="host-led-tip-empty">${esc(emptyText)}</div>`;
  const activeSet = toSelectionSet(activeKeys);
  return slices
    .map((s) => {
      const rowKey = s.key ?? s.vm ?? null;
      const isActive = Boolean(activeSet && rowKey && activeSet.has(rowKey));
      const name = s[labelProp] ?? s.label ?? s.name ?? '';
      const dotHtml = s.color ? `<span class="host-led-tip-dot" style="background:${s.color};"></span>` : '';
      const valText = s.value !== undefined ? String(s.value) : `${s.pct}%`;
      const rowCls = [
        'host-led-tip-row',
        isActive ? 'is-active' : '',
        s.divider ? 'is-divided' : ''
      ].filter(Boolean).join(' ');
      const valCls = [
        'host-led-tip-pct',
        s.warn === 'crit' ? 'is-crit' : (s.warn === 'warn' || s.warn === true ? 'is-warn' : '')
      ].filter(Boolean).join(' ');
      return `
        <div class="${rowCls}">
          <span class="host-led-tip-left">
            ${dotHtml}
            <span class="host-led-tip-name">${esc(name)}</span>
          </span>
          <span class="${valCls}">${esc(valText)}</span>
        </div>
      `;
    })
    .join('');
}

export function syncHostLedTooltip(page) {
  const tip = getHostLedTooltipEl();
  if (!tip) return;
  if (hostState.activeTab !== 'overview' || !['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
    tip.hidden = true;
    tip.classList.remove('is-pinned');
    return;
  }

  if (hostState.overviewResource === 'gpu' || hostState.overviewResource === 'npu') {
    const activeEng = hostState.hoveredGpuEngine;
    if (!activeEng || page.querySelector('.gpu-engine-flyout')) {
      tip.hidden = true;
      tip.classList.remove('is-pinned');
      return;
    }
    const escEng = typeof CSS !== 'undefined' && typeof CSS.escape === 'function' ? CSS.escape(activeEng) : String(activeEng).replace(/["\\]/g, '\\$&');
    const engCard = page?.querySelector?.(`[data-gpu-eng-card="${escEng}"]`);
    const rawGpuTip = engCard?.getAttribute?.('data-gpu-tip');
    if (!engCard || !rawGpuTip) {
      tip.hidden = true;
      tip.classList.remove('is-pinned');
      return;
    }
    const rect = engCard.getBoundingClientRect?.();
    const stageRect = page?.querySelector?.('.host-gpu-stage')?.getBoundingClientRect?.();
    if (rect && stageRect && (rect.bottom < stageRect.top || rect.top > stageRect.bottom)) {
      tip.hidden = true;
      tip.classList.remove('is-pinned');
      return;
    }
    if (typeof getComputedStyle === 'function') {
      const accent = getComputedStyle(engCard).getPropertyValue('--VmAccentBrush').trim();
      if (accent) tip.style.setProperty('--VmAccentBrush', accent);
    }
    tip.classList.remove('is-pinned');
    const activeGpuConsumers = buildActiveFocusSet(hostState.selectedGpuKeys, hostState.hoveredGpuKey);
    try {
      const parsed = JSON.parse(rawGpuTip);
      const slices = Array.isArray(parsed.slices) ? parsed.slices : [];
      const rowsHtml = renderLedTooltipRowsHtml(slices, activeGpuConsumers, 'name');
      const tipRight = parsed.sub || (parsed.isMultiGpu ? `GPU ${parsed.gpuIdx}` : '');
      const tipHeadCls = tipRight ? 'host-led-tip-head is-split' : 'host-led-tip-head';
      const tipRightHtml = tipRight ? `<span class="host-led-tip-core">${esc(tipRight)}</span>` : '';
      tip.innerHTML = `<div class="${tipHeadCls}${slices.length === 0 ? ' is-empty' : ''}"><span>${esc(parsed.label)}</span>${tipRightHtml}</div>${rowsHtml}`;
    } catch {
      tip.textContent = rawGpuTip;
    }
    tip.hidden = false;
    if (rect) {
      const tipRect = tip.getBoundingClientRect();
      const left = Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
      const top = rect.top - tipRect.height - 6 >= 8 ? rect.top - tipRect.height - 6 : rect.bottom + 6;
      tip.style.left = `${Math.round(left)}px`;
      tip.style.top = `${Math.round(top)}px`;
    }
    return;
  }

  const showSegPoolTooltip = (segVal, attrName, tipAttrName, activeSelectedList, hoveredKey) => {
    const escSeg = typeof CSS !== 'undefined' && typeof CSS.escape === 'function' ? CSS.escape(segVal) : String(segVal).replace(/["\\]/g, '\\$&');
    const anchorEl = page?.querySelector?.(`[${attrName}="${escSeg}"]`);
    const rawTip = anchorEl?.getAttribute?.(tipAttrName);
    if (!anchorEl || !rawTip) return false;
    if (typeof getComputedStyle === 'function') {
      const accent = getComputedStyle(anchorEl).getPropertyValue('--VmAccentBrush').trim();
      if (accent) tip.style.setProperty('--VmAccentBrush', accent);
    }
    let posEl = anchorEl;
    const explicitKey = anchorEl.getAttribute?.('data-storage-key') || anchorEl.getAttribute?.('data-mem-key');
    const segConsumer = explicitKey || (segVal && !segVal.startsWith('dimm:') ? segVal.slice(segVal.indexOf(':') + 1) : null);
    const activeConsumers = buildActiveFocusSet(activeSelectedList, segConsumer || hoveredKey);
    try {
      const parsed = JSON.parse(rawTip);
      const slices = Array.isArray(parsed.slices) ? parsed.slices : [];
      if (parsed.kind === 'pool') {
        posEl = anchorEl.closest?.('.host-share-bar') || anchorEl;
      }
      const rowsHtml = renderLedTooltipRowsHtml(
        slices,
        parsed.kind === 'pool' ? activeConsumers : null,
        'name',
        parsed.emptyText || t('空闲')
      );
      const subWarnCls = parsed.subWarn === 'crit' ? ' is-crit' : (parsed.subWarn === 'warn' ? ' is-warn' : '');
      const headHtml = parsed.sub
        ? `<div class="host-led-tip-head is-split${slices.length === 0 ? ' is-empty' : ''}"><span>${esc(parsed.title)}</span><span class="host-led-tip-core${subWarnCls}">${esc(parsed.sub)}</span></div>`
        : `<div class="host-led-tip-head${slices.length === 0 ? ' is-empty' : ''}">${esc(parsed.title)}</div>`;
      tip.innerHTML = `${headHtml}${rowsHtml}`;
    } catch {
      tip.textContent = rawTip;
    }
    tip.hidden = false;
    const rect = posEl.getBoundingClientRect?.();
    if (rect) {
      const tipRect = tip.getBoundingClientRect();
      const left = Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
      const top = rect.top - tipRect.height - 6 >= 8 ? rect.top - tipRect.height - 6 : rect.bottom + 6;
      tip.style.left = `${Math.round(left)}px`;
      tip.style.top = `${Math.round(top)}px`;
    }
    return true;
  };

  if (hostState.hoveredMemSeg !== null && hostState.overviewResource === 'mem') {
    if (showSegPoolTooltip(hostState.hoveredMemSeg, 'data-mem-seg', 'data-mem-tip', hostState.selectedMemKeys, hostState.hoveredMemKey)) {
      return;
    }
  }

  if (hostState.hoveredStorageSeg !== null && hostState.overviewResource === 'storage') {
    if (showSegPoolTooltip(hostState.hoveredStorageSeg, 'data-storage-seg', 'data-storage-tip', hostState.selectedStorageKeys, hostState.hoveredStorageKey)) {
      return;
    }
  }

  if (hostState.overviewResource === 'cpu' && hostState.hoveredLedLegend) {
    const infoEl = page?.querySelector?.('[data-guest-limit-info][data-guest-limit-tip]');
    const limitText = infoEl?.getAttribute?.('data-guest-limit-tip') || '';
    if (infoEl && limitText) {
      tip.classList.remove('is-pinned');
      tip.innerHTML = `<div class="host-led-tip-note is-single">${esc(limitText)}</div>`;
      tip.hidden = false;
      const rect = infoEl.getBoundingClientRect?.();
      if (rect) {
        const tipRect = tip.getBoundingClientRect();
        const leftRoom = rect.left - tipRect.width - 10;
        const left = leftRoom >= 8
          ? leftRoom
          : Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
        const top = Math.max(8, Math.min(window.innerHeight - tipRect.height - 8, rect.top + rect.height / 2 - tipRect.height / 2));
        tip.style.left = `${Math.round(left)}px`;
        tip.style.top = `${Math.round(top)}px`;
      }
      return;
    }
  }

  const activeLp = hostState.hoveredLedLp !== null
    ? hostState.hoveredLedLp
    : (hostState.selectedLedLp !== null ? String(hostState.selectedLedLp) : null);
  if (activeLp === null) {
    tip.hidden = true;
    tip.classList.remove('is-pinned');
    return;
  }
  const tile = page?.querySelector?.(`[data-led-lp="${activeLp}"]`);
  const rawTip = tile?.getAttribute?.('data-led-tip');
  if (!tile || !rawTip) {
    tip.hidden = true;
    tip.classList.remove('is-pinned');
    return;
  }
  const rect = tile.getBoundingClientRect?.();
  const gridRect = page?.querySelector?.('.host-share-stage, .host-led-tile-grid')?.getBoundingClientRect?.();
  if (rect && gridRect && (rect.bottom < gridRect.top || rect.top > gridRect.bottom)) {
    tip.hidden = true;
    tip.classList.remove('is-pinned');
    return;
  }
  if (typeof getComputedStyle === 'function') {
    const accent = getComputedStyle(tile).getPropertyValue('--VmAccentBrush').trim();
    if (accent) tip.style.setProperty('--VmAccentBrush', accent);
  }
  tip.classList.toggle('is-pinned', hostState.hoveredLedLp === null && hostState.selectedLedLp !== null);
  const activeCpuConsumers = buildActiveFocusSet(hostState.selectedLedVms, hostState.hoveredLedVm);
  try {
    const parsed = JSON.parse(rawTip);
    const slices = Array.isArray(parsed.slices) ? parsed.slices : [];
    const rowsHtml = renderLedTooltipRowsHtml(slices, activeCpuConsumers, 'label');
    const leftMeta = parsed.coreTypeLabel
      ? `<span class="host-led-tip-left"><span>${tf('线程 {0}', parsed.lp)}</span><span class="host-led-tip-core">${esc(parsed.coreTypeLabel)}</span></span>`
      : `<span>${tf('线程 {0}', parsed.lp)}</span>`;
    const rightMeta = Number.isFinite(parsed.totalPct)
      ? `<span class="host-led-tip-total">${parsed.totalPct}%</span>`
      : '';
    tip.innerHTML = `<div class="host-led-tip-head is-split${slices.length === 0 ? ' is-empty' : ''}">${leftMeta}${rightMeta}</div>${rowsHtml}`;
  } catch {
    tip.textContent = rawTip;
  }
  tip.hidden = false;
  if (rect) {
    const tipRect = tip.getBoundingClientRect();
    const left = Math.max(8, Math.min(window.innerWidth - tipRect.width - 8, rect.left + rect.width / 2 - tipRect.width / 2));
    const top = rect.top - tipRect.height - 6 >= 8 ? rect.top - tipRect.height - 6 : rect.bottom + 6;
    tip.style.left = `${Math.round(left)}px`;
    tip.style.top = `${Math.round(top)}px`;
  }
}

export function showFlyout(anchorBtn) {
  const flyout = document.getElementById('settingInfoFlyout');
  const winEl = document.getElementById('winuiWindow');
  if (!flyout || !winEl) return;
  const desc = anchorBtn.getAttribute('data-info-desc') || '';
  const reason = anchorBtn.getAttribute('data-info-reason') || '';
  const tone = anchorBtn.getAttribute('data-info-tone') || 'action';
  const winRect = winEl.getBoundingClientRect();
  const btnRect = anchorBtn.getBoundingClientRect();
  if (reason) {
    const toneColor = tone === 'hard' ? 'var(--SystemFillColorCriticalBrush, #FF99A4)' : 'var(--SystemFillColorCautionBrush, #FCE100)';
    flyout.innerHTML = `${desc ? `<div>${esc(desc)}</div>` : ''}<div style="margin-top:${desc ? '6px' : '0'};color:${toneColor};">${esc(reason)}</div>`;
  } else {
    flyout.textContent = desc;
  }
  flyout.hidden = false;
  const left = Math.max(12, Math.min(winRect.width - 352, btnRect.left - winRect.left - 8));
  const top = btnRect.bottom - winRect.top + 6;
  flyout.style.left = `${left}px`;
  flyout.style.top = `${top}px`;
}

export function applyKeys(keys) {
  keys.forEach((k) => {
    hostState.saved[k] = hostState.draft[k];
  });
}

function revertKeys(keys) {
  keys.forEach((k) => {
    hostState.draft[k] = hostState.saved[k];
  });
}

export function getHostDefaultVmPath() {
  return hostState?.draft?.defaultVmPath || hostState?.saved?.defaultVmPath || resolveInitialUnifiedVmPath();
}

export function setHostActionHandler(fn) {
  hostRuntime.hostActionHandler = typeof fn === 'function' ? fn : null;
}

export function setHostFsPicker(fn) {
  hostRuntime.hostFsPickerHandler = typeof fn === 'function' ? fn : null;
}

export function getActiveHostTab() {
  return hostState.activeTab;
}

export function getActiveOverviewResource() {
  return hostState.overviewResource;
}

export function isUserInteractingInHostPage() {
  if (hostState.policyBusy) return true;
  if (hostState.activeTab === 'overview' && hostState.overviewResource === 'net' && hostState.topoInspector) {
    return true;
  }
  if (typeof document === 'undefined') return false;
  const page = document.getElementById('pageHost');
  if (!page || page.hidden) return false;
  const active = document.activeElement;
  if (active && typeof page.contains === 'function' && page.contains(active)) {
    const tag = String(active.tagName || '').toUpperCase();
    const editableAttr = typeof active.getAttribute === 'function' ? active.getAttribute('contenteditable') : null;
    if (
      tag === 'INPUT' ||
      tag === 'TEXTAREA' ||
      tag === 'SELECT' ||
      (/** @type {HTMLElement} */ (active)).isContentEditable === true ||
      editableAttr === '' ||
      editableAttr === 'true'
    ) {
      return true;
    }
  }
  if (typeof page.querySelector === 'function') {
    if (page.querySelector('.winui-combo.is-open, .winui-combo-flyout:not([hidden]), [role="listbox"]:not([hidden]), [role="menu"]:not([hidden]), [aria-expanded="true"]')) {
      return true;
    }
  }
  return false;
}

function isHostMacInputFocused() {
  if (typeof document === 'undefined') return false;
  const activeId = document.activeElement?.id;
  return activeId === 'hostMacMinInput' || activeId === 'hostMacMaxInput';
}

export function applyLiveHostSnapshot(snapshot) {
  if (!snapshot) return;
  const keepMacDraft = isMacPoolDirty() || isHostMacInputFocused();
  const prevMacMin = hostState.draft.macMin;
  const prevMacMax = hostState.draft.macMax;
  hostState.isLive = true;
  hostState.networkIssue = snapshot.networkIssue || '';
  if (snapshot.sys) Object.assign(HOST_SYS, snapshot.sys);

  const pol = snapshot.policy && typeof snapshot.policy === 'object' ? snapshot.policy : {};
  if (snapshot.saved || Object.keys(pol).length > 0) {
    if (snapshot.saved) {
      Object.assign(hostState.saved, snapshot.saved);
      const vmPath = resolveVmRoot(snapshot.saved);
      const vhdPath = String(snapshot.saved.defaultVhdPath || '').trim() || vmPath;
      hostState.saved.defaultVmPath = vmPath;
      hostState.saved.defaultVhdPath = vhdPath;
    }
    const nullablePolicyKeys = [
      'numaSpanning',
      'enhancedSession',
      'volumeAutoMount',
      'pciePolicyUnlocked',
      'nativeNvme',
      'openHclFirmware',
      'serverProductTypeSpoof'
    ];
    for (const k of nullablePolicyKeys) {
      if (k in pol) {
        hostState.saved[k] = pol[k] === null ? null : Boolean(pol[k]);
      } else if (snapshot.saved && k in snapshot.saved) {
        hostState.saved[k] = snapshot.saved[k] === null ? null : Boolean(snapshot.saved[k]);
      }
    }
    if (hostState.saved.macMin === '--') hostState.saved.macMin = '';
    if (hostState.saved.macMax === '--') hostState.saved.macMax = '';
    const cfgSched = pol.configuredScheduler ?? snapshot.configuredScheduler ?? snapshot.saved?.configuredScheduler ?? snapshot.saved?.scheduler;
    if (cfgSched != null && cfgSched !== '') {
      hostState.saved.scheduler = String(cfgSched);
    }
    hostState.draft = structuredClone(hostState.saved);
    if (keepMacDraft) {
      hostState.draft.macMin = prevMacMin;
      hostState.draft.macMax = prevMacMax;
    }
  }
  const runSched = pol.runningScheduler ?? snapshot.runningScheduler ?? pol.schedulerType ?? snapshot.saved?.runningScheduler ?? snapshot.saved?.scheduler;
  if (runSched != null && runSched !== '') {
    hostState.runningScheduler = String(runSched);
  }
  if ('nativeNvmeSupported' in pol) {
    hostState.nativeNvmeSupported = pol.nativeNvmeSupported === null ? null : Boolean(pol.nativeNvmeSupported);
  } else if ('nativeNvmeSupported' in snapshot) {
    hostState.nativeNvmeSupported = snapshot.nativeNvmeSupported === null ? null : Boolean(snapshot.nativeNvmeSupported);
  }
  if ('pendingProductSwitch' in pol) hostState.pendingProductSwitch = pol.pendingProductSwitch || null;
  else if ('pendingProductSwitch' in snapshot) hostState.pendingProductSwitch = snapshot.pendingProductSwitch || null;
  if ('canApplyProductSwitch' in pol) hostState.canApplyProductSwitch = pol.canApplyProductSwitch;
  else if ('canApplyProductSwitch' in snapshot) hostState.canApplyProductSwitch = snapshot.canApplyProductSwitch;
  if ('isGenuineServerSystem' in pol) hostState.isGenuineServerSystem = Boolean(pol.isGenuineServerSystem);
  else if ('isGenuineServerSystem' in snapshot) hostState.isGenuineServerSystem = Boolean(snapshot.isGenuineServerSystem);
  if ('serverSwitchApplicable' in pol) hostState.serverSwitchApplicable = pol.serverSwitchApplicable;
  else if ('serverSwitchApplicable' in snapshot) hostState.serverSwitchApplicable = snapshot.serverSwitchApplicable;
  if ('hostEditionId' in pol) hostState.hostEditionId = String(pol.hostEditionId ?? '');
  else if ('hostEditionId' in snapshot) hostState.hostEditionId = String(snapshot.hostEditionId ?? '');
  if ('productSwitchReadError' in pol) hostState.productSwitchReadError = pol.productSwitchReadError ?? null;
  else if ('productSwitchReadError' in snapshot) hostState.productSwitchReadError = snapshot.productSwitchReadError ?? null;

  if (snapshot.sys && 'hyperVDiagnostics' in snapshot.sys) hostState.hyperVDiagnostics = snapshot.sys.hyperVDiagnostics || null;
  else if ('hyperVDiagnostics' in snapshot) hostState.hyperVDiagnostics = snapshot.hyperVDiagnostics || null;
  if (typeof (snapshot.hyperVServiceMessage ?? snapshot.sys?.hyperVServiceMessage) === 'string') {
    hostState.hyperVServiceMessage = snapshot.hyperVServiceMessage ?? snapshot.sys?.hyperVServiceMessage ?? '';
  }
  if (typeof (snapshot.hyperVUnsupportedReason ?? snapshot.sys?.hyperVUnsupportedReason) === 'string') {
    hostState.hyperVUnsupportedReason = snapshot.hyperVUnsupportedReason ?? snapshot.sys?.hyperVUnsupportedReason ?? '';
  }

  if (typeof snapshot.hyperVServiceState === 'string') hostState.hyperVServiceState = snapshot.hyperVServiceState;
  if (typeof snapshot.hyperVEnabled === 'boolean') hostState.hyperVEnabled = snapshot.hyperVEnabled;
  if (typeof snapshot.cpuVirtOk === 'boolean') hostState.cpuVirtOk = snapshot.cpuVirtOk;
  if (typeof snapshot.sys?.gpuPvOk === 'boolean') hostState.gpuPvOk = snapshot.sys.gpuPvOk;
  else if (typeof snapshot.gpuPvOk === 'boolean') hostState.gpuPvOk = snapshot.gpuPvOk;
  if (typeof snapshot.iommuOk === 'boolean') hostState.iommuOk = snapshot.iommuOk;
  if (typeof snapshot.isWindowsServer === 'boolean') hostState.isWindowsServer = snapshot.isWindowsServer;
  if (Array.isArray(snapshot.nics)) hostState.nics = snapshot.nics;
  if (Array.isArray(snapshot.switches)) hostState.switches = snapshot.switches;
  if (Array.isArray(snapshot.gpus)) hostState.gpus = snapshot.gpus;
  if (Array.isArray(snapshot.disks)) hostState.disks = snapshot.disks;
  if (Array.isArray(snapshot.pcieDevices)) hostState.pcieDevices = snapshot.pcieDevices;
  if (Array.isArray(snapshot.vmGroups)) hostState.vmGroups = snapshot.vmGroups;
  if (Array.isArray(snapshot.affinityProcs)) hostState.affinityProcs = snapshot.affinityProcs;
  if (Array.isArray(snapshot.cpuGroups)) hostState.cpuGroups = snapshot.cpuGroups;
  if (Array.isArray(snapshot.liveVms)) hostState.liveVms = snapshot.liveVms;
  hostState.liveHostThreadReport = snapshot.liveHostThreadReport || null;
  if (snapshot.sys?.threads) hostState.mockThreads = String(snapshot.sys.threads);

  const page = typeof document !== 'undefined' ? document.getElementById('pageHost') : null;
  if (page && !page.hidden && !isUserInteractingInHostPage()) renderHostPage();
}

export function applyLiveHostTelemetry(snapshot) {
  if (!snapshot) return;
  if ('networkIssue' in snapshot) hostState.networkIssue = snapshot.networkIssue;
  if (snapshot.sys) Object.assign(HOST_SYS, snapshot.sys);
  if (Array.isArray(snapshot.nics)) hostState.nics = snapshot.nics;
  if (Array.isArray(snapshot.switches)) hostState.switches = snapshot.switches;
  if (Array.isArray(snapshot.gpus)) hostState.gpus = snapshot.gpus;
  if (Array.isArray(snapshot.disks)) hostState.disks = snapshot.disks;
  if (Array.isArray(snapshot.liveVms)) hostState.liveVms = snapshot.liveVms;
  if (snapshot.liveHostThreadReport) hostState.liveHostThreadReport = snapshot.liveHostThreadReport;
  const page = typeof document !== 'undefined' ? document.getElementById('pageHost') : null;
  if (page && !page.hidden && !isUserInteractingInHostPage()) renderHostPage();
}

export function resetHostToDemo() {
  hostRuntime.hostActionHandler = null;
  hostState.isLive = false;
  hostState.liveVms = [];
  hostState.affinityProcs = [];
  Object.assign(HOST_SYS, structuredClone(DEMO_HOST_SNAPSHOT.sys));
  hostState.saved = structuredClone(DEMO_HOST_SNAPSHOT.saved);
  hostState.draft = structuredClone(hostState.saved);
  hostState.nics = structuredClone(DEMO_HOST_SNAPSHOT.nics);
  hostState.switches = structuredClone(DEMO_HOST_SNAPSHOT.switches);
  hostState.gpus = structuredClone(DEMO_HOST_SNAPSHOT.gpus);
  hostState.disks = structuredClone(DEMO_HOST_SNAPSHOT.disks);
  hostState.pcieDevices = structuredClone(DEMO_HOST_SNAPSHOT.pcieDevices);
  hostState.cpuGroups = structuredClone(DEMO_HOST_SNAPSHOT.cpuGroups);
  hostState.vmGroups = structuredClone(DEMO_HOST_SNAPSHOT.vmGroups);
  hostState.hyperVServiceState = DEMO_HOST_SNAPSHOT.hyperVServiceState;
  hostState.hyperVEnabled = DEMO_HOST_SNAPSHOT.hyperVEnabled;
  hostState.hyperVDiagnostics = null;
  hostState.hyperVServiceMessage = '';
  hostState.hyperVUnsupportedReason = '';
  hostState.cpuVirtOk = DEMO_HOST_SNAPSHOT.cpuVirtOk;
  hostState.gpuPvOk = DEMO_HOST_SNAPSHOT.gpuPvOk;
  hostState.iommuOk = DEMO_HOST_SNAPSHOT.iommuOk;
  hostState.isWindowsServer = DEMO_HOST_SNAPSHOT.isWindowsServer;
  hostState.isGenuineServerSystem = DEMO_HOST_SNAPSHOT.isGenuineServerSystem;
  hostState.serverSwitchApplicable = DEMO_HOST_SNAPSHOT.serverSwitchApplicable;
  hostState.hostEditionId = DEMO_HOST_SNAPSHOT.hostEditionId;
  hostState.runningScheduler = DEMO_HOST_SNAPSHOT.runningScheduler;
  hostState.nativeNvmeSupported = DEMO_HOST_SNAPSHOT.nativeNvmeSupported;
  hostState.pendingProductSwitch = null;
  hostState.canApplyProductSwitch = true;
  hostState.productSwitchReadError = null;
  hostState.policyBusy = false;
  hostState.liveHostThreadReport = null;
  hostState.cpuLayoutMode = 'bars';
  hostState.mockThreads = '12';
  hostState.mockGpuCount = '4';
  hostState.mockSocketCount = '1';
  hostState.mockNumaCount = '1';
  hostState.mockVmCount = '4';
  hostState.selectedLedVms = [];
  hostState.hoveredLedVm = null;
  hostState.hoveredLedLp = null;
  hostState.selectedLedLp = null;
  hostState.selectedMemKeys = [];
  hostState.hoveredMemKey = null;
  hostState.hoveredMemSeg = null;
  hostState.selectedGpuKeys = [];
  hostState.hoveredGpuKey = null;
  hostState.selectedGpuEngine = null;
  hostState.hoveredGpuEngine = null;
  hostState.selectedStorageKeys = [];
  hostState.hoveredStorageKey = null;
  hostState.hoveredStorageSeg = null;
  hostState.mockStoragePreset = 'default';
  hostState.storageStyle = 'capacity-hero';
  hostState.storageSpeed = 'off';
  hostState.storageSpeedIdle = 'hide-idle';
  hostState.topoLayout = 'host-center';
  hostState.mockNetDirectCount = '3';
  hostState.mockNetBridgeCount = '2';
  hostState.mockNetNatCount = '3';
  hostState.mockNetIsoCount = '2';
  hostState.mockNetVmCount = '3';
  hostState.mockNetVms = null;
  hostState.mockNetPortMeta = null;
  hostState.topoCardStyle = 'fluent-unified';
  hostState.topoEdgeMode = 'consumer-color';
  hostState.topoChrome = 'subtle-frame';
  hostState.colorScheme = 'fluent-distinct';
  hostState.colorOrder = 'host-first-desc';
  hostState.notice = null;
  renderHostAndNetworkPages();
}

hostRuntime.renderHostAndNetworkPages = renderHostAndNetworkPages;
