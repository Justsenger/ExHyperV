import { t, tf, tk } from '../i18n.js';
import { formatNoticePayload, noticeSeverity } from '../notice-modal.js';
import { VM_PATH_PRESETS as UNIFIED_VM_PATH_PRESETS } from '../vm-storage-defaults.js';

export const hostRuntime = {
  hostActionHandler: null,
  hostFsPickerHandler: null,
  onHostRenderCallback: null,
  onHostFullscreenChangeCallback: null,
  renderHostAndNetworkPages: () => {}
};

export const HOST_SYS = {
  os: tk('Windows 11 专业工作站版 (Build 28000)'),
  arch: 'ARM64',
  hostName: 'SURFACE-PRO-11',
  uptime: tk('3 天 14:49:43'),
  cpu: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz',
  cpuShort: 'Snapdragon X Elite',
  cores: 12,
  threads: 12,
  baseClock: '3.40 GHz',
  curClock: '3.42 GHz',
  numaNodes: 1,
  memoryGb: 16,
  usedMemoryGb: 9.4,
  cpuPct: 18,
  cpuHistory: [15, 20, 17, 24, 19, 21, 18],
  coreHistories: Array.from({ length: 12 }, (_, i) => {
    const base = 10 + ((i * 7) % 28);
    return [base - 4, base + 5, base - 2, base + 8, base + 2, base + 4, base];
  }),
  memHistory: [54, 56, 58, 57, 59, 58, 59],
  memPct: 59,
  memNote: tk('物理内存 16 GB'),
  memSpec: 'LPDDR5 8448 MT/s',
  runningVmCount: 2,
  totalVmCount: 3,
  vmAllocatedRamGb: 6.0,
  vmAllocatedVcpu: 12
};

export const SCHEDULER_OPTIONS = [
  { value: 'Classic', get label() { return t('经典'); }, get fullLabel() { return t('经典调度器'); } },
  { value: 'Core', get label() { return t('核心'); }, get fullLabel() { return t('核心调度器'); } },
  { value: 'Root', get label() { return t('根'); }, get fullLabel() { return t('根调度器'); } }
];

export function getSchedulerLabel(value, full = false) {
  const opt = SCHEDULER_OPTIONS.find((o) => o.value === value);
  if (!opt) return value || '';
  return full ? opt.fullLabel : opt.label;
}

const UNIFIED_VM_PATH_STORAGE_KEY = 'exhyperv.unifiedVmPath';

export { UNIFIED_VM_PATH_PRESETS };

function readPersistedUnifiedVmPath() {
  try {
    const val = typeof localStorage !== 'undefined' ? localStorage.getItem(UNIFIED_VM_PATH_STORAGE_KEY) : '';
    return val ? val.trim() : '';
  } catch {
    return '';
  }
}

export function writePersistedUnifiedVmPath(path) {
  try {
    if (typeof localStorage !== 'undefined' && path) {
      localStorage.setItem(UNIFIED_VM_PATH_STORAGE_KEY, path);
    }
  } catch {
    // Ignore storage errors inside restricted sandboxes.
  }
}

export function resolveInitialUnifiedVmPath() {
  return readPersistedUnifiedVmPath() || UNIFIED_VM_PATH_PRESETS[0];
}

export const INITIAL_NICS = [
  {
    id: 'nic-eth',
    name: tk('以太网'),
    media: 'wired',
    canBridge: true,
    mediaNote: tk('有线以太网，支持 Bridge / NAT'),
    description: 'Intel(R) Ethernet Controller I226-V',
    linkUp: true,
    speed: '2.5 Gbps',
    ipv4: '',
    mac: 'A8-A1-59-7B-2C-10',
    metric: 25,
    hasDefaultRoute: true,
    boundSwitch: 'External vSwitch (Bridge)',
    sendRate: '2.0 Mbps',
    recvRate: '8.4 Mbps',
    sendPts: [14, 22, 18, 28, 22, 26, 20],
    recvPts: [26, 40, 34, 52, 42, 48, 40]
  },
  {
    id: 'nic-eth-2',
    name: tk('以太网 2'),
    media: 'wired',
    canBridge: true,
    mediaNote: tk('万兆有线网口，支持外部直通桥接'),
    description: 'Intel(R) X550 10GbE Dual Port',
    linkUp: true,
    speed: '10 Gbps',
    ipv4: '',
    mac: 'A8-A1-59-7B-2C-11',
    metric: 30,
    hasDefaultRoute: false,
    boundSwitch: 'External Dedicated (Bridge)',
    sendRate: '4.4 Mbps',
    recvRate: '17.8 Mbps',
    sendPts: [14, 22, 18, 30, 24, 28, 22],
    recvPts: [28, 42, 34, 56, 46, 52, 44]
  },
  {
    id: 'nic-wifi',
    name: 'WLAN',
    media: 'wifi',
    canBridge: true,
    mediaNote: tk('802.11 Wi-Fi，Msvm_WiFiPort 可桥接'),
    description: 'Qualcomm FastConnect 7800 Wi-Fi 7',
    linkUp: true,
    speed: '1.2 Gbps',
    ipv4: '192.168.1.108',
    mac: '4C-D5-77-9A-12-E4',
    metric: 35,
    hasDefaultRoute: true,
    boundSwitch: tk('空闲（可桥接 / NAT）'),
    sendRate: '180 Kbps',
    recvRate: '640 Kbps',
    sendPts: [6, 9, 7, 14, 10, 12, 9],
    recvPts: [14, 20, 16, 28, 22, 24, 19]
  },
  {
    id: 'nic-cell',
    name: tk('手机网络'),
    media: 'cellular',
    canBridge: false,
    mediaNote: tk('蜂窝移动网络 (MBIM)，不可桥接（仅 NAT），按流量计费'),
    description: 'Qualcomm Snapdragon Cellular Modem',
    linkUp: true,
    speed: '420 Mbps',
    ipv4: '10.168.42.19',
    mac: tk('---（Raw IP 无二层 MAC）'),
    metric: 280,
    hasDefaultRoute: true,
    boundSwitch: tk('Default Switch 自动路由备选'),
    sendRate: '24 Kbps',
    recvRate: '96 Kbps',
    sendPts: [2, 3, 2, 5, 3, 4, 2],
    recvPts: [5, 8, 6, 12, 9, 10, 7]
  },
  {
    id: 'nic-tun',
    name: 'Clash TUN',
    media: 'tunnel',
    canBridge: false,
    mediaNote: tk('虚拟隧道，不可桥接，可承载宿主路由'),
    description: 'Meta / Wintun Userspace Tunnel',
    linkUp: true,
    speed: tk('虚拟隧道'),
    ipv4: '198.18.0.1',
    mac: tk('---（无物理 MAC）'),
    metric: 5,
    hasDefaultRoute: true,
    boundSwitch: tk('宿主路由 / NAT 代理出口'),
    sendRate: '1.4 Mbps',
    recvRate: '6.2 Mbps',
    sendPts: [10, 16, 13, 21, 17, 19, 15],
    recvPts: [24, 38, 30, 48, 40, 44, 36]
  }
];

