import { t, tf, tk } from '../i18n.js';
import {
  HOST_VM_CPU_ALLOCATIONS,
  INITIAL_NICS,
  INITIAL_SWITCHES,
  TOPOLOGY_CARD_STYLES,
  TOPOLOGY_CHROME_MODES,
  TOPOLOGY_EDGE_MODES,
  formatCompactRate,
  getHostColor,
  getHostGuestColor,
  getHostVmPaletteColor,
  hostState
} from './state.js';
import { getSwitchHcnTypeLabel, getSwitchProvider } from './switch-helpers.js';

// ============================================================================
// Host Network Overview (Whole-Host Global Topology Diagram + Zoom/Pan/Full)
// ============================================================================
export const NET_STRESS_PRESETS = {
  default: { direct: 3, bridge: 2, nat: 3, iso: 2, vm: 3 },
  'heavy-tunnel': { direct: 8, bridge: 1, nat: 1, iso: 1, vm: 3 },
  'heavy-switch': { direct: 3, bridge: 3, nat: 3, iso: 2, vm: 5 },
  'heavy-vm': { direct: 3, bridge: 2, nat: 2, iso: 1, vm: 10 },
  'no-bridge': { direct: 4, bridge: 0, nat: 2, iso: 1, vm: 4 },
  'empty-mix': { direct: 0, bridge: 1, nat: 0, iso: 1, vm: 0 }
};

const BRIDGE_NIC_TEMPLATES = [
  { id: 'nic-eth', name: tk('以太网'), media: 'wired', description: 'Intel(R) Ethernet Controller I226-V', speed: '2.5 Gbps', ipv4: '', hostIpv4: '192.168.1.100', metric: 25, hasDefaultRoute: true, sendRate: '1.2 Mbps', recvRate: '4.8 Mbps' },
  { id: 'nic-eth-2', name: tk('以太网 2'), media: 'wired', description: 'Intel(R) X550 10GbE Dual Port', speed: '10 Gbps', ipv4: '', hostIpv4: '10.10.2.15', metric: 30, hasDefaultRoute: true, sendRate: '4.6 Mbps', recvRate: '18.2 Mbps' },
  { id: 'nic-eth-3', name: tk('万兆光口 3'), media: 'wired', description: 'Mellanox ConnectX-6 Dx 25GbE', speed: '25 Gbps', ipv4: '', hostIpv4: '10.20.4.88', metric: 45, hasDefaultRoute: true, sendRate: '12.4 Mbps', recvRate: '42.0 Mbps' },
  { id: 'nic-eth-4', name: tk('USB-C 以太网'), media: 'wired', description: 'Realtek USB 2.5GbE Family', speed: '2.5 Gbps', ipv4: '', hostIpv4: '172.16.8.40', metric: 60, hasDefaultRoute: true, sendRate: '640 Kbps', recvRate: '2.1 Mbps' }
];

const DIRECT_NIC_TEMPLATES = [
  { id: 'nic-wifi', name: 'WLAN', media: 'wifi', description: 'Qualcomm FastConnect 7800 Wi-Fi 7', speed: '1.2 Gbps', ipv4: '192.168.1.108', metric: 35, hasDefaultRoute: true, sendRate: '180 Kbps', recvRate: '640 Kbps' },
  { id: 'nic-cell', name: tk('手机网络'), media: 'cellular', description: 'Qualcomm Snapdragon Cellular Modem', speed: tk('移动宽带'), ipv4: '10.168.42.19', metric: 280, hasDefaultRoute: true, sendRate: '24 Kbps', recvRate: '96 Kbps' },
  { id: 'nic-tun', name: 'Clash TUN', media: 'tunnel', description: 'Meta / Wintun Userspace Tunnel', speed: tk('虚拟隧道'), ipv4: '198.18.0.1', metric: 5, hasDefaultRoute: true, sendRate: '420 Kbps', recvRate: '2.4 Mbps' },
  { id: 'nic-ts', name: 'Tailscale', media: 'tunnel', description: 'Tailscale WireGuard Mesh', speed: tk('虚拟隧道'), ipv4: '100.88.14.22', metric: 55, hasDefaultRoute: true, sendRate: '110 Kbps', recvRate: '520 Kbps' },
  { id: 'nic-zt', name: 'ZeroTier', media: 'tunnel', description: 'ZeroTier One Virtual Port', speed: tk('虚拟隧道'), ipv4: '10.147.18.5', metric: 65, hasDefaultRoute: true, sendRate: '48 Kbps', recvRate: '180 Kbps' },
  { id: 'nic-wg', name: 'WireGuard', media: 'tunnel', description: 'WireGuard Tunnel wg0', speed: tk('虚拟隧道'), ipv4: '10.66.0.2', metric: 15, hasDefaultRoute: true, sendRate: '320 Kbps', recvRate: '1.9 Mbps' },
  { id: 'nic-wifi2', name: 'WLAN 2', media: 'wifi', description: 'Intel(R) Wi-Fi 6E AX211', speed: '2.4 Gbps', ipv4: '192.168.50.42', metric: 40, hasDefaultRoute: true, sendRate: '92 Kbps', recvRate: '410 Kbps' },
  { id: 'nic-usb', name: tk('USB 以太网'), media: 'wired', description: 'ASIX USB to Gigabit Adapter', speed: '1.0 Gbps', ipv4: '192.168.88.101', metric: 48, hasDefaultRoute: true, sendRate: '16 Kbps', recvRate: '64 Kbps' },
  { id: 'nic-ovpn', name: 'OpenVPN TUN', media: 'tunnel', description: 'TAP-Windows Adapter V9', speed: tk('虚拟隧道'), ipv4: '10.8.0.14', metric: 20, hasDefaultRoute: true, sendRate: '60 Kbps', recvRate: '210 Kbps' },
  { id: 'nic-ssl', name: tk('企业 SSL VPN'), media: 'tunnel', description: 'Fortinet Virtual SSL Adapter', speed: tk('虚拟隧道'), ipv4: '172.24.10.9', metric: 22, hasDefaultRoute: true, sendRate: '240 Kbps', recvRate: '980 Kbps' }
];

const STRESS_BRIDGE_SWITCH_DEFS = [
  { id: 'sw-ext', name: 'External vSwitch', allowManagementOs: true, hostIpv4: '192.168.1.100', sendRate: '184 Kbps', recvRate: '428 Kbps' },
  { id: 'sw-ext-2', name: 'External Trunk 2', allowManagementOs: true, hostIpv4: '10.10.2.15', sendRate: '1.2 Mbps', recvRate: '4.6 Mbps' },
  { id: 'sw-ext-3', name: 'External SAN 3', allowManagementOs: true, hostIpv4: '10.20.4.88', sendRate: '8.4 Mbps', recvRate: '21.6 Mbps' },
  { id: 'sw-ext-4', name: 'External Dedicated 4', allowManagementOs: false, hostIpv4: '', vmSubnetBase: '172.16.8.1', sendRate: '320 Kbps', recvRate: '1.1 Mbps' }
];

const STRESS_NAT_SWITCH_DEFS = [
  { id: 'sw-default', name: 'Default Switch', natEngine: 'HcnManaged', subnetPrefix: '172.30.240.0/20', hostIpv4: '172.30.240.1', sendRate: '0.4 Mbps', recvRate: '1.6 Mbps' },
  { id: 'sw-nat-2', name: 'DevContainer NAT', natEngine: 'WinNat', subnetPrefix: '172.26.16.0/24', hostIpv4: '172.26.16.1', sendRate: '280 Kbps', recvRate: '1.1 Mbps' },
  { id: 'sw-nat-3', name: 'WSL Hyper-V NAT', natEngine: 'IcsShared', subnetPrefix: '192.168.137.0/24', hostIpv4: '192.168.137.1', sendRate: '520 Kbps', recvRate: '2.8 Mbps' },
  { id: 'sw-nat-4', name: 'Sandbox NAT', natEngine: 'HcnManaged', subnetPrefix: '192.168.160.0/24', hostIpv4: '192.168.160.1', sendRate: '140 Kbps', recvRate: '610 Kbps' }
];

const STRESS_ISO_SWITCH_DEFS = [
  { id: 'sw-iso', name: 'Lab Isolated', switchKind: 'Private', allowManagementOs: false, hostIpv4: '', sendRate: '12.4 Mbps', recvRate: '12.8 Mbps' },
  { id: 'sw-iso-2', name: 'DMZ Private', switchKind: 'Private', allowManagementOs: false, hostIpv4: '', sendRate: '3.2 Mbps', recvRate: '4.5 Mbps' },
  { id: 'sw-iso-3', name: 'SAN Storage Net', switchKind: 'Private', allowManagementOs: false, hostIpv4: '', sendRate: '28.0 Mbps', recvRate: '31.4 Mbps' },
  { id: 'sw-iso-4', name: 'Cluster Heartbeat', switchKind: 'Private', allowManagementOs: false, hostIpv4: '', sendRate: '120 Kbps', recvRate: '124 Kbps' }
];

const STRESS_VM_DEFS = [
  { name: 'ubuntu-dev', running: false },
  { name: 'test', running: true },
  { name: 'win11-arm64', running: true },
  { name: 'k8s-master', running: true },
  { name: 'win-server-2025', running: true },
  { name: 'proxy-gateway', running: true },
  { name: 'db-postgres', running: true },
  { name: 'ci-runner-01', running: false },
  { name: 'arm-builder', running: true },
  { name: 'openwrt-lab', running: true },
  { name: 'fedora-ws', running: true },
  { name: 'redis-cache', running: false }
];

export function clampNetStressCount(raw, min, max, fallback) {
  const n = Number(raw);
  if (!Number.isFinite(n)) return fallback;
  return Math.max(min, Math.min(max, Math.round(n)));
}

