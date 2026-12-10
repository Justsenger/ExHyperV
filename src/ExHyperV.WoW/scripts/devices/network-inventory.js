import { t, tk } from '../i18n.js';
import { formatNicMacColon, networkItemsToVmAdapters } from '../ui-design-data.js';

/* ============================================================================
 * Network Adapter Workbench (Unified Guided-Add + Read-Only List + 1-Screen Chip Policy)
 * ============================================================================ */

const AVAILABLE_VSWITCHES = [
  {
    id: 'sw-default',
    name: 'Default Switch',
    mode: 'NAT',
    subnet: '172.24.112.0/20',
    desc: tk('自动共享宿主机外网连接，开箱即用（95% 场景推荐）')
  },
  {
    id: 'sw-ext',
    name: 'External vSwitch',
    mode: tk('外部桥接'),
    subnet: 'Intel I226-V 2.5GbE',
    desc: tk('直接桥接物理网卡，与局域网设备处于同一物理网段')
  },
  {
    id: 'sw-iso',
    name: 'Lab Isolated',
    mode: tk('内部隔离'),
    subnet: '10.10.0.0/24',
    desc: tk('仅宿主机与同交换机虚拟机内部互通，与外网物理隔离')
  }
];

function formatNicMac(raw = '') {
  return formatNicMacColon(raw);
}

function normalizeStaticMac(raw) {
  let text = String(raw || '').trim();
  if (text.length === 17 && (text[2] === ':' || text[2] === '-')) {
    const pairs = text.split(text[2]);
    if (pairs.length !== 6 || pairs.some((pair) => pair.length !== 2)) return null;
    text = pairs.join('');
  }
  return /^[0-9A-Fa-f]{12}$/.test(text) ? text.toUpperCase() : null;
}

function suggestStaticMac(adapters) {
  const occupied = new Set((adapters || []).map((a) => normalizeStaticMac(a.macAddress)).filter(Boolean));
  for (let offset = 0; offset < 256; offset += 1) {
    const tail = (0x0e + (adapters?.length || 0) + offset) & 0xff;
    const candidate = `00:15:5D:01:2A:${tail.toString(16).toUpperCase().padStart(2, '0')}`;
    if (!occupied.has(normalizeStaticMac(candidate))) return candidate;
  }
  return null;
}

function buildDefaultNicTemplates(scenario = 'single') {
  if (scenario === 'empty') return [];
  const primary = {
    id: 'nic-1',
    name: t('网络适配器'),
    isConnected: true,
    switchName: 'Default Switch',
    macAddress: '00:15:5D:01:2A:0B',
    isStaticMac: false,
    ipv4: ['172.24.118.94'],
    ipv6: ['fe80::215:5dff:fe01:2a0b'],
    vlanMode: 'Off', // 'Off' | 'Access' | 'Trunk' | 'Private'
    accessVlanId: 20,
    nativeVlanId: 1,
    trunkAllowedVlans: '10, 20, 30-40',
    pvlanMode: 'Isolated', // 'Isolated' | 'Community' | 'Promiscuous'
    pvlanPrimaryId: 100,
    pvlanSecondaryId: 101,
    bandwidthLimitMbps: 0,
    stormLimit: 0,
    macSpoofing: false,
    dhcpGuard: false,
    routerGuard: false,
    teamingAllowed: false,
    monitorMode: 'None', // 'None' | 'Source' | 'Destination'
    vmqEnabled: true,
    sriovEnabled: false,
    ipsecOffloadEnabled: true,
    expanded: true,
    activeSubTab: 'connection', // 'connection' | 'vlan' | 'bandwidth' | 'security'
    advDrawerOpen: false
  };
  if (scenario !== 'multi') return [primary];
  return [
    { ...primary, expanded: true },
    {
      ...primary,
      id: 'nic-2',
      name: t('网络适配器 2'),
      isConnected: true,
      switchName: 'External vSwitch',
      macAddress: '00:15:5D:01:2A:0C',
      isStaticMac: true,
      ipv4: ['192.168.1.128'],
      ipv6: ['240e:3b0:1280:1::128', 'fe80::215:5dff:fe01:2a0c'],
      vlanMode: 'Access',
      accessVlanId: 20,
      bandwidthLimitMbps: 1000,
      sriovEnabled: true,
      macSpoofing: true,
      expanded: false
    },
    {
      ...primary,
      id: 'nic-3',
      name: t('网络适配器 3'),
      isConnected: false,
      switchName: 'Lab Isolated',
      macAddress: '00:15:5D:01:2A:0D',
      isStaticMac: false,
      ipv4: [],
      ipv6: [],
      vlanMode: 'Off',
      expanded: false
    }
  ];
}

export function resetNetworkAdaptersForScenario(state, vm, scenario = 'single') {
  if (!state.networkAdaptersByVm) state.networkAdaptersByVm = {};
  const list = buildDefaultNicTemplates(scenario);
  state.networkAdaptersByVm[vm.id] = list;
  state.nicEditTargetId = list[0]?.id || null;
  state.nicPolicyDraft = null;
  state.nicPolicyDraftVmId = null;
  if (scenario === 'empty' && state.nicMode === 'policy') {
    state.nicMode = 'list';
  }
  syncVmAdaptersFromNetworkState(state, vm);
}

export function syncVmAdaptersFromNetworkState(state, vm) {
  const list = state.networkAdaptersByVm?.[vm.id] || [];
  const prevList = Array.isArray(vm.adapters) ? vm.adapters : [];
  vm.adapters = networkItemsToVmAdapters(list, prevList);
}

let activeSwitchesCatalog = AVAILABLE_VSWITCHES;

export function setActiveSwitchesCatalog(switches) {
  activeSwitchesCatalog = switches ?? AVAILABLE_VSWITCHES;
}

function getActiveHostSwitches(state) {
  if (activeSwitchesCatalog !== AVAILABLE_VSWITCHES) {
    return activeSwitchesCatalog;
  }
  const mode = state.nicHostSwitches || 'one';
  if (mode === 'none') return [];
  if (mode === 'one') return [AVAILABLE_VSWITCHES[0]];
  return AVAILABLE_VSWITCHES;
}

function getVmGeneration(_state, vm) {
  return Number(vm?.generation) === 1 ? 1 : 2;
}

export { formatNicMac, activeSwitchesCatalog, getActiveHostSwitches, getVmGeneration, suggestStaticMac, normalizeStaticMac, buildDefaultNicTemplates, AVAILABLE_VSWITCHES };