export const INITIAL_SWITCHES = [
  {
    id: 'sw-ext',
    name: 'External vSwitch',
    provider: 'WMI',
    switchKind: 'External',
    mode: 'Bridge',
    natEngine: 'None',
    subnetPrefix: null,
    allowManagementOs: true,
    upstream: 'Intel(R) Ethernet Controller I226-V',
    hostIpv4: '192.168.1.100',
    hostMetric: 25,
    hostHasDefaultRoute: true,
    hostSendRate: '184 Kbps',
    hostRecvRate: '428 Kbps',
    sendRate: '2.0 Mbps',
    recvRate: '8.4 Mbps',
    sendPts: [18, 34, 24, 58, 30, 42, 36],
    recvPts: [36, 78, 44, 88, 52, 74, 62],
    endpoints: ['ubuntu-dev', 'win11-arm64'],
    expanded: true
  },
  {
    id: 'sw-ext-vm',
    name: 'External Dedicated',
    provider: 'WMI',
    switchKind: 'External',
    mode: 'Bridge',
    natEngine: 'None',
    subnetPrefix: null,
    allowManagementOs: false,
    upstream: 'Intel(R) X550 10GbE Dual Port',
    hostIpv4: '',
    sendRate: '4.4 Mbps',
    recvRate: '17.8 Mbps',
    sendPts: [16, 24, 20, 34, 28, 30, 26],
    recvPts: [32, 48, 40, 64, 52, 58, 48],
    endpoints: ['win11-arm64'],
    expanded: false
  },
  {
    id: 'sw-default',
    name: 'Default Switch',
    provider: 'HCN',
    hcnType: 'ICS',
    hcnFeatures: tk('DHCP / DNS 代理'),
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'HcnManaged',
    subnetPrefix: '172.30.240.0/20',
    allowManagementOs: true,
    upstream: tk('宿主 HCN 动态共享出口'),
    hostIpv4: '172.30.240.1',
    sendRate: '400 Kbps',
    recvRate: '1.6 Mbps',
    sendPts: [6, 9, 8, 14, 11, 12, 10],
    recvPts: [12, 18, 15, 24, 20, 22, 18],
    endpoints: ['ubuntu-dev', 'win11-arm64'],
    expanded: false
  },
  {
    id: 'sw-wsl',
    name: 'WSL (Hyper-V firewall)',
    provider: 'HCN',
    hcnType: 'ICS',
    hcnFeatures: tk('DHCP / DNS 代理 / Hyper-V 防火墙'),
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'HcnManaged',
    subnetPrefix: '172.24.160.0/20',
    allowManagementOs: true,
    upstream: tk('WSL2 托管动态共享出口'),
    hostIpv4: '172.24.160.1',
    sendRate: '120 Kbps',
    recvRate: '540 Kbps',
    sendPts: [4, 7, 5, 9, 6, 8, 6],
    recvPts: [9, 14, 11, 18, 13, 16, 12],
    endpoints: [],
    expanded: false
  },
  {
    id: 'sw-winnat',
    name: 'Dev WinNat',
    provider: 'WMI',
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'WinNat',
    subnetPrefix: '192.168.50.0/24',
    allowManagementOs: true,
    upstream: tk('宿主 WinNat 规则转发'),
    hostIpv4: '192.168.50.1',
    sendRate: '280 Kbps',
    recvRate: '1.1 Mbps',
    sendPts: [8, 12, 10, 16, 13, 15, 12],
    recvPts: [16, 24, 19, 30, 25, 28, 22],
    endpoints: ['test'],
    expanded: false
  },
  {
    id: 'sw-ics',
    name: 'ICS Shared Net',
    provider: 'WMI',
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'IcsShared',
    subnetPrefix: '192.168.137.0/24',
    allowManagementOs: true,
    upstream: 'Qualcomm Snapdragon Cellular Modem',
    hostIpv4: '192.168.137.1',
    sendRate: '420 Kbps',
    recvRate: '2.1 Mbps',
    sendPts: [6, 10, 8, 15, 12, 13, 10],
    recvPts: [14, 22, 18, 28, 22, 24, 20],
    endpoints: ['test'],
    expanded: false
  },
  {
    id: 'sw-internal',
    name: 'Host-Only Lab',
    provider: 'WMI',
    switchKind: 'Internal',
    mode: 'Isolated',
    natEngine: 'None',
    subnetPrefix: null,
    allowManagementOs: true,
    upstream: tk('宿主与虚拟机二层互通'),
    hostIpv4: '10.20.0.1',
    hostSendRate: '2.1 Mbps',
    hostRecvRate: '1.8 Mbps',
    sendRate: '3.9 Mbps',
    recvRate: '3.9 Mbps',
    sendPts: [12, 18, 15, 24, 20, 22, 18],
    recvPts: [12, 18, 15, 24, 20, 22, 18],
    endpoints: ['test'],
    expanded: false
  },
  {
    id: 'sw-iso',
    name: 'Lab Isolated',
    provider: 'WMI',
    switchKind: 'Private',
    mode: 'Isolated',
    natEngine: 'None',
    subnetPrefix: null,
    allowManagementOs: false,
    upstream: tk('仅虚拟机之间二层互通'),
    hostIpv4: '',
    sendRate: '12.6 Mbps',
    recvRate: '12.6 Mbps',
    sendPts: [18, 28, 22, 36, 30, 34, 29],
    recvPts: [18, 28, 22, 36, 30, 34, 29],
    endpoints: ['test', 'win11-arm64'],
    expanded: false
  }
];

export const INITIAL_GPUS = [
  {
    id: 'gpu-0',
    deviceKind: 'gpu',
    name: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    manu: 'Qualcomm Incorporated',
    vendor: 'Qualcomm Incorporated',
    vram: '128 MB',
    driver: '31.0.170.0',
    instanceId: 'ACPI\\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\\0',
    partitionable: true,
    assignedVms: ['test', 'win11-arm64'],
    pct: 14,
    pts3d: [10, 14, 19, 15, 18, 14],
    ptsCopy: [2, 4, 5, 3, 4, 4],
    ptsEnc: [0, 0, 0, 0, 0, 0],
    ptsDec: [4, 6, 9, 5, 7, 6]
  },
  {
    id: 'npu-0',
    deviceKind: 'npu',
    name: 'Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU',
    manu: 'Qualcomm Technologies, Inc.',
    vendor: 'Qualcomm Technologies, Inc.',
    vram: '0 MB',
    driver: '30.0.225.10000',
    instanceId: 'ACPI\\QCOM0D0A\\2&DABA3FF&0',
    partitionable: true,
    assignedVms: ['test'],
    pct: 12,
    pts3d: [6, 10, 14, 11, 13, 12],
    ptsCopy: [0, 0, 0, 0, 0, 0],
    ptsEnc: [0, 0, 0, 0, 0, 0],
    ptsDec: [0, 0, 0, 0, 0, 0],
    mockHost: { d3: 4, copy: 0, enc: 0, dec: 0 },
    mockVmProfiles: [{ d3: 8, copy: 0, enc: 0, dec: 0 }]
  }
];

const INITIAL_DISKS = [
  {
    number: 0,
    name: 'WDC CH SN530 SDBPTPZ-1T00-1024',
    sizeText: '867.0 GB',
    serial: '21481E801024',
    path: '\\\\.\\PhysicalDrive0',
    status: tk('系统盘（不可直通）'),
    offline: false,
    readOnly: false,
    canPassthrough: false,
    pct: 4,
    readRate: '18.4 MB/s',
    writeRate: '6.2 MB/s',
    readPts: [8, 14, 12, 22, 16, 18],
    writePts: [4, 6, 5, 9, 7, 6]
  },
  {
    number: 1,
    name: 'WDC WD_BLACK SN850X 2TB',
    sizeText: '1,863.0 GB',
    serial: 'WD-WCC6Y4K8921A',
    path: '\\\\.\\PhysicalDrive1',
    status: tk('虚拟磁盘数据盘'),
    offline: false,
    readOnly: false,
    canPassthrough: false,
    pct: 14,
    readRate: '46.8 MB/s',
    writeRate: '22.4 MB/s',
    readPts: [22, 34, 29, 44, 38, 47],
    writePts: [10, 16, 14, 21, 19, 22]
  },
  {
    number: 2,
    name: 'Samsung SSD 990 PRO 2TB',
    sizeText: '1863.02 GB',
    serial: 'S73WNJ0W412089',
    path: '\\\\.\\PhysicalDrive2',
    status: tk('脱机，可直通'),
    offline: true,
    readOnly: false,
    canPassthrough: true,
    pct: 0,
    readRate: '0 KB/s',
    writeRate: '0 KB/s',
    readPts: [0, 0, 0, 0, 0, 0],
    writePts: [0, 0, 0, 0, 0, 0]
  }
];