function getNetStressStateCounts() {
  return {
    direct: clampNetStressCount(hostState.mockNetDirectCount, 0, 10, 3),
    bridge: clampNetStressCount(hostState.mockNetBridgeCount, 0, 4, 1),
    nat: clampNetStressCount(hostState.mockNetNatCount, 0, 4, 1),
    iso: clampNetStressCount(hostState.mockNetIsoCount, 0, 4, 1),
    vm: clampNetStressCount(hostState.mockNetVmCount, 0, 12, 3)
  };
}

export function resolveNetStressPresetKey(counts = getNetStressStateCounts()) {
  const match = Object.entries(NET_STRESS_PRESETS).find(
    ([, p]) =>
      p.direct === counts.direct &&
      p.bridge === counts.bridge &&
      p.nat === counts.nat &&
      p.iso === counts.iso &&
      p.vm === counts.vm
  );
  return match ? match[0] : 'custom';
}

export function syncHostMockNetworkStress() {
  if (hostState.isLive) return;
  const counts = getNetStressStateCounts();
  if (resolveNetStressPresetKey(counts) === 'default') {
    hostState.nics = structuredClone(INITIAL_NICS);
    hostState.switches = structuredClone(INITIAL_SWITCHES);
    hostState.mockNetVms = null;
    hostState.mockNetPortMeta = null;
    return;
  }

  const nextNics = [];
  for (let i = 0; i < counts.bridge; i++) {
    const tpl = BRIDGE_NIC_TEMPLATES[i];
    nextNics.push({
      id: tpl.id,
      name: tpl.name,
      media: tpl.media,
      canBridge: true,
      mediaNote: t('有线物理网口，支持外部桥接'),
      description: tpl.description,
      linkUp: true,
      speed: tpl.speed,
      ipv4: tpl.ipv4,
      mac: `A8-A1-59-7B-2C-1${i}`,
      metric: tpl.metric,
      hasDefaultRoute: Boolean(tpl.hasDefaultRoute),
      boundSwitch: `${STRESS_BRIDGE_SWITCH_DEFS[i].name} (Bridge)`,
      sendRate: tpl.sendRate,
      recvRate: tpl.recvRate,
      sendPts: [12, 18, 15, 26, 20, 24, 18],
      recvPts: [22, 34, 28, 46, 38, 42, 36]
    });
  }
  for (let i = 0; i < counts.direct; i++) {
    const tpl = DIRECT_NIC_TEMPLATES[i];
    nextNics.push({
      id: tpl.id,
      name: tpl.name,
      media: tpl.media,
      canBridge: tpl.media === 'wifi' || tpl.media === 'wired',
      mediaNote: tpl.media === 'tunnel' ? t('虚拟隧道，经宿主路由栈转发') : tpl.media === 'cellular' ? t('蜂窝数据模组，仅宿主路由 / NAT') : t('宿主活跃出口网口'),
      description: tpl.description,
      linkUp: true,
      speed: tpl.speed,
      ipv4: tpl.ipv4,
      mac: tpl.media === 'tunnel' || tpl.media === 'cellular' ? '--' : `4C-D5-77-9A-1${i}-E4`,
      metric: tpl.metric,
      hasDefaultRoute: Boolean(tpl.hasDefaultRoute),
      boundSwitch: t('宿主路由栈直连'),
      sendRate: tpl.sendRate,
      recvRate: tpl.recvRate,
      sendPts: [6, 9, 7, 14, 10, 12, 9],
      recvPts: [14, 20, 16, 28, 22, 24, 19]
    });
  }

  const nextSwitches = [];
  for (let i = 0; i < counts.bridge; i++) {
    const swDef = STRESS_BRIDGE_SWITCH_DEFS[i];
    const nicTpl = BRIDGE_NIC_TEMPLATES[i];
    nextSwitches.push({
      id: swDef.id,
      name: swDef.name,
      switchKind: 'External',
      mode: 'Bridge',
      natEngine: 'None',
      subnetPrefix: null,
      allowManagementOs: swDef.allowManagementOs,
      upstream: nicTpl.description,
      hostIpv4: swDef.hostIpv4 || '',
      vmSubnetBase: swDef.vmSubnetBase || '',
      sendRate: swDef.sendRate,
      recvRate: swDef.recvRate,
      sendPts: [18, 34, 24, 58, 30, 42, 36],
      recvPts: [36, 78, 44, 88, 52, 74, 62],
      endpoints: [],
      expanded: i === 0
    });
  }
  for (let i = 0; i < counts.nat; i++) {
    const swDef = STRESS_NAT_SWITCH_DEFS[i];
    nextSwitches.push({
      id: swDef.id,
      name: swDef.name,
      switchKind: 'Internal',
      mode: 'NAT',
      natEngine: swDef.natEngine || 'HcnManaged',
      subnetPrefix: swDef.subnetPrefix || null,
      allowManagementOs: true,
      upstream: t('经宿主 OS NAT 转发'),
      hostIpv4: swDef.hostIpv4 || '',
      sendRate: swDef.sendRate,
      recvRate: swDef.recvRate,
      sendPts: [6, 9, 8, 14, 11, 12, 10],
      recvPts: [12, 18, 15, 24, 20, 22, 18],
      endpoints: [],
      expanded: false
    });
  }
  for (let i = 0; i < counts.iso; i++) {
    const swDef = STRESS_ISO_SWITCH_DEFS[i];
    nextSwitches.push({
      id: swDef.id,
      name: swDef.name,
      switchKind: swDef.switchKind || 'Private',
      mode: 'Isolated',
      natEngine: 'None',
      subnetPrefix: null,
      allowManagementOs: Boolean(swDef.allowManagementOs),
      upstream: swDef.allowManagementOs ? t('宿主与虚拟机二层互通') : t('仅虚拟机之间二层互通'),
      hostIpv4: swDef.hostIpv4 || '',
      sendRate: swDef.sendRate,
      recvRate: swDef.recvRate,
      sendPts: [18, 28, 22, 36, 30, 34, 29],
      recvPts: [20, 30, 24, 38, 32, 36, 31],
      endpoints: [],
      expanded: false
    });
  }

  const nextVms = STRESS_VM_DEFS.slice(0, counts.vm);
  const nextPortMeta = {};
  const bridges = nextSwitches.filter((s) => s.mode === 'Bridge');
  const nats = nextSwitches.filter((s) => s.mode === 'NAT');
  const isos = nextSwitches.filter((s) => s.mode === 'Isolated');

  const resolveMockVmPortIp = (sw, vmIdx) => {
    const raw = String(sw?.hostIpv4 || sw?.vmSubnetBase || sw?.ipv4 || '');
    const m = raw.match(/^(\d+\.\d+\.\d+)\.\d+$/);
    if (m) return `${m[1]}.${20 + vmIdx}`;
    return `10.10.0.${20 + vmIdx}`;
  };

  const attach = (vm, sw, portName, tx, rx) => {
    if (!sw) return;
    if (!sw.endpoints.includes(vm.name)) sw.endpoints.push(vm.name);
    const vmIdx = nextVms.indexOf(vm);
    nextPortMeta[`${vm.name}::${sw.id}`] = {
      name: portName,
      ip: vm.running ? resolveMockVmPortIp(sw, Math.max(0, vmIdx)) : '--',
      tx: vm.running ? tx : '0 Kbps',
      rx: vm.running ? rx : '0 Kbps',
      vlan: sw.mode === 'Isolated' ? 'VLAN 10' : t('未标记')
    };
  };

  nextVms.forEach((vm, idx) => {
    if (!nextSwitches.length) return;
    if (vm.name === 'ubuntu-dev') {
      attach(vm, bridges[0] || nextSwitches[0], t('网络适配器'), '0 Kbps', '0 Kbps');
      attach(vm, nats[0], t('旧版网口'), '0 Kbps', '0 Kbps');
      if (nextPortMeta['ubuntu-dev::' + (nats[0]?.id || '')]) nextPortMeta['ubuntu-dev::' + nats[0].id].isLegacy = true;
      return;
    }
    if (vm.name === 'test') {
      attach(vm, nats[0] || bridges[0] || isos[0], t('以太网'), '140 Kbps', '620 Kbps');
      return;
    }
    if (vm.name === 'win11-arm64') {
      attach(vm, nats[0] || bridges[0], t('以太网'), '260 Kbps', '980 Kbps');
      attach(vm, isos[0] || nats[1], t('内网网卡'), '6.2 Mbps', '6.4 Mbps');
      return;
    }
    const bandDenom = Math.max(1, nextVms.length - 3);
    const bandPos = Math.min(nextSwitches.length - 1, Math.floor(((idx - 3) * nextSwitches.length) / bandDenom));
    const primarySw = nextSwitches[bandPos];
    const primaryLabel = primarySw.mode === 'Bridge' ? t('外网桥接') : primarySw.mode === 'NAT' ? t('NAT 网卡') : t('内网通道');
    attach(vm, primarySw, primaryLabel, `${80 + idx * 35} Kbps`, `${320 + idx * 110} Kbps`);
    if (nextSwitches.length > 1 && idx % 3 === 0) {
      const neighborIdx = bandPos + 1 < nextSwitches.length ? bandPos + 1 : bandPos - 1;
      const secSw = nextSwitches[neighborIdx];
      if (!nextPortMeta[`${vm.name}::${secSw.id}`]) {
        attach(
          vm,
          secSw,
          secSw.mode === 'Bridge' ? t('外网桥接') : secSw.mode === 'NAT' ? t('NAT 口') : t('内网通道'),
          `${120 + idx * 25} Kbps`,
          `${540 + idx * 90} Kbps`
        );
      }
    }
    if (isos.length > 0 && idx % 2 === 0 && primarySw.mode !== 'Isolated') {
      const isoIdx = Math.min(isos.length - 1, Math.floor(((idx - 3) * isos.length) / bandDenom));
      const iSw = isos[isoIdx];
      if (!nextPortMeta[`${vm.name}::${iSw.id}`]) {
        attach(vm, iSw, t('内网通道'), `${(1.4 + (idx % 5) * 0.6).toFixed(1)} Mbps`, `${(2.1 + (idx % 4) * 0.8).toFixed(1)} Mbps`);
      }
    }
  });

  // Ensure every generated switch still displays realistically even if round-robin missed one on small vmCount
  if (nextVms.length > 0) {
    nextSwitches.forEach((sw, swIdx) => {
      if (sw.endpoints.length > 0) return;
      const vm = nextVms[swIdx % nextVms.length];
      attach(vm, sw, sw.mode === 'Bridge' ? t('桥接口') : sw.mode === 'NAT' ? t('NAT 口') : t('内网口'), '96 Kbps', '420 Kbps');
    });
  }

  hostState.nics = nextNics;
  hostState.switches = nextSwitches;
  hostState.mockNetVms = nextVms;
  hostState.mockNetPortMeta = nextPortMeta;
}

