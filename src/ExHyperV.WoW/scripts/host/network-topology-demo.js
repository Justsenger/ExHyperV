import { HOST_VM_CPU_ALLOCATIONS, INITIAL_NICS, INITIAL_SWITCHES, hostState } from './state.js';
import { t, tk } from '../i18n.js';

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

export { VM_NET_PORT_MOCK_META };