const INITIAL_PCIE = [
  {
    id: 'pcie-nvme',
    name: 'Samsung NVMe SSD 990 PRO 2TB',
    classType: 'DiskDrive',
    vendor: 'Samsung Electronics',
    instanceId: 'PCI\\VEN_144D&DEV_A80C&SUBSYS_A801144D\\4&19A8F1&0&0009',
    path: 'PCIROOT(0)#PCI(0102)#PCI(0000)',
    ownerKind: 'host',
    ownerName: tk('宿主机'),
    expanded: false
  },
  {
    id: 'pcie-nic',
    name: 'Intel(R) Ethernet Controller I226-V',
    classType: 'Net',
    vendor: 'Intel Corporation',
    instanceId: 'PCI\\VEN_8086&DEV_125C&SUBSYS_00008086\\6&3B912A&0&0010',
    path: 'PCIROOT(0)#PCI(0201)#PCI(0000)',
    ownerKind: 'host',
    ownerName: tk('宿主机'),
    expanded: false
  },
  {
    id: 'pcie-usb',
    name: 'AMD USB 3.20 eXtensible Host Controller',
    classType: 'USB',
    vendor: 'AMD',
    instanceId: 'PCI\\VEN_1022&DEV_43F7&SUBSYS_11421B21\\4&8A12F&0&00A3',
    path: 'PCIROOT(0)#PCI(0801)#PCI(0003)',
    ownerKind: 'unassigned',
    ownerName: tk('已从宿主卸下（待分配）'),
    expanded: true
  }
];

const INITIAL_CPU_GROUPS = [
  {
    id: '3fa85f64-5717-4562-b3fc-2c963f66afa6',
    name: tk('高性能核心组 (0-7)'),
    processors: '0 - 7',
    members: ['test', 'Windows11-ARM64'],
    cpuCap: 100,
    priority: 5,
    idleReserve: 2,
    weight: 1000,
    expanded: true
  },
  {
    id: '8c12a109-1b2c-4d3e-9a01-99100234ab12',
    name: tk('能效后台组 (8-11)'),
    processors: '8 - 11',
    members: ['Win7-Gen1'],
    cpuCap: 75,
    priority: 2,
    idleReserve: 0,
    weight: 200,
    expanded: false
  }
];

const INITIAL_VM_GROUPS = [
  { id: 'grp-prod', name: tk('日常主力环境'), kind: 'Groups', children: [tk('Windows 桌面'), tk('Linux 编译节点')], vms: [] },
  { id: 'grp-desk', name: tk('Windows 桌面'), kind: 'VirtualMachines', children: [], vms: ['test', 'win11-arm64'] },
  { id: 'grp-lin', name: tk('Linux 编译节点'), kind: 'VirtualMachines', children: [], vms: ['ubuntu-dev'] }
];

export const HOST_TABS_BASE = [
  { key: 'overview', get label() { return t('总览'); }, icon: '&#xE80F;' },
  { key: 'policy', get label() { return t('设置'); }, icon: '&#xE713;' }
];

export const CARD_STYLE_CANDIDATES = ['vm-3row', 'compact-2row', 'kpi-matrix', 'merged-tabs', 'slim-bar'];

export const CARD_CONTENT_CANDIDATES = ['identity-ready', 'ops-summary', 'full-workstation'];

export const CPU_DETAIL_STYLES = [
  'art-winui-bar',
  'art-fill-x',
  'art-fill-y',
  'art-history-bars',
  'art-micro-leds',
  'art-chunky-bar',
  'art-ring',
  'art-aurora',
  'art-blocks'
];

export const HIGHLIGHT_STYLES = ['fluent-tint', 'pill-accent', 'elevated-card', 'focus-ring', 'top-accent'];

export const TOPOLOGY_CARD_STYLES = ['fluent-unified', 'fluent-legend', 'baseline-polished', 'legacy'];

export const TOPOLOGY_EDGE_MODES = ['consumer-color', 'switch-mode'];

export const TOPOLOGY_CHROME_MODES = ['borderless-cols', 'subtle-frame', 'legacy-glow'];

export const TOPOLOGY_LAYOUT_MODES = ['host-center'];