const VM_NET_PORT_MOCK_META = {
  'ubuntu-dev::sw-ext': { name: tk('网络适配器'), ip: '--', mac: '00:15:5D:01:2A:01', tx: '0 Kbps', rx: '0 Kbps', vlan: tk('未标记') },
  'ubuntu-dev::sw-default': { name: tk('旧版网口'), ip: '--', mac: '00:15:5D:01:2A:02', tx: '0 Kbps', rx: '0 Kbps', isLegacy: true, vlan: tk('未标记') },
  'win11-arm64::sw-ext': { name: tk('网络适配器'), ip: '192.168.1.115', mac: '00:15:5D:01:2A:11', tx: '1.8 Mbps', rx: '8.0 Mbps', vlan: tk('未标记') },
  'win11-arm64::sw-ext-vm': { name: tk('万兆网口'), ip: '10.10.2.21', mac: '00:15:5D:01:2A:12', tx: '4.4 Mbps', rx: '17.8 Mbps', vlan: tk('未标记') },
  'win11-arm64::sw-default': { name: tk('默认网口'), ip: '172.30.240.12', mac: '00:15:5D:01:2A:13', tx: '400 Kbps', rx: '1.6 Mbps', vlan: tk('未标记') },
  'win11-arm64::sw-iso': { name: tk('隔离专网'), ip: '10.10.0.12', mac: '00:15:5D:01:2A:14', tx: '6.2 Mbps', rx: '6.4 Mbps', vlan: 'VLAN 10' },
  'test::sw-winnat': { name: tk('WinNat 网口'), ip: '192.168.50.11', mac: '00:15:5D:01:2A:21', tx: '280 Kbps', rx: '1.1 Mbps', vlan: tk('未标记') },
  'test::sw-ics': { name: tk('NAT 共享口'), ip: '192.168.137.11', mac: '00:15:5D:01:2A:22', tx: '420 Kbps', rx: '2.1 Mbps', vlan: tk('未标记') },
  'test::sw-internal': { name: tk('宿主内网口'), ip: '10.20.0.11', mac: '00:15:5D:01:2A:23', tx: '1.8 Mbps', rx: '2.1 Mbps', vlan: tk('未标记') },
  'test::sw-iso': { name: tk('隔离专网'), ip: '10.10.0.11', mac: '00:15:5D:01:2A:24', tx: '6.4 Mbps', rx: '6.2 Mbps', vlan: 'VLAN 10' }
};

export function ensureMockVmAdapters() {
  if (Array.isArray(hostState.mockVmAdapters)) return hostState.mockVmAdapters;
  const list = [];
  let seq = 1;
  (hostState.switches || []).forEach((sw) => {
    (sw.endpoints || []).forEach((vmName) => {
      const meta = VM_NET_PORT_MOCK_META[`${vmName}::${sw.id}`] || {
        name: t('网络适配器'),
        ip: '--',
        mac: `00:15:5D:01:2B:${String(seq).padStart(2, '0')}`,
        tx: '0 Kbps',
        rx: '0 Kbps',
        vlan: t('未标记')
      };
      const vlanMatch = String(meta.vlan || '').match(/(\d+)/);
      list.push({
        id: `vnic-${seq++}`,
        portId: `port:${vmName}:vnic-${seq - 1}`,
        vmName,
        name: meta.name || t('网络适配器'),
        switchId: sw.id,
        ip: meta.ip || '--',
        mac: meta.mac || `00:15:5D:01:2B:${String(seq).padStart(2, '0')}`,
        tx: meta.tx || '0 Kbps',
        rx: meta.rx || '0 Kbps',
        vlanId: vlanMatch ? vlanMatch[1] : '',
        isLegacy: Boolean(meta.isLegacy)
      });
    });
  });
  hostState.mockVmAdapters = list;
  return list;
}

export function syncSwitchEndpointsFromAdapters() {
  if (hostState.isLive || hostState.mockNetVms) return;
  const adapters = ensureMockVmAdapters();
  const vmRunningMap = new Map(HOST_VM_CPU_ALLOCATIONS.map((v) => [v.name, Boolean(v.running)]));
  const validSwitchIds = new Set((hostState.switches || []).map((s) => s.id));
  adapters.forEach((a) => {
    if (a.switchId && !validSwitchIds.has(a.switchId)) {
      a.switchId = null;
    }
  });
  (hostState.switches || []).forEach((sw) => {
    const matched = adapters.filter((a) => a.switchId === sw.id);
    sw.endpoints = Array.from(new Set(matched.map((a) => a.vmName)));
    sw.endpointDetails = matched.map((a) => ({
      vm: a.vmName,
      nic: a.name,
      portId: a.portId,
      adapterId: a.id,
      running: vmRunningMap.has(a.vmName) ? vmRunningMap.get(a.vmName) : true,
      ip: a.ip || '--',
      mac: a.mac || '--',
      vlan: a.vlanId ? `VLAN ${a.vlanId}` : ''
    }));
  });
}

function hostInterfaceAddress(nic) {
  if (nic.ipv4 && nic.ipv4 !== '--') return nic.ipv4;
  const linkLocal = nic.ipv4Addresses?.find(ip => ip.startsWith('169.254.'));
  if (!linkLocal) return nic.ipv6 || '--';
  return nic.media === 'tunnel' ? linkLocal : `${linkLocal} (APIPA)`;
}