export const MOCK_EXTRA_GPUS = [
  {
    id: 'gpu-1',
    name: 'NVIDIA GeForce RTX 4070 Laptop GPU',
    manu: 'NVIDIA',
    vendor: 'NVIDIA',
    vram: '8 GB',
    driver: '566.14',
    instanceId: 'PCI\\VEN_10DE&DEV_2820\\1',
    partitionable: true,
    assignedVms: ['win11-arm64'],
    pct: 38,
    pts3d: [30, 34, 41, 36, 39, 38],
    ptsCopy: [9, 12, 11, 14, 10, 12],
    ptsEnc: [14, 16, 15, 18, 17, 16],
    ptsDec: [5, 6, 8, 6, 7, 6],
    mockHost: { d3: 6, copy: 2, enc: 1, dec: 2 },
    mockVmProfiles: [{ d3: 32, copy: 10, enc: 15, dec: 4 }]
  },
  {
    id: 'gpu-2',
    name: 'AMD Radeon PRO W7800',
    manu: 'Advanced Micro Devices, Inc.',
    vendor: 'AMD',
    vram: '32 GB',
    driver: '32.0.12019.1028',
    instanceId: 'PCI\\VEN_1002&DEV_7448\\2',
    partitionable: true,
    assignedVms: ['test', 'win11-arm64'],
    pct: 28,
    pts3d: [22, 25, 29, 26, 31, 28],
    ptsCopy: [7, 8, 10, 8, 9, 9],
    ptsEnc: [3, 4, 5, 4, 4, 4],
    ptsDec: [9, 10, 12, 11, 10, 11],
    mockHost: { d3: 3, copy: 1, enc: 0, dec: 1 },
    mockVmProfiles: [
      { d3: 16, copy: 5, enc: 4, dec: 3 },
      { d3: 9, copy: 3, enc: 0, dec: 7 }
    ]
  },
  {
    id: 'gpu-3',
    name: 'Intel(R) Arc(TM) Pro B60',
    manu: 'Intel Corporation',
    vendor: 'Intel',
    vram: '24 GB',
    driver: '32.0.101.6647',
    instanceId: 'PCI\\VEN_8086&DEV_E211\\3',
    partitionable: true,
    assignedVms: ['test'],
    pct: 22,
    pts3d: [10, 12, 14, 11, 15, 13],
    ptsCopy: [5, 6, 8, 6, 7, 7],
    ptsEnc: [18, 20, 24, 21, 23, 22],
    ptsDec: [12, 14, 16, 13, 15, 15],
    mockHost: { d3: 2, copy: 1, enc: 0, dec: 1 },
    mockVmProfiles: [{ d3: 11, copy: 6, enc: 22, dec: 14 }]
  },
  {
    id: 'gpu-4',
    name: 'NVIDIA GeForce RTX 5090',
    manu: 'NVIDIA',
    vendor: 'NVIDIA',
    vram: '32 GB',
    driver: '572.42',
    instanceId: 'PCI\\VEN_10DE&DEV_2B85\\4',
    partitionable: true,
    assignedVms: ['win11-arm64', 'Windows11-Enterprise-Dev-ARM64'],
    pct: 46,
    pts3d: [38, 42, 49, 44, 47, 46],
    ptsCopy: [12, 14, 16, 13, 15, 15],
    ptsEnc: [8, 10, 11, 9, 12, 10],
    ptsDec: [6, 8, 9, 7, 8, 8],
    mockHost: { d3: 4, copy: 2, enc: 0, dec: 1 },
    mockVmProfiles: [
      { d3: 28, copy: 8, enc: 7, dec: 5 },
      { d3: 14, copy: 5, enc: 3, dec: 2 }
    ]
  },
  {
    id: 'gpu-5',
    name: 'NVIDIA RTX 6000 Ada Generation',
    manu: 'NVIDIA',
    vendor: 'NVIDIA',
    vram: '48 GB',
    driver: '566.14',
    instanceId: 'PCI\\VEN_10DE&DEV_26B1\\5',
    partitionable: true,
    assignedVms: ['test', 'win11-arm64'],
    pct: 34,
    pts3d: [28, 31, 35, 33, 36, 34],
    ptsCopy: [14, 16, 18, 15, 17, 16],
    ptsEnc: [4, 5, 6, 4, 6, 5],
    ptsDec: [7, 9, 10, 8, 9, 9],
    mockHost: { d3: 3, copy: 1, enc: 0, dec: 1 },
    mockVmProfiles: [
      { d3: 19, copy: 9, enc: 5, dec: 4 },
      { d3: 12, copy: 6, enc: 0, dec: 4 }
    ]
  },
  {
    id: 'gpu-6',
    name: 'Intel(R) Arc(TM) B580 Graphics',
    manu: 'Intel Corporation',
    vendor: 'Intel',
    vram: '12 GB',
    driver: '32.0.101.6559',
    instanceId: 'PCI\\VEN_8086&DEV_E20B\\6',
    partitionable: true,
    assignedVms: ['test', 'ubuntu-build-runner-01'],
    pct: 19,
    pts3d: [15, 17, 21, 18, 20, 19],
    ptsCopy: [4, 5, 6, 5, 6, 5],
    ptsEnc: [11, 13, 15, 12, 14, 13],
    ptsDec: [9, 10, 12, 9, 11, 10],
    mockHost: { d3: 3, copy: 1, enc: 1, dec: 1 },
    mockVmProfiles: [
      { d3: 9, copy: 3, enc: 8, dec: 5 },
      { d3: 7, copy: 1, enc: 4, dec: 4 }
    ]
  },
  {
    id: 'gpu-7',
    name: 'AMD Radeon RX 7900 XTX',
    manu: 'Advanced Micro Devices, Inc.',
    vendor: 'AMD',
    vram: '24 GB',
    driver: '32.0.12019.1028',
    instanceId: 'PCI\\VEN_1002&DEV_744C\\7',
    partitionable: true,
    assignedVms: ['win11-arm64'],
    pct: 12,
    pts3d: [9, 11, 14, 10, 13, 12],
    ptsCopy: [2, 3, 4, 2, 3, 3],
    ptsEnc: [0, 0, 0, 0, 0, 0],
    ptsDec: [4, 5, 7, 5, 6, 5],
    mockHost: { d3: 2, copy: 1, enc: 0, dec: 1 },
    mockVmProfiles: [{ d3: 10, copy: 2, enc: 0, dec: 4 }]
  }
];

export const HOST_COLOR_SCHEMES = {
  'fluent-distinct': {
    dark: {
      host: '#4CC2FF',
      guest: '#7E90A8',
      vms: ['#6CCB5F', '#F2B649', '#A88BF8', '#2DD4BF', '#EC7992', '#A3D64A', '#F09260', '#D686DC', '#D8CB4E', '#67DF96', '#C69BFF', '#F4A2B8']
    },
    light: {
      host: '#0067C0',
      guest: '#64748B',
      vms: ['#1E8E3E', '#C57B00', '#744CE0', '#0F8C7E', '#C83E5D', '#5C8D14', '#C75822', '#A240AD', '#9B870C', '#18864B', '#6A44C4', '#B5446E']
    }
  },
  'cool-warm-bipolar': {
    dark: {
      host: '#4CC2FF',
      guest: '#7E90A8',
      vms: ['#F2B649', '#F08C55', '#E86F88', '#A7CC4E', '#DFCA52', '#D97B9A', '#F5A66B', '#B8BF4D', '#E8836B', '#C9B449', '#ED99A8', '#98C454']
    },
    light: {
      host: '#0067C0',
      guest: '#64748B',
      vms: ['#C47700', '#C7581C', '#BE3B58', '#688A16', '#9C860A', '#A83F66', '#B86228', '#787E14', '#C04F35', '#8C7A0E', '#B3536B', '#5A821C']
    }
  },
  'teal-mint-order': {
    dark: {
      host: '#4CC2FF',
      guest: '#7E90A8',
      vms: ['#5BD178', '#2EC9A7', '#A488F2', '#95D150', '#D482D8', '#E5B24C', '#4EC0C7', '#B69EFF', '#7AD868', '#52C48F', '#8FA2F6', '#CFA2E8']
    },
    light: {
      host: '#0067C0',
      guest: '#64748B',
      vms: ['#188A40', '#0C8772', '#6F4BD6', '#568818', '#9A3AA3', '#B87600', '#167A85', '#5D3FC2', '#2E8022', '#127D54', '#5064C8', '#894FA8']
    }
  },
  'spectrum-step': {
    dark: {
      host: '#4CC2FF',
      guest: '#7E90A8',
      vms: ['#5ECD69', '#A8D44B', '#F0C04A', '#F38D59', '#EC6D8A', '#C97CE6', '#8E88F4', '#37CEAE', '#7CD15A', '#E8A54C', '#E476AF', '#4DBAC6']
    },
    light: {
      host: '#0067C0',
      guest: '#64748B',
      vms: ['#1E8E3E', '#5D8D14', '#BA8400', '#C8561B', '#C33A5A', '#983BB8', '#5E4FD4', '#0E8872', '#3A8724', '#BA6D14', '#AF3B7D', '#127885']
    }
  },
  'legacy-winui': {
    dark: {
      host: '#287BB1',
      guest: '#60CDFF',
      vms: ['#6CCB5F', '#4AA86C', '#348E7B', '#3D7A8A', '#4B6B7F', '#566475', '#5C616B', '#4B5563', '#4B5563', '#4B5563', '#4B5563', '#4B5563']
    },
    light: {
      host: '#0067C0',
      guest: '#4DA9DA',
      vms: ['#6CCB5F', '#4AA86C', '#348E7B', '#3D7A8A', '#4B6B7F', '#566475', '#5C616B', '#4B5563', '#4B5563', '#4B5563', '#4B5563', '#4B5563']
    }
  }
};

const HOST_COLOR_SCHEME_KEYS = Object.keys(HOST_COLOR_SCHEMES);

export const HOST_COLOR_ORDER_MODES = ['host-first-desc', 'host-first-slot', 'vm-desc-host-right', 'host-first-dynamic'];

export const HOST_LED_OTHER_COLOR = '#4B5563';

const HOST_LED_MOCK_NAMES = [
  'test',
  'win11-arm64',
  'Windows11-Enterprise-Dev-ARM64',
  'ubuntu-build-runner-01',
  'sql-prod-replica',
  'docker-swarm-node-alpha',
  'macos-ci-sandbox',
  'debian-kernel-lab',
  'win10-ltsc-compat-test',
  'freebsd-router-gw',
  'alpine-edge-proxy',
  'arch-dev-workstation',
  'rocky9-k8s-worker-01',
  'fedora-wayland-test',
  'suse-sap-sandbox',
  'nix-flake-builder',
  'winserver-2025-ad',
  'kali-sec-audit',
  'oracle-db-standby',
  'centos-stream-mirror',
  'void-musl-chroot',
  'gentoo-stage4-ci',
  'talos-controlplane',
  'openwrt-mesh-lab'
];

export function getHostUiThemeMode() {
  const win = typeof document !== 'undefined' ? document.getElementById('winuiWindow') : null;
  return win?.getAttribute?.('data-theme') === 'light' ? 'light' : 'dark';
}

export function getHostColorSchemeKey() {
  return HOST_COLOR_SCHEMES[hostState.colorScheme] ? hostState.colorScheme : 'fluent-distinct';
}

export function getHostColorOrderMode() {
  return HOST_COLOR_ORDER_MODES.includes(hostState.colorOrder) ? hostState.colorOrder : 'host-first-desc';
}

function getHostActivePalette() {
  const scheme = HOST_COLOR_SCHEMES[getHostColorSchemeKey()];
  const mode = getHostUiThemeMode();
  return scheme[mode] || scheme.dark;
}

export function getHostColor() {
  return getHostActivePalette().host;
}

export function getHostGuestColor() {
  return getHostActivePalette().guest;
}

export function getHostVmPaletteColor(idx) {
  const pal = getHostActivePalette().vms;
  const n = pal.length;
  return pal[(((Number(idx) || 0) % n) + n) % n];
}

export function arrangeHostConsumers({ hostItem = null, vmItems = [], tailItems = [], valueKey = 'gb', slotKey = 'slotIdx', colorOrder = getHostColorOrderMode() }) {
  const rawVms = (vmItems || []).map((v, idx) => ({ ...v, [slotKey]: Number.isFinite(v[slotKey]) ? v[slotKey] : idx }));
  const numOf = (it) => Number(it?.[valueKey] || 0);
  let orderedVms;
  if (colorOrder === 'host-first-slot') {
    orderedVms = [...rawVms].sort((a, b) => a[slotKey] - b[slotKey]);
  } else {
    orderedVms = [...rawVms].sort((a, b) => (numOf(b) - numOf(a)) || (a[slotKey] - b[slotKey]));
    if (colorOrder === 'host-first-dynamic') {
      orderedVms = orderedVms.map((v, rank) => ({ ...v, color: getHostVmPaletteColor(rank) }));
    }
  }
  if (colorOrder === 'vm-desc-host-right') {
    return [...orderedVms, ...(hostItem ? [hostItem] : []), ...tailItems];
  }
  return [...(hostItem ? [hostItem] : []), ...orderedVms, ...tailItems];
}

export function getMockVmName(idx) {
  const i = Number(idx) || 0;
  return HOST_LED_MOCK_NAMES[i] || `vm-node-${String(i + 1).padStart(2, '0')}`;
}

export const HOST_VM_CPU_ALLOCATIONS = [
  { name: 'test', running: true, vcpu: 8, pct: 18, weight: 100, limit: 100, reserve: 0, affinity: tk('绑定 0-7'), allowedLps: [0, 1, 2, 3, 4, 5, 6, 7], color: '#FFB900', cpuGroup: tk('宿主逻辑核心组') },
  { name: 'win11-arm64', running: true, vcpu: 4, pct: 11, weight: 100, limit: 100, reserve: 10, affinity: tk('自动调度'), allowedLps: null, color: '#6CCB5F', cpuGroup: tk('宿主逻辑核心组') },
  { name: 'ubuntu-dev', running: false, vcpu: 4, pct: 0, weight: 100, limit: 80, reserve: 0, affinity: tk('自动调度'), allowedLps: null, color: '#C299FF', cpuGroup: tk('未分组') }
];

export function getRunningLedVms(hostThreads, numaCount = 1) {
  const count = Math.max(1, Number(hostState.mockVmCount) || 2);
  const perNode = Math.max(1, Math.ceil(hostThreads / Math.max(1, numaCount)));
  return Array.from({ length: count }, (_, i) => {
    const name = getMockVmName(i);
    const vcpu = Math.min(hostThreads, i % 3 === 0 ? 8 : 4);
    let allowedLps = null;
    if (numaCount >= 2 && i === 0) {
      allowedLps = Array.from({ length: perNode }, (_, k) => k);
    } else if (count <= 4) {
      if (i % 2 === 0 && hostThreads >= 8) {
        allowedLps = Array.from({ length: Math.max(2, Math.floor(hostThreads * 0.65)) }, (_, k) => (k + i) % hostThreads);
      }
    } else {
      const nodeBase = numaCount >= 2 ? (i % numaCount) * perNode : 0;
      const nodeSize = numaCount >= 2 ? Math.max(1, Math.min(perNode, hostThreads - nodeBase)) : hostThreads;
      const isWideVm = i === 1 && hostThreads <= 16;
      const maxSpan = hostThreads >= 32 ? Math.min(vcpu, 6) : Math.min(vcpu, Math.ceil(nodeSize * 0.55));
      const span = isWideVm
        ? nodeSize
        : Math.min(nodeSize, Math.max(Math.min(nodeSize, 3), maxSpan));
      const stride = Math.max(2, Math.floor(nodeSize / Math.max(1, Math.ceil(count / Math.max(1, numaCount)))));
      const offset = (i * stride) % nodeSize;
      allowedLps = Array.from({ length: span }, (_, k) => nodeBase + ((offset + k) % nodeSize));
    }
    return {
      name,
      running: true,
      vcpu,
      pct: Math.max(4, 22 - (i % 10)),
      color: getHostVmPaletteColor(i),
      allowedLps
    };
  });
}

export function toggleSelectionKey(list, key) {
  if (!key) return [];
  const arr = Array.isArray(list) ? list : [];
  return arr.includes(key) ? [] : [key];
}

export function toSelectionSet(val) {
  if (!val) return null;
  if (val instanceof Set) return val.size ? val : null;
  if (Array.isArray(val)) return val.length ? new Set(val) : null;
  return new Set([String(val)]);
}

export function buildActiveFocusSet(selectedList, hoveredKey, validSet = null) {
  const selected = (Array.isArray(selectedList) ? selectedList : []).filter((k) => !validSet || validSet.has(k));
  const hasHover = Boolean(hoveredKey && (!validSet || validSet.has(hoveredKey)));
  if (selected.length === 0 && !hasHover) return null;
  const focusSet = new Set(selected);
  if (hasHover) focusSet.add(hoveredKey);
  return focusSet;
}