export function buildHostNetworkTopology() {
  const switches = hostState.switches || [];
  const configuredUplinks = switches.flatMap(sw => sw.uplinks || []);
  const boundIds = new Set(configuredUplinks.map(n => n.id));
  const interfaces = new Map(configuredUplinks.map(n => [n.id, n]));
  for (const nic of hostState.nics || []) interfaces.set(nic.id, nic);
  const nics = [...interfaces.values()].filter(n => !n.isManagementPort && (n.linkUp || boundIds.has(n.id)));
  const activeStressVms = !hostState.isLive && Array.isArray(hostState.mockNetVms) ? hostState.mockNetVms : null;
  const activePortMeta = !hostState.isLive && hostState.mockNetPortMeta ? hostState.mockNetPortMeta : VM_NET_PORT_MOCK_META;
  const effectiveMockVms = activeStressVms || HOST_VM_CPU_ALLOCATIONS;

  const vmMetaByName = hostState.isLive
    ? new Map(
        [...(hostState.liveVms || [])]
          .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')))
          .map((v, i) => [
            v.id,
            {
              name: v.name,
              running: Boolean(v.running),
              color: getHostVmPaletteColor(i),
              adapters: v.adapters || []
            }
          ])
      )
    : new Map(
        effectiveMockVms.map((v, i) => [
          v.name,
          { ...v, color: v.color || getHostVmPaletteColor(i) }
        ])
      );

  const resolveSwitchKind = (sw) => {
    if (sw?.switchKind === 'External' || sw?.switchKind === 'Internal' || sw?.switchKind === 'Private') {
      return sw.switchKind;
    }
    if (sw?.mode === 'Bridge') return 'External';
    if (sw?.mode === 'NAT' || sw?.allowManagementOs) return 'Internal';
    return 'Private';
  };
  const resolveSwitchNatEngine = (sw) => {
    if (sw?.natEngine === 'HcnManaged' || sw?.natEngine === 'WinNat' || sw?.natEngine === 'IcsShared' || sw?.natEngine === 'None') {
      return sw.natEngine;
    }
    return sw?.mode === 'NAT' ? 'HcnManaged' : 'None';
  };
  const switchModeAccent = (sw) => {
    const mode = typeof sw === 'string' ? sw : sw?.mode;
    if (mode === 'Bridge') return '#3898EC';
    if (mode === 'NAT') return '#00B7C3';
    return resolveSwitchKind(sw) === 'Internal' ? '#7C8CFF' : '#9D5CE6';
  };
  const buildVmPortItem = ({
    id,
    switchId,
    switchName,
    mode,
    switchObj,
    name,
    ipText,
    tx,
    rx,
    active,
    vlan = t('未标记'),
    isLegacy = false,
    sriov = false,
    isConnected = Boolean(switchId),
    vmColor = null
  }) => {
    const cleanVlan = vlan && vlan !== '未标记' && vlan !== '未启用' && vlan !== t('未标记') && vlan !== t('未启用') && vlan !== 'Untagged' ? t(vlan) : '';
    const badgeLabel = t('虚拟网卡');

    return {
      id,
      switchId,
      switchName,
      mode,
      isConnected,
      icon: '&#xE839;',
      isSwitchIcon: false,
      accentColor: isConnected ? (vmColor || switchModeAccent(switchObj || mode)) : '#94A3B8',
      name,
      subText: !isConnected ? (switchName ? tf('已断开（{0}）', switchName) : t('已断开'))
        : isLegacy ? 'Legacy Network Adapter' : 'Hyper-V Network Adapter',
      subRightText: cleanVlan,
      badgeLabel,
      ipText: active ? ipText : '--',
      rateText: active ? formatCompactRate(tx, rx, 'arrow-compact') : hostState.isLive ? '--' : '0 Kbps',
      tx,
      rx,
      active
    };
  };

  const vmPortsByName = new Map();
  if (hostState.isLive) {
    (hostState.liveVms || []).forEach((v) => {
      vmPortsByName.set(v.id, []);
    });
  } else {
    effectiveMockVms.forEach((v) => vmPortsByName.set(v.name, []));
  }

  if (hostState.isLive) {
    const byId = new Map(switches.map(sw => [sw.id, sw]));
    for (const vm of hostState.liveVms || []) {
      const vmColor = vmMetaByName.get(vm.id)?.color || null;
      for (const adapter of vm.adapters || []) {
        const sw = byId.get(adapter.switchId);
        const connectedToLive = Boolean(adapter.isConnected && sw);
        vmPortsByName.get(vm.id).push(buildVmPortItem({
          id: `port:${vm.id}:${adapter.deviceId}`, switchId: connectedToLive ? adapter.switchId : null, switchName: sw?.name || (adapter.isConnected ? '' : adapter.switchName),
          mode: sw?.mode, switchObj: sw, name: adapter.title || adapter.name,
          ipText: [...(adapter.ips || [])].join(t('，')) || '--',
          tx: adapter.sendRate, rx: adapter.recvRate, active: vm.running && connectedToLive,
          vlan: adapter.vlanText, isLegacy: adapter.isLegacy, isConnected: connectedToLive,
          vmColor
        }));
      }
    }
  } else if (!activeStressVms) {
    syncSwitchEndpointsFromAdapters();
    const byId = new Map(switches.map((sw) => [sw.id, sw]));
    ensureMockVmAdapters().forEach((adapter) => {
      if (!vmPortsByName.has(adapter.vmName)) vmPortsByName.set(adapter.vmName, []);
      const sw = adapter.switchId ? byId.get(adapter.switchId) || null : null;
      const vmInfo = vmMetaByName.get(adapter.vmName) || { running: true, color: '#6CCB5F' };
      const connected = Boolean(sw);
      const isActive = Boolean(vmInfo.running && connected);
      const tx = isActive ? adapter.tx : '0 Kbps';
      const rx = isActive ? adapter.rx : '0 Kbps';
      vmPortsByName.get(adapter.vmName).push(
        buildVmPortItem({
          id: adapter.portId,
          switchId: sw?.id || null,
          switchName: sw?.name || '',
          mode: sw?.mode || null,
          switchObj: sw,
          name: adapter.name,
          ipText: isActive && adapter.ip && adapter.ip !== '--' ? adapter.ip : connected ? t('未获取 IP') : t('未连接'),
          tx,
          rx,
          active: isActive,
          vlan: adapter.vlanId ? `VLAN ${adapter.vlanId}` : t('未标记'),
          isLegacy: Boolean(adapter.isLegacy),
          sriov: false,
          isConnected: connected,
          vmColor: vmInfo.color
        })
      );
    });
  } else {
    switches.forEach((sw) => {
      (sw.endpoints || []).forEach((vmName) => {
        if (!vmPortsByName.has(vmName)) vmPortsByName.set(vmName, []);
        const meta = activePortMeta[`${vmName}::${sw.id}`] || {
          name: t('虚拟网卡'),
          ip: '--',
          tx: '0 Kbps',
          rx: '0 Kbps',
          vlan: t('未标记')
        };
        const vmInfo = vmMetaByName.get(vmName) || { running: true, color: '#6CCB5F' };
        const tx = vmInfo.running ? meta.tx : '0 Kbps';
        const rx = vmInfo.running ? meta.rx : '0 Kbps';
        vmPortsByName.get(vmName).push(
          buildVmPortItem({
            id: `port:${vmName}:${sw.id}`,
            switchId: sw.id,
            switchName: sw.name,
            mode: sw.mode,
            switchObj: sw,
            name: meta.name,
            ipText: meta.ip && meta.ip !== '--' ? meta.ip : '--',
            tx,
            rx,
            active: Boolean(vmInfo.running),
            vlan: meta.vlan || t('未标记'),
            isLegacy: Boolean(meta.isLegacy),
            sriov: Boolean(meta.sriov),
            isConnected: true,
            vmColor: vmInfo.color
          })
        );
      });
    });
  }

  const cardStyle = TOPOLOGY_CARD_STYLES.includes(hostState.topoCardStyle)
    ? hostState.topoCardStyle
    : 'fluent-unified';
  const edgeMode = TOPOLOGY_EDGE_MODES.includes(hostState.topoEdgeMode)
    ? hostState.topoEdgeMode
    : 'consumer-color';
  const chromeMode = TOPOLOGY_CHROME_MODES.includes(hostState.topoChrome)
    ? hostState.topoChrome
    : 'subtle-frame';
  const isFluent = cardStyle === 'fluent-unified' || cardStyle === 'fluent-legend';
  const showColHeaders = chromeMode === 'borderless-cols';

  const mediaIcons = {
    wired: '&#xE839;',
    wifi: '&#xE701;',
    cellular: '&#xEC3B;',
    tunnel: '&#xE705;'
  };
  const mediaLabels = {
    wired: t('以太网'),
    wifi: 'Wi-Fi',
    cellular: t('蜂窝网络'),
    tunnel: t('虚拟隧道'),
    other: t('网络适配器')
  };
  const directTypeLabels = {
    wired: t('以太网'),
    wifi: 'Wi-Fi',
    cellular: t('蜂窝网络'),
    tunnel: t('虚拟隧道'),
    other: t('网络适配器')
  };
  const hostColor = getHostColor();
  const guestColor = getHostGuestColor();
  const mediaColors = isFluent
    ? { wired: hostColor, wifi: hostColor, cellular: guestColor, tunnel: guestColor }
    : { wired: '#4CC2FF', wifi: '#38BDF8', cellular: '#F59E0B', tunnel: '#10B981' };

  const getSwitchShortBadge = (sw) => {
    if (sw.stateError) return t('读取异常');
    if (sw.mode === 'Unknown') return t('未知');
    if (sw.mode === 'Bridge') return t('桥接');
    if (sw.mode === 'NAT') return 'NAT';
    return resolveSwitchKind(sw) === 'Internal' ? t('内网') : t('隔离');
  };
  const getSwitchFootTags = (sw) => {
    if (sw.stateError) return [];
    const provider = getSwitchProvider(sw);
    const tags = [provider];
    if (provider === 'HCN') {
      const hcnType = getSwitchHcnTypeLabel(sw);
      if (hcnType) tags.push(hcnType);
    } else if (sw.mode === 'NAT') {
      const engine = resolveSwitchNatEngine(sw);
      if (engine === 'WinNat') tags.push('WinNAT');
      else if (engine === 'IcsShared') tags.push('ICS');
    }
    return tags;
  };
  const getSwitchFootLeft = (sw) => {
    if (sw.stateError) return sw.stateError;
    return getSwitchFootTags(sw).join(' ');
  };

  const nicById = new Map(nics.map((n) => [n.id, n]));
  const bridgeBindings = new Map();
  for (const sw of switches.filter(s => s.mode === 'Bridge')) {
    const ids = hostState.isLive ? (sw.uplinks || []).map(n => n.id)
      : nics.filter(n => sw.upstream?.includes(n.description)).map(n => n.id).slice(0, 1);
    bridgeBindings.set(sw.id, ids);
  }
  const bridgedNicIds = new Set([...bridgeBindings.values()].flat());
  const directNics = nics.filter((n) => !bridgedNicIds.has(n.id));

  let natMetricIdx = 0;
  let isoMetricIdx = 0;
  const switchHostPorts = hostState.isLive ? switches.flatMap(sw => (sw.hostPorts || []).map(nic => ({
    id: `hostport:${nic.id}`, interfaceId: nic.id, natSource: sw.natHostPortIds?.includes(nic.id),
    natEngine: sw.natEngine, upstreamId: sw.upstreamId, defaultRouteNextHop: nic.defaultRouteNextHop, switchId: sw.id, switchName: sw.name, mode: sw.mode, icon: '&#xE839;',
    accentColor: switchModeAccent(sw), badgeLabel: t('虚拟网卡'), name: nic.name, subText: nic.description,
    ipText: hostInterfaceAddress(nic), rateText: formatCompactRate(nic.sendRate, nic.recvRate, 'arrow-compact'),
    metric: nic.metric, hasDefaultRoute: nic.hasDefaultRoute, isPrimaryExit: nic.isPrimaryExit,
    metricText: '', active: nic.linkUp
  }))) : switches
    .filter((sw) => sw.allowManagementOs)
    .map((sw) => {
      const boundNic = sw.mode === 'Bridge' ? nicById.get(bridgeBindings.get(sw.id)?.[0]) : null;
      let fallbackMetric = 5000 + natMetricIdx * 10;
      if (sw.mode === 'Bridge') {
        fallbackMetric = Number.isFinite(boundNic?.metric) ? boundNic.metric : 25;
      } else if (sw.mode === 'NAT') {
        fallbackMetric = 5000 + natMetricIdx * 10;
        natMetricIdx += 1;
      } else {
        fallbackMetric = 5500 + isoMetricIdx * 10;
        isoMetricIdx += 1;
      }
      const metric = Number.isFinite(sw.hostMetric) ? sw.hostMetric : fallbackMetric;
      const hasDefaultRoute = typeof sw.hostHasDefaultRoute === 'boolean'
        ? sw.hostHasDefaultRoute
        : (sw.mode === 'Bridge' && Boolean(boundNic?.hasDefaultRoute));
      const hostIpVal = sw.hostIpv4 || (sw.ipv4 && sw.ipv4 !== '--' ? sw.ipv4 : '');
      return {
        id: `hostport:${sw.id}`,
        switchId: sw.id,
        switchName: sw.name,
        mode: sw.mode,
        icon: '&#xE839;',
        isSwitchIcon: false,
        accentColor: switchModeAccent(sw),
        badgeLabel: t('虚拟网卡'),
        name: `vEthernet (${sw.name})`,
        subText: sw.hostAdapterDesc || 'Hyper-V Virtual Ethernet Adapter',
        ipText: hostIpVal || '--',
        rateText: formatCompactRate(sw.hostSendRate ?? sw.sendRate, sw.hostRecvRate ?? sw.recvRate, 'arrow-compact'),
        metric,
        hasDefaultRoute,
        isPrimaryExit: false,
        metricText: '',
        active: true
      };
    });

  const directHostPorts = directNics
    .map((nic, origIdx) => ({
      id: `hostdirect:${nic.id}`, interfaceId: nic.id, defaultRouteNextHop: nic.defaultRouteNextHop,
      nicId: `nic:${nic.id}`,
      icon: mediaIcons[nic.media] || '&#xE774;',
      isSwitchIcon: false,
      accentColor: mediaColors[nic.media] || hostColor,
      badgeLabel: mediaLabels[nic.media] || t('网络适配器'),
      name: nic.name,
      subText: nic.description || t('宿主活跃出口网口'),
      ipText: hostInterfaceAddress(nic),
      rateText: formatCompactRate(nic.sendRate, nic.recvRate, 'arrow-compact'),
      metric: Number.isFinite(nic.metric) ? nic.metric : null,
      hasDefaultRoute: hostState.isLive ? nic.hasDefaultRoute === true : nic.hasDefaultRoute !== false,
      isPrimaryExit: hostState.isLive && nic.isPrimaryExit,
      metricText: '',
      _origIdx: origIdx,
      active: true
    }));

  // Resolve primary internet exit across default-route host interfaces, and display interface metric on every host port
  const allHostPortsCombined = [...switchHostPorts, ...directHostPorts];
  const defaultRouteHostPorts = allHostPortsCombined.filter(
    (p) => p.hasDefaultRoute && Number.isFinite(p.metric)
  );
  if (!hostState.isLive && defaultRouteHostPorts.length > 0) {
    let primaryPort = defaultRouteHostPorts[0];
    defaultRouteHostPorts.forEach((p) => {
      if (p.metric < primaryPort.metric) primaryPort = p;
    });
    primaryPort.isPrimaryExit = true;
  }
  allHostPortsCombined.forEach((p) => {
    if (!Number.isFinite(p.metric)) return;
    p.metricText = p.isPrimaryExit ? tf('默认出口 跃点 {0}', p.metric) : tf('跃点 {0}', p.metric);
  });

  const vmEntries = Array.from(vmPortsByName.entries()).map(([vmName, ports]) => {
    const vmInfo = vmMetaByName.get(vmName) || { running: true, color: getHostVmPaletteColor(0) };
    return {
      nodeId: `vm:${vmName}`,
      kind: 'vm',
      name: vmInfo.name || vmName,
      running: Boolean(vmInfo.running),
      color: vmInfo.color,
      ports
    };
  });

  const layoutOrder = ensureHostTopoLayoutOrder();
  const compareOrdinalIgnoreCase = (a, b) => {
    const sa = String(a || '').toLowerCase();
    const sb = String(b || '').toLowerCase();
    return sa < sb ? -1 : sa > sb ? 1 : 0;
  };
  const isDefaultSw = (sw) =>
    String(sw?.id || '').toLowerCase() === 'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444' ||
    sw?.isDefault === true;
  const modeRank = (sw) => (sw.mode === 'Bridge' ? 0 : sw.mode === 'NAT' ? 1 : 2);
  const orderedSwitches = switches
    .map((sw, origIdx) => ({ sw, origIdx }))
    .sort((a, b) => {
      const aExt = a.sw.mode === 'Bridge' ? 0 : 1;
      const bExt = b.sw.mode === 'Bridge' ? 0 : 1;
      if (aExt !== bExt) return aExt - bExt;
      const aPin = Object.prototype.hasOwnProperty.call(layoutOrder.switches, a.sw.id)
        ? layoutOrder.switches[a.sw.id]
        : Number.MAX_SAFE_INTEGER;
      const bPin = Object.prototype.hasOwnProperty.call(layoutOrder.switches, b.sw.id)
        ? layoutOrder.switches[b.sw.id]
        : Number.MAX_SAFE_INTEGER;
      if (aPin !== bPin) return aPin - bPin;
      const mr = modeRank(a.sw) - modeRank(b.sw);
      if (mr !== 0) return mr;
      const dr = (isDefaultSw(a.sw) ? 0 : 1) - (isDefaultSw(b.sw) ? 0 : 1);
      if (dr !== 0) return dr;
      if (hostState.isLive) {
        return compareOrdinalIgnoreCase(a.sw.name, b.sw.name) || compareOrdinalIgnoreCase(a.sw.id, b.sw.id);
      }
      return a.origIdx - b.origIdx;
    })
    .map((x) => x.sw);
  const bridgedNicsOrdered = nics.filter((n) => bridgedNicIds.has(n.id));
  const bridgeShareSwitchesList = orderedSwitches.filter((sw) => sw.mode === 'Bridge' && sw.allowManagementOs);
  const shareBridgeCount = bridgeShareSwitchesList.length;

  const nicH = 88;
  const nicGap = 12;
  const swH = 64;
  const swGap = 18;
  const bridgeCorridorGap = 56;
  const vmHeadH = 43;
  const portH = 88;
  const portGap = 8;
  const vmPadBottom = 11;
  const vmGap = 14;
  const topPad = showColHeaders ? 46 : 24;
  const colHeadY = 12;
  const bottomPad = 24;

  const sortedSwitchHostPorts = [...switchHostPorts].sort((a, b) => {
    const ar = a.mode === 'Bridge' ? 0 : a.mode === 'NAT' ? 1 : 2;
    const br = b.mode === 'Bridge' ? 0 : b.mode === 'NAT' ? 1 : 2;
    return ar - br;
  });

  const hostPortsCenter = [
    ...sortedSwitchHostPorts.map((p, idx) => ({
      ...p,
      side: 'right',
      role: p.mode === 'Bridge' ? 'switch-share' : p.mode === 'NAT' && (!hostState.isLive || p.natSource) ? 'switch-nat' : 'switch-internal',
      _sortGroup: p.mode === 'Bridge' ? 0 : p.mode === 'NAT' ? 2 : 3,
      _sortIdx: idx
    })),
    ...directHostPorts.map((p, idx) => ({
      ...p,
      side: 'internal',
      role: 'direct-nic',
      _sortGroup: 1,
      _sortIdx: idx
    }))
  ]
    .sort((a, b) => {
      const am = Number.isFinite(a.metric) ? a.metric : Number.MAX_SAFE_INTEGER;
      const bm = Number.isFinite(b.metric) ? b.metric : Number.MAX_SAFE_INTEGER;
      return am - bm || a._sortGroup - b._sortGroup || a._sortIdx - b._sortIdx;
    })
    .map((p, idx) => ({
      ...p,
      ly: vmHeadH + idx * (portH + portGap) + Math.round(portH / 2)
    }));

  const natSourcePorts = hostPortsCenter.filter((p) => p.role === 'switch-nat');
  const exitRoutePorts = hostPortsCenter.filter((p) => p.hasDefaultRoute && Number.isFinite(p.metric));
  const liveRoutes = hostState.isLive ? exitRoutePorts.map(exit => ({
    exit, sources: natSourcePorts.filter(source => source.active && exit.active && source !== exit &&
      !exit.defaultRouteNextHop?.includes(':') && (source.natEngine === 'IcsShared' ? source.upstreamId === exit.interfaceId : true))
  })).filter(route => route.sources.length) : [];
  const hasRouteBus = hostState.isLive ? liveRoutes.length > 0 : natSourcePorts.length > 0 && exitRoutePorts.some(p => p.isPrimaryExit);
  const hostLeftPad = hasRouteBus ? 30 : 10;

  const gap1 = shareBridgeCount >= 3 ? 112 : 96;
  const col1X = 20;
  const hostColW = hasRouteBus ? 330 : 310;
  const bridgedNicW = 288;
  const bridgedNicX = col1X + hostLeftPad + 1;
  const swColX = col1X + hostColW + gap1;
  const swColW = 256;
  const gap2 = vmEntries.length >= 8 ? 156 : vmEntries.length >= 5 || orderedSwitches.length >= 6 ? 124 : 96;
  const vmColX = swColX + swColW + gap2;
  const vmColW = 310;
  const canvasW = vmColX + vmColW + 20;

  const hostPortCount = Math.max(1, hostPortsCenter.length);
  const hostHeight = vmHeadH + hostPortCount * portH + (hostPortCount - 1) * portGap + vmPadBottom;

  const internalRoutes = [];
  if (hostState.isLive) {
    for (const { exit, sources } of liveRoutes) {
      const x = hostLeftPad + 1;
      internalRoutes.push({
        id: `edge:host-route:${exit.id}`, portId: exit.id, sourceIds: sources.map(p => p.id),
        isPrimary: exit.isPrimaryExit, color: exit.isPrimaryExit ? '#00B7C3' : '#38BDF8',
        d: sources.map(p => `M ${x} ${p.ly} H 15 V ${exit.ly} H ${x}`).join(' '),
        sourceDots: sources.map(p => ({ x, y: p.ly })), endDot: { x, y: exit.ly }
      });
    }
  } else if (hasRouteBus) {
    const cardLeftX = hostLeftPad + 1;
    const busX = 15;
    const primaryExit = exitRoutePorts.find((p) => p.isPrimaryExit) || exitRoutePorts[0];
    const sourceYs = natSourcePorts.map((p) => p.ly);
    const trunkMinY = Math.min(...sourceYs, primaryExit.ly);
    const trunkMaxY = Math.max(...sourceYs, primaryExit.ly);
    const r = 6;
    const parts = [];
    natSourcePorts.forEach((src) => {
      const targetY = primaryExit.ly;
      if (Math.abs(targetY - src.ly) < 2) {
        parts.push(`M ${cardLeftX} ${src.ly} L ${busX} ${src.ly}`);
      } else {
        const sy = targetY > src.ly ? 1 : -1;
        parts.push(`M ${cardLeftX} ${src.ly} L ${busX + r} ${src.ly} Q ${busX} ${src.ly} ${busX} ${src.ly + r * sy}`);
      }
    });
    const lastSrcY = natSourcePorts[natSourcePorts.length - 1].ly;
    const primaryEntryOriginY = sourceYs.some((y) => y < primaryExit.ly) && sourceYs.some((y) => y > primaryExit.ly)
      ? trunkMinY + r
      : lastSrcY;
    const psy = primaryExit.ly >= primaryEntryOriginY ? 1 : -1;
    if (trunkMaxY - trunkMinY >= 2 * r) {
      parts.push(`M ${busX} ${trunkMinY + (trunkMinY === primaryExit.ly ? r : r)} L ${busX} ${trunkMaxY - r}`);
    }
    if (Math.abs(primaryExit.ly - lastSrcY) < 2 && natSourcePorts.length === 1) {
      parts.push(`M ${cardLeftX} ${lastSrcY} L ${cardLeftX} ${primaryExit.ly}`);
    } else {
      parts.push(`M ${busX} ${primaryExit.ly - r * psy} Q ${busX} ${primaryExit.ly} ${busX + r} ${primaryExit.ly} L ${cardLeftX} ${primaryExit.ly}`);
    }
    internalRoutes.push({
      id: `edge:host-route:${primaryExit.id}`,
      portId: primaryExit.id,
      isPrimary: true,
      color: '#00B7C3',
      sourceDots: natSourcePorts.map((s) => ({ x: cardLeftX, y: s.ly })),
      endDot: { x: cardLeftX, y: primaryExit.ly },
      d: parts.join(' ')
    });

    const aboveBackups = exitRoutePorts.filter((p) => p !== primaryExit && p.ly < trunkMinY).sort((a, b) => b.ly - a.ly);
    const belowBackups = exitRoutePorts.filter((p) => p !== primaryExit && p.ly > trunkMaxY).sort((a, b) => a.ly - b.ly);
    const midBackups = exitRoutePorts.filter((p) => p !== primaryExit && p.ly >= trunkMinY && p.ly <= trunkMaxY);
    const backupColor = '#38BDF8';

    let curAboveAnchor = trunkMinY;
    aboveBackups.forEach((bp) => {
      const startY = curAboveAnchor === trunkMinY && trunkMinY !== primaryExit.ly && !sourceYs.includes(trunkMinY)
        ? trunkMinY
        : curAboveAnchor;
      const d = `M ${busX} ${startY} L ${busX} ${bp.ly + r} Q ${busX} ${bp.ly} ${busX + r} ${bp.ly} L ${cardLeftX} ${bp.ly}`;
      internalRoutes.push({
        id: `edge:host-route:${bp.id}`,
        portId: bp.id,
        isPrimary: false,
        color: backupColor,
        endDot: { x: cardLeftX, y: bp.ly },
        d
      });
      curAboveAnchor = bp.ly;
    });

    let curBelowAnchor = trunkMaxY;
    belowBackups.forEach((bp) => {
      const d = `M ${busX} ${curBelowAnchor} L ${busX} ${bp.ly - r} Q ${busX} ${bp.ly} ${busX + r} ${bp.ly} L ${cardLeftX} ${bp.ly}`;
      internalRoutes.push({
        id: `edge:host-route:${bp.id}`,
        portId: bp.id,
        isPrimary: false,
        color: backupColor,
        endDot: { x: cardLeftX, y: bp.ly },
        d
      });
      curBelowAnchor = bp.ly;
    });

    midBackups.forEach((bp) => {
      const d = `M ${busX} ${bp.ly} L ${cardLeftX} ${bp.ly}`;
      internalRoutes.push({
        id: `edge:host-route:${bp.id}`,
        portId: bp.id,
        isPrimary: false,
        color: backupColor,
        endDot: { x: cardLeftX, y: bp.ly },
        d
      });
    });
  }

  const nicNodesCenter = [];
  let nicCurY = topPad;
  bridgedNicsOrdered.forEach((nic) => {
    nicNodesCenter.push({
      nodeId: `nic:${nic.id}`,
      nic,
      isDirect: false,
      icon: mediaIcons[nic.media] || '&#xE774;',
      mediaLabel: mediaLabels[nic.media] || t('网络适配器'),
      mediaColor: mediaColors[nic.media] || hostColor,
      x: bridgedNicX,
      y: nicCurY,
      w: bridgedNicW,
      h: nicH,
      portAnchorX: bridgedNicX + bridgedNicW,
      portAnchorY: nicCurY + Math.round(nicH / 2)
    });
    nicCurY += nicH + nicGap;
  });
  const lastBridgeNicBottom = bridgedNicsOrdered.length
    ? nicNodesCenter[nicNodesCenter.length - 1].y + nicH
    : topPad - 18;

  const nicNodeById = new Map(nicNodesCenter.map((n) => [n.nic.id, n]));
  const bridgeSwitches = orderedSwitches.filter((sw) => sw.mode === 'Bridge');
  const downstreamSwitches = orderedSwitches.filter((sw) => sw.mode !== 'Bridge');
  const bridgeSwitchNodes = [];
  let curY = topPad;
  bridgeSwitches.forEach((sw) => {
    const pairedNic = nicNodeById.get(bridgeBindings.get(sw.id)?.[0]);
    const swY = pairedNic ? Math.max(curY, pairedNic.y + Math.round((nicH - swH) / 2)) : curY;
    bridgeSwitchNodes.push({
      nodeId: `sw:${sw.id}`,
      sw,
      subText: '',
      footLeft: getSwitchFootLeft(sw),
      footTags: getSwitchFootTags(sw),
      modeLabel: getSwitchShortBadge(sw),
      modeColor: switchModeAccent(sw),
      portCount: 0,
      x: swColX,
      y: swY,
      w: swColW,
      h: swH,
      portInX: swColX,
      portInY: swY + Math.round(swH / 2),
      portOutX: swColX + swColW,
      portOutY: swY + Math.round(swH / 2)
    });
    curY = swY + swH + swGap;
  });
  const lastBridgeSwBottom = bridgeSwitchNodes.length
    ? bridgeSwitchNodes[bridgeSwitchNodes.length - 1].y + bridgeSwitchNodes[bridgeSwitchNodes.length - 1].h
    : topPad - 18;

  const naturalHostTopY = bridgeSwitchNodes.length
    ? Math.max(lastBridgeNicBottom + 18, lastBridgeSwBottom + 18)
    : topPad;
  const naturalDownstreamTopY = bridgeSwitchNodes.length
    ? Math.max(lastBridgeSwBottom + 28, naturalHostTopY + vmHeadH)
    : topPad;

  const downstreamStackSpan = downstreamSwitches.length
    ? downstreamSwitches.length * swH + (downstreamSwitches.length - 1) * swGap
    : 0;

  let finalHostTopY = naturalHostTopY;
  let downstreamStartY = naturalDownstreamTopY;

  curY = downstreamStartY;
  const downstreamSwitchNodes = [];
  downstreamSwitches.forEach((sw) => {
    const modeColor = switchModeAccent(sw);
    downstreamSwitchNodes.push({
      nodeId: `sw:${sw.id}`,
      sw,
      subText: '',
      footLeft: getSwitchFootLeft(sw),
      footTags: getSwitchFootTags(sw),
      modeLabel: getSwitchShortBadge(sw),
      modeColor,
      portCount: 0,
      x: swColX,
      y: curY,
      w: swColW,
      h: swH,
      portInX: swColX,
      portInY: curY + Math.round(swH / 2),
      portOutX: swColX + swColW,
      portOutY: curY + Math.round(swH / 2)
    });
    curY += swH + swGap;
  });
  const switchNodesCenter = [...bridgeSwitchNodes, ...downstreamSwitchNodes];

  const hostNodeCenter = {
    nodeId: 'host-os',
    kind: 'host',
    name: t('宿主机 OS'),
    running: true,
    color: hostColor,
    hasRouteBus,
    internalRoutes,
    x: col1X,
    y: finalHostTopY,
    w: hostColW,
    h: hostHeight,
    ports: hostPortsCenter.map((p, idx) => ({
      ...p,
      anchorX: col1X + hostColW - 11,
      anchorY: finalHostTopY + vmHeadH + idx * (portH + portGap) + Math.round(portH / 2)
    }))
  };

  const vmEntriesCenter = vmEntries
    .map((entry, origIdx) => {
      const sortedPorts = entry.ports
        .map((p, pIdx) => ({ p, pIdx }))
        .sort((a, b) => {
          const aKey = `${entry.nodeId}::${a.p.id}`;
          const bKey = `${entry.nodeId}::${b.p.id}`;
          const aPin = Object.prototype.hasOwnProperty.call(layoutOrder.ports, aKey)
            ? layoutOrder.ports[aKey]
            : Number.MAX_SAFE_INTEGER;
          const bPin = Object.prototype.hasOwnProperty.call(layoutOrder.ports, bKey)
            ? layoutOrder.ports[bKey]
            : Number.MAX_SAFE_INTEGER;
          if (aPin !== bPin) return aPin - bPin;
          if (hostState.isLive) {
            return compareOrdinalIgnoreCase(a.p.name, b.p.name) || compareOrdinalIgnoreCase(a.p.id, b.p.id);
          }
          return a.pIdx - b.pIdx;
        })
        .map((x) => x.p);
      const portCount = Math.max(1, sortedPorts.length);
      return {
        ...entry,
        ports: sortedPorts,
        _origIdx: origIdx,
        height: vmHeadH + portCount * portH + (portCount - 1) * portGap + vmPadBottom
      };
    })
    .sort((a, b) => {
      const aPin = Object.prototype.hasOwnProperty.call(layoutOrder.vms, a.nodeId)
        ? layoutOrder.vms[a.nodeId]
        : Number.MAX_SAFE_INTEGER;
      const bPin = Object.prototype.hasOwnProperty.call(layoutOrder.vms, b.nodeId)
        ? layoutOrder.vms[b.nodeId]
        : Number.MAX_SAFE_INTEGER;
      if (aPin !== bPin) return aPin - bPin;
      if (hostState.isLive) {
        return compareOrdinalIgnoreCase(a.name, b.name) || compareOrdinalIgnoreCase(a.nodeId, b.nodeId);
      }
      return a._origIdx - b._origIdx;
    });
  orderedSwitches.forEach((sw) => {
    if (!Object.prototype.hasOwnProperty.call(layoutOrder.switches, sw.id)) {
      layoutOrder.switches[sw.id] = layoutOrder.nextSwitch++;
    }
  });
  vmEntriesCenter.forEach((entry) => {
    if (!Object.prototype.hasOwnProperty.call(layoutOrder.vms, entry.nodeId)) {
      layoutOrder.vms[entry.nodeId] = layoutOrder.nextVm++;
    }
    entry.ports.forEach((p) => {
      const key = `${entry.nodeId}::${p.id}`;
      if (!Object.prototype.hasOwnProperty.call(layoutOrder.ports, key)) {
        layoutOrder.ports[key] = layoutOrder.nextPort++;
      }
    });
  });
  const vmSpan = vmEntriesCenter.length
    ? vmEntriesCenter.reduce((s, r) => s + r.height, 0) + Math.max(0, vmEntriesCenter.length - 1) * vmGap
    : 88;
  const switchesSpan = switchNodesCenter.length
    ? switchNodesCenter[switchNodesCenter.length - 1].y + switchNodesCenter[switchNodesCenter.length - 1].h - topPad
    : hostHeight;
  const leftColsMaxBottom = Math.max(
    nicNodesCenter.length ? nicNodesCenter[nicNodesCenter.length - 1].y + nicNodesCenter[nicNodesCenter.length - 1].h : topPad,
    hostNodeCenter.y + hostNodeCenter.h,
    switchNodesCenter.length ? switchNodesCenter[switchNodesCenter.length - 1].y + switchNodesCenter[switchNodesCenter.length - 1].h : topPad
  );
  const leftColsSpan = leftColsMaxBottom - topPad;
  const shiftColumnY = (colNodes, dy) => {
    if (!dy) return;
    colNodes.forEach((n) => {
      n.y += dy;
      if (Number.isFinite(n.portAnchorY)) n.portAnchorY += dy;
      if (Number.isFinite(n.portInY)) n.portInY += dy;
      if (Number.isFinite(n.portOutY)) n.portOutY += dy;
    });
  };

  let emptySwY = topPad;
  let emptyVmY = topPad;
  let rightStartY = topPad + Math.max(0, Math.round((leftColsSpan - vmSpan) / 2));

  if (bridgeSwitchNodes.length === 0) {
    const maxAllSpan = Math.max(hostHeight, switchesSpan, vmSpan, 88);
    const hostShift = Math.max(0, Math.round((maxAllSpan - hostHeight) / 2));
    const swShift = Math.max(0, Math.round((maxAllSpan - switchesSpan) / 2));
    if (hostShift > 0) {
      hostNodeCenter.y += hostShift;
      hostNodeCenter.ports.forEach((p) => {
        p.anchorY += hostShift;
      });
    }
    shiftColumnY(switchNodesCenter, swShift);
    const emptyCenterY = topPad + Math.max(0, Math.round((maxAllSpan - 88) / 2));
    emptySwY = emptyCenterY;
    emptyVmY = emptyCenterY;
    rightStartY = topPad + Math.max(0, Math.round((maxAllSpan - vmSpan) / 2));
  } else if (vmSpan > leftColsSpan) {
    const leftShiftY = Math.round((vmSpan - leftColsSpan) / 2);
    shiftColumnY(nicNodesCenter, leftShiftY);
    hostNodeCenter.y += leftShiftY;
    hostNodeCenter.ports.forEach((p) => {
      p.anchorY += leftShiftY;
    });
    shiftColumnY(switchNodesCenter, leftShiftY);
    emptySwY = topPad + leftShiftY;
    rightStartY = topPad;
  } else if (vmEntriesCenter.length === 0) {
    emptyVmY = topPad + Math.max(0, Math.round((Math.max(leftColsSpan, switchesSpan) - 88) / 2));
  }
  curY = rightStartY;
  const rightNodesCenter = vmEntriesCenter.map((entry) => {
    const entryTopY = curY;
    const builtPorts = entry.ports.map((p, idx) => ({
      ...p,
      anchorX: vmColX + 11,
      anchorY: entryTopY + vmHeadH + idx * (portH + portGap) + Math.round(portH / 2)
    }));
    curY += entry.height + vmGap;
    return {
      ...entry,
      ports: builtPorts,
      x: vmColX,
      y: entryTopY,
      w: vmColW,
      h: entry.height
    };
  });

  const edgesCenter = [];
  const bridgeShareNodes = switchNodesCenter.filter((s) => s.sw.mode === 'Bridge' && s.sw.allowManagementOs);
  const bridgeStackBottom = bridgeSwitchNodes.length
    ? Math.max(...bridgeSwitchNodes.map((b) => b.y + b.h))
    : topPad;
  switchNodesCenter.forEach((swNode) => {
    const { sw } = swNode;
    if (sw.mode === 'Bridge') {
      for (const boundId of bridgeBindings.get(sw.id) || []) {
        const matchedNic = nicNodeById.get(boundId);
        if (!matchedNic) continue;
        edgesCenter.push({
          id: `edge:${matchedNic.nodeId}:${swNode.nodeId}`,
          fromId: matchedNic.nodeId,
          toId: swNode.nodeId,
          x1: matchedNic.portAnchorX,
          y1: matchedNic.portAnchorY,
          x2: swNode.portInX,
          y2: swNode.portInY,
          kind: 'bridge',
          color: isFluent && edgeMode === 'consumer-color' ? guestColor : swNode.modeColor,
          active: matchedNic.nic.linkUp,
          label: ''
        });
      }
      for (const hostSharePort of hostNodeCenter.ports.filter(p => p.switchId === sw.id)) {
        const tapIdx = Math.max(0, bridgeShareNodes.indexOf(swNode));
        edgesCenter.push({
          id: `edge:${swNode.nodeId}:${hostSharePort.id}`,
          fromId: swNode.nodeId,
          toId: hostNodeCenter.nodeId,
          toPortId: hostSharePort.id,
          x1: swNode.portInX,
          y1: swNode.y + Math.round(swNode.h * 0.78),
          x2: hostSharePort.anchorX,
          y2: hostSharePort.anchorY,
          tapIdx,
          kind: 'switch-to-host',
          color: hostColor,
          active: hostSharePort.active,
          label: ''
        });
      }
    } else {
      for (const hostPort of hostNodeCenter.ports.filter(p => p.switchId === sw.id)) {
        edgesCenter.push({
          id: hostState.isLive ? `edge:${hostPort.id}:${swNode.nodeId}` : `edge:${hostNodeCenter.nodeId}:${swNode.nodeId}`,
          fromId: hostNodeCenter.nodeId,
          fromPortId: hostPort.id,
          toId: swNode.nodeId,
          x1: hostPort.anchorX,
          y1: hostPort.anchorY,
          x2: swNode.portInX,
          y2: swNode.portInY,
          kind: hostPort.role === 'switch-nat' ? 'host-nat-out' : 'host-internal',
          color: swNode.modeColor || hostColor,
          active: hostPort.active,
          label: ''
        });
      }
    }

    const vmTargets = [];
    rightNodesCenter.forEach((rNode) => {
      rNode.ports.forEach((p) => {
        if (p.isConnected && p.switchId === sw.id) vmTargets.push({ rightNode: rNode, port: p });
      });
    });
    swNode.portCount = hostNodeCenter.ports.filter(p => p.switchId === sw.id).length + vmTargets.length;
    vmTargets.forEach((t, idx) => {
      const count = vmTargets.length;
      const spread = count > 1 ? ((idx / (count - 1)) - 0.5) * 28 : 0;
      const isActive = t.rightNode.running;
      const y1 = Math.round(swNode.portOutY + spread);
      edgesCenter.push({
        id: `edge:${swNode.nodeId}:${t.port.id}`,
        fromId: swNode.nodeId,
        toId: t.rightNode.nodeId,
        toPortId: t.port.id,
        x1: swNode.portOutX,
        y1,
        x2: t.port.anchorX,
        y2: t.port.anchorY,
        kind: isActive ? 'vm-live' : 'vm-off',
        color: edgeMode === 'consumer-color'
          ? t.rightNode.color
          : swNode.modeColor,
        active: isActive,
        label: ''
      });
    });
  });

  const placeholders = [];
  if (switchNodesCenter.length === 0) {
    placeholders.push({ nodeId: 'empty:sw', title: (hostState.isLive && hostState.networkIssue) || t('当前宿主机未配置任何虚拟交换机'), sub: '', x: swColX, y: emptySwY, w: swColW, h: 88 });
  }
  if (rightNodesCenter.length === 0) {
    placeholders.push({ nodeId: 'empty:vm', title: (!hostState.isLive && activeStressVms) ? t('暂无虚拟机') : t('无虚拟机'), sub: '', x: vmColX, y: emptyVmY, w: vmColW, h: 88 });
  }

  const centerBoundsNodes = [...nicNodesCenter, hostNodeCenter, ...switchNodesCenter, ...rightNodesCenter, ...placeholders];
  const maxSpan = Math.max(
    nicNodesCenter.length ? nicNodesCenter[nicNodesCenter.length - 1].y + nicNodesCenter[nicNodesCenter.length - 1].h - topPad : 88,
    switchNodesCenter.length ? switchNodesCenter[switchNodesCenter.length - 1].y + switchNodesCenter[switchNodesCenter.length - 1].h - topPad : 88,
    hostNodeCenter.y + hostNodeCenter.h - topPad,
    rightNodesCenter.length ? rightNodesCenter[rightNodesCenter.length - 1].y + rightNodesCenter[rightNodesCenter.length - 1].h - topPad : 88
  );
  const centerBounds = {
    minX: Math.min(...centerBoundsNodes.map((n) => n.x)),
    maxX: Math.max(...centerBoundsNodes.map((n) => n.x + n.w)),
    minY: Math.min(...centerBoundsNodes.map((n) => n.y), showColHeaders ? colHeadY : Infinity),
    maxY: Math.max(...centerBoundsNodes.map((n) => n.y + n.h))
  };

  return {
    layoutMode: 'host-center',
    cardStyle,
    edgeMode,
    chromeMode,
    isFluent,
    showColHeaders,
    cols: [
      { title: t('宿主机与桥接接入'), count: nicNodesCenter.length + hostNodeCenter.ports.length, x: col1X, w: hostColW },
      { title: t('虚拟交换机'), count: switchNodesCenter.length, x: swColX, w: swColW },
      { title: t('虚拟机'), count: rightNodesCenter.length, x: vmColX, w: vmColW }
    ],
    colHeadY,
    canvasW,
    canvasH: Math.max(centerBounds.maxY + bottomPad, topPad + maxSpan + bottomPad),
    bounds: centerBounds,
    nicNodes: nicNodesCenter,
    hostNode: hostNodeCenter,
    switchNodes: switchNodesCenter,
    rightNodes: rightNodesCenter,
    placeholders,
    edges: edgesCenter
  };
}