export const hostState = {
  cardStyle: 'compact-2row', // 'vm-3row' | 'compact-2row' | 'kpi-matrix' | 'merged-tabs' | 'slim-bar'
  cardContent: 'ops-summary', // 'identity-ready' | 'ops-summary' | 'full-workstation'
  cpuDetailStyle: 'art-ring',
  cpuLayoutMode: 'bars',
  highlightStyle: 'elevated-card', // 'fluent-tint' | 'pill-accent' | 'elevated-card' | 'focus-ring' | 'top-accent'
  legendPlacement: 'right', // 'right' | 'bottom'
  hoveredLedLegend: false,
  mockThreads: '12',
  mockSocketCount: '1',
  mockNumaCount: '1',
  mockVmCount: '4',
  overviewResource: 'env',
  selectedLedVms: [],
  hoveredLedVm: null,
  hoveredLedLp: null,
  selectedLedLp: null,
  selectedMemKeys: [],
  hoveredMemKey: null,
  hoveredMemSeg: null,
  selectedGpuKeys: [],
  hoveredGpuKey: null,
  selectedStorageKeys: [],
  hoveredStorageKey: null,
  hoveredStorageSeg: null,
  mockStoragePreset: 'default',
  storageStyle: 'capacity-hero',
  storageSpeed: 'off',
  storageSpeedIdle: 'hide-idle',
  colorScheme: 'fluent-distinct',
  colorOrder: 'host-first-desc',
  selectedTopoNode: null,
  hoveredTopoNode: null,
  suppressedHoverTopoNode: null,
  topoInspector: null, // null | { kind: 'switch', switchId } | { kind: 'create-switch' } | { kind: 'port', portId, adapterId } | { kind: 'host-link', switchId }
  mockVmAdapters: null,
  topoPanX: 0,
  topoPanY: 0,
  topoZoom: 1,
  topoRightInset: 0,
  topoAutoFit: true,
  topoLayoutOrder: null,
  topoFullscreen: false,
  topoLayout: 'host-center',
  mockNetDirectCount: '3',
  mockNetBridgeCount: '2',
  mockNetNatCount: '3',
  mockNetIsoCount: '2',
  mockNetVmCount: '3',
  mockNetVms: null,
  mockNetPortMeta: null,
  topoCardStyle: 'fluent-unified',
  topoEdgeMode: 'consumer-color',
  topoChrome: 'subtle-frame',
  mockGpuCount: '4',
  gpuEngineSlots: /** @type {string[][]} */ ([]),
  selectedGpuEngine: null,
  hoveredGpuEngine: null,
  activeTab: 'overview',
  policySub: 'general',
  switchScenario: 'standard', // 'standard' | 'minimal' | 'dense' | 'empty'
  switchViewMode: 'detail', // 'detail' | 'create' | 'policy'
  selectedSwitchId: 'sw-ext',
  switchSearch: '',
  switchCreateDraft: { name: '', mode: 'Bridge', upstream: '', allowManagementOs: true },
  switchEditDrafts: {},
  switchDeleteConfirmId: null,
  switchComboOpen: null,

  hyperVServiceState: 'ready',
  hyperVEnabled: true,
  hyperVDiagnostics: null,
  hyperVServiceMessage: '',
  hyperVUnsupportedReason: '',
  cpuVirtOk: true,
  gpuPvOk: true,
  iommuOk: true,
  isWindowsServer: false,
  isGenuineServerSystem: false,
  serverSwitchApplicable: true,
  hostEditionId: '',
  runningScheduler: 'Core',
  nativeNvmeSupported: true,
  pendingProductSwitch: null,
  canApplyProductSwitch: true,
  productSwitchReadError: null,
  policyBusy: false,
  isLive: false,
  liveVms: [],
  affinityProcs: [],

  notice: null,

  saved: {
    scheduler: 'Core',
    numaSpanning: true,
    defaultVmPath: resolveInitialUnifiedVmPath(),
    defaultVhdPath: resolveInitialUnifiedVmPath(),
    enhancedSession: true,
    volumeAutoMount: true,
    macMin: '00-15-5D-01-00-00',
    macMax: '00-15-5D-01-FF-FF',
    pciePolicyUnlocked: false,
    serverProductTypeSpoof: false,
    nativeNvme: false,
    openHclFirmware: false
  },
  draft: null,

  nics: structuredClone(INITIAL_NICS),
  switches: structuredClone(INITIAL_SWITCHES),
  gpus: structuredClone(INITIAL_GPUS),
  disks: structuredClone(INITIAL_DISKS),
  pcieDevices: structuredClone(INITIAL_PCIE),
  cpuGroups: structuredClone(INITIAL_CPU_GROUPS),
  vmGroups: structuredClone(INITIAL_VM_GROUPS),
  liveHostThreadReport: null
};

hostState.draft = structuredClone(hostState.saved);

export const DEMO_HOST_SNAPSHOT = {
  sys: structuredClone(HOST_SYS),
  saved: structuredClone(hostState.saved),
  nics: structuredClone(INITIAL_NICS),
  switches: structuredClone(INITIAL_SWITCHES),
  gpus: structuredClone(INITIAL_GPUS),
  disks: structuredClone(INITIAL_DISKS),
  pcieDevices: structuredClone(INITIAL_PCIE),
  cpuGroups: structuredClone(INITIAL_CPU_GROUPS),
  vmGroups: structuredClone(INITIAL_VM_GROUPS),
  hyperVServiceState: 'ready',
  hyperVEnabled: true,
  hyperVDiagnostics: null,
  hyperVServiceMessage: '',
  hyperVUnsupportedReason: '',
  cpuVirtOk: true,
  gpuPvOk: true,
  iommuOk: true,
  isWindowsServer: false,
  isGenuineServerSystem: false,
  serverSwitchApplicable: true,
  hostEditionId: '',
  runningScheduler: 'Core',
  nativeNvmeSupported: true,
  pendingProductSwitch: null,
  canApplyProductSwitch: true,
  productSwitchReadError: null
};

export function resolveHostWindowTheme() {
  if (typeof document === 'undefined') return 'dark';
  const raw =
    document.querySelector?.('.winui-window[data-theme]')?.getAttribute?.('data-theme') ||
    document.getElementById?.('winuiWindow')?.getAttribute?.('data-theme') ||
    document.documentElement?.getAttribute?.('data-theme') ||
    'dark';
  return String(raw).toLowerCase() === 'light' ? 'light' : 'dark';
}

export function normalizeMacForCompare(value) {
  return String(value ?? '').trim().toUpperCase().replaceAll(':', '-');
}

export function isMacPoolDirty() {
  return (
    normalizeMacForCompare(hostState.draft.macMin) !== normalizeMacForCompare(hostState.saved.macMin) ||
    normalizeMacForCompare(hostState.draft.macMax) !== normalizeMacForCompare(hostState.saved.macMax)
  );
}

export function isMacPoolDefault() {
  const defMin = '00-15-5D-01-00-00';
  const defMax = '00-15-5D-01-FF-FF';
  return (
    normalizeMacForCompare(hostState.draft.macMin) === defMin &&
    normalizeMacForCompare(hostState.draft.macMax) === defMax &&
    normalizeMacForCompare(hostState.saved.macMin) === defMin &&
    normalizeMacForCompare(hostState.saved.macMax) === defMax
  );
}

export function readNullableFloat(val) {
  if (val === null || val === undefined || val === '') return null;
  const num = Number(val);
  return Number.isFinite(num) ? num : null;
}

export function sanitizeEnvDiagnosticText(text) {
  const raw = String(text ?? '').trim();
  if (!raw) return t('无法确认当前 Hyper-V 状态');
  return raw.replaceAll('\uFF1B', '\uFF0C').replaceAll(';', ',').replaceAll('\u00B7', ',');
}

export function resolveEffectiveServerProductSwitch() {
  if (hostState.isGenuineServerSystem) return true;
  const pendingSw = hostState.pendingProductSwitch;
  const isPendingConfirmed = Boolean(pendingSw && (pendingSw.isConfirmed ?? pendingSw.IsConfirmed));
  const pendingTarget = String(pendingSw?.targetType ?? pendingSw?.TargetType ?? '').trim();
  if (isPendingConfirmed && pendingTarget) {
    return pendingTarget.toLowerCase() === 'servernt';
  }
  return hostState.draft.serverProductTypeSpoof;
}

export function openHostProductSwitchConfirmDialog(toServer) {
  if (typeof document === 'undefined' || typeof document.createElement !== 'function' || !document.body) {
    return Promise.resolve(false);
  }
  return new Promise((resolve) => {
    document.getElementById('hostConfirmDialogBackdrop')?.remove();
    const backdrop = document.createElement('div');
    backdrop.id = 'hostConfirmDialogBackdrop';
    backdrop.className = 'winui-dialog-backdrop vm-delete-backdrop';
    const syncTheme = () => {
      backdrop.setAttribute('data-theme', resolveHostWindowTheme());
    };
    syncTheme();

    let themeObserver = null;
    if (typeof MutationObserver === 'function') {
      const hostWin = document.querySelector?.('.winui-window[data-theme]') || document.getElementById?.('winuiWindow');
      themeObserver = new MutationObserver(syncTheme);
      if (hostWin) themeObserver.observe(hostWin, { attributes: true, attributeFilter: ['data-theme'] });
      if (document.documentElement && document.documentElement !== hostWin) {
        themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
      }
    }

    const titleText = toServer ? t('切换系统为服务器版本？') : t('确认切换系统产品类型');
    const bodyText = toServer
      ? t('切换为服务器版本后，部分驱动、应用程序可能出现异常，极端情况下可能导致系统无法正常启动，继续即表示你自愿承担相关风险。确定继续吗？')
      : t('重启宿主机后，系统将恢复为工作站标识。备份会保存在当前用户的本地应用数据文件夹中。确定继续吗？');

    backdrop.innerHTML = `
      <div class="cp-confirm-dialog vm-delete-dialog" role="dialog" aria-modal="true" aria-labelledby="hostConfirmDialogTitle">
        <div class="host-confirm-content">
          <div class="cp-confirm-title" id="hostConfirmDialogTitle">${esc(titleText)}</div>
          <div class="cp-confirm-body"><p>${esc(bodyText)}</p></div>
        </div>
        <div class="cp-confirm-actions">
          <button type="button" class="cp-confirm-btn is-danger" id="hostConfirmOkBtn">${esc(toServer ? t('确认') : t('确定'))}</button>
          <button type="button" class="cp-confirm-btn" id="hostConfirmCancelBtn">${esc(t('取消'))}</button>
        </div>
      </div>
    `;

    let settled = false;
    const finish = (confirmed) => {
      if (settled) return;
      settled = true;
      themeObserver?.disconnect();
      themeObserver = null;
      document.removeEventListener('keydown', onKeyDown, true);
      backdrop.remove();
      resolve(Boolean(confirmed));
    };
    const onKeyDown = (ev) => {
      if (ev.key === 'Escape') {
        ev.preventDefault();
        ev.stopPropagation();
        finish(false);
      }
    };
    document.addEventListener('keydown', onKeyDown, true);
    backdrop.querySelector('#hostConfirmOkBtn')?.addEventListener('click', () => finish(true));
    backdrop.querySelector('#hostConfirmCancelBtn')?.addEventListener('click', () => finish(false));
    document.body.appendChild(backdrop);
    (/** @type {HTMLElement} */ (backdrop.querySelector('#hostConfirmCancelBtn')))?.focus?.();
  });
}

const HOST_POLICY_MUTATION_ACTIONS = new Set([
  'scheduler',
  'defaultUnifiedVmPath',
  'macRange',
  'numaSpanning',
  'enhancedSession',
  'volumeAutoMount',
  'pciePolicyUnlocked',
  'nativeNvme',
  'openHclFirmware',
  'serverProductTypeSpoof'
]);

export function saveScheduler(next) {
  if (hostState.saved.scheduler?.toLowerCase() === next.toLowerCase()) return;
  const running = SCHEDULER_OPTIONS.find(o => o.value.toLowerCase() === hostState.runningScheduler?.toLowerCase());
  const notice = running?.value === next ? null : {
    severity: 'success',
    text: running ? t('调度器类型已更改，请重启宿主机生效') : t('已保存调度器设置')
  };
  const apply = () => {
    hostState.draft.scheduler = next;
    hostState.saved.scheduler = next;
  };
  hostState.notice = null;
  dispatchHostMutation('scheduler', { type: next }, apply, notice, apply);
}

export function dispatchHostMutation(action, payload, applyDemoFallback, successNotice, onLiveSuccess = null) {
  const isPolicyAction = HOST_POLICY_MUTATION_ACTIONS.has(action);
  if (typeof hostRuntime.hostActionHandler === 'function') {
    if (isPolicyAction && hostState.policyBusy) return;
    if (isPolicyAction) {
      hostState.policyBusy = true;
      hostRuntime.renderHostAndNetworkPages();
    }
    Promise.resolve(hostRuntime.hostActionHandler(action, payload))
      .then((handled) => {
        if (handled === false) {
          if (hostState.isLive) hostState.notice = { severity: 'info', text: t('此设置只能查看') };
          else applyDemoFallback?.();
        } else {
          onLiveSuccess?.();
          if (successNotice) hostState.notice = successNotice;
        }
      })
      .catch((err) => {
        const formatted = formatNoticePayload(err, t('宿主机操作失败'));
        hostState.notice = {
          severity: noticeSeverity(err, 'error'),
          text: formatted.summary,
          detail: formatted.detail
        };
      })
      .finally(() => {
        if (isPolicyAction) hostState.policyBusy = false;
        hostRuntime.renderHostAndNetworkPages();
      });
    return;
  }
  if (hostState.isLive) return;
  applyDemoFallback?.();
  if (successNotice) hostState.notice = successNotice;
  hostRuntime.renderHostAndNetworkPages();
}