export function computeHostTopoFocusSets(topo, focusId) {
  if (!focusId) return null;
  const activeNodes = new Set([focusId]);
  const activeEdges = new Set();
  const secondaryNodes = new Set();
  const secondaryEdges = new Set();

  const portOwner = new Map();
  const portSide = new Map();
  (topo.hostNode?.ports || []).forEach((p) => {
    portOwner.set(p.id, topo.hostNode.nodeId);
    portSide.set(p.id, p.side || 'right');
  });
  (topo.rightNodes || []).forEach((r) => {
    (r.ports || []).forEach((p) => {
      portOwner.set(p.id, r.nodeId);
      portSide.set(p.id, 'vm');
    });
  });

  const recordEdge = (e, asSecondary = false) => {
    const edgeSet = asSecondary ? secondaryEdges : activeEdges;
    const nodeSet = asSecondary ? secondaryNodes : activeNodes;
    edgeSet.add(e.id);
    nodeSet.add(e.fromId);
    nodeSet.add(e.toId);
    if (e.fromPortId) nodeSet.add(e.fromPortId);
    if (e.toPortId) nodeSet.add(e.toPortId);
  };

  const walkDirected = (startId, direction, initialStop = false, firstHopFilter = null, asSecondary = false) => {
    const queue = [{ id: startId, stopForward: initialStop, isFirst: true }];
    const visited = new Set([`${direction}:${asSecondary ? 's' : 'p'}:${startId}`]);
    while (queue.length) {
      const { id: cur, stopForward, isFirst } = queue.shift();
      if (!isFirst && cur === 'host-os') continue;
      if (direction === 'forward' && stopForward) continue;
      topo.edges.forEach((e) => {
        if (direction === 'forward' && e.fromId === cur) {
          if (isFirst && firstHopFilter && !firstHopFilter(e)) return;
          recordEdge(e, asSecondary);
          const nextKey = `${direction}:${asSecondary ? 's' : 'p'}:${e.toId}`;
          if (!visited.has(nextKey)) {
            visited.add(nextKey);
            queue.push({ id: e.toId, stopForward: e.kind === 'switch-to-host', isFirst: false });
          }
        } else if (direction === 'backward' && e.toId === cur) {
          if (isFirst && firstHopFilter && !firstHopFilter(e)) return;
          recordEdge(e, asSecondary);
          const nextKey = `${direction}:${asSecondary ? 's' : 'p'}:${e.fromId}`;
          if (!visited.has(nextKey)) {
            visited.add(nextKey);
            queue.push({ id: e.fromId, stopForward: false, isFirst: false });
          }
        }
      });
    }
  };

  const traceHostNatUpstream = () => {
    const routes = topo.hostNode?.internalRoutes || [];
    const exitPorts = (topo.hostNode?.ports || []).filter(p => p.hasDefaultRoute && routes.some(route =>
      route.portId === p.id && (!route.sourceIds || route.sourceIds.some(id => activeNodes.has(id)))));
    exitPorts.forEach((p) => {
      const asSecondary = !p.isPrimaryExit;
      (asSecondary ? secondaryNodes : activeNodes).add(p.id);
      (asSecondary ? secondaryEdges : activeEdges).add(`edge:host-route:${p.id}`);
      if (p.role === 'switch-share') {
        walkDirected(
          'host-os',
          'backward',
          false,
          (edge) => edge.kind === 'switch-to-host' && edge.toPortId === p.id,
          asSecondary
        );
      }
    });
  };

  const demoteAndTraceHostNatUpstream = () => {
    const touchedNat = topo.edges.some(
      (e) => activeEdges.has(e.id) && e.fromId === 'host-os' && e.kind === 'host-nat-out'
    );
    if (!touchedNat || !activeNodes.has('host-os')) return;
    [...activeEdges].forEach((eid) => {
      const edgeObj = topo.edges.find((item) => item.id === eid);
      if (
        edgeObj &&
        (edgeObj.kind === 'switch-to-host' ||
          (edgeObj.kind === 'bridge' &&
            !topo.edges.some((other) => activeEdges.has(other.id) && other.fromId === edgeObj.toId && other.kind !== 'switch-to-host')))
      ) {
        activeEdges.delete(eid);
        if (edgeObj.toPortId && edgeObj.toPortId !== focusId) activeNodes.delete(edgeObj.toPortId);
      }
    });
    (topo.edges || []).forEach((e) => {
      if (e.kind !== 'switch-to-host' && e.kind !== 'bridge') return;
      const nid = e.fromId;
      if (
        nid !== focusId &&
        !topo.switchNodes.some((s) => s.nodeId === nid && activeEdges.has(`edge:${s.nodeId}:${focusId}`)) &&
        !topo.edges.some((other) => activeEdges.has(other.id) && other.fromId === nid && other.kind !== 'switch-to-host' && other.kind !== 'bridge')
      ) {
        activeNodes.delete(nid);
      }
    });
    traceHostNatUpstream();
  };

  const ownerId = portOwner.get(focusId);
  if (ownerId) {
    activeNodes.add(ownerId);
    const touching = topo.edges.filter((e) => e.fromPortId === focusId || e.toPortId === focusId);
    const side = portSide.get(focusId);
    if (ownerId === 'host-os') {
      const hostPort = topo.hostNode.ports.find(p => p.id === focusId);
      const route = hostPort?.hasDefaultRoute && topo.hostNode.internalRoutes.find(r => r.portId === focusId);
      if (route) {
        activeEdges.add(route.id);
        walkDirected('host-os', 'forward', false, edge => edge.kind === 'host-nat-out' &&
          (!route.sourceIds || route.sourceIds.includes(edge.fromPortId)));
      }
      if (side === 'internal') {
        return { activeNodes, activeEdges, secondaryNodes, secondaryEdges, isPortFocus: true, focusedPortId: focusId, focusedPortOwner: ownerId };
      }
    }
    touching.forEach((e) => {
      recordEdge(e);
      if (e.toPortId === focusId) {
        if (e.fromId === 'host-os') {
          activeNodes.add(e.fromPortId || '');
          if (e.kind === 'host-nat-out') traceHostNatUpstream();
        } else {
          walkDirected(e.fromId, 'backward', false, null, false);
        }
      }
      if (e.fromPortId === focusId) {
        walkDirected(e.toId, 'forward', e.kind === 'switch-to-host');
      }
    });
    if (side === 'vm') demoteAndTraceHostNatUpstream();
    return { activeNodes, activeEdges, secondaryNodes, secondaryEdges, isPortFocus: true, focusedPortId: focusId, focusedPortOwner: ownerId };
  }

  if (focusId === 'host-os') {
    (topo.hostNode?.ports || []).forEach((p) => activeNodes.add(p.id));
    walkDirected(focusId, 'forward');
    walkDirected(focusId, 'backward');
    traceHostNatUpstream();
  } else {
    const matchedVm = (topo.rightNodes || []).find((r) => r.nodeId === focusId);
    if (matchedVm) (matchedVm.ports || []).forEach((p) => activeNodes.add(p.id));
    walkDirected(focusId, 'forward');
    walkDirected(focusId, 'backward', false, null, false);
    demoteAndTraceHostNatUpstream();
  }
  return { activeNodes, activeEdges, secondaryNodes, secondaryEdges, isPortFocus: false, focusedPortId: null, focusedPortOwner: null };
}

function ensureHostTopoLayoutOrder() {
  if (!hostState.topoLayoutOrder || typeof hostState.topoLayoutOrder !== 'object') {
    hostState.topoLayoutOrder = {
      switches: {},
      vms: {},
      ports: {},
      nextSwitch: 0,
      nextVm: 0,
      nextPort: 0
    };
  }
  return hostState.topoLayoutOrder;
}

export function resetHostTopoLayoutOrder() {
  hostState.topoLayoutOrder = null;
}