export function esc(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function isAccentMode() {
  const sw = document.getElementById('settingsAccentSwitch');
  return sw ? sw.classList.contains('on') : true;
}

export function labelHtml(title, desc, disabledReason = '', reasonTone = 'action') {
  const safeDesc = desc ? esc(desc) : '';
  const safeReason = disabledReason ? esc(disabledReason) : '';
  const reasonAttrs = safeReason ? ` data-info-reason="${safeReason}" data-info-tone="${esc(reasonTone || 'action')}"` : '';
  const titleAttr = [safeDesc, safeReason].filter(Boolean).join('\n\n');
  const infoBtn = (safeDesc || safeReason)
    ? `<button type="button" class="setting-info-btn" data-info-desc="${safeDesc}"${reasonAttrs} title="${titleAttr}"><span class="fi" style="font-size:15px;">&#xE946;</span></button>`
    : '';
  return `
    <div class="setting-label-grid">
      <span class="setting-label-title">${esc(title)}</span>
      ${infoBtn}
    </div>
  `;
}

function toggleFieldHtml(key, title, desc, { span2 = false, disabled = false } = {}) {
  const rawVal = hostState.draft[key];
  const isUnknown = rawVal === null;
  const isDisabled = Boolean(disabled) || isUnknown || Boolean(hostState.policyBusy);
  const on = rawVal === true;
  return `
    <div class="field-editor-toggle-row ${span2 ? 'host-span-2' : ''}">
      ${labelHtml(title, desc)}
      <div class="winui-switch ${on ? 'on' : ''} ${isDisabled ? 'disabled' : ''}" data-host-draft-switch="${key}" role="switch" aria-checked="${on}" aria-disabled="${isDisabled}" tabindex="${isDisabled ? -1 : 0}">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        <span class="switch-state-label">${isUnknown ? '--' : (on ? t('启用') : t('关闭'))}</span>
      </div>
    </div>
  `;
}

function isGroupDirty(keys) {
  return keys.some((k) => hostState.draft[k] !== hostState.saved[k]);
}

function actionRowHtml(groupId, keys) {
  const dirty = isGroupDirty(keys);
  return `
    <div class="host-actions-row">
      <button type="button" class="winui-btn accent" data-host-apply="${groupId}" ${dirty ? '' : 'disabled'}>${t('应用')}</button>
      <button type="button" class="winui-btn" data-host-revert="${groupId}" ${dirty ? '' : 'disabled'}>${t('还原')}</button>
    </div>
  `;
}

function buildChartSvg(points, isGpu = false) {
  const w = 240;
  const h = 100;
  const step = w / Math.max(1, points.length - 1);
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

function createUsageChartHtml(caption, active, valueText, points = [], isGpu = false, customHeight = null) {
  const styleAttr = customHeight ? `style="height:${customHeight}px;"` : '';
  return `
    <div class="vm-usage-chart" ${styleAttr}>
      <span class="vm-usage-chart-caption">${esc(caption)}</span>
      ${active && Array.isArray(points) && points.length > 1 ? buildChartSvg(points, isGpu) : ''}
      ${active ? `<span class="vm-usage-chart-value">${esc(valueText)}</span>` : ''}
    </div>
  `;
}

function renderSparkThumbSvg(points, active, strokeColor = 'var(--VmAccentBrush)', fillColor = 'var(--VmChartFillBrush)') {
  const w = 52;
  const h = 46;
  if (!active || !Array.isArray(points) || points.length < 2) return '';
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

function renderTitleFirstKvItemHtml({ title, stateText, caution = false, wide = false }) {
  const itemCls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
  const stateCls = `${caution ? 'dt-kv-state is-caution' : 'dt-kv-state'}${wide ? ' tc-mid-fit' : ''}`;
  return `
    <div class="${itemCls}">
      <div class="dt-kv-head">
        <span class="dt-kv-title">${esc(title)}</span>
      </div>
      <span class="${stateCls}" title="${esc(stateText)}">${esc(stateText)}</span>
    </div>
  `;
}

function renderTmScaleBar(leftText, rightText) {
  return `
    <div class="host-tm-scale-row">
      <span>${esc(leftText)}</span>
      <span>${esc(rightText)}</span>
    </div>
  `;
}

export function renderHostSegmentedBarHtml({
  slices,
  focusKeys = null,
  attrName = 'data-host-led-vm',
  getKey = (s) => s.vm ?? s.key,
  getVal = (s) => s.pct ?? s.val ?? 0
}) {
  const focusSet = toSelectionSet(focusKeys);
  const validSlices = (slices || []).filter((s) => (getVal(s) || 0) > 0);
  const rawSum = validSlices.reduce((acc, s) => acc + (getVal(s) || 0), 0);
  const scale = rawSum > 100 ? 100 / rawSum : 1;
  let renderList = validSlices;
  if (!focusSet && validSlices.length > 7) {
    const kept = [];
    let tailVal = 0;
    validSlices.forEach((s, idx) => {
      const scaledVal = (getVal(s) || 0) * scale;
      if (idx < 6 || scaledVal >= 2) {
        kept.push(s);
      } else {
        tailVal += scaledVal;
      }
    });
    if (tailVal > 0) {
      kept.push({
        __isOther: true,
        vm: '__other__',
        key: '__other__',
        color: HOST_LED_OTHER_COLOR,
        pct: tailVal / scale,
        val: tailVal / scale
      });
    }
    renderList = kept;
  }
  const segsHtml = renderList
    .map((s) => {
      const isOther = Boolean(s.__isOther);
      const key = isOther ? '__other__' : getKey(s);
      const val = isOther ? s.pct * scale : (getVal(s) || 0) * scale;
      const op = focusSet && !focusSet.has(key) ? 0.14 : 1;
      const hitAttr = !isOther && key && key !== '__other__' ? ` ${attrName}="${esc(key)}"` : '';
      return `<div class="host-led-winui-seg${hitAttr ? ' host-slice-clickable' : ''}"${hitAttr} style="width:${Number(val.toFixed(2))}%;background:${s.color};opacity:${op};"></div>`;
    })
    .join('');
  return `<div class="host-led-winui-bar">${segsHtml}</div>`;
}

export function formatCompactRate(sendRate, recvRate, format = hostState.railRateFormat) {
  if (hostState.isLive && (!sendRate || !recvRate || sendRate === '--' || recvRate === '--')) return '--';
  const normalizeUnit = (rawUnit) => {
    const lower = String(rawUnit || 'Kbps').toLowerCase();
    if (lower === 'gbps') return 'Gbps';
    if (lower === 'mbps') return 'Mbps';
    if (lower === 'kbps') return 'Kbps';
    return 'bps';
  };
  const parse = (s) => {
    const m = String(s || '0 Kbps').trim().match(/^([\d.]+)\s*(bps|Kbps|Mbps|Gbps)$/i);
    if (!m) return { val: '0', num: 0, unit: 'Kbps' };
    const num = parseFloat(m[1]);
    return { val: m[1], num: Number.isFinite(num) ? num : 0, unit: normalizeUnit(m[2]) };
  };
  const tx = parse(sendRate);
  const rx = parse(recvRate);
  if (tx.num <= 0 && rx.num <= 0) return '0 Kbps';
  const txStr = `${tx.val} ${tx.unit}`;
  const rxStr = `${rx.val} ${rx.unit}`;
  if (format === 'arrow-compact') return `↑ ${txStr} ↓ ${rxStr}`;
  if (format === 'slash-compact') return `${txStr} / ${rxStr}`;
  return tf('发 {0} 收 {1}', txStr, rxStr);
}

export function getSwitchModeLabel(sw, style = hostState.railSwitchSubStyle) {
  const mode = sw.mode || 'Isolated';
  if (style === 'en-3way') {
    return mode;
  }
  if (mode === 'Unknown') return t('未知');
  if (mode === 'Bridge') return t('桥接');
  if (mode === 'NAT') return 'NAT';
  if (sw.switchKind === 'Internal' || sw.allowManagementOs) return t('内网');
  return t('隔离');
}

function getNicRailCopy(nic, layout = hostState.railNicLayout) {
  const mediaTitles = {
    wired: t('以太网'),
    wifi: 'Wi-Fi',
    cellular: t('蜂窝网络'),
    tunnel: t('虚拟隧道')
  };
  const mediaCap = {
    wired: t('以太网'),
    wifi: 'Wi-Fi',
    cellular: t('蜂窝网络'),
    tunnel: t('虚拟隧道')
  };
  if (layout === 'media-name-rate') {
    return { title: mediaTitles[nic.media] || t('网络适配器'), sub: nic.name };
  }
  if (layout === 'name-media-rate') {
    return { title: t(nic.name), sub: mediaCap[nic.media] || t(nic.mediaNote) || '' };
  }
  if (layout === 'name-rate-2line') {
    return { title: nic.name, sub: '' };
  }
  // 'name-model-rate'
  return { title: nic.name, sub: nic.description };
}

function getSwitchRailCopy(sw, layout = hostState.railSwitchLayout) {
  const modeLabel = getSwitchModeLabel(sw);
  const rate = formatCompactRate(sw.sendRate, sw.recvRate);
  if (layout === 'kind-name-rate') {
    return { title: modeLabel, sub: sw.name, stat: rate, modeLabel };
  }
  if (layout === 'name-rate-2line') {
    return { title: sw.name, sub: '', stat: rate, modeLabel };
  }
  if (layout === 'name-inline-2line') {
    return { title: sw.name, sub: '', stat: `${modeLabel} ${rate}`, modeLabel };
  }
  // 'name-l2l3-rate'
  return { title: sw.name, sub: modeLabel, stat: rate, modeLabel };
}
