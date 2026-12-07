import { renderNpuIconSvg } from './ui-design-data.js';

const HOST_SYS = {
  os: 'Windows 11 专业工作站版 (Build 28000)',
  arch: 'ARM64',
  hostName: 'SURFACE-PRO-11',
  uptime: '3 天 14:49:43',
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
  memNote: '物理内存 16 GB',
  memSpec: 'LPDDR5 8448 MT/s',
  runningVmCount: 2,
  totalVmCount: 3,
  vmAllocatedRamGb: 6.0,
  vmAllocatedVcpu: 12
};

const SCHEDULER_OPTIONS = [
  { value: 'Classic', label: '经典', fullLabel: '经典调度器' },
  { value: 'Core', label: '核心', fullLabel: '核心调度器' },
  { value: 'Root', label: '根', fullLabel: '根调度器' }
];

function getSchedulerLabel(value, full = false) {
  const opt = SCHEDULER_OPTIONS.find((o) => o.value === value);
  if (!opt) return value || '';
  return full ? opt.fullLabel : opt.label;
}

const UNIFIED_VM_PATH_STORAGE_KEY = 'exhyperv.unifiedVmPath';
const UNIFIED_VM_PATH_PRESETS = [
  'C:\\Hyper-V',
  'D:\\Hyper-V',
  'E:\\Hyper-V'
];

function readPersistedUnifiedVmPath() {
  try {
    const val = typeof localStorage !== 'undefined' ? localStorage.getItem(UNIFIED_VM_PATH_STORAGE_KEY) : '';
    return val ? val.trim() : '';
  } catch {
    return '';
  }
}

function writePersistedUnifiedVmPath(path) {
  try {
    if (typeof localStorage !== 'undefined' && path) {
      localStorage.setItem(UNIFIED_VM_PATH_STORAGE_KEY, path);
    }
  } catch {
    // Ignore storage errors inside restricted sandboxes.
  }
}

function resolveInitialUnifiedVmPath() {
  return readPersistedUnifiedVmPath() || UNIFIED_VM_PATH_PRESETS[0];
}

const INITIAL_NICS = [
  {
    id: 'nic-eth',
    name: '以太网',
    media: 'wired',
    canBridge: true,
    mediaNote: '有线以太网，支持 Bridge / NAT',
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
    name: '以太网 2',
    media: 'wired',
    canBridge: true,
    mediaNote: '万兆有线网口，支持外部直通桥接',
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
    mediaNote: '802.11 Wi-Fi，Msvm_WiFiPort 可桥接',
    description: 'Qualcomm FastConnect 7800 Wi-Fi 7',
    linkUp: true,
    speed: '1.2 Gbps',
    ipv4: '192.168.1.108',
    mac: '4C-D5-77-9A-12-E4',
    metric: 35,
    hasDefaultRoute: true,
    boundSwitch: '空闲（可桥接 / NAT）',
    sendRate: '180 Kbps',
    recvRate: '640 Kbps',
    sendPts: [6, 9, 7, 14, 10, 12, 9],
    recvPts: [14, 20, 16, 28, 22, 24, 19]
  },
  {
    id: 'nic-cell',
    name: '手机网络',
    media: 'cellular',
    canBridge: false,
    mediaNote: '蜂窝移动网络 (MBIM)，不可桥接（仅 NAT），按流量计费',
    description: 'Qualcomm Snapdragon Cellular Modem',
    linkUp: true,
    speed: '420 Mbps',
    ipv4: '10.168.42.19',
    mac: '---（Raw IP 无二层 MAC）',
    metric: 280,
    hasDefaultRoute: true,
    boundSwitch: 'Default Switch 自动路由备选',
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
    mediaNote: '虚拟隧道，不可桥接，可承载宿主路由',
    description: 'Meta / Wintun Userspace Tunnel',
    linkUp: true,
    speed: '虚拟隧道',
    ipv4: '198.18.0.1',
    mac: '---（无物理 MAC）',
    metric: 5,
    hasDefaultRoute: true,
    boundSwitch: '宿主路由 / NAT 代理出口',
    sendRate: '1.4 Mbps',
    recvRate: '6.2 Mbps',
    sendPts: [10, 16, 13, 21, 17, 19, 15],
    recvPts: [24, 38, 30, 48, 40, 44, 36]
  }
];

const INITIAL_SWITCHES = [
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
    hcnFeatures: 'DHCP / DNS 代理',
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'HcnManaged',
    subnetPrefix: '172.30.240.0/20',
    allowManagementOs: true,
    upstream: '宿主 HCN 动态共享出口',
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
    hcnFeatures: 'DHCP / DNS 代理 / Hyper-V 防火墙',
    switchKind: 'Internal',
    mode: 'NAT',
    natEngine: 'HcnManaged',
    subnetPrefix: '172.24.160.0/20',
    allowManagementOs: true,
    upstream: 'WSL2 托管动态共享出口',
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
    upstream: '宿主 WinNat 规则转发',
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
    upstream: '宿主与虚拟机二层互通',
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
    upstream: '仅虚拟机之间二层互通',
    hostIpv4: '',
    sendRate: '12.6 Mbps',
    recvRate: '12.6 Mbps',
    sendPts: [18, 28, 22, 36, 30, 34, 29],
    recvPts: [18, 28, 22, 36, 30, 34, 29],
    endpoints: ['test', 'win11-arm64'],
    expanded: false
  }
];

const INITIAL_GPUS = [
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
    status: '系统盘（不可直通）',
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
    status: '虚拟磁盘数据盘',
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
    status: '脱机，可直通',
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
    ownerName: '宿主机',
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
    ownerName: '宿主机',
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
    ownerName: '已从宿主卸下（待分配）',
    expanded: true
  }
];

const INITIAL_CPU_GROUPS = [
  {
    id: '3fa85f64-5717-4562-b3fc-2c963f66afa6',
    name: '高性能核心组 (0-7)',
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
    name: '能效后台组 (8-11)',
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
  { id: 'grp-prod', name: '日常主力环境', kind: 'Groups', children: ['Windows 桌面', 'Linux 编译节点'], vms: [] },
  { id: 'grp-desk', name: 'Windows 桌面', kind: 'VirtualMachines', children: [], vms: ['test', 'win11-arm64'] },
  { id: 'grp-lin', name: 'Linux 编译节点', kind: 'VirtualMachines', children: [], vms: ['ubuntu-dev'] }
];

const HOST_TABS_BASE = [
  { key: 'overview', label: '总览', icon: '&#xE80F;' },
  { key: 'policy', label: '设置', icon: '&#xE713;' }
];

const CARD_STYLE_CANDIDATES = ['vm-3row', 'compact-2row', 'kpi-matrix', 'merged-tabs', 'slim-bar'];
const CARD_CONTENT_CANDIDATES = ['identity-ready', 'ops-summary', 'full-workstation'];
const CPU_DETAIL_STYLES = [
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
const HIGHLIGHT_STYLES = ['fluent-tint', 'pill-accent', 'elevated-card', 'focus-ring', 'top-accent'];
const TOPOLOGY_CARD_STYLES = ['fluent-unified', 'fluent-legend', 'baseline-polished', 'legacy'];
const TOPOLOGY_EDGE_MODES = ['consumer-color', 'switch-mode'];
const TOPOLOGY_CHROME_MODES = ['borderless-cols', 'subtle-frame', 'legacy-glow'];
const TOPOLOGY_LAYOUT_MODES = ['host-center'];
const MOCK_EXTRA_GPUS = [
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

const HOST_COLOR_SCHEMES = {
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
const HOST_COLOR_ORDER_MODES = ['host-first-desc', 'host-first-slot', 'vm-desc-host-right', 'host-first-dynamic'];
const HOST_LED_OTHER_COLOR = '#4B5563';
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

function getHostUiThemeMode() {
  const win = typeof document !== 'undefined' ? document.getElementById('winuiWindow') : null;
  return win?.getAttribute?.('data-theme') === 'light' ? 'light' : 'dark';
}

function getHostColorSchemeKey() {
  return HOST_COLOR_SCHEMES[hostState.colorScheme] ? hostState.colorScheme : 'fluent-distinct';
}

function getHostColorOrderMode() {
  return HOST_COLOR_ORDER_MODES.includes(hostState.colorOrder) ? hostState.colorOrder : 'host-first-desc';
}

function getHostActivePalette() {
  const scheme = HOST_COLOR_SCHEMES[getHostColorSchemeKey()];
  const mode = getHostUiThemeMode();
  return scheme[mode] || scheme.dark;
}

function getHostColor() {
  return getHostActivePalette().host;
}

function getHostGuestColor() {
  return getHostActivePalette().guest;
}

function getHostVmPaletteColor(idx) {
  const pal = getHostActivePalette().vms;
  const n = pal.length;
  return pal[(((Number(idx) || 0) % n) + n) % n];
}

function arrangeHostConsumers({ hostItem = null, vmItems = [], tailItems = [], valueKey = 'gb', slotKey = 'slotIdx', colorOrder = getHostColorOrderMode() }) {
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

function getMockVmName(idx) {
  const i = Number(idx) || 0;
  return HOST_LED_MOCK_NAMES[i] || `vm-node-${String(i + 1).padStart(2, '0')}`;
}

const HOST_VM_CPU_ALLOCATIONS = [
  { name: 'test', running: true, vcpu: 8, pct: 18, weight: 100, limit: 100, reserve: 0, affinity: '绑定 0-7', allowedLps: [0, 1, 2, 3, 4, 5, 6, 7], color: '#FFB900', cpuGroup: '宿主逻辑核心组' },
  { name: 'win11-arm64', running: true, vcpu: 4, pct: 11, weight: 100, limit: 100, reserve: 10, affinity: '自动调度', allowedLps: null, color: '#6CCB5F', cpuGroup: '宿主逻辑核心组' },
  { name: 'ubuntu-dev', running: false, vcpu: 4, pct: 0, weight: 100, limit: 80, reserve: 0, affinity: '自动调度', allowedLps: null, color: '#C299FF', cpuGroup: '未分组' }
];

function getRunningLedVms(hostThreads, numaCount = 1) {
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

function toggleSelectionKey(list, key) {
  if (!key) return [];
  const arr = Array.isArray(list) ? list : [];
  return arr.includes(key) ? [] : [key];
}

function toSelectionSet(val) {
  if (!val) return null;
  if (val instanceof Set) return val.size ? val : null;
  if (Array.isArray(val)) return val.length ? new Set(val) : null;
  return new Set([String(val)]);
}

function buildActiveFocusSet(selectedList, hoveredKey, validSet = null) {
  const selected = (Array.isArray(selectedList) ? selectedList : []).filter((k) => !validSet || validSet.has(k));
  const hasHover = Boolean(hoveredKey && (!validSet || validSet.has(hoveredKey)));
  if (selected.length === 0 && !hasHover) return null;
  const focusSet = new Set(selected);
  if (hasHover) focusSet.add(hoveredKey);
  return focusSet;
}

const hostState = {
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
  cpuVirtOk: true,
  gpuPvOk: true,
  iommuOk: true,
  isWindowsServer: false,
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

const DEMO_HOST_SNAPSHOT = {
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
  cpuVirtOk: true,
  gpuPvOk: true,
  iommuOk: true,
  isWindowsServer: false
};

let hostActionHandler = null;
let hostFsPickerHandler = null;

function dispatchHostMutation(action, payload, applyDemoFallback, successNotice, onLiveSuccess = null) {
  if (typeof hostActionHandler === 'function') {
    Promise.resolve(hostActionHandler(action, payload))
      .then((handled) => {
        if (handled === false) {
          if (hostState.isLive) hostState.notice = { severity: 'info', text: '此设置仅供查看' };
          else applyDemoFallback?.();
        } else {
          onLiveSuccess?.();
          if (successNotice) hostState.notice = successNotice;
        }
        renderHostAndNetworkPages();
      })
      .catch((err) => {
        hostState.notice = {
          severity: 'error',
          text: err?.message || '宿主机操作失败'
        };
        renderHostAndNetworkPages();
      });
    return;
  }
  if (hostState.isLive) return;
  applyDemoFallback?.();
  if (successNotice) hostState.notice = successNotice;
  renderHostAndNetworkPages();
}

function esc(text) {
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

function labelHtml(title, desc, disabledReason = '', reasonTone = 'action') {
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
  const on = Boolean(hostState.draft[key]);
  return `
    <div class="field-editor-toggle-row ${span2 ? 'host-span-2' : ''}">
      ${labelHtml(title, desc)}
      <div class="winui-switch ${on ? 'on' : ''} ${disabled ? 'disabled' : ''}" data-host-draft-switch="${key}" role="switch" aria-checked="${on}" tabindex="${disabled ? -1 : 0}">
        <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        <span class="switch-state-label">${on ? '启用' : '关闭'}</span>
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
      <button type="button" class="winui-btn primary" data-host-apply="${groupId}" ${dirty ? '' : 'disabled'}>应用</button>
      <button type="button" class="winui-btn" data-host-revert="${groupId}" ${dirty ? '' : 'disabled'}>还原</button>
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

function renderHostSegmentedBarHtml({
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

function formatCompactRate(sendRate, recvRate, format = hostState.railRateFormat) {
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
  return `发 ${txStr} 收 ${rxStr}`;
}

function getSwitchModeLabel(sw, style = hostState.railSwitchSubStyle) {
  const mode = sw.mode || 'Isolated';
  if (style === 'en-3way') {
    return mode;
  }
  if (mode === 'Unknown') return '未知';
  if (mode === 'Bridge') return '桥接';
  if (mode === 'NAT') return 'NAT';
  if (sw.switchKind === 'Internal' || sw.allowManagementOs) return '内网';
  return '隔离';
}

function getNicRailCopy(nic, layout = hostState.railNicLayout) {
  const mediaTitles = {
    wired: '以太网',
    wifi: 'Wi-Fi',
    cellular: '蜂窝网络',
    tunnel: '虚拟隧道'
  };
  const mediaCap = {
    wired: '以太网',
    wifi: 'Wi-Fi',
    cellular: '蜂窝网络',
    tunnel: '虚拟隧道'
  };
  if (layout === 'media-name-rate') {
    return { title: mediaTitles[nic.media] || '网络适配器', sub: nic.name };
  }
  if (layout === 'name-media-rate') {
    return { title: nic.name, sub: mediaCap[nic.media] || nic.mediaNote || '' };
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

// ============================================================================
// Host Memory Object Model (Step 1: Pure Object Ownership without Diagrams)
// ============================================================================
function getMockMemHardwareSpec(sockets, numaCount, totalThreads) {
  if (sockets === 1 && numaCount === 1) {
    if (totalThreads <= 4) return 'DDR4 2666 MT/s';
    if (totalThreads <= 8) return 'DDR4 3200 MT/s';
    if (totalThreads <= 12) return 'LPDDR5 8448 MT/s';
    if (totalThreads <= 16) return 'DDR5 4800 MT/s';
    if (totalThreads <= 24) return 'DDR5 5600 MT/s';
    if (totalThreads <= 32) return 'DDR5 6000 MT/s';
    if (totalThreads <= 64) return 'DDR5 5200 MT/s';
    return 'DDR5 4800 MT/s';
  }
  return 'DDR5 4800 MT/s';
}

function buildHostMemoryBreakdown() {
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  if (hostState.isLive) {
    const totalGb = Math.max(1, Number(HOST_SYS.memoryGb) || 16);
    const rawUsed = Number(HOST_SYS.usedMemoryGb || 0);
    const inUseGb = Number(Math.min(totalGb - 0.1, Math.max(0.1, rawUsed)).toFixed(1));
    const freeGb = Number(Math.max(0.1, totalGb - inUseGb).toFixed(1));

    const liveRunning = [...(hostState.liveVms || []).filter((v) => v.running)]
      .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
    const vmsStable = liveRunning
      .map((vm, slotIdx) => {
        const assignedGb = Number(Math.max(0.1, vm.memoryGb || 0).toFixed(1));
        const isDyn = Boolean(vm.memoryRaw?.DynamicMemoryEnabled);
        const pressureRaw = vm.memoryRaw?.CurrentPressure ?? vm.pressurePct;
        const pressurePct = Number.isFinite(Number(pressureRaw)) && Number(pressureRaw) > 0
          ? Math.round(Number(pressureRaw))
          : null;
        const smartPagingMb = Number(vm.memoryRaw?.SmartPagingWorkingSetSize) || 0;
        const remoteMb = Number(vm.remoteMb) || 0;
        return {
          key: `vm:${vm.name}`,
          name: vm.name,
          slotIdx,
          kind: 'vm',
          color: getHostVmPaletteColor(slotIdx),
          modeText: vm.memoryRaw ? (isDyn ? '动态' : '固定') : '已分配',
          gb: assignedGb,
          pressurePct,
          smartPagingMb,
          remoteMb,
          sharePct: Math.max(1, Math.round((assignedGb / totalGb) * 100))
        };
      });
    const sortedVms = arrangeHostConsumers({ hostItem: null, vmItems: vmsStable, valueKey: 'gb', colorOrder });
    const vmSumGb = Number(sortedVms.reduce((s, item) => s + item.gb, 0).toFixed(1));
    const hostGb = Number(Math.max(0, inUseGb - vmSumGb).toFixed(1));
    const hostSharePct = hostGb > 0 ? Math.max(1, Math.round((hostGb / totalGb) * 100)) : 0;
    const freePct = Math.max(1, Math.round((freeGb / totalGb) * 100));

    const hostItem = {
      key: '__host__',
      name: '宿主机',
      gb: hostGb,
      sharePct: hostSharePct,
      color: hostColor,
      kind: 'host',
      modeText: '系统',
      nodeIndices: [0]
    };
    const freeItem = {
      key: '__free__',
      name: '空闲',
      gb: freeGb,
      sharePct: freePct,
      color: 'rgba(128, 136, 148, 0.32)',
      kind: 'free',
      modeText: '可用',
      nodeIndices: [0]
    };
    const consumers = arrangeHostConsumers({
      hostItem: hostGb > 0 ? hostItem : null,
      vmItems: vmsStable.map((v) => ({ ...v, nodeIndices: [0] })),
      valueKey: 'gb',
      colorOrder
    });
    const liveNodeLabel = String(HOST_SYS.memSpec || '').trim() || '系统内存池';
    const node = {
      nodeIdx: 0,
      label: liveNodeLabel,
      hasRemote: sortedVms.some((v) => v.remoteMb > 0),
      totalGb,
      inUseGb,
      inUsePct: Math.max(1, Math.round((inUseGb / totalGb) * 100)),
      freeGb,
      freePct,
      consumers,
      freeItem,
      barItems: [...consumers, freeItem]
    };
    const vmsOut = sortedVms.map((v) => ({ ...v, nodeIndices: [0] }));
    return {
      totalGb,
      inUseGb,
      inUsePct: node.inUsePct,
      hostGb,
      vmSumGb,
      freeGb,
      nodes: [node],
      vms: vmsOut,
      hostItem,
      freeItem,
      orderedItems: [hostItem, ...vmsOut, freeItem]
    };
  }

  const numaCount = Math.max(1, Math.min(8, Number(hostState.mockNumaCount) || 1));
  const mockSocketCount = Math.max(1, Math.min(2, Number(hostState.mockSocketCount) || 1));
  const mockThreadCount = Math.max(numaCount, Number(hostState.mockThreads) || HOST_SYS.threads || 12);
  const singleNodeLabel = getMockMemHardwareSpec(mockSocketCount, numaCount, mockThreadCount) || '系统内存池';
  const vmCount = Math.max(1, Number(hostState.mockVmCount) || HOST_SYS.runningVmCount || 2);
  const vmsBase = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    const isDynamic = i % 2 === 1;
    const pressurePct = [78, 54, 86, 62, 71, 45][i % 6];
    return {
      key: `vm:${name}`,
      name,
      idx: i,
      slotIdx: i,
      kind: 'vm',
      modeText: isDynamic ? '动态' : '固定',
      pressurePct,
      remoteMb: numaCount >= 2 && i === 2 ? 384 : 0,
      smartPagingMb: i === 3 && vmCount >= 4 ? 128 : 0,
      color: getHostVmPaletteColor(i),
      weight: Math.max(0.45, 1.5 - i * 0.055)
    };
  });

  // Assign each VM to either one local NUMA node or spanning 2 nodes
  const vmTargetsPerVm = vmsBase.map((v) => {
    if (numaCount === 1) return [{ nodeIdx: 0, ratio: 1 }];
    if (v.idx === 0) return [{ nodeIdx: 0, ratio: 1 }];
    if (v.idx === 1) return [{ nodeIdx: 0, ratio: 0.42 }, { nodeIdx: 1, ratio: 0.58 }];
    if (v.idx % 3 === 1) {
      const a = v.idx % numaCount;
      const b = (a + 1) % numaCount;
      return [{ nodeIdx: a, ratio: 0.48 }, { nodeIdx: b, ratio: 0.52 }];
    }
    return [{ nodeIdx: v.idx % numaCount, ratio: 1 }];
  });

  const rawNodes = Array.from({ length: numaCount }, (_, nIdx) => {
    const totalGb = numaCount === 1 ? 15.6 : nIdx === 1 && numaCount === 2 ? 48.0 : 64.0;
    const hostBase = numaCount === 1 ? 6.2 : nIdx === 0 ? Math.min(totalGb * 0.22, 8.2) : Math.min(totalGb * 0.14, 4.4);
    const hostGb = Number(hostBase.toFixed(1));

    const nodeVmSpecs = [];
    vmsBase.forEach((vm, idx) => {
      const hit = vmTargetsPerVm[idx].find((t) => t.nodeIdx === nIdx);
      if (hit) nodeVmSpecs.push({ vm, relWeight: vm.weight * hit.ratio });
    });

    const maxVmBudget = Math.max(0.5, totalGb * 0.86 - hostGb);
    const weightSum = nodeVmSpecs.reduce((s, x) => s + x.relWeight, 0) || 1;
    const targetVmFill = numaCount === 1
      ? Math.min(maxVmBudget, Math.max(3.6, nodeVmSpecs.length * 2.8))
      : Math.min(maxVmBudget, Math.max(totalGb * 0.25, nodeVmSpecs.length * 4.8));

    const vmConsumers = nodeVmSpecs.map(({ vm, relWeight }) => {
      const raw = targetVmFill * (relWeight / weightSum);
      const gb = Number(Math.max(0.4, Math.min(maxVmBudget / Math.max(1, nodeVmSpecs.length * 0.55), raw)).toFixed(1));
      return {
        key: vm.key,
        name: vm.name,
        slotIdx: vm.slotIdx,
        kind: 'vm',
        modeText: vm.modeText,
        pressurePct: vm.pressurePct,
        remoteMb: vm.remoteMb,
        smartPagingMb: vm.smartPagingMb,
        color: vm.color,
        gb,
        sharePct: Math.max(1, Math.round((gb / totalGb) * 100))
      };
    });

    let vmUsed = vmConsumers.reduce((s, c) => s + c.gb, 0);
    if (hostGb + vmUsed > totalGb * 0.92 && vmUsed > 0) {
      const scale = (totalGb * 0.88 - hostGb) / vmUsed;
      vmConsumers.forEach((c) => {
        c.gb = Number(Math.max(0.2, c.gb * scale).toFixed(1));
        c.sharePct = Math.max(1, Math.round((c.gb / totalGb) * 100));
      });
      vmUsed = vmConsumers.reduce((s, c) => s + c.gb, 0);
    }

    const inUseGb = Number((hostGb + vmUsed).toFixed(1));
    const freeGb = Number(Math.max(0.5, totalGb - inUseGb).toFixed(1));
    const inUsePct = Math.max(1, Math.min(99, Math.round((inUseGb / totalGb) * 100)));
    const freePct = Math.max(1, 100 - inUsePct);

    const hostNodeItem = {
      key: '__host__',
      name: '宿主机',
      kind: 'host',
      modeText: '系统',
      color: hostColor,
      gb: hostGb,
      sharePct: Math.max(1, Math.round((hostGb / totalGb) * 100))
    };
    const freeNodeItem = {
      key: '__free__',
      name: '空闲',
      kind: 'free',
      modeText: '可用',
      color: 'rgba(128, 136, 148, 0.32)',
      gb: freeGb,
      sharePct: freePct
    };

    const consumers = arrangeHostConsumers({
      hostItem: hostNodeItem,
      vmItems: vmConsumers,
      valueKey: 'gb',
      colorOrder
    });
    return {
      nodeIdx: nIdx,
      label: numaCount > 1 ? `NUMA ${nIdx}` : singleNodeLabel,
      hasRemote: vmConsumers.some((v) => v.remoteMb > 0),
      totalGb,
      inUseGb,
      inUsePct,
      freeGb,
      freePct,
      consumers,
      freeItem: freeNodeItem,
      barItems: [...consumers, freeNodeItem]
    };
  });

  const totalGb = Number(rawNodes.reduce((s, n) => s + n.totalGb, 0).toFixed(1));
  const inUseGb = Number(rawNodes.reduce((s, n) => s + n.inUseGb, 0).toFixed(1));
  const freeGb = Number(rawNodes.reduce((s, n) => s + n.freeGb, 0).toFixed(1));
  const hostGb = Number(rawNodes.reduce((s, n) => s + (n.consumers.find((c) => c.key === '__host__')?.gb || 0), 0).toFixed(1));

  const vmMap = new Map();
  rawNodes.forEach((n) => {
    n.consumers
      .filter((c) => c.kind === 'vm')
      .forEach((c) => {
        const prev = vmMap.get(c.key);
        if (!prev) {
          vmMap.set(c.key, {
            key: c.key,
            name: c.name,
            slotIdx: c.slotIdx,
            kind: 'vm',
            modeText: c.modeText,
            pressurePct: c.pressurePct,
            remoteMb: c.remoteMb || 0,
            smartPagingMb: c.smartPagingMb || 0,
            color: c.color,
            gb: c.gb,
            nodeIndices: [n.nodeIdx]
          });
        } else {
          prev.gb = Number((prev.gb + c.gb).toFixed(1));
          if (!prev.nodeIndices.includes(n.nodeIdx)) prev.nodeIndices.push(n.nodeIdx);
        }
      });
  });
  const sortedVms = arrangeHostConsumers({
    hostItem: null,
    vmItems: Array.from(vmMap.values()),
    valueKey: 'gb',
    colorOrder
  }).map((v) => ({ ...v, sharePct: Math.max(1, Math.round((v.gb / totalGb) * 100)) }));

  const hostItem = {
    key: '__host__',
    name: '宿主机',
    gb: hostGb,
    sharePct: Math.max(1, Math.round((hostGb / totalGb) * 100)),
    color: hostColor,
    kind: 'host',
    modeText: '系统',
    nodeIndices: rawNodes.map((n) => n.nodeIdx)
  };
  const freeItem = {
    key: '__free__',
    name: '空闲',
    gb: freeGb,
    sharePct: Math.max(1, Math.round((freeGb / totalGb) * 100)),
    color: 'rgba(128, 136, 148, 0.32)',
    kind: 'free',
    nodeIndices: rawNodes.map((n) => n.nodeIdx)
  };

  return {
    totalGb,
    inUseGb,
    inUsePct: Math.max(1, Math.round((inUseGb / totalGb) * 100)),
    hostGb,
    freeGb,
    nodes: rawNodes,
    vms: sortedVms,
    hostItem,
    freeItem,
    orderedItems: [hostItem, ...sortedVms, freeItem]
  };
}

function renderHostMemoryLegendSidebar(mem, focusSet, hoveredKey) {
  const selectedSet = new Set(hostState.selectedMemKeys || []);
  const isMultiNuma = (mem.nodes || []).length > 1;
  const makeChip = (it, extraCls = '') => {
    const nodeSummary = isMultiNuma ? (it.nodeIndices || []).map((idx) => `NUMA ${idx}`).join(', ') : '';
    const extraTip = it.key === '__host__' ? '系统' : (it.smartPagingMb > 0 ? `分页 ${Math.round(it.smartPagingMb)} MB` : '');
    const details = [formatStorageSizeGb(it.gb), extraTip, nodeSummary].filter(Boolean).join(' / ');
    const tipText = `${it.name} (${details})`;
    return `
      <button type="button"
        class="host-led-chip ${extraCls} ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-mem-key="${esc(it.key)}"
        title="${esc(tipText)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host">
        ${makeChip(mem.hostItem)}
      </div>
      <div class="host-led-legend host-led-vm-scroll">
        ${mem.vms.map((v) => makeChip(v)).join('')}
      </div>
    </div>
  `;
}

function renderHostMemoryOverview(mem, focusKeys, hoveredKey, hlCls) {
  const focusSet = toSelectionSet(focusKeys);
  const nodeCount = mem.nodes.length;
  const countCls = nodeCount <= 4 ? `is-mem-count-${nodeCount}` : 'is-mem-count-many';

  const cardsHtml = mem.nodes
    .map((node) => {
      const matchedItems = focusSet ? node.barItems.filter((it) => focusSet.has(it.key)) : [];
      const nodeHasFocus = !focusSet || matchedItems.length > 0;
      const focusedGb = matchedItems.reduce((sum, it) => sum + (it.gb || 0), 0);
      const headReading = formatStoragePairReading(focusSet ? focusedGb : node.inUseGb, node.totalGb);

      const poolTipJson = JSON.stringify({
        kind: 'pool',
        title: node.label,
        sub: formatStoragePairReading(node.inUseGb, node.totalGb),
        slices: [
          ...node.consumers.map((c) => ({
            key: c.key,
            name: c.name,
            value: formatStorageSizeGb(c.gb),
            color: c.color
          })),
          {
            key: '__free__',
            name: '空闲内存',
            value: formatStorageSizeGb(node.freeGb),
            color: 'rgba(128, 136, 148, 0.55)',
            divider: true
          }
        ]
      });

      const segmentsHtml = node.barItems
        .map((c) => {
          const isFree = c.kind === 'free';
          const isFocused = !isFree && Boolean(focusSet && focusSet.has(c.key));
          const isDimmed = Boolean(focusSet) && !isFocused;
          const pct = node.totalGb > 0 ? (c.gb / node.totalGb) * 100 : 0;
          const segId = `${node.nodeIdx}:${c.key}`;
          const cls = [
            'host-share-seg',
            isFree ? 'is-free' : '',
            isFocused ? 'is-focused' : '',
            isDimmed ? 'is-dimmed' : ''
          ].filter(Boolean).join(' ');
          const bgStyle = isFree ? '' : `background:${c.color};`;
          const keyAttr = isFree ? '' : ` data-mem-key="${esc(c.key)}"`;
          return `<div class="${cls}"${keyAttr} data-mem-seg="${esc(segId)}" data-mem-tip="${esc(poolTipJson)}" style="width:${Math.max(0.8, pct).toFixed(2)}%;${bgStyle}"></div>`;
        })
        .join('');

      return `
        <div class="host-share-card host-mem-node-card ${nodeHasFocus ? '' : 'is-dimmed'}" data-mem-node="${node.nodeIdx}">
          <div class="host-share-card-head">
            <div class="host-share-card-title-wrap">
              <div class="host-share-icon-box"><span class="fi">&#xEEA0;</span></div>
              <div class="host-share-title-line">
                <span class="host-share-title">${esc(node.label)}</span>
                ${node.hasRemote ? '<span class="vm-badge is-mini"><span class="vm-badge-text">跨节点</span></span>' : ''}
              </div>
            </div>
            <div class="host-share-reading-col">
              <span class="host-share-reading">${esc(headReading)}</span>
            </div>
          </div>

          <div class="host-share-bar is-hero">${segmentsHtml}</div>
        </div>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-share-stage is-mem-stage ${countCls}">${cardsHtml}</div>
      ${renderHostMemoryLegendSidebar(mem, focusSet, hoveredKey)}
    </div>
  `;
}

const CPU_PERF_BOLT_PATH = 'M9.5 1.5L3.8 8.8h3.7L6.5 14.5l5.7-7.3H8.5l1-5.7z';
const CPU_EFF_LEAF_PATH = 'M17 8C8 10 5.9 16.17 3.82 21.34l1.89.66.95-2.3c.48.17.98.3 1.34.3C19 20 22 3 22 3c-1 2-8 2.25-13 3.25S2 11.5 2 13.5s1.75 3.75 1.75 3.75C7 8 17 8 17 8z';

function parseHostSysCpuInfo(rawCpu) {
  const cleaned = String(rawCpu || '').trim();
  const text = !cleaned || cleaned.toUpperCase() === 'N/A' || cleaned === 'Unknown CPU' ? 'CPU' : cleaned;
  const multiMatch = text.match(/^(.*?)\s*(?:×|x)\s*(\d+)$/i);
  if (multiMatch) {
    return {
      baseModel: multiMatch[1].trim() || text,
      socketCount: Math.max(1, Number(multiMatch[2]) || 1),
      displayTitle: text
    };
  }
  return { baseModel: text, socketCount: 1, displayTitle: text };
}

function getMockCpuHardwareProfile(sockets, numaCount, totalThreads) {
  if (sockets === 1 && numaCount === 1) {
    if (totalThreads <= 4) {
      return { model: 'Intel(R) Core(TM) i3-9100 CPU @ 3.60GHz', hybrid: false, effCount: 0, effFirst: false };
    }
    if (totalThreads <= 8) {
      return { model: 'Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz', hybrid: false, effCount: 0, effFirst: false };
    }
    if (totalThreads <= 12) {
      return { model: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz', hybrid: true, effCount: 4, effFirst: true };
    }
    if (totalThreads <= 16) {
      return { model: 'Intel(R) Core(TM) i5-13400', hybrid: true, effCount: 4, effFirst: false };
    }
    if (totalThreads <= 24) {
      return { model: 'Intel(R) Core(TM) i7-13700K', hybrid: true, effCount: 8, effFirst: false };
    }
    if (totalThreads <= 32) {
      return { model: 'Intel(R) Core(TM) i9-14900K', hybrid: true, effCount: 16, effFirst: false };
    }
    if (totalThreads <= 64) {
      return { model: 'AMD Ryzen Threadripper 7970X 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    }
    return { model: 'AMD EPYC 9554P 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  }

  if (sockets === 1) {
    if (totalThreads <= 4) return { model: 'AMD EPYC 4124P 4-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 8) return { model: 'AMD EPYC 7262 8-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 16) return { model: 'AMD EPYC 9124 16-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 32) return { model: 'AMD EPYC 9224 24-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 64) return { model: 'AMD EPYC 9354P 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    return { model: 'AMD EPYC 9554P 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  }

  const perSocket = totalThreads / Math.max(1, sockets);
  if (perSocket <= 4) return { model: 'AMD EPYC 4124P 4-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 8) return { model: 'AMD EPYC 7262 8-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 16) return { model: 'AMD EPYC 9124 16-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 32) return { model: 'AMD EPYC 9354 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  return { model: 'AMD EPYC 9554 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
}

function getCpuCoreTypeMeta(lp, totalThreads, rawType, hwProfile = null) {
  let resolved = null;
  if (rawType === 1 || (typeof rawType === 'string' && /^(performance|p)$/i.test(rawType))) {
    resolved = 'performance';
  } else if (rawType === 2 || (typeof rawType === 'string' && /^(efficient|e)$/i.test(rawType))) {
    resolved = 'efficient';
  } else if (rawType === 0 || (typeof rawType === 'string' && rawType.trim().toLowerCase() === 'unknown')) {
    resolved = 'unknown';
  } else if (rawType == null && hwProfile?.hybrid && hwProfile.effCount > 0 && hwProfile.effCount < totalThreads) {
    const isEffLp = hwProfile.effFirst
      ? lp < hwProfile.effCount
      : lp >= totalThreads - hwProfile.effCount;
    resolved = isEffLp ? 'efficient' : 'performance';
  } else {
    resolved = 'unknown';
  }

  if (resolved === 'unknown') {
    return { isEff: false, label: '', badgeHtml: '' };
  }

  const isEff = resolved === 'efficient';
  const vb = isEff ? 24 : 16;
  const path = isEff ? CPU_EFF_LEAF_PATH : CPU_PERF_BOLT_PATH;
  const color = isEff ? '#6CCB5F' : '#FAA146';
  return {
    isEff,
    label: isEff ? '能效核' : '性能核',
    badgeHtml: `<svg class="host-led-core-badge" viewBox="0 0 ${vb} ${vb}" aria-hidden="true"><path d="${path}" fill="${color}"/></svg>`
  };
}

// ============================================================================
// Host GPU Overview (3 Redesign Candidates + Legacy Comparison)
// ============================================================================
function parseGpuVramGb(vramStr) {
  const m = String(vramStr || '').trim().match(/^([\d.]+)\s*(TB|GB|MB)$/i);
  if (!m) return 0;
  const v = parseFloat(m[1]) || 0;
  const u = m[2].toUpperCase();
  if (u === 'TB') return v * 1024;
  if (u === 'MB') return v / 1024;
  return v;
}

function normalizeMockGpuCount(raw, fallback = 4) {
  if (raw === '' || raw === null || raw === undefined) return fallback;
  const n = Number(raw);
  if (!Number.isFinite(n)) return fallback;
  return Math.max(0, Math.min(16, Math.round(n)));
}

function isHostNpuDevice(gpu) {
  return String(gpu?.deviceKind || '').toLowerCase() === 'npu';
}

function sortHostGpusBeforeNpus(list) {
  return [...list].sort((a, b) => (isHostNpuDevice(a) ? 1 : 0) - (isHostNpuDevice(b) ? 1 : 0));
}

function getEffectiveHostGpus() {
  const base = Array.isArray(hostState.gpus) && hostState.gpus.length ? hostState.gpus : INITIAL_GPUS;
  if (hostState.isLive) return sortHostGpusBeforeNpus(base);
  const targetCount = normalizeMockGpuCount(hostState.mockGpuCount, 4);
  if (targetCount === 0) return [];
  const basePool = [...base, ...MOCK_EXTRA_GPUS.map((g) => structuredClone(g))];
  if (targetCount <= basePool.length) {
    return sortHostGpusBeforeNpus(basePool.slice(0, targetCount));
  }
  const extras = [];
  for (let idx = basePool.length; idx < targetCount; idx++) {
    const tpl = MOCK_EXTRA_GPUS[(idx - basePool.length) % MOCK_EXTRA_GPUS.length];
    const clone = structuredClone(tpl);
    clone.id = `gpu-${idx}`;
    clone.instanceId = `${String(tpl.instanceId || `PCI\\GPU\\${idx}`).replace(/\\\d+$/, '')}\\${idx}`;
    const offset = ((idx % 4) + 1) * 2 * (idx % 2 === 0 ? 1 : -1);
    const shift = (arr, fallback) => (arr || fallback).map((v) => Math.max(0, Math.min(100, v + offset)));
    clone.pct = Math.max(4, Math.min(92, (tpl.pct || 20) + offset));
    clone.pts3d = shift(tpl.pts3d, [12, 16, 18, 15, 19, 16]);
    clone.ptsCopy = shift(tpl.ptsCopy, [3, 4, 5, 4, 5, 4]);
    clone.ptsEnc = shift(tpl.ptsEnc, [0, 0, 0, 0, 0, 0]);
    clone.ptsDec = shift(tpl.ptsDec, [4, 5, 6, 5, 6, 5]);
    extras.push(clone);
  }
  return sortHostGpusBeforeNpus([...basePool, ...extras]);
}

function buildHostGpuBreakdown(deviceKind = 'gpu') {
  const isNpuView = deviceKind === 'npu';
  const allGpus = getEffectiveHostGpus();
  const gpus = allGpus.filter((g) => (isNpuView ? isHostNpuDevice(g) : !isHostNpuDevice(g)));
  const multiGpu = gpus.length > 1;
  const singleGpu = allGpus.length <= 1;
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  const gpuOnlyTotal = gpus.filter((g) => !isHostNpuDevice(g)).length;
  const npuOnlyTotal = gpus.filter((g) => isHostNpuDevice(g)).length;
  const resolveCardBadgeLabel = (gpu, list, idx) => {
    const isNpu = isHostNpuDevice(gpu);
    const sameKindPrior = list.slice(0, idx).filter((x) => isHostNpuDevice(x) === isNpu).length;
    if (isNpu) return npuOnlyTotal > 1 ? `NPU ${sameKindPrior}` : 'NPU';
    return gpuOnlyTotal > 1 ? `GPU ${sameKindPrior}` : 'GPU';
  };

  if (hostState.isLive) {
    const runningVms = [...(hostState.liveVms || []).filter((v) => v.running)]
      .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
    const vmSlotByName = new Map(runningVms.map((v, i) => [v.name, i]));
    const cards = gpus.map((gpu, gpuIdx) => {
      const isNpu = isHostNpuDevice(gpu);
      const badgeLabel = resolveCardBadgeLabel(gpu, gpus, gpuIdx);
      const totalD3 = Math.round(gpu.pts3d?.at(-1) ?? gpu.pct ?? 0);
      const totalCopy = Math.round(gpu.ptsCopy?.at(-1) ?? 0);
      const totalEnc = Math.round(gpu.ptsEnc?.at(-1) ?? 0);
      const totalDec = Math.round(gpu.ptsDec?.at(-1) ?? 0);
      const assignedList = Array.isArray(gpu.assignedVms) ? gpu.assignedVms : [];
      const vmConsumers = [];
      let vmD3Sum = 0;
      let vmCopySum = 0;
      let vmEncSum = 0;
      let vmDecSum = 0;

      const normHostGpuKey = (raw) => {
        let s = String(raw || '').trim().toUpperCase();
        if (s.startsWith('\\\\?\\')) s = s.slice(4);
        const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
        if (brace >= 0) s = s.slice(0, brace);
        return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
      };
      const thisGpuKey = normHostGpuKey(gpu.instanceId || gpu.id);
      const dedicatedTotalGbEarly = gpu.vramBytes != null ? gpu.vramBytes / 1073741824 : parseGpuVramGb(gpu.vram);
      const isUmaGpuEarly = isNpu || dedicatedTotalGbEarly < 0.5;
      let vmVramSum = 0;

      assignedList.forEach((vmName, idx) => {
        const v = runningVms.find((x) => x.name === vmName);
        if (!v) return;
        const slotIdx = vmSlotByName.has(vmName) ? vmSlotByName.get(vmName) : idx;
        const tel = v.telemetry || {};
        const perAdapter = thisGpuKey && tel.gpuByDevice ? tel.gpuByDevice[thisGpuKey] : null;
        const vmAssignedGpuCount = Array.isArray(v.gpuAssignments) ? v.gpuAssignments.length : (tel.gpuByDevice ? Object.keys(tel.gpuByDevice).length : 1);
        const allowAggregateFallback = !tel.gpuByDevice && vmAssignedGpuCount <= 1;
        const d3 = perAdapter
          ? Math.round((isNpu ? perAdapter.compute : perAdapter.d3) || 0)
          : (allowAggregateFallback ? Math.round((isNpu ? tel.gpuComputePct : tel.gpu3dPct) || 0) : 0);
        const copy = isNpu ? 0 : (perAdapter ? Math.round(perAdapter.copy || 0) : (allowAggregateFallback ? Math.round(tel.gpuCopyPct || 0) : 0));
        const enc = isNpu ? 0 : (perAdapter ? Math.round(perAdapter.enc || 0) : (allowAggregateFallback ? Math.round(tel.gpuEncPct || 0) : 0));
        const dec = isNpu ? 0 : (perAdapter ? Math.round(perAdapter.dec || 0) : (allowAggregateFallback ? Math.round(tel.gpuDecPct || 0) : 0));
        const vmVramGb = perAdapter
          ? Number(((isUmaGpuEarly ? perAdapter.sharedGb : perAdapter.dedicatedGb) || 0).toFixed(2))
          : (allowAggregateFallback ? Number(((isUmaGpuEarly ? tel.gpuSharedUsedGb : tel.gpuDedicatedUsedGb) || 0).toFixed(2)) : 0);
        vmD3Sum += d3;
        vmCopySum += copy;
        vmEncSum += enc;
        vmDecSum += dec;
        vmVramSum += vmVramGb;
        vmConsumers.push({
          key: `vm:${vmName}`,
          name: vmName,
          slotIdx,
          kind: 'vm',
          roleTag: isNpu ? 'NPU-PV 分区' : 'GPU-PV 分区',
          shortRole: isNpu ? 'NPU-PV' : 'GPU-PV',
          color: getHostVmPaletteColor(slotIdx),
          engines: { d3, copy, enc, dec },
          peakPct: Math.max(d3, copy, enc, dec),
          vramGb: vmVramGb,
          active: true
        });
      });

      const attributable = singleGpu || assignedList.length === 0 || (vmD3Sum + vmCopySum + vmEncSum + vmDecSum > 0);
      const hostEngines = {
        d3: Math.max(0, totalD3 - vmD3Sum),
        copy: Math.max(0, totalCopy - vmCopySum),
        enc: Math.max(0, totalEnc - vmEncSum),
        dec: Math.max(0, totalDec - vmDecSum)
      };

      const hostConsumer = {
        key: '__host__',
        name: '宿主机',
        kind: 'host',
        roleTag: isNpu ? '宿主系统与本地 AI 计算' : '宿主桌面与系统合成',
        shortRole: isNpu ? '宿主计算' : '桌面合成',
        color: hostColor,
        engines: hostEngines,
        peakPct: Math.max(hostEngines.d3 || 0, hostEngines.copy || 0, hostEngines.enc || 0, hostEngines.dec || 0),
        active: true
      };
      const consumers = arrangeHostConsumers({
        hostItem: hostConsumer,
        vmItems: vmConsumers,
        valueKey: 'peakPct',
        colorOrder
      });
      const resolvedColorMap = new Map(consumers.map((c) => [c.key, c.color]));

      const engines = (isNpu
        ? [{ id: 'd3', label: '计算', total: Math.min(100, Math.max(totalD3, vmD3Sum)) }]
        : [
            { id: 'd3', label: '3D 渲染', total: Math.min(100, Math.max(totalD3, vmD3Sum)) },
            { id: 'copy', label: '数据复制', total: Math.min(100, Math.max(totalCopy, vmCopySum)) },
            { id: 'enc', label: '视频编码', total: Math.min(100, Math.max(totalEnc, vmEncSum)) },
            { id: 'dec', label: '视频解码', total: Math.min(100, Math.max(totalDec, vmDecSum)) }
          ]
      ).map((eng) => {
        const hVal = hostEngines[eng.id] || 0;
        const engVms = vmConsumers
          .filter((c) => (c.engines[eng.id] || 0) > 0)
          .map((c) => ({ key: c.key, name: c.name, slotIdx: c.slotIdx, color: resolvedColorMap.get(c.key) || c.color, val: c.engines[eng.id] || 0 }));
        const engHost = hVal > 0 ? { key: '__host__', name: '宿主机', color: hostColor, val: hVal } : null;
        return {
          ...eng,
          slices: arrangeHostConsumers({ hostItem: engHost, vmItems: engVms, valueKey: 'val', colorOrder })
        };
      });

      const totalPct = Math.max(...engines.map((e) => e.total), 0);
      const totalWeight = consumers.reduce((s, c) => s + (c.peakPct || 0), 0) || 1;
      const shareBar = consumers.map((c) => ({
        key: c.key,
        name: c.name,
        color: c.color,
        pctOfCard: c.peakPct || 0,
        shareRatio: ((c.peakPct || 0) / totalWeight) * totalPct
      }));

      const dedicatedTotalGb = gpu.vramBytes != null ? gpu.vramBytes / 1073741824 : parseGpuVramGb(gpu.vram);
      const isUmaGpu = isNpu || dedicatedTotalGb < 0.5;
      const vramTotalGb = isUmaGpu
        ? (gpu.sharedVramBytes != null ? gpu.sharedVramBytes / 1073741824 : Number(Math.max(2, (Number(HOST_SYS.memoryGb) || 16) * 0.5).toFixed(1)))
        : dedicatedTotalGb;
      const liveVramUsed = isUmaGpu ? gpu.sharedVramUsedGb : gpu.vramUsedGb;
      if (liveVramUsed != null) {
        hostConsumer.vramGb = Number(Math.max(0, Number(liveVramUsed) - vmVramSum).toFixed(2));
      }
      const vramCard = liveVramUsed != null && vramTotalGb > 0
        ? {
            label: isNpu ? '共享内存' : isUmaGpu ? '共享显存' : '专用显存',
            isUma: isUmaGpu,
            totalGb: vramTotalGb,
            usedGb: Number(Math.min(vramTotalGb, Math.max(0, Number(liveVramUsed) || 0)).toFixed(1)),
            slices: consumers
              .filter((c) => (c.vramGb || 0) > 0)
              .map((c) => ({
                key: c.key,
                name: c.name,
                color: c.color,
                val: Number((((c.vramGb || 0) / vramTotalGb) * 100).toFixed(2)),
                vramGb: c.vramGb
              }))
          }
        : null;

      return { gpuIdx, isNpu, badgeLabel, gpu, totalPct, attributable, consumers, engines, shareBar, vramCard };
    });

    const hostItem = {
      key: '__host__',
      name: '宿主机',
      color: hostColor,
      peakPct: cards.reduce((m, c) => Math.max(m, c.consumers.find((x) => x.key === '__host__')?.peakPct || 0), 0),
      gpuIndices: cards.map((c) => c.gpuIdx)
    };
    const vmByKey = new Map();
    cards.forEach((c) => {
      c.consumers
        .filter((x) => x.kind === 'vm')
        .forEach((x) => {
          const prev = vmByKey.get(x.key);
          if (!prev) {
            vmByKey.set(x.key, {
              key: x.key,
              name: x.name,
              slotIdx: x.slotIdx,
              color: x.color,
              peakPct: x.peakPct ?? 0,
              gpuIndices: [c.gpuIdx]
            });
          } else {
            prev.peakPct = Math.max(prev.peakPct, x.peakPct ?? 0);
            if (!prev.gpuIndices.includes(c.gpuIdx)) prev.gpuIndices.push(c.gpuIdx);
          }
        });
    });
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: Array.from(vmByKey.values()),
      valueKey: 'peakPct',
      colorOrder
    });
    const activeIdx = Math.min(cards.length - 1, Math.max(0, Number(hostState.selectedGpuIdx) || 0));
    const activeCard = cards[activeIdx] || cards[0];
    return { deviceKind: isNpuView ? 'npu' : 'gpu', cards, activeCard, multiGpu, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const vmCount = Math.max(1, Number(hostState.mockVmCount) || HOST_SYS.runningVmCount || 2);
  const vms = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    return {
      key: `vm:${name}`,
      name,
      slotIdx: i,
      color: getHostVmPaletteColor(i)
    };
  });

  const cards = gpus.map((gpu, gpuIdx) => {
    const isNpu = isHostNpuDevice(gpu);
    const badgeLabel = resolveCardBadgeLabel(gpu, gpus, gpuIdx);
    const baseD3 = Math.round(gpu.pts3d?.at(-1) ?? gpu.pct ?? 14);
    const baseCopy = Math.round(gpu.ptsCopy?.at(-1) ?? 4);
    const baseEnc = Math.round(gpu.ptsEnc?.at(-1) ?? 2);
    const baseDec = Math.round(gpu.ptsDec?.at(-1) ?? 8);

    const assignedNames = Array.isArray(gpu.assignedVms) ? gpu.assignedVms : [];
    const matched = assignedNames.length ? vms.filter((vm) => assignedNames.includes(vm.name)) : [];
    const extraPool = vms.slice(2).filter((_, exIdx) => exIdx % Math.max(1, gpus.length) === gpuIdx);
    const activePool = [...matched, ...extraPool];
    if (!activePool.length && gpu.partitionable && vms.length) {
      activePool.push(vms[gpuIdx % vms.length]);
    }

    const hostEngines = gpu.mockHost || { d3: 4, copy: 1, enc: 0, dec: 1 };
    const hostConsumer = {
      key: '__host__',
      name: '宿主机',
      kind: 'host',
      roleTag: '宿主桌面与系统合成',
      shortRole: '桌面合成',
      color: hostColor,
      engines: hostEngines,
      peakPct: Math.max(hostEngines.d3 || 0, hostEngines.copy || 0, hostEngines.enc || 0, hostEngines.dec || 0),
      active: true
    };
    const rawVmConsumers = [];

    if (gpu.partitionable) {
      activePool.forEach((vm, idx) => {
        const profile = Array.isArray(gpu.mockVmProfiles) && gpu.mockVmProfiles[idx];
        const d3 = profile ? profile.d3 : (idx === 0 ? 6 : idx === 1 ? 4 : Math.max(1, 3 - (idx % 3)));
        const copy = profile ? profile.copy : (idx === 0 ? 2 : idx === 1 ? 1 : (idx % 2 === 0 ? 1 : 0));
        const enc = profile ? profile.enc : (idx === 0 ? 2 : 0);
        const dec = profile ? profile.dec : (idx === 0 ? 2 : idx === 1 ? 5 : (idx % 2 === 1 ? 2 : 0));
        rawVmConsumers.push({
          key: vm.key,
          name: vm.name,
          slotIdx: vm.slotIdx,
          kind: 'vm',
          roleTag: 'GPU-PV 分区',
          shortRole: 'GPU-PV',
          color: vm.color,
          engines: { d3, copy, enc, dec },
          peakPct: Math.max(d3, copy, enc, dec),
          active: true
        });
      });
    }

    const consumers = arrangeHostConsumers({
      hostItem: hostConsumer,
      vmItems: rawVmConsumers,
      valueKey: 'peakPct',
      colorOrder
    });
    const resolvedColorMap = new Map(consumers.map((c) => [c.key, c.color]));

    const sumOrBase = (prop, fallback) =>
      Math.min(100, consumers.reduce((s, c) => s + (c.engines[prop] || 0), 0) || fallback);

    const engines = (isNpu
      ? [{ id: 'd3', label: '计算', total: sumOrBase('d3', baseD3) }]
      : [
          { id: 'd3', label: '3D 渲染', total: sumOrBase('d3', baseD3) },
          { id: 'copy', label: '数据复制', total: sumOrBase('copy', baseCopy) },
          { id: 'enc', label: '视频编码', total: sumOrBase('enc', baseEnc) },
          { id: 'dec', label: '视频解码', total: sumOrBase('dec', baseDec) }
        ]
    ).map((eng) => {
      const hVal = hostEngines[eng.id] || 0;
      const engVms = rawVmConsumers
        .filter((c) => (c.engines[eng.id] || 0) > 0)
        .map((c) => ({ key: c.key, name: c.name, slotIdx: c.slotIdx, color: resolvedColorMap.get(c.key) || c.color, val: c.engines[eng.id] || 0 }));
      const engHost = hVal > 0 ? { key: '__host__', name: '宿主机', color: hostColor, val: hVal } : null;
      return {
        ...eng,
        slices: arrangeHostConsumers({ hostItem: engHost, vmItems: engVms, valueKey: 'val', colorOrder })
      };
    });

    const totalPct = Math.max(...engines.map((e) => e.total), 0);
    const totalWeight = consumers.reduce((s, c) => s + (c.peakPct || 0), 0) || 1;
    const shareBar = consumers.map((c) => ({
      key: c.key,
      name: c.name,
      color: c.color,
      pctOfCard: c.peakPct || 0,
      shareRatio: ((c.peakPct || 0) / totalWeight) * totalPct
    }));

    const dedicatedTotalGb = gpu.vramBytes != null ? gpu.vramBytes / 1073741824 : parseGpuVramGb(gpu.vram);
    const isUmaGpu = isNpu || dedicatedTotalGb < 0.5;
    const vramLabel = isNpu ? '共享内存' : isUmaGpu ? '共享显存' : '专用显存';
    const vramTotalGb = isUmaGpu
      ? Number(Math.max(2, (Number(HOST_SYS.memoryGb) || 16) * 0.5).toFixed(1))
      : dedicatedTotalGb;
    const hostBaseFactor = isUmaGpu ? 0.16 : 0.08;
    const hostVramGb = Number(Math.min(vramTotalGb * 0.22, Math.max(0.6, vramTotalGb * hostBaseFactor)).toFixed(1));
    const budgetCap = isUmaGpu ? 0.52 : 0.85;
    const maxVmBudget = Math.max(0.2, vramTotalGb * budgetCap - hostVramGb);
    const vmList = consumers.filter((c) => c.kind === 'vm');
    const vmBaseWeight = isUmaGpu ? 0.08 : 0.14;
    const rawVmVram = vmList.map((c, idx) =>
      Math.max(0.3, vramTotalGb * (vmBaseWeight + Math.min(0.26, (c.peakPct || 6) / 100)) * Math.max(0.45, 1 - idx * 0.08))
    );
    const rawSum = rawVmVram.reduce((s, v) => s + v, 0) || 1;
    const scale = rawSum > maxVmBudget ? maxVmBudget / rawSum : 1;
    const minPerVm = Math.min(0.2, maxVmBudget / Math.max(1, vmList.length));
    let vmIdx = 0;
    consumers.forEach((c) => {
      if (c.kind === 'host') {
        c.vramGb = hostVramGb;
      } else {
        c.vramGb = Number(Math.max(minPerVm, rawVmVram[vmIdx++] * scale).toFixed(1));
      }
    });
    const vramHostSlice = hostVramGb > 0
      ? {
          key: '__host__',
          name: '宿主机',
          color: hostColor,
          val: Number(((hostVramGb / vramTotalGb) * 100).toFixed(2)),
          vramGb: hostVramGb
        }
      : null;
    const vramVmSlices = vmList
      .filter((c) => (c.vramGb || 0) > 0)
      .map((c) => ({
        key: c.key,
        name: c.name,
        slotIdx: c.slotIdx,
        color: c.color,
        val: Number((((c.vramGb || 0) / vramTotalGb) * 100).toFixed(2)),
        vramGb: c.vramGb
      }));
    const vramSlices = arrangeHostConsumers({
      hostItem: vramHostSlice,
      vmItems: vramVmSlices,
      valueKey: 'vramGb',
      colorOrder
    });
    const vramUsedGb = Number(Math.min(vramTotalGb, vramSlices.reduce((s, x) => s + (x.vramGb || 0), 0)).toFixed(1));
    const vramCard = { label: vramLabel, isUma: isUmaGpu, totalGb: vramTotalGb, usedGb: vramUsedGb, slices: vramSlices };

    return {
      gpuIdx,
      isNpu,
      badgeLabel,
      gpu,
      totalPct,
      attributable: true,
      consumers,
      engines,
      shareBar,
      vramCard
    };
  });

  const activeCard = cards[0] || null;
  const hostPeakGlobal = cards.reduce((m, c) => Math.max(m, c.consumers.find((x) => x.key === '__host__')?.peakPct || 0), 0);
  const hostItem = {
    key: '__host__',
    name: '宿主机',
    color: hostColor,
    peakPct: hostPeakGlobal,
    gpuIndices: cards.map((c) => c.gpuIdx)
  };
  const vmByKey = new Map();
  cards.forEach((c) => {
    c.consumers
      .filter((x) => x.kind === 'vm')
      .forEach((x) => {
        const prev = vmByKey.get(x.key);
        if (!prev) {
          vmByKey.set(x.key, {
            key: x.key,
            name: x.name,
            slotIdx: x.slotIdx,
            color: x.color,
            peakPct: x.peakPct ?? 0,
            gpuIndices: [c.gpuIdx]
          });
        } else {
          prev.peakPct = Math.max(prev.peakPct, x.peakPct ?? 0);
          if (!prev.gpuIndices.includes(c.gpuIdx)) prev.gpuIndices.push(c.gpuIdx);
        }
      });
  });
  const vmItems = arrangeHostConsumers({
    hostItem: null,
    vmItems: Array.from(vmByKey.values()),
    valueKey: 'peakPct',
    colorOrder
  });

  return {
    deviceKind: isNpuView ? 'npu' : 'gpu',
    cards,
    activeCard,
    multiGpu,
    hostItem,
    vmItems,
    orderedItems: [hostItem, ...vmItems]
  };
}

function renderHostGpuLegendSidebar(gpuData, hoveredKey) {
  const selectedSet = new Set(hostState.selectedGpuKeys || []);
  const cardLabelByIdx = new Map(gpuData.cards.map((c) => [c.gpuIdx, c.badgeLabel || `GPU ${c.gpuIdx}`]));
  const makeChip = (it) => {
    const gList = (it.gpuIndices || []).map((idx) => cardLabelByIdx.get(idx) || `GPU ${idx}`).join(' / ');
    const parts = [];
    if (Number.isFinite(it.peakPct)) parts.push(`${Number(it.peakPct).toFixed(1)}%`);
    if (it.vramGb > 0) parts.push(formatStorageSizeGb(it.vramGb));
    if (gList) parts.push(gList);
    const tipText = parts.length ? `${it.name} (${parts.join(' / ')})` : it.name;
    return `
      <button type="button"
        class="host-led-chip ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-gpu-key="${esc(it.key)}"
        title="${esc(tipText)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host">
        ${makeChip(gpuData.hostItem)}
      </div>
      <div class="host-led-legend host-led-vm-scroll">
        ${gpuData.vmItems.map((v) => makeChip(v)).join('')}
      </div>
    </div>
  `;
}

function renderHostGpuHeaderHtml(card, isMultiGpu) {
  const iconHtml = card.isNpu ? renderNpuIconSvg(16) : '<span class="fi">&#xF211;</span>';
  const badgeText = card.badgeLabel || (card.isNpu ? (isMultiGpu ? `NPU ${card.gpuIdx}` : 'NPU') : (isMultiGpu ? `GPU ${card.gpuIdx}` : 'GPU'));
  const titleHtml = `<span class="host-gpu-head-idx">${esc(badgeText)}</span><span class="host-gpu-head-model" title="${esc(card.gpu.name)}">${esc(card.gpu.name)}</span>`;
  return `
    <div class="host-gpu-head">
      <div class="host-gpu-head-left">
        <div class="host-gpu-head-icon">${iconHtml}</div>
        <div class="host-gpu-head-title-row">
          ${titleHtml}
        </div>
      </div>
    </div>
  `;
}

function renderHostGpuOverview(gpuData, focusKeys, hoveredKey) {
  const focusSet = toSelectionSet(focusKeys);
  const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;
  const activeEngKey = hostState.selectedGpuEngine;
  const hasEngSelection = Boolean(activeEngKey);
  const isMultiGpu = gpuData.cards.length > 1;

  const isNpuView = gpuData.deviceKind === 'npu';
  const emptyIconHtml = isNpuView ? renderNpuIconSvg(16) : '<span class="fi">&#xF211;</span>';
  const emptyTitle = isNpuView ? '未检测到物理 NPU' : '未检测到物理 GPU';

  const sectionsHtml = gpuData.cards.length === 0
    ? `
      <section class="host-gpu-section is-empty">
        <div class="host-gpu-head">
          <div class="host-gpu-head-left">
            <div class="host-gpu-head-icon">${emptyIconHtml}</div>
            <div class="host-gpu-head-title-row">
              <span class="host-gpu-head-idx host-cpu-single-model">${emptyTitle}</span>
            </div>
          </div>
        </div>
      </section>
    `
    : gpuData.cards
    .map((card) => {
      const assignedOnCard = !focusSet || card.consumers.some((c) => focusSet.has(c.key));
      const sectionDimmed = !hasEngSelection && Boolean(focusSet) && !assignedOnCard;

      const vramTileHtml = (() => {
        if (!card.vramCard) return '';
        const vramFullKey = `${card.gpuIdx}:vram`;
        const isVramSel = activeEngKey === vramFullKey;
        const matchedVram = focusSet && card.attributable
          ? card.vramCard.slices.filter((s) => focusSet.has(s.key) && s.vramGb > 0)
          : [];
        const matchedGb = matchedVram.reduce((s, x) => s + (x.vramGb || 0), 0);
        const vramReading = formatStoragePairReading(
          focusSet && card.attributable ? matchedGb : card.vramCard.usedGb,
          card.vramCard.totalGb
        );
        const vramFreeGb = Math.max(0, (card.vramCard.totalGb || 0) - (card.vramCard.usedGb || 0));
        const vramBarSlices = [
          ...card.vramCard.slices,
          ...(vramFreeGb > 0.01 && card.vramCard.totalGb > 0
            ? [{ key: '__free__', name: '空闲', val: (vramFreeGb / card.vramCard.totalGb) * 100, vramGb: vramFreeGb, color: 'rgba(128, 136, 148, 0.35)', isFree: true }]
            : [])
        ];
        const vramBarHtml = renderHostSegmentedBarHtml({
          slices: vramBarSlices,
          focusKeys: card.attributable ? focusSet : null,
          attrName: 'data-gpu-key',
          getKey: (s) => s.key,
          getVal: (s) => s.val
        });
        const isVramHi = hasEngSelection
          ? isVramSel
          : Boolean(focusSet && card.attributable && matchedGb > 0);
        const isVramDim = hasEngSelection
          ? !isVramSel
          : Boolean(focusSet && card.attributable && matchedGb === 0);
        const vramLabel = card.vramCard.label || '专用显存';
        const vramTipJson = JSON.stringify({
          gpuIdx: card.gpuIdx,
          isMultiGpu,
          id: 'vram',
          label: vramLabel,
          sub: vramReading,
          slices: [
            ...card.vramCard.slices.map((s) => ({
              key: s.key,
              name: s.name,
              value: formatStorageSizeGb(s.vramGb),
              color: s.color
            })),
            ...(vramFreeGb > 0.01
              ? [{ key: '__free__', name: '空闲', value: formatStorageSizeGb(vramFreeGb), color: 'rgba(128, 136, 148, 0.55)', divider: true }]
              : [])
          ]
        });
        const vramCls = [
          'host-cpu-bar-tile',
          'host-gpu-eng-card',
          'host-gpu-bar-card',
          'host-gpu-vram-tile',
          isVramDim ? 'is-dimmed' : '',
          isVramHi ? 'is-highlighted' : '',
          isVramSel ? 'is-core-selected' : ''
        ].filter(Boolean).join(' ');
        return `
          <div class="${vramCls}" data-gpu-eng-card="${esc(vramFullKey)}" data-gpu-tip="${esc(vramTipJson)}" style="--led-color:${matchedVram[0]?.color || getHostColor()};">
            <div class="host-led-tile-head">
              <span class="host-led-lp-wrap">
                <span class="host-led-lp">${esc(vramLabel)}</span>
              </span>
              <span class="host-led-pct">${esc(vramReading)}</span>
            </div>
            ${vramBarHtml}
          </div>
        `;
      })();

      const tilesHtml = card.engines
        .map((eng) => {
          const engFullKey = `${card.gpuIdx}:${eng.id}`;
          const isCardSelected = activeEngKey === engFullKey;
          const matchedSlices = focusSet && card.attributable ? eng.slices.filter((s) => focusSet.has(s.key) && s.val > 0) : [];
          const matchedPct = Math.min(100, matchedSlices.reduce((sum, s) => sum + (s.val || 0), 0));
          const displayPct = focusSet && card.attributable ? matchedPct : eng.total;

          const positiveSlices = eng.slices.filter((s) => s.val > 0);
          const idlePct = Math.max(0, 100 - Math.min(100, Number(eng.total) || 0));
          const engBarSlices = [
            ...positiveSlices,
            ...(idlePct > 0.05 ? [{ key: '__free__', name: '空闲', val: idlePct, color: 'rgba(128, 136, 148, 0.35)', isFree: true }] : [])
          ];
          const barHtml = renderHostSegmentedBarHtml({
            slices: engBarSlices,
            focusKeys: card.attributable ? focusSet : null,
            attrName: 'data-gpu-key',
            getKey: (s) => s.key,
            getVal: (s) => s.val
          });

          const isTileHighlighted = hasEngSelection
            ? isCardSelected
            : Boolean(focusSet && card.attributable && displayPct > 0);
          const isTileDimmed = hasEngSelection
            ? !isCardSelected
            : Boolean(focusSet && card.attributable && displayPct === 0);

          const tipJson = JSON.stringify({
            gpuIdx: card.gpuIdx,
            isMultiGpu,
            id: eng.id,
            label: eng.label,
            slices: [
              ...positiveSlices.map((s) => ({ key: s.key, name: s.name, pct: Number(s.val).toFixed(1), color: s.color })),
              { key: '__free__', name: '空闲', pct: idlePct.toFixed(1), color: 'rgba(128, 136, 148, 0.55)', divider: true }
            ]
          });

          const cls = [
            'host-cpu-bar-tile',
            'host-gpu-eng-card',
            'host-gpu-bar-card',
            card.engines.length === 1 ? 'host-gpu-full-tile' : '',
            isTileDimmed ? 'is-dimmed' : '',
            isTileHighlighted ? 'is-highlighted' : '',
            isCardSelected ? 'is-core-selected' : ''
          ].filter(Boolean).join(' ');
          const pctText = Number.isFinite(Number(displayPct)) ? `${Number(displayPct).toFixed(1)}%` : '--';

          return `
            <div class="${cls}" data-gpu-eng-card="${esc(engFullKey)}" data-gpu-tip="${esc(tipJson)}" style="--led-color:${matchedSlices[0]?.color || getHostColor()};">
              <div class="host-led-tile-head">
                <span class="host-led-lp-wrap">
                  <span class="host-led-lp">${esc(eng.label)}</span>
                </span>
                <span class="host-led-pct">${pctText}</span>
              </div>
              ${barHtml}
            </div>
          `;
        })
        .join('');

      return `
        <section class="host-gpu-section ${sectionDimmed ? 'is-dimmed' : ''}" data-gpu-section="${card.gpuIdx}">
          ${renderHostGpuHeaderHtml(card, isMultiGpu)}
          <div class="host-gpu-bar-grid">${vramTileHtml}${tilesHtml}</div>
        </section>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-gpu-stage">${sectionsHtml}</div>
      ${gpuData.cards.length > 0 ? renderHostGpuLegendSidebar(gpuData, hoveredKey) : ''}
    </div>
  `;
}

// ============================================================================
// Host Storage Overview (3 Clean Bar Candidates: Capacity + Live IO + Tooltips)
// ============================================================================
const STORAGE_STYLE_CANDIDATES = ['cap-plus-io', 'side-by-side', 'capacity-hero'];
const STORAGE_SPEED_MODES = ['off', 'header-pill', 'footer-row', 'dual-bar'];
const STORAGE_SPEED_IDLE_MODES = ['hide-idle', 'always'];

function parseStorageRateMb(rateStr) {
  const m = String(rateStr || '0 KB/s').trim().match(/^([\d.]+)\s*(KB\/s|MB\/s|GB\/s)$/i);
  if (!m) return 0;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'GB/S') return val * 1024;
  if (unit === 'KB/S') return val / 1024;
  return val;
}

function parseStorageSizeGb(sizeStr) {
  const cleaned = String(sizeStr || '0 GB').replaceAll(',', '').trim();
  const m = cleaned.match(/^([\d.]+)\s*(TB|GB|GiB|MB)$/i);
  if (!m) return 100;
  const val = parseFloat(m[1]) || 0;
  const unit = m[2].toUpperCase();
  if (unit === 'TB') return val * 1024;
  if (unit === 'MB') return val / 1024;
  return val || 100;
}

function formatStorageSizeGb(gb) {
  const val = Math.max(0, Number(gb) || 0);
  if (val <= 0) return '0.0 GB';
  if (val >= 1000) return `${(val / 1024).toFixed(2)} TB`;
  if (val >= 1) return `${val.toFixed(1)} GB`;
  const mb = val * 1024;
  if (mb >= 1) return `${mb >= 10 ? Math.round(mb) : mb.toFixed(1)} MB`;
  const kb = mb * 1024;
  if (kb >= 1) return `${Math.round(kb)} KB`;
  return `${Math.max(1, Math.round(kb * 1024))} B`;
}

function formatStorageRateMb(mb) {
  const val = Math.max(0, Number(mb) || 0);
  if (val <= 0) return '0 KB/s';
  if (val >= 1024) return `${(val / 1024).toFixed(2)} GB/s`;
  if (val >= 1) return `${val.toFixed(1)} MB/s`;
  const kb = val * 1024;
  if (kb >= 1) return `${kb >= 10 ? Math.round(kb) : kb.toFixed(1)} KB/s`;
  return `${Math.max(1, Math.round(kb * 1024))} B/s`;
}

function formatStoragePairReading(usedGb, totalGb) {
  const totalText = formatStorageSizeGb(totalGb);
  const ti = totalText.lastIndexOf(' ');
  const totalUnit = ti > 0 ? totalText.slice(ti + 1) : '';
  const uVal = Math.max(0, Number(usedGb) || 0);
  if (uVal <= 0 && totalUnit) {
    return `${totalUnit === 'TB' ? '0.00' : '0.0'} / ${totalText}`;
  }
  const usedText = formatStorageSizeGb(uVal);
  const ui = usedText.lastIndexOf(' ');
  const usedUnit = ui > 0 ? usedText.slice(ui + 1) : '';
  return usedUnit && usedUnit === totalUnit ? `${usedText.slice(0, ui)} / ${totalText}` : `${usedText} / ${totalText}`;
}

const HOST_STORAGE_PRESETS = {
  default: {
    defaultVmCount: '4',
    disks: null
  },
  'idle-silent': {
    defaultVmCount: '4',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 SDBPTPZ-1T00-1024',
        sizeText: '867.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s',
        hostGb: 168.4,
        assignments: [
          { vmIdx: 0, actualGb: 32.0 },
          { vmIdx: 1, actualGb: 24.0 }
        ]
      },
      {
        number: 1,
        name: 'WD Blue SN580 NVMe 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s',
        hostGb: 24.0,
        assignments: [
          { vmIdx: 2, actualGb: 51.0 }
        ]
      },
      {
        number: 2,
        name: 'Crucial P3 Plus NVMe 4TB',
        sizeText: '3,726.0 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  },
  'single-nvme': {
    defaultVmCount: '3',
    disks: [
      {
        number: 0,
        name: 'Micron 2450 NVMe 1TB',
        sizeText: '953.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 18,
        readRate: '62.4 MB/s',
        writeRate: '28.5 MB/s',
        hostGb: 148.0,
        assignments: [
          { vmIdx: 0, actualGb: 64.0 },
          { vmIdx: 1, actualGb: 48.0 },
          { vmIdx: 2, actualGb: 32.0 }
        ]
      }
    ]
  },
  'high-usage': {
    defaultVmCount: '4',
    disks: [
      {
        number: 0,
        name: 'Samsung PM9A1 NVMe 512GB',
        sizeText: '476.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 68,
        readRate: '112.6 MB/s',
        writeRate: '76.4 MB/s',
        hostGb: 148.0,
        assignments: [
          { vmIdx: 0, actualGb: 112.0 },
          { vmIdx: 1, actualGb: 98.0 },
          { vmIdx: 3, actualGb: 86.0 }
        ]
      },
      {
        number: 1,
        name: 'WDC WD_BLACK SN850X 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 24,
        readRate: '45.0 MB/s',
        writeRate: '30.2 MB/s',
        hostGb: 64.0,
        assignments: [
          { vmIdx: 2, actualGb: 280.0 }
        ]
      }
    ]
  },
  'passthrough-mix': {
    defaultVmCount: '2',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 1TB',
        sizeText: '953.9 GB',
        offline: false,
        canPassthrough: false,
        pct: 6,
        readRate: '18.2 MB/s',
        writeRate: '7.4 MB/s',
        hostGb: 164.0,
        assignments: [
          { vmIdx: 0, actualGb: 56.0 }
        ]
      },
      {
        number: 1,
        name: 'Samsung SSD 990 PRO 2TB',
        sizeText: '1,863.0 GB',
        offline: true,
        canPassthrough: false,
        pct: 42,
        readRate: '148.5 MB/s',
        writeRate: '68.0 MB/s',
        passthroughVmIdx: 1
      },
      {
        number: 2,
        name: 'WD Ultrastar DC HC310 4TB',
        sizeText: '3,726.0 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  },
  'multi-vm': {
    defaultVmCount: '8',
    disks: [
      {
        number: 0,
        name: 'Solidigm P44 Pro 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 22,
        readRate: '64.0 MB/s',
        writeRate: '32.0 MB/s',
        hostGb: 150.0,
        assignments: [
          { vmIdx: 0, actualGb: 142.0 },
          { vmIdx: 1, actualGb: 210.0 },
          { vmIdx: 3, actualGb: 118.0 },
          { vmIdx: 4, actualGb: 164.0 },
          { vmIdx: 6, actualGb: 96.0 }
        ]
      },
      {
        number: 1,
        name: 'Samsung 980 PRO 1TB',
        sizeText: '931.5 GB',
        offline: false,
        canPassthrough: false,
        pct: 18,
        readRate: '49.4 MB/s',
        writeRate: '22.8 MB/s',
        hostGb: 88.0,
        assignments: [
          { vmIdx: 2, actualGb: 240.0 },
          { vmIdx: 5, actualGb: 175.0 },
          { vmIdx: 7, actualGb: 148.0 }
        ]
      }
    ]
  },
  'host-only': {
    defaultVmCount: '0',
    disks: [
      {
        number: 0,
        name: 'WDC CH SN530 SDBPTPZ-1T00-1024',
        sizeText: '867.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 4,
        readRate: '12.0 MB/s',
        writeRate: '4.8 MB/s',
        hostGb: 214.0,
        assignments: []
      },
      {
        number: 1,
        name: 'WDC WD_BLACK SN850X 2TB',
        sizeText: '1,863.0 GB',
        offline: false,
        canPassthrough: false,
        pct: 1,
        readRate: '2.4 MB/s',
        writeRate: '0.8 MB/s',
        hostGb: 412.0,
        assignments: []
      }
    ]
  },
  'enterprise-6disk': {
    defaultVmCount: '8',
    disks: [
      {
        number: 0,
        name: 'Micron 7450 PRO 480GB NVMe System Boot',
        sizeText: '447.1 GB',
        offline: false,
        canPassthrough: false,
        pct: 64,
        readRate: '96.4 MB/s',
        writeRate: '58.2 MB/s',
        hostGb: 142.0,
        assignments: [
          { vmIdx: 0, actualGb: 152.0 },
          { vmIdx: 1, actualGb: 122.0 }
        ]
      },
      {
        number: 1,
        name: 'Intel Optane SSD P5800X 800GB High Endurance Cache',
        sizeText: '745.2 GB',
        offline: false,
        canPassthrough: false,
        pct: 38,
        readRate: '185.0 MB/s',
        writeRate: '124.0 MB/s',
        hostGb: 48.0,
        assignments: [
          { vmIdx: 2, actualGb: 118.0 },
          { vmIdx: 3, actualGb: 102.0 },
          { vmIdx: 4, actualGb: 90.0 }
        ]
      },
      {
        number: 2,
        name: 'Samsung PM9A3 U.2 Enterprise 1.92TB',
        sizeText: '1,788.1 GB',
        offline: false,
        canPassthrough: false,
        pct: 22,
        readRate: '74.2 MB/s',
        writeRate: '42.6 MB/s',
        hostGb: 64.0,
        assignments: [
          { vmIdx: 5, actualGb: 180.0 },
          { vmIdx: 6, actualGb: 145.0 },
          { vmIdx: 7, actualGb: 112.0 }
        ]
      },
      {
        number: 3,
        name: 'KIOXIA CM6-R Enterprise NVMe 3.84TB',
        sizeText: '3,576.2 GB',
        offline: true,
        canPassthrough: false,
        pct: 49,
        readRate: '320.4 MB/s',
        writeRate: '140.0 MB/s',
        passthroughVmIdx: 0
      },
      {
        number: 4,
        name: 'Solidigm D5-P5316 QLC Enterprise 7.68TB',
        sizeText: '7,152.5 GB',
        offline: false,
        canPassthrough: false,
        pct: 9,
        readRate: '54.0 MB/s',
        writeRate: '19.5 MB/s',
        hostGb: 120.0,
        assignments: [
          { vmIdx: 2, actualGb: 2400.0 },
          { vmIdx: 4, actualGb: 640.0 }
        ]
      },
      {
        number: 5,
        name: 'Micron 7450 MAX 1.6TB Standby Pool',
        sizeText: '1,490.2 GB',
        offline: true,
        canPassthrough: true,
        pct: 0,
        readRate: '0 KB/s',
        writeRate: '0 KB/s'
      }
    ]
  }
};

function buildHostStorageBreakdown() {
  const activePresetKey = HOST_STORAGE_PRESETS[hostState.mockStoragePreset] ? hostState.mockStoragePreset : 'default';
  const activePreset = HOST_STORAGE_PRESETS[activePresetKey];
  const diskList = !hostState.isLive && Array.isArray(activePreset?.disks)
    ? activePreset.disks
    : (hostState.disks || []);
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  if (hostState.isLive) {
    const runningVms = [...(hostState.liveVms || []).filter((v) => v.running)]
      .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
    const totalsByKey = new Map();
    const addSummary = (key, meta, actualGb, ioMb) => {
      const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, totalMb: 0 };
      prev.actualGb = Number((prev.actualGb + actualGb).toFixed(1));
      prev.totalMb = Number((prev.totalMb + ioMb).toFixed(2));
      totalsByKey.set(key, prev);
    };
    addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, 0, 0);

    const cards = diskList.map((disk) => {
      const sizeGb = Math.max(10, parseStorageSizeGb(disk.sizeText || (disk.sizeGiB ? `${disk.sizeGiB} GB` : '500 GB')));
      const totalRead = parseStorageRateMb(disk.readRate);
      const totalWrite = parseStorageRateMb(disk.writeRate);
      const totalIo = Number((totalRead + totalWrite).toFixed(2));
      const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

      if (disk.offline) {
        return {
          disk,
          sizeGb,
          usedGb: 0,
          actualUsedGb: 0,
          freeGb: sizeGb,
          activePct: 0,
          totalRead: 0,
          totalWrite: 0,
          totalIo: 0,
          capConsumers: [],
          capBarItems: [{ key: '__free__', name: '空闲', kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.32)' }],
          ioConsumers: []
        };
      }

      const vmCapConsumers = [];
      const vmIoConsumers = [];
      let vmUsedGb = 0;
      let vmIoSum = 0;
      runningVms.forEach((vm, slotIdx) => {
        const vmDisks = Array.isArray(vm.disks) ? vm.disks : [];
        const matched = vmDisks.filter((vd) => {
          const p = String(vd.path || '');
          const physMatch = p.match(/PhysicalDrive(\d+)/i);
          if (physMatch) return Number(physMatch[1]) === Number(disk.number);
          return disk.number === 0;
        });
        if (!matched.length) return;
        const actualGb = Number(matched.reduce((s, d) => s + (Number(d.currentSizeBytes ?? d.fileSizeBytes ?? 0) / 1073741824 || 24), 0).toFixed(1));
        const readMb = Number(matched.reduce((s, d) => s + (Number(d.readBytesPerSec || 0) / 1048576), 0).toFixed(2));
        const writeMb = Number(matched.reduce((s, d) => s + (Number(d.writeBytesPerSec || 0) / 1048576), 0).toFixed(2));
        const ioSum = Number((readMb + writeMb).toFixed(2));
        const color = getHostVmPaletteColor(slotIdx);
        vmUsedGb += actualGb;
        vmIoSum += ioSum;
        vmCapConsumers.push({ key: `vm:${vm.name}`, name: vm.name, slotIdx, kind: 'vm', color, actualGb });
        if (ioSum > 0) vmIoConsumers.push({ key: `vm:${vm.name}`, name: vm.name, slotIdx, kind: 'vm', color, readMb, writeMb, totalMb: ioSum, iops: 0, queue: 0 });
        addSummary(`vm:${vm.name}`, { key: `vm:${vm.name}`, name: vm.name, slotIdx, kind: 'vm', color }, actualGb, ioSum);
      });

      const hostGb = Number(Math.min(Math.max(12, sizeGb * 0.16), Math.max(0, sizeGb * 0.88 - vmUsedGb)).toFixed(1));
      const actualUsedGb = Number(Math.min(sizeGb, hostGb + vmUsedGb).toFixed(1));
      const freeGb = Number(Math.max(0, sizeGb - actualUsedGb).toFixed(1));

      const hostRead = Number(Math.max(0, totalRead * 0.45).toFixed(2));
      const hostWrite = Number(Math.max(0, totalWrite * 0.45).toFixed(2));
      const hostIo = Number(Math.max(0, totalIo - vmIoSum > 0 ? totalIo - vmIoSum : hostRead + hostWrite).toFixed(2));
      addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, hostGb, hostIo);

      const hostCap = { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, actualGb: hostGb };
      const capConsumers = arrangeHostConsumers({
        hostItem: hostCap,
        vmItems: vmCapConsumers,
        valueKey: 'actualGb',
        colorOrder
      });
      const capBarItems = freeGb > 0.05
        ? [...capConsumers, { key: '__free__', name: '空闲', kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
        : capConsumers;
      const ioConsumers = arrangeHostConsumers({
        hostItem: { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIo, iops: 0, queue: 0 },
        vmItems: vmIoConsumers,
        valueKey: 'totalMb',
        colorOrder
      }).filter((c) => c.totalMb > 0);

      return {
        disk,
        sizeGb,
        usedGb: actualUsedGb,
        actualUsedGb,
        freeGb,
        activePct,
        totalRead,
        totalWrite,
        totalIo: Number(Math.max(totalIo, ioConsumers.reduce((s, c) => s + c.totalMb, 0)).toFixed(2)),
        capConsumers,
        capBarItems,
        ioConsumers
      };
    });

    const hostItem = totalsByKey.get('__host__');
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: runningVms.map((v) => totalsByKey.get(`vm:${v.name}`)).filter(Boolean),
      valueKey: 'actualGb',
      colorOrder
    });
    return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const rawVmCount = hostState.mockVmCount;
  const parsedVmCount = rawVmCount === '' || rawVmCount === null || rawVmCount === undefined
    ? (HOST_SYS.runningVmCount || 2)
    : Number(rawVmCount);
  const vmCount = Math.max(0, Number.isFinite(parsedVmCount) ? Math.round(parsedVmCount) : 2);

  if (activePresetKey !== 'default') {
    const totalsByKey = new Map();
    const addSummary = (key, meta, actualGb, ioMb) => {
      const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, totalMb: 0 };
      prev.actualGb = Number((prev.actualGb + actualGb).toFixed(1));
      prev.totalMb = Number((prev.totalMb + ioMb).toFixed(2));
      totalsByKey.set(key, prev);
    };
    addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, 0, 0);

    const onlineNonPtIndexes = diskList
      .map((d, idx) => (!d.offline && d.passthroughVmIdx === undefined ? idx : -1))
      .filter((idx) => idx >= 0);

    const presetBaseCount = Math.max(0, Number(activePreset?.defaultVmCount) || 0);
    const extraCount = Math.max(0, vmCount - presetBaseCount);
    const extraPerDisk = new Map();
    for (let e = 0; e < extraCount && onlineNonPtIndexes.length > 0; e++) {
      const vmIdx = presetBaseCount + e;
      const targetDiskIdx = onlineNonPtIndexes[e % onlineNonPtIndexes.length];
      if (!extraPerDisk.has(targetDiskIdx)) extraPerDisk.set(targetDiskIdx, []);
      extraPerDisk.get(targetDiskIdx).push({
        vmIdx,
        actualGb: 36 + ((vmIdx * 7) % 44)
      });
    }

    const cards = diskList.map((disk, diskIdx) => {
      const sizeGb = Math.max(10, parseStorageSizeGb(disk.sizeText));
      const totalRead = parseStorageRateMb(disk.readRate);
      const totalWrite = parseStorageRateMb(disk.writeRate);
      const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

      if (disk.offline && disk.passthroughVmIdx !== undefined && vmCount > 0) {
        const vmIdx = disk.passthroughVmIdx;
        const name = getMockVmName(vmIdx);
        const key = `vm:${name}`;
        const color = getHostVmPaletteColor(vmIdx);
        const ptConsumer = {
          key,
          name,
          slotIdx: vmIdx,
          kind: 'vm',
          color,
          actualGb: Number(sizeGb.toFixed(1)),
          passthrough: true
        };
        const ptIo = Number((totalRead + totalWrite).toFixed(1));
        addSummary(key, { key, name, slotIdx: vmIdx, kind: 'vm', color }, ptConsumer.actualGb, ptIo);
        return {
          disk,
          sizeGb,
          usedGb: sizeGb,
          actualUsedGb: sizeGb,
          freeGb: 0,
          activePct,
          totalRead,
          totalWrite,
          totalIo: ptIo,
          capConsumers: [ptConsumer],
          capBarItems: [ptConsumer],
          ioConsumers: ptIo > 0 ? [{ key, name, slotIdx: vmIdx, kind: 'vm', color, readMb: totalRead, writeMb: totalWrite, totalMb: ptIo, iops: 420, queue: 2 }] : []
        };
      }

      if (disk.offline) {
        return {
          disk,
          sizeGb,
          usedGb: 0,
          actualUsedGb: 0,
          freeGb: sizeGb,
          activePct: 0,
          totalRead: 0,
          totalWrite: 0,
          totalIo: 0,
          capConsumers: [],
          capBarItems: [{ key: '__free__', name: '未分配空闲', kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.25)' }],
          ioConsumers: []
        };
      }

      const hostGb = Number((typeof disk.hostGb === 'number' ? disk.hostGb : 48.0).toFixed(1));
      const baseAssign = Array.isArray(disk.assignments) ? disk.assignments : [];
      const activeAssign = vmCount === 0
        ? []
        : [...baseAssign.filter((a) => a.vmIdx < vmCount || vmCount >= presetBaseCount), ...(extraPerDisk.get(diskIdx) || [])];

      const rawVmSum = activeAssign.reduce((s, a) => s + Math.max(0.1, Number(a.actualGb) || 0), 0);
      const maxVmRoom = Math.max(0, sizeGb * 0.94 - hostGb);
      const scaleFactor = rawVmSum > maxVmRoom && rawVmSum > 0 ? maxVmRoom / rawVmSum : 1;

      const vmCapConsumers = activeAssign.map((a) => {
        const name = getMockVmName(a.vmIdx);
        const key = `vm:${name}`;
        const actualGb = Number(Math.max(0.1, (Number(a.actualGb) || 0) * scaleFactor).toFixed(1));
        return {
          key,
          name,
          slotIdx: a.vmIdx,
          kind: 'vm',
          color: getHostVmPaletteColor(a.vmIdx),
          actualGb
        };
      });

      const vmUsedGb = Number(vmCapConsumers.reduce((s, c) => s + c.actualGb, 0).toFixed(1));
      const actualUsedGb = Number(Math.min(sizeGb, hostGb + vmUsedGb).toFixed(1));
      const freeGb = Number(Math.max(0, sizeGb - actualUsedGb).toFixed(1));

      const hostRead = Number((totalRead * (vmCapConsumers.length === 0 ? 1 : disk.number === 0 ? 0.45 : 0.14)).toFixed(1));
      const hostWrite = Number((totalWrite * (vmCapConsumers.length === 0 ? 1 : disk.number === 0 ? 0.42 : 0.12)).toFixed(1));
      const hostIoTotal = Number((hostRead + hostWrite).toFixed(1));
      const vmIoConsumers = [];
      let remR = Number(Math.max(0, totalRead - hostRead).toFixed(1));
      let remW = Number(Math.max(0, totalWrite - hostWrite).toFixed(1));
      vmCapConsumers.forEach((vc, idx) => {
        const isLast = idx === vmCapConsumers.length - 1;
        const share = isLast ? 1 : 1 / Math.max(1, vmCapConsumers.length - idx);
        const r = Number((remR * share).toFixed(1));
        const w = Number((remW * share).toFixed(1));
        remR = Math.max(0, Number((remR - r).toFixed(1)));
        remW = Math.max(0, Number((remW - w).toFixed(1)));
        const sum = Number((r + w).toFixed(1));
        if (sum > 0) {
          vmIoConsumers.push({
            key: vc.key,
            name: vc.name,
            slotIdx: vc.slotIdx,
            kind: 'vm',
            color: vc.color,
            readMb: r,
            writeMb: w,
            totalMb: sum,
            iops: Math.max(24, Math.round(sum * 32)),
            queue: sum >= 8 ? 2 : 1
          });
        }
      });

      const ioMap = new Map(vmIoConsumers.map((c) => [c.key, c.totalMb]));
      vmCapConsumers.forEach((c) => addSummary(c.key, c, c.actualGb, ioMap.get(c.key) || 0));
      addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, hostGb, hostIoTotal);

      const hostCap = hostGb > 0.01 ? { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, actualGb: hostGb } : null;
      const capConsumers = arrangeHostConsumers({
        hostItem: hostCap,
        vmItems: vmCapConsumers,
        valueKey: 'actualGb',
        colorOrder
      });
      const capBarItems = freeGb > 0.05
        ? [...capConsumers, { key: '__free__', name: '空闲', kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
        : capConsumers;
      const ioConsumers = arrangeHostConsumers({
        hostItem: { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIoTotal, iops: 120, queue: 1 },
        vmItems: vmIoConsumers,
        valueKey: 'totalMb',
        colorOrder
      }).filter((c) => c.totalMb > 0);

      return {
        disk,
        sizeGb,
        usedGb: actualUsedGb,
        actualUsedGb,
        freeGb,
        activePct,
        totalRead,
        totalWrite,
        totalIo: Number(ioConsumers.reduce((s, c) => s + c.totalMb, 0).toFixed(1)),
        capConsumers,
        capBarItems,
        ioConsumers
      };
    });

    const hostItem = totalsByKey.get('__host__');
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: Array.from(totalsByKey.values()).filter((it) => it.kind === 'vm'),
      valueKey: 'actualGb',
      colorOrder
    });
    return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const vms = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    return {
      idx: i,
      slotIdx: i,
      key: `vm:${name}`,
      name,
      color: getHostVmPaletteColor(i),
      actualGb: Math.max(16, 56 - ((i * 5) % 34))
    };
  });

  const totalsByKey = new Map();
  const addSummary = (key, meta, actualGb, ioMb) => {
    const prev = totalsByKey.get(key) || { ...meta, actualGb: 0, totalMb: 0 };
    prev.actualGb = Number((prev.actualGb + actualGb).toFixed(1));
    prev.totalMb = Number((prev.totalMb + ioMb).toFixed(2));
    totalsByKey.set(key, prev);
  };
  addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, 0, 0);
  vms.forEach((vm) => addSummary(vm.key, { ...vm, kind: 'vm' }, 0, 0));

  const onlineDisks = diskList.filter((d) => !d.offline);
  const hasSecondaryOnline = onlineDisks.length > 1;

  const cards = diskList.map((disk) => {
    const sizeGb = Math.max(10, parseStorageSizeGb(disk.sizeText));
    const totalRead = parseStorageRateMb(disk.readRate);
    const totalWrite = parseStorageRateMb(disk.writeRate);
    const totalIo = Number((totalRead + totalWrite).toFixed(2));
    const activePct = Math.max(0, Math.min(100, Math.round(disk.pct || 0)));

    if (disk.offline) {
      return {
        disk,
        sizeGb,
        usedGb: 0,
        actualUsedGb: 0,
        freeGb: sizeGb,
        activePct: 0,
        totalRead: 0,
        totalWrite: 0,
        totalIo: 0,
        capConsumers: [],
        capBarItems: [{ key: '__free__', name: '未分配空闲', kind: 'free', actualGb: sizeGb, color: 'rgba(128, 136, 148, 0.25)' }],
        ioConsumers: []
      };
    }

    const hostGb = disk.number === 0 ? 168.4 : 24.0;
    const diskVms = hasSecondaryOnline
      ? vms.filter((v) => (disk.number === 0 ? v.idx === 0 || v.idx % 4 === 0 : v.idx !== 0 && v.idx % 4 !== 0))
      : vms;

    const maxVmCap = Math.max(0, sizeGb * 0.86 - hostGb);
    const rawVmSum = diskVms.reduce((s, v) => s + v.actualGb, 0) || 1;
    const capScale = rawVmSum > maxVmCap ? maxVmCap / rawVmSum : 1;

    const vmCapConsumers = diskVms.map((v) => {
      const gb = Number((v.actualGb * capScale).toFixed(1));
      return {
        key: v.key,
        name: v.name,
        slotIdx: v.slotIdx,
        kind: 'vm',
        color: v.color,
        actualGb: gb
      };
    });

    const vmUsedGb = Number(vmCapConsumers.reduce((s, c) => s + c.actualGb, 0).toFixed(1));
    const actualUsedGb = Number(Math.min(sizeGb, hostGb + vmUsedGb).toFixed(1));
    const freeGb = Number(Math.max(0, sizeGb - actualUsedGb).toFixed(1));

    const hostRead = Number((totalRead * (disk.number === 0 ? 0.45 : 0.12)).toFixed(1));
    const hostWrite = Number((totalWrite * (disk.number === 0 ? 0.42 : 0.10)).toFixed(1));
    const hostIoTotal = Number((hostRead + hostWrite).toFixed(1));
    const vmIoConsumers = [];
    const activeIoVms = diskVms.slice(0, Math.min(diskVms.length, 6));
    let remR = Number(Math.max(0, totalRead - hostRead).toFixed(1));
    let remW = Number(Math.max(0, totalWrite - hostWrite).toFixed(1));

    activeIoVms.forEach((vm, idx) => {
      const isLast = idx === activeIoVms.length - 1;
      const ratio = idx === 0 ? 0.48 : Math.max(0.12, 0.52 / Math.max(1, activeIoVms.length - 1));
      const r = isLast ? Number(remR.toFixed(1)) : Number((remR * ratio).toFixed(1));
      const w = isLast ? Number(remW.toFixed(1)) : Number((remW * ratio).toFixed(1));
      if (!isLast) {
        remR = Math.max(0, Number((remR - r).toFixed(1)));
        remW = Math.max(0, Number((remW - w).toFixed(1)));
      }
      const sum = Number((r + w).toFixed(1));
      if (sum > 0) {
        vmIoConsumers.push({
          key: vm.key,
          name: vm.name,
          slotIdx: vm.slotIdx,
          kind: 'vm',
          color: vm.color,
          readMb: r,
          writeMb: w,
          totalMb: sum,
          iops: Math.max(24, Math.round(sum * 32)),
          queue: sum >= 8 ? 2 : sum >= 3 ? 1 : 0
        });
      }
    });

    const ioMap = new Map(vmIoConsumers.map((c) => [c.key, c.totalMb]));
    vmCapConsumers.forEach((c) => addSummary(c.key, c, c.actualGb, ioMap.get(c.key) || 0));
    addSummary('__host__', { key: '__host__', name: '宿主机', kind: 'host', color: hostColor }, hostGb, hostIoTotal);

    const hostCap = { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, actualGb: hostGb };
    const capConsumers = arrangeHostConsumers({
      hostItem: hostCap,
      vmItems: vmCapConsumers,
      valueKey: 'actualGb',
      colorOrder
    });
    const capBarItems = freeGb > 0.05
      ? [...capConsumers, { key: '__free__', name: '空闲', kind: 'free', color: 'rgba(128, 136, 148, 0.32)', actualGb: freeGb }]
      : capConsumers;
    const ioConsumers = arrangeHostConsumers({
      hostItem: { key: '__host__', name: '宿主机', kind: 'host', color: hostColor, readMb: hostRead, writeMb: hostWrite, totalMb: hostIoTotal, iops: disk.number === 0 ? 310 : 95, queue: 1 },
      vmItems: vmIoConsumers,
      valueKey: 'totalMb',
      colorOrder
    }).filter((c) => c.totalMb > 0);

    return {
      disk,
      sizeGb,
      usedGb: actualUsedGb,
      actualUsedGb,
      freeGb,
      activePct,
      totalRead,
      totalWrite,
      totalIo: Number(ioConsumers.reduce((s, c) => s + c.totalMb, 0).toFixed(1)),
      capConsumers,
      capBarItems,
      ioConsumers
    };
  });

  const hostItem = totalsByKey.get('__host__');
  const vmItems = arrangeHostConsumers({
    hostItem: null,
    vmItems: vms.map((v) => totalsByKey.get(v.key)).filter(Boolean),
    valueKey: 'actualGb',
    colorOrder
  });
  return { cards, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
}

function renderHostStorageLegendSidebar(storageData, hoveredKey) {
  const selectedSet = new Set(hostState.selectedStorageKeys || []);
  const makeChip = (it) => {
    const chipReading = formatStorageSizeGb(it.actualGb);
    const chipTitle = `${it.name}，实占 ${chipReading}，速率 ${formatStorageRateMb(it.readMb || 0)} / ${formatStorageRateMb(it.writeMb || 0)}`;
    return `
      <button type="button"
        class="host-led-chip ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-storage-key="${esc(it.key)}"
        title="${esc(chipTitle)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host">
        ${makeChip(storageData.hostItem)}
      </div>
      <div class="host-led-legend host-led-vm-scroll">
        ${storageData.vmItems.map((v) => makeChip(v)).join('')}
      </div>
    </div>
  `;
}

function buildStorageBarSegmentsHtml({ diskNumber, kind, tipJson, items, totalValue, focusSet, barCls, isIoBar = false }) {
  const safeTotal = Math.max(0.01, totalValue);
  let renderItems = items;
  if (isIoBar && !focusSet && items.length > 6) {
    const kept = [];
    let otherMb = 0;
    items.forEach((it) => {
      const pct = (it.totalMb / safeTotal) * 100;
      if (it.kind === 'host' || kept.length < 5 || pct >= 4) {
        kept.push(it);
      } else {
        otherMb += it.totalMb;
      }
    });
    if (otherMb > 0) {
      kept.push({ key: '__other__', name: '其他低负载虚拟机', kind: 'other', color: HOST_LED_OTHER_COLOR, totalMb: otherMb });
    }
    renderItems = kept;
  }

  const segsHtml = renderItems
    .map((item) => {
      const isFree = item.kind === 'free';
      const isOther = item.kind === 'other';
      const isSelectable = !isFree && !isOther;
      const isFocused = isSelectable && Boolean(focusSet && focusSet.has(item.key));
      const isDimmed = Boolean(focusSet) && !isFocused;
      const segId = `${kind}:${diskNumber}:${item.key}`;
      const keyAttr = isSelectable ? ` data-storage-key="${esc(item.key)}"` : '';
      const val = isIoBar ? item.totalMb : item.actualGb;
      if (val <= 0) return '';
      const rawPct = (val / safeTotal) * 100;
      const cls = [
        'host-share-seg',
        isFree ? 'is-free' : '',
        isFocused ? 'is-focused' : '',
        isDimmed ? 'is-dimmed' : ''
      ].filter(Boolean).join(' ');
      const bgStyle = isFree ? '' : `background:${item.color};`;
      return `<div class="${cls}"${keyAttr} data-storage-seg="${esc(segId)}" data-storage-tip="${esc(tipJson)}" style="width:${Math.max(0.5, rawPct).toFixed(2)}%;${bgStyle}"></div>`;
    })
    .filter(Boolean)
    .join('');

  return `<div class="host-share-bar ${barCls}">${segsHtml}</div>`;
}

function getStorageDiskMeta(card, focusSet, orderedItems) {
  const {
    disk,
    sizeGb,
    actualUsedGb,
    freeGb,
    capConsumers,
    capBarItems,
    ioConsumers,
    totalRead,
    totalWrite,
    activePct
  } = card;
  const matchedCap = focusSet ? capBarItems.filter((c) => c.kind !== 'free' && focusSet.has(c.key)) : [];
  const matchedIo = focusSet ? ioConsumers.filter((c) => focusSet.has(c.key)) : [];
  const focusedActualGb = matchedCap.reduce((s, c) => s + (c.actualGb || 0), 0);
  const focusedRead = matchedIo.reduce((s, c) => s + (c.readMb || 0), 0);
  const focusedWrite = matchedIo.reduce((s, c) => s + (c.writeMb || 0), 0);

  const isOfflineEmpty = Boolean(disk.offline) && capConsumers.length === 0;
  const hasFocusMatch = !focusSet || (isOfflineEmpty ? focusSet.has('__host__') : (matchedCap.length > 0 || matchedIo.length > 0));
  const headCapReading = focusSet
    ? formatStorageSizeGb(focusedActualGb)
    : formatStoragePairReading(actualUsedGb, sizeGb);
  const headIoReading = focusSet
    ? `${formatStorageRateMb(focusedRead)} / ${formatStorageRateMb(focusedWrite)}`
    : `${formatStorageRateMb(totalRead)} / ${formatStorageRateMb(totalWrite)}`;

  const singleItem = focusSet && focusSet.size === 1 ? orderedItems.find((it) => focusSet.has(it.key)) : null;
  const headSubText = isOfflineEmpty
    ? '已脱机（可直通独占）'
    : focusSet
      ? `${singleItem ? singleItem.name : `已选 ${focusSet.size} 项`}  读 ${formatStorageRateMb(focusedRead)}  写 ${formatStorageRateMb(focusedWrite)}`
      : disk.offline
        ? `直通独占  读 ${formatStorageRateMb(totalRead)}  写 ${formatStorageRateMb(totalWrite)}`
        : `空闲 ${formatStorageSizeGb(freeGb)}  读 ${formatStorageRateMb(totalRead)}  写 ${formatStorageRateMb(totalWrite)}`;

  const capTipSlices = capConsumers.map((c) => ({
    key: c.key,
    name: c.name,
    value: formatStorageSizeGb(c.actualGb),
    color: c.color
  }));
  capTipSlices.push({
    key: '__free__',
    name: '空闲',
    value: formatStorageSizeGb(freeGb),
    color: 'rgba(128, 136, 148, 0.55)',
    divider: true
  });

  const capTipJson = JSON.stringify({
    kind: 'pool',
    title: `磁盘 ${disk.number}`,
    sub: formatStoragePairReading(actualUsedGb, sizeGb),
    slices: capTipSlices
  });

  const ioTipJson = JSON.stringify({
    kind: 'pool',
    title: `磁盘 ${disk.number}`,
    sub: `实时 IO (${formatStorageRateMb(card.totalIo)} / 活动 ${activePct}%)`,
    slices: ioConsumers.map((c) => ({
      key: c.key,
      name: c.name,
      value: `读 ${formatStorageRateMb(c.readMb)} / 写 ${formatStorageRateMb(c.writeMb)}`,
      color: c.color
    })),
    emptyText: '当前磁盘无读写吞吐'
  });

  const roleBadge = disk.number === 0
    ? '系统盘'
    : disk.offline && !isOfflineEmpty
      ? '直通独占盘'
      : disk.canPassthrough
        ? '可直通独占'
        : '数据盘';
  const vmCountOnDisk = Math.max(0, card.capConsumers.filter((c) => c.kind === 'vm').length);
  const shareBadge = isOfflineEmpty
    ? '已脱机'
    : disk.offline
      ? 'VM 直通独占'
      : vmCountOnDisk > 0
        ? `宿主 + ${vmCountOnDisk} 台 VM`
        : '仅宿主使用';

  return {
    hasFocusMatch,
    isOfflineEmpty,
    headCapReading,
    headIoReading,
    headSubText,
    focusedGb: focusedActualGb,
    focusedRead,
    focusedWrite,
    capTipJson,
    ioTipJson,
    roleBadge,
    shareBadge
  };
}

function renderHostStorageOverview(storageData, focusKeys, hoveredKey) {
  const focusSet = toSelectionSet(focusKeys);
  const styleMode = STORAGE_STYLE_CANDIDATES.includes(hostState.storageStyle) ? hostState.storageStyle : 'capacity-hero';
  const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;

  if (styleMode === 'capacity-hero') {
    const onlineCount = storageData.cards.filter((c) => !(c.disk.offline && c.capConsumers.length === 0)).length;
    const stageCount = onlineCount > 0 ? onlineCount : storageData.cards.length;
    const countCls = stageCount <= 4 ? `is-mem-count-${stageCount}` : 'is-mem-count-many';
    const speedMode = STORAGE_SPEED_MODES.includes(hostState.storageSpeed) ? hostState.storageSpeed : 'off';
    const idleMode = STORAGE_SPEED_IDLE_MODES.includes(hostState.storageSpeedIdle) ? hostState.storageSpeedIdle : 'hide-idle';
    const cardsHtml = storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        if (meta.isOfflineEmpty) {
          return `
            <div class="host-share-card host-mem-node-card host-storage-hero-card is-offline-disk ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
              <div class="host-share-card-head">
                <div class="host-share-card-title-wrap">
                  <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                  <div class="host-share-title-line">
                    <span class="host-share-title">磁盘 ${card.disk.number}</span>
                    <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  </div>
                </div>
                <div class="host-share-reading-col">
                  <span class="host-share-reading-sub">已脱机</span>
                  <span class="host-share-reading">${esc(formatStorageSizeGb(card.sizeGb))}</span>
                </div>
              </div>
            </div>
          `;
        }
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-hero'
        });
        const heroReading = meta.headCapReading;
        const readMb = focusSet ? meta.focusedRead : card.totalRead;
        const writeMb = focusSet ? meta.focusedWrite : card.totalWrite;
        const isRateActive = readMb + writeMb >= 0.1;
        const showRate = speedMode !== 'off' && (idleMode === 'always' || isRateActive);
        const rateText = `读 ${formatStorageRateMb(readMb)} / 写 ${formatStorageRateMb(writeMb)}`;
        const headerPillHtml = speedMode === 'header-pill' && showRate
          ? `<span class="host-storage-rate-pill ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
          : '';
        let extraSpeedHtml = '';
        if (speedMode === 'footer-row') {
          const rightRateHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : '';
          extraSpeedHtml = `
            <div class="host-storage-hero-foot">
              <span>空闲 ${esc(formatStorageSizeGb(card.freeGb))}</span>
              ${rightRateHtml}
            </div>
          `;
        } else if (speedMode === 'dual-bar') {
          const ioBarHtml = buildStorageBarSegmentsHtml({
            diskNumber: card.disk.number,
            kind: 'io',
            tipJson: meta.ioTipJson,
            items: card.ioConsumers,
            totalValue: Math.max(0.1, card.totalIo),
            focusSet,
            barCls: 'is-hero-io',
            isIoBar: true
          });
          const ioRightHtml = showRate
            ? `<span class="host-storage-hero-rate ${isRateActive ? 'is-active' : 'is-quiet'}">${esc(rateText)}</span>`
            : '<span class="host-storage-hero-rate is-quiet">静默</span>';
          extraSpeedHtml = `
            <div class="host-storage-hero-io">
              <div class="host-storage-hero-io-head">
                <span>实时读写分摊</span>
                ${ioRightHtml}
              </div>
              ${ioBarHtml}
            </div>
          `;
        }
        return `
          <div class="host-share-card host-mem-node-card host-storage-hero-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-share-card-head">
              <div class="host-share-card-title-wrap">
                <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
                <div class="host-share-title-line">
                  <span class="host-share-title">磁盘 ${card.disk.number}</span>
                  <span class="host-share-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  ${headerPillHtml}
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(heroReading)}</span>
              </div>
            </div>
            ${capBarHtml}
            ${extraSpeedHtml}
          </div>
        `;
      })
      .join('');
    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-mem-stage ${countCls}">${cardsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  if (styleMode === 'side-by-side') {
    const sectionsHtml = storageData.cards
      .map((card) => {
        const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
        const capBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'cap',
          tipJson: meta.capTipJson,
          items: card.capBarItems,
          totalValue: card.sizeGb,
          focusSet,
          barCls: 'is-storage-side'
        });
        const ioBarHtml = buildStorageBarSegmentsHtml({
          diskNumber: card.disk.number,
          kind: 'io',
          tipJson: meta.ioTipJson,
          items: card.ioConsumers,
          totalValue: Math.max(0.1, card.totalIo),
          focusSet,
          barCls: 'is-storage-side',
          isIoBar: true
        });
        const capFootLeft = focusSet
          ? `所选实占 ${formatStorageSizeGb(meta.focusedGb)} / 总容量 ${formatStorageSizeGb(card.sizeGb)}`
          : `已用 ${Math.round((card.actualUsedGb / card.sizeGb) * 100)}% / 总容量 ${formatStorageSizeGb(card.sizeGb)}`;
        const capFootRight = `空闲 ${formatStorageSizeGb(card.freeGb)}`;

        const pairHtml = meta.isOfflineEmpty
          ? `
            <div class="host-storage-offline-bar">
              <span class="fi">&#xEDA2;</span>
              <span>当前物理盘已脱机（${card.disk.canPassthrough ? '支持直通给单台虚拟机独占访问，不参与宿主文件系统共享' : '当前未联机分配'}）</span>
            </div>
          `
          : `
            <div class="host-storage-pair-grid">
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">空间分配</span>
                  <span class="host-led-pct">${esc(meta.headCapReading)}</span>
                </div>
                ${capBarHtml}
                <div class="host-storage-foot">
                  <span>${esc(capFootLeft)}</span>
                  <span>${esc(capFootRight)}</span>
                </div>
              </div>
              <div class="host-cpu-bar-tile host-storage-metric-tile">
                <div class="host-led-tile-head">
                  <span class="host-led-lp">实时吞吐（读 / 写）</span>
                  <span class="host-led-pct">${esc(meta.headIoReading)}</span>
                </div>
                ${ioBarHtml}
                <div class="host-storage-foot">
                  <span>活动时间 ${card.activePct}%</span>
                  <span>总吞吐 ${formatStorageRateMb(card.totalIo)}</span>
                </div>
              </div>
            </div>
          `;

        return `
          <section class="host-cpu-section ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
            <div class="host-cpu-head">
              <div class="host-gpu-head-left">
                <div class="host-gpu-head-icon"><span class="fi">&#xEDA2;</span></div>
                <div class="host-gpu-head-title-row">
                  <span class="host-gpu-head-idx">磁盘 ${card.disk.number}</span>
                  <span class="host-gpu-head-model" title="${esc(card.disk.name)}">${esc(card.disk.name)}</span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(meta.isOfflineEmpty ? '已脱机' : meta.headCapReading)}</span>
              </div>
            </div>
            ${pairHtml}
          </section>
        `;
      })
      .join('');

    return `
      <div class="host-rel-wrap is-legend-right ${hlCls}">
        <div class="host-share-stage is-cpu-stage">${sectionsHtml}</div>
        ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
      </div>
    `;
  }

  // Candidate 3 ('cap-plus-io'): Per-disk card with Hero Capacity Bar + Sleek Live IO Bar
  const cardsHtml = storageData.cards
    .map((card) => {
      const meta = getStorageDiskMeta(card, focusSet, storageData.orderedItems);
      const capBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'cap',
        tipJson: meta.capTipJson,
        items: card.capBarItems,
        totalValue: card.sizeGb,
        focusSet,
        barCls: 'is-storage-cap'
      });
      const ioBarHtml = buildStorageBarSegmentsHtml({
        diskNumber: card.disk.number,
        kind: 'io',
        tipJson: meta.ioTipJson,
        items: card.ioConsumers,
        totalValue: Math.max(0.1, card.totalIo),
        focusSet,
        barCls: 'is-storage-io',
        isIoBar: true
      });
      const capRightLabel = `已用 ${formatStorageSizeGb(card.actualUsedGb)} / 空闲 ${formatStorageSizeGb(card.freeGb)}`;

      const bodyBarsHtml = meta.isOfflineEmpty
        ? `
          <div class="host-storage-offline-bar">
            <span class="fi">&#xEDA2;</span>
            <span>${card.disk.canPassthrough ? '当前磁盘已脱机并处于可直通状态，尚未挂载到任何虚拟机。挂载后将由单台虚拟机独占访问。' : '当前物理盘处于脱机状态。'}</span>
          </div>
        `
        : `
          <div class="host-share-bar-section">
            <div class="host-share-bar-label">
              <span>空间分配</span>
              <span>${esc(capRightLabel)}</span>
            </div>
            ${capBarHtml}
          </div>
          <div class="host-share-bar-section is-io-row">
            <div class="host-share-bar-label">
              <span>实时读写 IO 分摊</span>
              <span>读 ${formatStorageRateMb(focusSet ? meta.focusedRead : card.totalRead)} / 写 ${formatStorageRateMb(focusSet ? meta.focusedWrite : card.totalWrite)} / 活动 ${card.activePct}%</span>
            </div>
            ${ioBarHtml}
          </div>
        `;

      return `
        <div class="host-share-card host-storage-card ${meta.hasFocusMatch ? '' : 'is-dimmed'}">
          <div class="host-share-card-head">
            <div class="host-share-card-title-wrap">
              <div class="host-share-icon-box"><span class="fi">&#xEDA2;</span></div>
              <div class="host-share-title-col">
                <div class="host-share-title-line">
                  <span class="host-share-title">磁盘 ${card.disk.number}</span>
                  <span class="host-share-model">${esc(card.disk.name)}</span>
                </div>
                <div class="host-share-badges">
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(card.disk.sizeText)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.shareBadge)}</span></span>
                  <span class="vm-badge is-mini"><span class="vm-badge-text">${esc(meta.roleBadge)}</span></span>
                </div>
              </div>
            </div>
            <div class="host-share-reading-col">
              <span class="host-share-reading">${esc(meta.isOfflineEmpty ? '已脱机' : meta.headCapReading)}</span>
            </div>
          </div>
          ${bodyBarsHtml}
        </div>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-share-stage">${cardsHtml}</div>
      ${renderHostStorageLegendSidebar(storageData, hoveredKey)}
    </div>
  `;
}

// ============================================================================
// Host Network Overview (Whole-Host Global Topology Diagram + Zoom/Pan/Full)
// ============================================================================
const NET_STRESS_PRESETS = {
  default: { direct: 3, bridge: 2, nat: 3, iso: 2, vm: 3 },
  'heavy-tunnel': { direct: 8, bridge: 1, nat: 1, iso: 1, vm: 3 },
  'heavy-switch': { direct: 3, bridge: 3, nat: 3, iso: 2, vm: 5 },
  'heavy-vm': { direct: 3, bridge: 2, nat: 2, iso: 1, vm: 10 },
  'no-bridge': { direct: 4, bridge: 0, nat: 2, iso: 1, vm: 4 },
  'empty-mix': { direct: 0, bridge: 1, nat: 0, iso: 1, vm: 0 }
};

const BRIDGE_NIC_TEMPLATES = [
  { id: 'nic-eth', name: '以太网', media: 'wired', description: 'Intel(R) Ethernet Controller I226-V', speed: '2.5 Gbps', ipv4: '', hostIpv4: '192.168.1.100', metric: 25, hasDefaultRoute: true, sendRate: '1.2 Mbps', recvRate: '4.8 Mbps' },
  { id: 'nic-eth-2', name: '以太网 2', media: 'wired', description: 'Intel(R) X550 10GbE Dual Port', speed: '10 Gbps', ipv4: '', hostIpv4: '10.10.2.15', metric: 30, hasDefaultRoute: true, sendRate: '4.6 Mbps', recvRate: '18.2 Mbps' },
  { id: 'nic-eth-3', name: '万兆光口 3', media: 'wired', description: 'Mellanox ConnectX-6 Dx 25GbE', speed: '25 Gbps', ipv4: '', hostIpv4: '10.20.4.88', metric: 45, hasDefaultRoute: true, sendRate: '12.4 Mbps', recvRate: '42.0 Mbps' },
  { id: 'nic-eth-4', name: 'USB-C 以太网', media: 'wired', description: 'Realtek USB 2.5GbE Family', speed: '2.5 Gbps', ipv4: '', hostIpv4: '172.16.8.40', metric: 60, hasDefaultRoute: true, sendRate: '640 Kbps', recvRate: '2.1 Mbps' }
];

const DIRECT_NIC_TEMPLATES = [
  { id: 'nic-wifi', name: 'WLAN', media: 'wifi', description: 'Qualcomm FastConnect 7800 Wi-Fi 7', speed: '1.2 Gbps', ipv4: '192.168.1.108', metric: 35, hasDefaultRoute: true, sendRate: '180 Kbps', recvRate: '640 Kbps' },
  { id: 'nic-cell', name: '手机网络', media: 'cellular', description: 'Qualcomm Snapdragon Cellular Modem', speed: '移动宽带', ipv4: '10.168.42.19', metric: 280, hasDefaultRoute: true, sendRate: '24 Kbps', recvRate: '96 Kbps' },
  { id: 'nic-tun', name: 'Clash TUN', media: 'tunnel', description: 'Meta / Wintun Userspace Tunnel', speed: '虚拟隧道', ipv4: '198.18.0.1', metric: 5, hasDefaultRoute: true, sendRate: '420 Kbps', recvRate: '2.4 Mbps' },
  { id: 'nic-ts', name: 'Tailscale', media: 'tunnel', description: 'Tailscale WireGuard Mesh', speed: '虚拟隧道', ipv4: '100.88.14.22', metric: 55, hasDefaultRoute: true, sendRate: '110 Kbps', recvRate: '520 Kbps' },
  { id: 'nic-zt', name: 'ZeroTier', media: 'tunnel', description: 'ZeroTier One Virtual Port', speed: '虚拟隧道', ipv4: '10.147.18.5', metric: 65, hasDefaultRoute: true, sendRate: '48 Kbps', recvRate: '180 Kbps' },
  { id: 'nic-wg', name: 'WireGuard', media: 'tunnel', description: 'WireGuard Tunnel wg0', speed: '虚拟隧道', ipv4: '10.66.0.2', metric: 15, hasDefaultRoute: true, sendRate: '320 Kbps', recvRate: '1.9 Mbps' },
  { id: 'nic-wifi2', name: 'WLAN 2', media: 'wifi', description: 'Intel(R) Wi-Fi 6E AX211', speed: '2.4 Gbps', ipv4: '192.168.50.42', metric: 40, hasDefaultRoute: true, sendRate: '92 Kbps', recvRate: '410 Kbps' },
  { id: 'nic-usb', name: 'USB 以太网', media: 'wired', description: 'ASIX USB to Gigabit Adapter', speed: '1.0 Gbps', ipv4: '192.168.88.101', metric: 48, hasDefaultRoute: true, sendRate: '16 Kbps', recvRate: '64 Kbps' },
  { id: 'nic-ovpn', name: 'OpenVPN TUN', media: 'tunnel', description: 'TAP-Windows Adapter V9', speed: '虚拟隧道', ipv4: '10.8.0.14', metric: 20, hasDefaultRoute: true, sendRate: '60 Kbps', recvRate: '210 Kbps' },
  { id: 'nic-ssl', name: '企业 SSL VPN', media: 'tunnel', description: 'Fortinet Virtual SSL Adapter', speed: '虚拟隧道', ipv4: '172.24.10.9', metric: 22, hasDefaultRoute: true, sendRate: '240 Kbps', recvRate: '980 Kbps' }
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

function clampNetStressCount(raw, min, max, fallback) {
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

function resolveNetStressPresetKey(counts = getNetStressStateCounts()) {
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

function syncHostMockNetworkStress() {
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
      mediaNote: '有线物理网口，支持外部桥接',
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
      mediaNote: tpl.media === 'tunnel' ? '虚拟隧道，经宿主路由栈转发' : tpl.media === 'cellular' ? '蜂窝数据模组，仅宿主路由 / NAT' : '宿主活跃出口网口',
      description: tpl.description,
      linkUp: true,
      speed: tpl.speed,
      ipv4: tpl.ipv4,
      mac: tpl.media === 'tunnel' || tpl.media === 'cellular' ? '--' : `4C-D5-77-9A-1${i}-E4`,
      metric: tpl.metric,
      hasDefaultRoute: Boolean(tpl.hasDefaultRoute),
      boundSwitch: '宿主路由栈直连',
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
      upstream: '经宿主 OS NAT 转发',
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
      upstream: swDef.allowManagementOs ? '宿主与虚拟机二层互通' : '仅虚拟机之间二层互通',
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
      vlan: sw.mode === 'Isolated' ? 'VLAN 10' : '未标记'
    };
  };

  nextVms.forEach((vm, idx) => {
    if (!nextSwitches.length) return;
    if (vm.name === 'ubuntu-dev') {
      attach(vm, bridges[0] || nextSwitches[0], '网络适配器', '0 Kbps', '0 Kbps');
      attach(vm, nats[0], '旧版网口', '0 Kbps', '0 Kbps');
      if (nextPortMeta['ubuntu-dev::' + (nats[0]?.id || '')]) nextPortMeta['ubuntu-dev::' + nats[0].id].isLegacy = true;
      return;
    }
    if (vm.name === 'test') {
      attach(vm, nats[0] || bridges[0] || isos[0], '以太网', '140 Kbps', '620 Kbps');
      return;
    }
    if (vm.name === 'win11-arm64') {
      attach(vm, nats[0] || bridges[0], '以太网', '260 Kbps', '980 Kbps');
      attach(vm, isos[0] || nats[1], '内网网卡', '6.2 Mbps', '6.4 Mbps');
      return;
    }
    const bandDenom = Math.max(1, nextVms.length - 3);
    const bandPos = Math.min(nextSwitches.length - 1, Math.floor(((idx - 3) * nextSwitches.length) / bandDenom));
    const primarySw = nextSwitches[bandPos];
    const primaryLabel = primarySw.mode === 'Bridge' ? '外网桥接' : primarySw.mode === 'NAT' ? 'NAT 网卡' : '内网通道';
    attach(vm, primarySw, primaryLabel, `${80 + idx * 35} Kbps`, `${320 + idx * 110} Kbps`);
    if (nextSwitches.length > 1 && idx % 3 === 0) {
      const neighborIdx = bandPos + 1 < nextSwitches.length ? bandPos + 1 : bandPos - 1;
      const secSw = nextSwitches[neighborIdx];
      if (!nextPortMeta[`${vm.name}::${secSw.id}`]) {
        attach(
          vm,
          secSw,
          secSw.mode === 'Bridge' ? '外网桥接' : secSw.mode === 'NAT' ? 'NAT 口' : '内网通道',
          `${120 + idx * 25} Kbps`,
          `${540 + idx * 90} Kbps`
        );
      }
    }
    if (isos.length > 0 && idx % 2 === 0 && primarySw.mode !== 'Isolated') {
      const isoIdx = Math.min(isos.length - 1, Math.floor(((idx - 3) * isos.length) / bandDenom));
      const iSw = isos[isoIdx];
      if (!nextPortMeta[`${vm.name}::${iSw.id}`]) {
        attach(vm, iSw, '内网通道', `${(1.4 + (idx % 5) * 0.6).toFixed(1)} Mbps`, `${(2.1 + (idx % 4) * 0.8).toFixed(1)} Mbps`);
      }
    }
  });

  // Ensure every generated switch still displays realistically even if round-robin missed one on small vmCount
  if (nextVms.length > 0) {
    nextSwitches.forEach((sw, swIdx) => {
      if (sw.endpoints.length > 0) return;
      const vm = nextVms[swIdx % nextVms.length];
      attach(vm, sw, sw.mode === 'Bridge' ? '桥接口' : sw.mode === 'NAT' ? 'NAT 口' : '内网口', '96 Kbps', '420 Kbps');
    });
  }

  hostState.nics = nextNics;
  hostState.switches = nextSwitches;
  hostState.mockNetVms = nextVms;
  hostState.mockNetPortMeta = nextPortMeta;
}

const VM_NET_PORT_MOCK_META = {
  'ubuntu-dev::sw-ext': { name: '网络适配器', ip: '--', mac: '00:15:5D:01:2A:01', tx: '0 Kbps', rx: '0 Kbps', vlan: '未标记' },
  'ubuntu-dev::sw-default': { name: '旧版网口', ip: '--', mac: '00:15:5D:01:2A:02', tx: '0 Kbps', rx: '0 Kbps', isLegacy: true, vlan: '未标记' },
  'win11-arm64::sw-ext': { name: '网络适配器', ip: '192.168.1.115', mac: '00:15:5D:01:2A:11', tx: '1.8 Mbps', rx: '8.0 Mbps', vlan: '未标记' },
  'win11-arm64::sw-ext-vm': { name: '万兆网口', ip: '10.10.2.21', mac: '00:15:5D:01:2A:12', tx: '4.4 Mbps', rx: '17.8 Mbps', vlan: '未标记' },
  'win11-arm64::sw-default': { name: '默认网口', ip: '172.30.240.12', mac: '00:15:5D:01:2A:13', tx: '400 Kbps', rx: '1.6 Mbps', vlan: '未标记' },
  'win11-arm64::sw-iso': { name: '隔离专网', ip: '10.10.0.12', mac: '00:15:5D:01:2A:14', tx: '6.2 Mbps', rx: '6.4 Mbps', vlan: 'VLAN 10' },
  'test::sw-winnat': { name: 'WinNat 网口', ip: '192.168.50.11', mac: '00:15:5D:01:2A:21', tx: '280 Kbps', rx: '1.1 Mbps', vlan: '未标记' },
  'test::sw-ics': { name: 'NAT 共享口', ip: '192.168.137.11', mac: '00:15:5D:01:2A:22', tx: '420 Kbps', rx: '2.1 Mbps', vlan: '未标记' },
  'test::sw-internal': { name: '宿主内网口', ip: '10.20.0.11', mac: '00:15:5D:01:2A:23', tx: '1.8 Mbps', rx: '2.1 Mbps', vlan: '未标记' },
  'test::sw-iso': { name: '隔离专网', ip: '10.10.0.11', mac: '00:15:5D:01:2A:24', tx: '6.4 Mbps', rx: '6.2 Mbps', vlan: 'VLAN 10' }
};

function ensureMockVmAdapters() {
  if (Array.isArray(hostState.mockVmAdapters)) return hostState.mockVmAdapters;
  const list = [];
  let seq = 1;
  (hostState.switches || []).forEach((sw) => {
    (sw.endpoints || []).forEach((vmName) => {
      const meta = VM_NET_PORT_MOCK_META[`${vmName}::${sw.id}`] || {
        name: '网络适配器',
        ip: '--',
        mac: `00:15:5D:01:2B:${String(seq).padStart(2, '0')}`,
        tx: '0 Kbps',
        rx: '0 Kbps',
        vlan: '未标记'
      };
      const vlanMatch = String(meta.vlan || '').match(/(\d+)/);
      list.push({
        id: `vnic-${seq++}`,
        portId: `port:${vmName}:vnic-${seq - 1}`,
        vmName,
        name: meta.name || '网络适配器',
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

function syncSwitchEndpointsFromAdapters() {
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
    vlan = '未标记',
    isLegacy = false,
    sriov = false,
    isConnected = Boolean(switchId)
  }) => {
    const cleanVlan = vlan && vlan !== '未标记' && vlan !== '未启用' && vlan !== 'Untagged' ? vlan : '';
    const badgeLabel = '虚拟网卡';

    return {
      id,
      switchId,
      switchName,
      mode,
      isConnected,
      icon: '&#xE839;',
      isSwitchIcon: false,
      accentColor: isConnected ? switchModeAccent(switchObj || mode) : '#94A3B8',
      name,
      subText: !isConnected ? (switchName ? `已断开（${switchName}）` : '已断开')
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
      for (const adapter of vm.adapters || []) {
        const sw = byId.get(adapter.switchId);
        const connectedToLive = Boolean(adapter.isConnected && sw);
        vmPortsByName.get(vm.id).push(buildVmPortItem({
          id: `port:${vm.id}:${adapter.deviceId}`, switchId: connectedToLive ? adapter.switchId : null, switchName: sw?.name || (adapter.isConnected ? '' : adapter.switchName),
          mode: sw?.mode, switchObj: sw, name: adapter.title || adapter.name,
          ipText: [...(adapter.ips || [])].join('，') || '--',
          tx: adapter.sendRate, rx: adapter.recvRate, active: vm.running && connectedToLive,
          vlan: adapter.vlanText, isLegacy: adapter.isLegacy, isConnected: connectedToLive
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
          ipText: isActive && adapter.ip && adapter.ip !== '--' ? adapter.ip : connected ? '未获取 IP' : '未连接',
          tx,
          rx,
          active: isActive,
          vlan: adapter.vlanId ? `VLAN ${adapter.vlanId}` : '未标记',
          isLegacy: Boolean(adapter.isLegacy),
          sriov: false,
          isConnected: connected
        })
      );
    });
  } else {
    switches.forEach((sw) => {
      (sw.endpoints || []).forEach((vmName) => {
        if (!vmPortsByName.has(vmName)) vmPortsByName.set(vmName, []);
        const meta = activePortMeta[`${vmName}::${sw.id}`] || {
          name: '虚拟网卡',
          ip: '--',
          tx: '0 Kbps',
          rx: '0 Kbps',
          vlan: '未标记'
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
            vlan: meta.vlan || '未标记',
            isLegacy: Boolean(meta.isLegacy),
            sriov: Boolean(meta.sriov),
            isConnected: true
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
    wired: '以太网',
    wifi: 'Wi-Fi',
    cellular: '蜂窝网络',
    tunnel: '虚拟隧道',
    other: '网络适配器'
  };
  const directTypeLabels = {
    wired: '以太网',
    wifi: 'Wi-Fi',
    cellular: '蜂窝网络',
    tunnel: '虚拟隧道',
    other: '网络适配器'
  };
  const hostColor = getHostColor();
  const guestColor = getHostGuestColor();
  const mediaColors = isFluent
    ? { wired: hostColor, wifi: hostColor, cellular: guestColor, tunnel: guestColor }
    : { wired: '#4CC2FF', wifi: '#38BDF8', cellular: '#F59E0B', tunnel: '#10B981' };

  const getSwitchShortBadge = (sw) => {
    if (sw.mode === 'Unknown') return '未知';
    if (sw.mode === 'Bridge') return '桥接';
    if (sw.mode === 'NAT') return 'NAT';
    return resolveSwitchKind(sw) === 'Internal' ? '内网' : '隔离';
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
    accentColor: switchModeAccent(sw), badgeLabel: '虚拟网卡', name: nic.name, subText: nic.description,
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
        badgeLabel: '虚拟网卡',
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
      badgeLabel: mediaLabels[nic.media] || '网络适配器',
      name: nic.name,
      subText: nic.description || '宿主活跃出口网口',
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
    p.metricText = p.isPrimaryExit ? `默认出口 跃点 ${p.metric}` : `跃点 ${p.metric}`;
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
      mediaLabel: mediaLabels[nic.media] || '网络适配器',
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
    name: '宿主机 OS',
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
      const nextActive = vmTargets.slice(idx + 1).some((n) => n.rightNode.running);
      const y1Bias = isActive && nextActive && Math.abs(t.port.anchorY - swNode.portOutY) < 28 ? -6 : 0;
      const y1 = Math.round(swNode.portOutY + spread + y1Bias);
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
        color: !isActive
          ? 'rgba(148, 163, 184, 0.45)'
          : edgeMode === 'consumer-color'
            ? t.rightNode.color
            : swNode.modeColor,
        active: isActive,
        label: ''
      });
    });
  });

  const placeholders = [];
  if (switchNodesCenter.length === 0) {
    placeholders.push({ nodeId: 'empty:sw', title: (hostState.isLive && hostState.networkIssue) || '暂无虚拟交换机', sub: hostState.isLive ? '' : '可通过右侧压测调节数量', x: swColX, y: emptySwY, w: swColW, h: 88 });
  }
  if (rightNodesCenter.length === 0) {
    placeholders.push({ nodeId: 'empty:vm', title: '暂无虚拟机', sub: hostState.isLive ? '' : '可通过右侧压测调节数量', x: vmColX, y: emptyVmY, w: vmColW, h: 88 });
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
      { title: '宿主机与桥接接入', count: nicNodesCenter.length + hostNodeCenter.ports.length, x: col1X, w: hostColW },
      { title: '虚拟交换机', count: switchNodesCenter.length, x: swColX, w: swColW },
      { title: '虚拟机', count: rightNodesCenter.length, x: vmColX, w: vmColW }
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

function getHostTopoFocusId() {
  const hoverId =
    hostState.hoveredTopoNode && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode
      ? hostState.hoveredTopoNode
      : null;
  return hostState.selectedTopoNode || hoverId;
}

function applyHostTopoFocusDom(page) {
  const stage = page?.querySelector?.('#hostTopoStage');
  if (!stage) return;
  const focusId = getHostTopoFocusId();
  const topo = buildHostNetworkTopology();
  const focusSets = computeHostTopoFocusSets(topo, focusId);
  const isHostContextFocus = focusId === 'host-os';

  stage.querySelectorAll('[data-topo-node]').forEach((el) => {
    const id = el.getAttribute('data-topo-node');
    const isSelected = hostState.selectedTopoNode === id;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.setAttribute('aria-pressed', String(isSelected));
    el.classList.toggle('is-selected', isSelected);
    el.classList.toggle('is-focused', isFocused);
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-dimmed', isDimmed);
    if (!el.classList.contains('host-topo-port-card')) {
      el.classList.toggle(
        'has-active-port',
        Boolean(focusSets?.isPortFocus) && focusSets.focusedPortOwner === id
      );
    }
  });

  stage.querySelectorAll('[data-topo-edge]').forEach((el) => {
    const id = el.getAttribute('data-topo-edge');
    const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.classList.toggle('is-focused', isFocused);
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-host-context', isFocused && isHostContextFocus && el.classList.contains('is-host-direct'));
    el.classList.toggle('is-dimmed', isDimmed);
    if (isFocused && el.parentNode) {
      el.parentNode.appendChild(el);
    }
  });

  page.querySelectorAll('[data-topo-legend]').forEach((el) => {
    const id = el.getAttribute('data-topo-legend');
    const isSelected = hostState.selectedTopoNode === id;
    const isHovered = !isSelected && hostState.hoveredTopoNode === id && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    el.classList.toggle('is-selected', isSelected);
    el.classList.toggle('is-hovered', isHovered || (Boolean(focusSets) && isFocused && !isSelected));
    el.classList.toggle('is-secondary-focused', isSecondary);
    el.classList.toggle('is-dimmed', isDimmed);
  });
}

function syncHostTopoViewport(page, forceAutoFit = false) {
  const stage = page?.querySelector?.('#hostTopoStage');
  const panLayer = page?.querySelector?.('#hostTopoPanLayer');
  const zoomBtn = page?.querySelector?.('#hostTopoZoomResetBtn');
  if (!stage || !panLayer) return;

  const canvasW = Number(panLayer.getAttribute('data-topo-w')) || 1136;
  const canvasH = Number(panLayer.getAttribute('data-topo-h')) || 440;
  const minX = Number(panLayer.getAttribute('data-topo-minx') ?? 24);
  const maxX = Number(panLayer.getAttribute('data-topo-maxx') ?? canvasW - 24);
  const minY = Number(panLayer.getAttribute('data-topo-miny') ?? 20);
  const maxY = Number(panLayer.getAttribute('data-topo-maxy') ?? Math.max(20, canvasH - 20));
  const sw = stage.clientWidth || 0;
  const sh = stage.clientHeight || 0;

  if ((hostState.topoAutoFit || forceAutoFit) && sw > 60 && sh > 60) {
    const rightInset = Math.max(0, Math.min(Math.round(sw * 0.42), Number(hostState.topoRightInset) || 0));
    const availW = Math.max(220, sw - rightInset);
    const boundsW = Math.max(1, maxX - minX);
    const boundsH = Math.max(1, maxY - minY);
    const topMargin = 22;
    const bottomMargin = 58;
    const availH = Math.max(120, sh - topMargin - bottomMargin);
    const fitZoom = Math.min((availW - 40) / boundsW, availH / boundsH);
    const nextZoom = boundsW <= availW - 40 && boundsH <= availH
      ? 1
      : Math.floor(Math.min(1, Math.max(0.18, fitZoom)) * 100) / 100;
    const centerX = (minX + maxX) / 2;
    const centerY = (minY + maxY) / 2;
    hostState.topoZoom = nextZoom;
    hostState.topoPanX = Math.round(availW / 2 - centerX * nextZoom);
    hostState.topoPanY = Math.round((topMargin + (sh - bottomMargin)) / 2 - centerY * nextZoom);
    hostState.topoStageW = sw;
    hostState.topoStageH = sh;
  } else if (!hostState.topoAutoFit && sw > 0 && sh > 0) {
    if (hostState.topoStageW > 0 && hostState.topoStageH > 0) {
      hostState.topoPanX = (Number(hostState.topoPanX) || 0) + (sw - hostState.topoStageW) / 2;
      hostState.topoPanY = (Number(hostState.topoPanY) || 0) + (sh - hostState.topoStageH) / 2;
    }
    hostState.topoStageW = sw;
    hostState.topoStageH = sh;
  }

  const z = Number(hostState.topoZoom) || 1;
  const x = Number(hostState.topoPanX) || 0;
  const y = Number(hostState.topoPanY) || 0;
  panLayer.style.transform = `translate3d(${x}px, ${y}px, 0) scale(${z})`;
  if (zoomBtn) zoomBtn.textContent = `${Math.round(z * 100)}%`;
}

function renderHostNetworkLegendSidebar(topo, focusSets) {
  const hostNode = topo.hostNode || topo.rightNodes.find((r) => r.kind === 'host');
  const vmNodes = topo.rightNodes.filter((r) => r.kind === 'vm');
  const parseRateKbps = (str) => {
    const m = String(str || '0 Kbps').trim().match(/^([\d.]+)\s*(Kbps|Mbps|Gbps)$/i);
    if (!m) return 0;
    const val = parseFloat(m[1]) || 0;
    const unit = m[2].toUpperCase();
    if (unit === 'GBPS') return val * 1_000_000;
    if (unit === 'MBPS') return val * 1_000;
    return val;
  };
  const fmtTotalKbps = (txKbps, rxKbps) => {
    const sum = txKbps + rxKbps;
    if (sum <= 0) return '0 Kbps';
    if (sum >= 1_000_000) return `${(sum / 1_000_000).toFixed(1)} Gbps`;
    if (sum >= 1_000) return `${(sum / 1_000).toFixed(1)} Mbps`;
    if (sum >= 1) return `${sum >= 10 ? Math.round(sum) : sum.toFixed(1)} Kbps`;
    return `${Math.max(1, Math.round(sum * 1000))} bps`;
  };
  const makeChip = (node, readoutText, extraCls = '') => {
    const isSelected = hostState.selectedTopoNode === node.nodeId;
    const isHovered = !isSelected && hostState.hoveredTopoNode === node.nodeId && hostState.hoveredTopoNode !== hostState.suppressedHoverTopoNode;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(node.nodeId);
    const isDimmed = Boolean(focusSets) && !isFocused;
    const cls = [
      'host-led-chip',
      'host-mem-side-chip',
      extraCls,
      isSelected ? 'is-selected' : '',
      isHovered || (Boolean(focusSets) && isFocused && !isSelected) ? 'is-hovered' : '',
      isDimmed ? 'is-dimmed' : ''
    ].filter(Boolean).join(' ');
    const tipTitle = `${node.name} (${readoutText})`;
    return `
      <button type="button"
        class="${cls}"
        data-topo-legend="${esc(node.nodeId)}"
        title="${esc(tipTitle)}"
        style="--led-color:${node.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(node.name)}</span>
        <span class="host-mem-chip-gb">${esc(readoutText)}</span>
      </button>
    `;
  };

  const hostChipHtml = hostNode ? makeChip(hostNode, `${hostNode.ports.length} 端口`) : '';
  const vmChipsHtml = vmNodes.length
    ? vmNodes
        .map((r) => {
          const readout = !r.running
            ? '已关机'
            : fmtTotalKbps(
                r.ports.reduce((s, p) => s + parseRateKbps(p.tx), 0),
                r.ports.reduce((s, p) => s + parseRateKbps(p.rx), 0)
              );
          return makeChip(r, readout, r.running ? '' : 'is-off');
        })
        .join('')
    : '<div class="host-gpu-empty-note">当前无虚拟机网络端口</div>';

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host">
        ${hostChipHtml}
      </div>
      <div class="host-led-legend host-led-vm-scroll">
        ${vmChipsHtml}
      </div>
    </div>
  `;
}

let latestHostTopo = null;

function isCuttableTopoEdge(edge) {
  if (!edge || hostState.isLive || hostState.mockNetVms) return false;
  if (edge.kind === 'vm-live' || edge.kind === 'vm-off') return true;
  if (edge.kind === 'bridge' && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    return Boolean(sw && !isHcnSwitch(sw));
  }
  if (edge.kind === 'switch-to-host' && String(edge.fromId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.fromId.slice(3));
    return Boolean(sw && !isHcnSwitch(sw));
  }
  if ((edge.kind === 'host-internal' || edge.kind === 'host-nat-out') && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    return Boolean(sw && !isHcnSwitch(sw));
  }
  return false;
}

function sampleTopoEdgePoints(e) {
  const pts = [];
  const evalCubic = (x0, y0, cx1, cy1, cx2, cy2, x3, y3, steps = 14) => {
    for (let i = 0; i <= steps; i++) {
      const t = i / steps;
      const mt = 1 - t;
      pts.push({
        x: mt ** 3 * x0 + 3 * mt ** 2 * t * cx1 + 3 * mt * t ** 2 * cx2 + t ** 3 * x3,
        y: mt ** 3 * y0 + 3 * mt ** 2 * t * cy1 + 3 * mt * t ** 2 * cy2 + t ** 3 * y3
      });
    }
  };
  const span = Math.abs(e.x2 - e.x1);
  const dx = e.kind === 'switch-to-host'
    ? Math.min(Math.max(40, span * 0.78), Math.max(40, span * (0.48 + (e.tapIdx || 0) * 0.08)))
    : Math.max(40, span * 0.48);
  const dir = e.x2 >= e.x1 ? 1 : -1;
  evalCubic(e.x1, e.y1, e.x1 + dir * dx, e.y1, e.x2 - dir * dx, e.y2, e.x2, e.y2, 16);
  return pts;
}

function topoSegmentsIntersect(p1, p2, p3, p4) {
  const ccw = (a, b, c) => (c.y - a.y) * (b.x - a.x) - (b.y - a.y) * (c.x - a.x);
  const d1 = ccw(p3, p4, p1);
  const d2 = ccw(p3, p4, p2);
  const d3 = ccw(p1, p2, p3);
  const d4 = ccw(p1, p2, p4);
  if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) {
    return true;
  }
  return false;
}

function topoPolylineCrossesEdge(knifePts, edge) {
  if (!Array.isArray(knifePts) || knifePts.length < 2) return false;
  const edgePts = edge._samplePts || (edge._samplePts = sampleTopoEdgePoints(edge));
  for (let i = 0; i < knifePts.length - 1; i++) {
    const k1 = knifePts[i];
    const k2 = knifePts[i + 1];
    const kMinX = Math.min(k1.x, k2.x);
    const kMaxX = Math.max(k1.x, k2.x);
    const kMinY = Math.min(k1.y, k2.y);
    const kMaxY = Math.max(k1.y, k2.y);
    for (let j = 0; j < edgePts.length - 1; j++) {
      const e1 = edgePts[j];
      const e2 = edgePts[j + 1];
      if (Math.max(e1.x, e2.x) < kMinX || Math.min(e1.x, e2.x) > kMaxX || Math.max(e1.y, e2.y) < kMinY || Math.min(e1.y, e2.y) > kMaxY) {
        continue;
      }
      if (topoSegmentsIntersect(k1, k2, e1, e2)) return true;
    }
  }
  return false;
}

function connectVmPortToSwitch(portId, nextSwitchId) {
  const adapter = ensureMockVmAdapters().find((a) => a.portId === portId);
  if (!adapter) return false;
  const nextSw = nextSwitchId ? (hostState.switches || []).find((s) => s.id === nextSwitchId) : null;
  if ((adapter.switchId || null) === (nextSw?.id || null)) return false;
  adapter.switchId = nextSw ? nextSw.id : null;
  if (!nextSw) {
    adapter.ip = '--';
    adapter.tx = '0 Kbps';
    adapter.rx = '0 Kbps';
  } else {
    const seed = adapter.id.charCodeAt(adapter.id.length - 1) % 30;
    if (nextSw.subnetPrefix) {
      adapter.ip = nextSw.subnetPrefix.replace(/0\/\d+$/, String(12 + seed));
    } else if (nextSw.mode === 'Bridge') {
      adapter.ip = `192.168.1.${115 + seed}`;
    } else {
      adapter.ip = `10.20.0.${11 + seed}`;
    }
    if (adapter.tx === '0 Kbps') adapter.tx = '180 Kbps';
    if (adapter.rx === '0 Kbps') adapter.rx = '640 Kbps';
  }
  syncSwitchEndpointsFromAdapters();
  return true;
}

function bindWmiSwitchToNic(switchId, nicId) {
  const sw = (hostState.switches || []).find((s) => s.id === switchId);
  const nic = (hostState.nics || []).find((n) => n.id === nicId);
  if (!sw || isHcnSwitch(sw) || !nic || !nic.canBridge) return { ok: false, reason: '该网卡不支持桥接' };
  const occupiedBy = (hostState.switches || []).find(
    (other) => other.id !== sw.id && other.mode === 'Bridge' && other.upstream === nic.description
  );
  if (occupiedBy) {
    return { ok: false, reason: `物理网卡“${nic.name}”已被“${occupiedBy.name}”占用` };
  }
  sw.mode = 'Bridge';
  sw.switchKind = 'External';
  sw.natEngine = 'None';
  sw.subnetPrefix = null;
  sw.upstream = nic.description;
  delete hostState.switchEditDrafts[sw.id];
  return { ok: true, sw, nic };
}

function attachWmiSwitchToHost(switchId) {
  const sw = (hostState.switches || []).find((s) => s.id === switchId);
  if (!sw || isHcnSwitch(sw)) return { ok: false, reason: '系统托管交换机不支持修改宿主接入' };
  if (sw.mode === 'NAT' || sw.allowManagementOs) return { ok: false, reason: '' };
  sw.allowManagementOs = true;
  if (sw.mode === 'Isolated') {
    sw.switchKind = 'Internal';
    sw.upstream = '宿主与虚拟机二层互通';
  }
  if (!sw.hostIpv4) {
    sw.hostIpv4 = sw.mode === 'Bridge' ? '192.168.1.120' : '10.20.0.1';
  }
  delete hostState.switchEditDrafts[sw.id];
  return { ok: true, sw };
}

function applyTopoEdgeCut(edge) {
  if (!isCuttableTopoEdge(edge)) return false;
  if (edge.kind === 'vm-live' || edge.kind === 'vm-off') {
    return connectVmPortToSwitch(edge.toPortId, null);
  }
  if (edge.kind === 'bridge' && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.mode = 'Isolated';
    sw.switchKind = sw.allowManagementOs ? 'Internal' : 'Private';
    sw.natEngine = 'None';
    sw.subnetPrefix = null;
    sw.upstream = sw.allowManagementOs ? '宿主与虚拟机二层互通' : '仅虚拟机之间二层互通';
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  if (edge.kind === 'switch-to-host' && String(edge.fromId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.fromId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.allowManagementOs = false;
    sw.hostIpv4 = '';
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  if ((edge.kind === 'host-internal' || edge.kind === 'host-nat-out') && String(edge.toId || '').startsWith('sw:')) {
    const sw = (hostState.switches || []).find((s) => s.id === edge.toId.slice(3));
    if (!sw || isHcnSwitch(sw)) return false;
    sw.mode = 'Isolated';
    sw.switchKind = 'Private';
    sw.natEngine = 'None';
    sw.subnetPrefix = null;
    sw.allowManagementOs = false;
    sw.hostIpv4 = '';
    sw.upstream = '仅虚拟机之间二层互通';
    delete hostState.switchEditDrafts[sw.id];
    return true;
  }
  return false;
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

function resetHostTopoLayoutOrder() {
  hostState.topoLayoutOrder = null;
}

function compensateHostTopoViewportAnchor(prevTopo, nextTopo) {
  if (!prevTopo || !nextTopo || hostState.topoAutoFit) return;
  const z = Number(hostState.topoZoom) || 1;
  const prevSw = prevTopo.switchNodes || [];
  const nextSwById = new Map((nextTopo.switchNodes || []).map((n) => [n.nodeId, n]));
  const nextVmById = new Map((nextTopo.rightNodes || []).map((n) => [n.nodeId, n]));
  const selectedId = hostState.selectedTopoNode;

  const tryAnchor = (oldNode, newNode) => {
    if (!oldNode || !newNode) return false;
    const dx = (oldNode.x - newNode.x) * z;
    const dy = (oldNode.y - newNode.y) * z;
    if (Math.abs(dx) > 0.01 || Math.abs(dy) > 0.01) {
      hostState.topoPanX = (Number(hostState.topoPanX) || 0) + dx;
      hostState.topoPanY = (Number(hostState.topoPanY) || 0) + dy;
    }
    return true;
  };

  const sameSwitchZone = (a, b) => (a?.sw?.mode === 'Bridge') === (b?.sw?.mode === 'Bridge');

  if (selectedId) {
    const oldSelSw = prevSw.find((n) => n.nodeId === selectedId);
    const newSelSw = oldSelSw ? nextSwById.get(selectedId) : null;
    if (oldSelSw && newSelSw && sameSwitchZone(oldSelSw, newSelSw)) {
      tryAnchor(oldSelSw, newSelSw);
      return;
    }
    const oldSelVm = (prevTopo.rightNodes || []).find((n) => n.nodeId === selectedId);
    const newSelVm = oldSelVm ? nextVmById.get(selectedId) : null;
    if (tryAnchor(oldSelVm, newSelVm)) return;
  }

  for (const oldNode of prevSw.filter((n) => n.sw?.mode !== 'Bridge')) {
    const nextNode = nextSwById.get(oldNode.nodeId);
    if (nextNode && sameSwitchZone(oldNode, nextNode) && tryAnchor(oldNode, nextNode)) return;
  }
  for (const oldNode of prevTopo.rightNodes || []) {
    if (tryAnchor(oldNode, nextVmById.get(oldNode.nodeId))) return;
  }
  for (const oldNode of prevSw) {
    const nextNode = nextSwById.get(oldNode.nodeId);
    if (nextNode && sameSwitchZone(oldNode, nextNode) && tryAnchor(oldNode, nextNode)) return;
  }
  if (prevTopo.hostNode && nextTopo.hostNode) {
    tryAnchor(prevTopo.hostNode, nextTopo.hostNode);
  }
}

function renderHostNetworkOverview() {
  const prevTopo = latestHostTopo;
  const topo = buildHostNetworkTopology();
  compensateHostTopoViewportAnchor(prevTopo, topo);
  latestHostTopo = topo;
  const cardStyle = topo.cardStyle || 'fluent-unified';
  const styleCls = topo.isFluent ? 'is-style-fluent-unified' : `is-style-${cardStyle}`;
  const chromeCls = topo.chromeMode === 'borderless-cols'
    ? 'is-chrome-borderless'
    : topo.chromeMode === 'subtle-frame'
      ? 'is-chrome-subtle'
      : 'is-chrome-legacy';
  const focusId = getHostTopoFocusId();
  const focusSets = computeHostTopoFocusSets(topo, focusId);
  const isHostContextFocus = focusId === 'host-os';
  const isFullscreen = Boolean(hostState.topoFullscreen);

  const orderedEdges = [...topo.edges].sort((a, b) => {
    const af = Boolean(focusSets) && focusSets.activeEdges.has(a.id) ? 1 : 0;
    const bf = Boolean(focusSets) && focusSets.activeEdges.has(b.id) ? 1 : 0;
    return af - bf;
  });

  const buildEdgePath = (e) => {
    const span = Math.abs(e.x2 - e.x1);
    const dx = e.kind === 'switch-to-host'
      ? Math.min(Math.max(40, span * 0.78), Math.max(40, span * (0.48 + (e.tapIdx || 0) * 0.08)))
      : Math.max(40, span * 0.48);
    const dir = e.x2 >= e.x1 ? 1 : -1;
    return `M ${e.x1} ${e.y1} C ${e.x1 + dir * dx} ${e.y1}, ${e.x2 - dir * dx} ${e.y2}, ${e.x2} ${e.y2}`;
  };

  const renderEdgeMarkup = (e) => {
    const d = buildEdgePath(e);
    const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(e.id);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(e.id));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    const cls = [
      'host-topo-edge',
      `is-${e.kind}`,
      isFocused ? 'is-focused' : '',
      isSecondary ? 'is-secondary-focused' : '',
      isDimmed ? 'is-dimmed' : ''
    ]
      .filter(Boolean)
      .join(' ');
    const dashAttr = !e.active ? 'stroke-dasharray="4 3"' : '';
    return `
      <g class="${cls}" data-topo-edge="${esc(e.id)}">
        <path class="host-topo-path" d="${d}" stroke="${e.color}" ${dashAttr} />
        <circle class="host-topo-dot" cx="${e.x1}" cy="${e.y1}" r="3.5" fill="${e.color}" />
        <circle class="host-topo-dot" cx="${e.x2}" cy="${e.y2}" r="3.5" fill="${e.color}" />
      </g>
    `;
  };

  const fgWiresSvg = orderedEdges.map(renderEdgeMarkup).join('');

  const evalCubicPt = (e, t) => {
    const dx = Math.max(40, Math.abs(e.x2 - e.x1) * 0.48);
    const c1x = e.x1 + dx;
    const c2x = e.x2 - dx;
    const mt = 1 - t;
    return {
      x: Math.round(mt ** 3 * e.x1 + 3 * mt ** 2 * t * c1x + 3 * mt * t ** 2 * c2x + t ** 3 * e.x2),
      y: Math.round(mt ** 3 * e.y1 + 3 * mt ** 2 * t * e.y1 + 3 * mt * t ** 2 * e.y2 + t ** 3 * e.y2)
    };
  };

  const pillItems = orderedEdges
    .filter((e) => e.label && (e.kind === 'switch-to-host' || e.kind === 'host-nat-out' || e.kind === 'host'))
    .map((e) => ({
      e,
      pillW: Math.min(114, Math.max(66, Math.round(e.label.length * 6.4 + 16))),
      pillH: 19
    }));

  const placedPillBoxes = [];
  const hasBoxConflict = (cx, cy, w, h) => {
    const padX = 4;
    const padY = 3;
    const l1 = cx - w / 2 - padX;
    const r1 = cx + w / 2 + padX;
    const t1 = cy - h / 2 - padY;
    const b1 = cy + h / 2 + padY;
    return placedPillBoxes.some((b) => l1 < b.r && r1 > b.l && t1 < b.b && b1 > b.t);
  };

  const bridgeEdges = orderedEdges.filter((ed) => ed.kind === 'bridge');
  const evalBridgeWireYAtX = (be, targetX) => {
    let bestY = (be.y1 + be.y2) / 2;
    let bestDx = Infinity;
    for (let step = 0.05; step <= 0.95; step += 0.05) {
      const pt = evalCubicPt(be, step);
      const dx = Math.abs(pt.x - targetX);
      if (dx < bestDx) {
        bestDx = dx;
        bestY = pt.y;
      }
    }
    return bestY;
  };
  const hasBridgeWireConflict = (cx, cy, h) => {
    const halfClear = h / 2 + 10;
    return bridgeEdges.some((be) => {
      if (cx < Math.min(be.x1, be.x2) || cx > Math.max(be.x1, be.x2)) return false;
      return Math.abs(cy - evalBridgeWireYAtX(be, cx)) < halfClear;
    });
  };

  const pillsSvg = pillItems
    .map(({ e, pillW, pillH }) => {
      let mx;
      let my;
      if (e.kind === 'switch-to-host') {
        if (Number.isFinite(e.laneX)) {
          mx = Math.round(e.laneX);
          const frac = e.tapCount > 1 ? 0.24 + (e.tapIdx / (e.tapCount - 1)) * 0.46 : 0.45;
          my = Math.round(e.y1 + (e.y2 - e.y1) * frac);
          if (hasBoxConflict(mx, my, pillW, pillH) || hasBridgeWireConflict(mx, my, pillH)) {
            const steps = [0.22, 0.34, 0.48, 0.62, 0.74, 0.84, 0.14, 0.9];
            let placedClean = false;
            for (const step of steps) {
              const candY = Math.round(e.y1 + (e.y2 - e.y1) * step);
              if (!hasBoxConflict(mx, candY, pillW, pillH) && !hasBridgeWireConflict(mx, candY, pillH)) {
                my = candY;
                placedClean = true;
                break;
              }
            }
            if (!placedClean) {
              for (const step of steps) {
                const candY = Math.round(e.y1 + (e.y2 - e.y1) * step);
                if (!hasBoxConflict(mx, candY, pillW, pillH)) {
                  my = candY;
                  break;
                }
              }
            }
          }
        } else {
          mx = Math.round(e.x1);
          my = Math.round((e.y1 + e.y2) / 2) - 4;
        }
      } else {
        const baseT = Number.isFinite(e.pillT) ? e.pillT : 0.5;
        const candidates = [baseT, 0.2, 0.8, 0.34, 0.66, 0.42, 0.58, 0.27, 0.73];
        const calcConflictArea = (cx, cy, w, h) => {
          const l1 = cx - w / 2 - 4;
          const r1 = cx + w / 2 + 4;
          const t1 = cy - h / 2 - 3;
          const b1 = cy + h / 2 + 3;
          return placedPillBoxes.reduce((sum, b) => {
            const ox = Math.min(r1, b.r) - Math.max(l1, b.l);
            const oy = Math.min(b1, b.b) - Math.max(t1, b.t);
            return sum + (ox > 0 && oy > 0 ? ox * oy : 0);
          }, 0);
        };
        let picked = evalCubicPt(e, baseT);
        let minArea = calcConflictArea(picked.x, picked.y, pillW, pillH);
        if (minArea > 0) {
          for (const t of candidates) {
            const pt = evalCubicPt(e, t);
            const area = calcConflictArea(pt.x, pt.y, pillW, pillH);
            if (area === 0) {
              picked = pt;
              break;
            }
            if (area < minArea) {
              minArea = area;
              picked = pt;
            }
          }
        }
        mx = picked.x;
        my = picked.y;
      }
      placedPillBoxes.push({ l: mx - pillW / 2, r: mx + pillW / 2, t: my - pillH / 2, b: my + pillH / 2 });
      const isFocused = Boolean(focusSets) && focusSets.activeEdges.has(e.id);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryEdges?.has(e.id));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-edge-pill', topo.isFluent ? 'is-flat' : '', `is-${e.kind}`, isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const pillX = (-pillW / 2).toFixed(1);
      const pillRx = topo.isFluent ? 4 : 10;
      return `
        <g class="${cls}" data-topo-edge="${esc(e.id)}" transform="translate(${mx}, ${my})">
          <rect x="${pillX}" y="-9.5" width="${pillW}" height="19" rx="${pillRx}" />
          <text x="0" y="3.5" text-anchor="middle">${esc(e.label)}</text>
        </g>
      `;
    })
    .join('');

  const pathsSvg = `
    <g class="host-topo-wires-layer">${fgWiresSvg}</g>
  `;

  const colHeadersHtml = topo.showColHeaders
    ? (topo.cols || [])
        .map(
          (col) => `
      <div class="host-topo-col-title" style="left:${col.x}px;top:${topo.colHeadY}px;width:${col.w}px;">
        <span>${esc(col.title)}</span>
        <span class="host-topo-col-count">${col.count}</span>
      </div>`
        )
        .join('')
    : '';

  const renderTopoAdapterBodyHtml = ({ icon, isSwitchIcon, title, badge, subText = '', subRightHtml = '', footLeft = '', footLeftHtml = '', footRight = '', footLeftError = false, compactTwoRow = false }) => `
    <div class="host-topo-node-head">
      <span class="host-topo-node-icon${isSwitchIcon ? ' is-switch' : ''}"><span class="fi">${icon}</span></span>
      <span class="host-topo-node-title" title="${esc(title)}">${esc(title)}</span>
      ${badge ? `<span class="vm-badge is-mini"><span class="vm-badge-text">${esc(badge)}</span></span>` : ''}
    </div>
    ${compactTwoRow ? '' : `
    <div class="host-topo-node-sub-row">
      <span class="host-topo-node-sub" title="${esc(subText)}">${esc(subText)}</span>
      ${subRightHtml}
    </div>`}
    <div class="host-topo-node-foot">
      ${
        footLeftHtml
          ? `<span class="host-topo-meta host-topo-meta-tags" title="${esc(footLeft)}">${footLeftHtml}</span>`
          : `<span class="host-topo-meta${footLeftError ? ' is-error' : ''}" title="${esc(footLeft)}">${esc(footLeft)}</span>`
      }
      <span class="host-topo-rate">${esc(footRight)}</span>
    </div>
  `;

  const nicsHtml = topo.nicNodes
    .map((n) => {
      const { nic } = n;
      const isSelected = hostState.selectedTopoNode === n.nodeId;
      const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(n.nodeId);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(n.nodeId));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-node', styleCls, 'is-nic', isSelected ? 'is-selected' : '', isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const rateStr = formatCompactRate(nic.sendRate, nic.recvRate, 'arrow-compact');
      return `
        <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(n.nodeId)}" style="left:${n.x}px;top:${n.y}px;width:${n.w}px;height:${n.h}px;--topo-accent:${n.mediaColor};">
          ${renderTopoAdapterBodyHtml({
            icon: n.icon,
            isSwitchIcon: false,
            title: nic.name,
            badge: nic.linkUp ? n.mediaLabel : '已断开',
            subText: nic.description,
            footLeft: '',
            footRight: rateStr
          })}
        </div>
      `;
    })
    .join('');

  const switchesHtml = topo.switchNodes
    .map((s) => {
      const { sw } = s;
      const isSelected = hostState.selectedTopoNode === s.nodeId;
      const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(s.nodeId);
      const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(s.nodeId));
      const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
      const cls = ['host-topo-node', styleCls, 'is-switch', isSelected ? 'is-selected' : '', isFocused ? 'is-focused' : '', isSecondary ? 'is-secondary-focused' : '', isDimmed ? 'is-dimmed' : '']
        .filter(Boolean)
        .join(' ');
      const footLeft = s.footLeft || '';
      const footLeftHtml = !sw.stateError && Array.isArray(s.footTags) && s.footTags.length
        ? s.footTags.map((tag) => `<span class="host-topo-mini-tag">${esc(tag)}</span>`).join('')
        : '';
      const rateStr = formatCompactRate(sw.sendRate, sw.recvRate, 'arrow-compact');
      return `
        <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(s.nodeId)}" style="left:${s.x}px;top:${s.y}px;width:${s.w}px;height:${s.h}px;--topo-accent:${s.modeColor};">
          ${renderTopoAdapterBodyHtml({
            icon: '&#xE774;',
            isSwitchIcon: true,
            title: sw.name,
            badge: s.modeLabel,
            footLeft,
            footLeftHtml,
            footLeftError: Boolean(sw.stateError),
            footRight: rateStr,
            compactTwoRow: true
          })}
        </div>
      `;
    })
    .join('');

  const renderHostOrVmNodeHtml = (r) => {
    const isSelected = hostState.selectedTopoNode === r.nodeId;
    const isFocused = Boolean(focusSets) && focusSets.activeNodes.has(r.nodeId);
    const isSecondary = !isFocused && Boolean(focusSets?.secondaryNodes?.has(r.nodeId));
    const isDimmed = Boolean(focusSets) && !isFocused && !isSecondary;
    const hasActivePort = Boolean(focusSets?.isPortFocus) && focusSets.focusedPortOwner === r.nodeId;
    const cls = [
      'host-topo-node',
      'is-container',
      styleCls,
      r.kind === 'host' ? 'is-host' : 'is-vm',
      r.hasRouteBus ? 'has-route-bus' : '',
      !r.running ? 'is-off' : '',
      isSelected ? 'is-selected' : '',
      isFocused ? 'is-focused' : '',
      isSecondary ? 'is-secondary-focused' : '',
      hasActivePort ? 'has-active-port' : '',
      isDimmed ? 'is-dimmed' : ''
    ]
      .filter(Boolean)
      .join(' ');
    const internalRoutesSvg = r.kind === 'host' && Array.isArray(r.internalRoutes) && r.internalRoutes.length
      ? `
        <svg class="host-topo-internal-svg" width="${r.w}" height="${r.h}">
          ${r.internalRoutes
            .map((ir) => {
              const irFocused = Boolean(focusSets) && focusSets.activeEdges.has(ir.id);
              const irSecondary = !irFocused && Boolean(focusSets?.secondaryEdges?.has(ir.id));
              const irDimmed = Boolean(focusSets) && !irFocused && !irSecondary;
              const irCls = [
                'host-topo-edge',
                'host-topo-internal-edge',
                ir.isPrimary ? 'is-primary' : 'is-backup',
                irFocused ? 'is-focused' : '',
                irSecondary ? 'is-secondary-focused' : '',
                irDimmed ? 'is-dimmed' : ''
              ]
                .filter(Boolean)
                .join(' ');
              const dots = (ir.sourceDots || [])
                .map((dt) => `<circle class="host-topo-dot" cx="${dt.x}" cy="${dt.y}" r="3" fill="${ir.color}" />`)
                .join('');
              const endDot = ir.endDot
                ? `<circle class="host-topo-dot" cx="${ir.endDot.x}" cy="${ir.endDot.y}" r="${ir.isPrimary ? 3 : 2.5}" fill="${ir.color}" />`
                : '';
              return `
                <g class="${irCls}" data-topo-edge="${esc(ir.id)}">
                  <path class="host-topo-path" d="${ir.d}" stroke="${ir.color}" ${ir.isPrimary ? '' : 'stroke-dasharray="3 3"'} />
                  ${dots}
                  ${endDot}
                </g>
              `;
            })
            .join('')}
        </svg>
      `
      : '';
    const portsHtml = !r.ports.length
      ? `<div class="host-topo-port-card ${styleCls} is-empty-port"><span>${r.kind === 'host' ? '无宿主机网络接口' : '未添加网卡'}</span></div>`
      : r.ports
          .map((p) => {
            const pSelected = hostState.selectedTopoNode === p.id;
            const pFocused = Boolean(focusSets) && focusSets.activeNodes.has(p.id);
            const pSecondary = !pFocused && Boolean(focusSets?.secondaryNodes?.has(p.id));
            const pDimmed = Boolean(focusSets) && !pFocused && !pSecondary;
            const pCls = [
              'host-topo-port-card',
              styleCls,
              p.active ? '' : 'is-off',
              pSelected ? 'is-selected' : '',
              pFocused ? 'is-focused' : '',
              pSecondary ? 'is-secondary-focused' : '',
              pDimmed ? 'is-dimmed' : ''
            ]
              .filter(Boolean)
              .join(' ');
            const portAccent = p.accentColor || r.color;
            const subRightVal = p.metricText || p.subRightText || '';
            const metricHtml = subRightVal
              ? `<span class="host-topo-metric${p.isPrimaryExit ? ' is-primary' : ''}">${esc(subRightVal)}</span>`
              : '';
            return `
              <div class="${pCls}" tabindex="0" role="button" aria-pressed="${pSelected}" data-topo-node="${esc(p.id)}" style="--topo-accent:${portAccent};">
                ${renderTopoAdapterBodyHtml({
                  icon: p.icon || '&#xE839;',
                  isSwitchIcon: Boolean(p.isSwitchIcon),
                  title: p.name,
                  badge: p.badgeLabel || '',
                  subText: p.subText || p.switchName || '',
                  subRightHtml: metricHtml,
                  footLeft: p.ipText || '--',
                  footRight: p.rateText || ''
                })}
              </div>
            `;
          })
          .join('');

    return `
      <div class="${cls}" tabindex="0" role="button" aria-pressed="${isSelected}" data-topo-node="${esc(r.nodeId)}" style="left:${r.x}px;top:${r.y}px;width:${r.w}px;height:${r.h}px;--topo-accent:${r.color};">
        ${internalRoutesSvg}
        <div class="host-topo-node-head host-topo-container-head">
          <span class="host-topo-node-swatch" style="background:${r.color};"></span>
          <span class="host-topo-node-title">${esc(r.name)}</span>
          ${r.kind === 'host' ? '' : `<span class="vm-badge is-mini"><span class="vm-badge-text">${r.running ? '运行中' : '已关机'}</span></span>`}
        </div>
        <div class="host-topo-ports">${portsHtml}</div>
      </div>
    `;
  };

  const centerHostHtml = topo.hostNode ? renderHostOrVmNodeHtml(topo.hostNode) : '';
  const rightHtml = topo.rightNodes.map(renderHostOrVmNodeHtml).join('');
  const placeholdersHtml = (topo.placeholders || [])
    .map(
      (p) => `
      <div class="host-topo-node ${styleCls} is-empty" style="left:${p.x}px;top:${p.y}px;width:${p.w}px;height:${p.h}px;">
        <div class="host-topo-node-head"><span class="host-topo-node-title">${esc(p.title)}</span></div>
        <div class="host-topo-node-sub">${esc(p.sub)}</div>
      </div>`
    )
    .join('');

  const zoomPct = Math.round((Number(hostState.topoZoom) || 1) * 100);
  const panX = Number(hostState.topoPanX) || 0;
  const panY = Number(hostState.topoPanY) || 0;
  const zoomVal = Number(hostState.topoZoom) || 1;

  const renderHostTopoInspectorHtml = () => {
    const insp = hostState.topoInspector;
    if (!insp) return '';

    const closeBtnHtml = `<button type="button" class="host-topo-drawer-close" data-topo-drawer-close="1" title="关闭" aria-label="关闭"><span class="fi">&#xE711;</span></button>`;

    if (insp.kind === 'create-switch') {
      const draft = hostState.switchCreateDraft;
      const availNics = getAvailableUpstreamNics(draft.mode, null);
      if ((draft.mode === 'Bridge' || draft.mode === 'NAT') && !availNics.some((n) => n.description === draft.upstream)) {
        draft.upstream = availNics[0]?.description || '';
      }
      const validation = validateSwitchConfig(draft, { isCreate: true });
      const needUpstream = draft.mode === 'Bridge' || draft.mode === 'NAT';
      return `
        <div class="host-topo-drawer" data-topo-keep-open="1">
          <div class="host-topo-drawer-head">
            <div class="host-topo-drawer-title-wrap">
              <span class="host-topo-drawer-title">新建交换机</span>
              <span class="host-sw-pill is-sm is-engine">WMI</span>
            </div>
            ${closeBtnHtml}
          </div>
          <div class="host-topo-drawer-body">
            <div class="host-topo-field">
              <span class="host-topo-field-label">名称</span>
              <input type="text" class="winui-textbox host-topo-input" id="hostSwCreateNameInput" placeholder="例如：Lab Bridge" value="${esc(draft.name)}" />
            </div>
            <div class="host-topo-field">
              <span class="host-topo-field-label">连接模式</span>
              <div class="isa-pill-track cols-3 host-topo-pill-track">
                <button type="button" class="isa-pill-btn ${draft.mode === 'Bridge' ? 'active' : ''}" data-sw-create-mode="Bridge">桥接</button>
                <button type="button" class="isa-pill-btn ${draft.mode === 'NAT' ? 'active' : ''}" data-sw-create-mode="NAT">NAT</button>
                <button type="button" class="isa-pill-btn ${draft.mode === 'Isolated' ? 'active' : ''}" data-sw-create-mode="Isolated">仅内网</button>
              </div>
            </div>
            ${
              needUpstream
                ? `
            <div class="host-topo-field ${hostState.switchComboOpen === 'create' ? 'has-open-combo' : ''}">
              <span class="host-topo-field-label">上游物理网卡</span>
              ${renderUpstreamComboHtml({
                comboKey: 'create',
                selectedDesc: draft.upstream,
                availNics,
                actionAttr: 'data-sw-create-upstream-opt'
              })}
            </div>
            `
                : ''
            }
            <div class="host-sw-validation-bar host-topo-val-bar" id="hostSwCreateError" ${validation.error ? '' : 'hidden'}>
              <span id="hostSwCreateErrorText">${esc(validation.error)}</span>
            </div>
          </div>
          <div class="host-topo-drawer-foot" style="justify-content:flex-end;">
            <button type="button" class="winui-btn primary" id="hostSwCreateSubmitBtn" data-sw-create-submit="1" ${validation.valid ? '' : 'disabled'}>创建</button>
          </div>
        </div>
      `;
    }

    if (insp.kind === 'switch') {
      const sw = (hostState.switches || []).find((x) => x.id === insp.switchId);
      if (!sw || isHcnSwitch(sw)) return '';

      const readOnly = false;
      const draft = getSwitchDraftFor(sw);
      const activeMode = readOnly ? sw.mode : draft.mode;
      const keepWinNat = sw.natEngine === 'WinNat' && activeMode === 'NAT';
      const activeUpstream = readOnly ? sw.upstream : draft.upstream;
      const activeMgmt = readOnly ? Boolean(sw.allowManagementOs) : Boolean(draft.allowManagementOs);
      const needUpstream = !keepWinNat && (activeMode === 'Bridge' || activeMode === 'NAT');
      const availNics = readOnly || !needUpstream ? [] : getAvailableUpstreamNics(activeMode, sw.id);
      if (!readOnly && needUpstream && !availNics.some((n) => n.description === activeUpstream)) {
        draft.upstream = availNics[0]?.description || '';
      }
      const dirty = !readOnly && isSwitchDraftDirty(sw);
      const validation = readOnly ? { valid: true, error: '' } : validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
      const confirmingDelete = hostState.switchDeleteConfirmId === sw.id;
      const editComboKey = `topo-edit:${sw.id}`;
      return `
        <div class="host-topo-drawer" data-topo-keep-open="1">
          <div class="host-topo-drawer-head">
            <div class="host-topo-drawer-title-wrap">
              <span class="host-topo-drawer-title" title="${esc(sw.name)}">${esc(sw.name)}</span>
              <span class="host-sw-pill is-sm is-engine">WMI</span>
              ${getSwitchEngineBadge(sw) ? `<span class="host-sw-pill is-sm is-system">${esc(getSwitchEngineBadge(sw))}</span>` : ''}
            </div>
            ${closeBtnHtml}
          </div>
          <div class="host-topo-drawer-body">
            <div class="host-topo-field">
              <span class="host-topo-field-label">名称</span>
              <input type="text" class="winui-textbox host-topo-input" id="hostSwEditNameInput" data-sw-edit-name="${esc(sw.id)}" placeholder="例如：Lab Bridge" value="${esc(readOnly ? sw.name : (draft.name ?? sw.name))}" ${readOnly ? 'disabled' : ''} />
            </div>
            <div class="host-topo-field">
              <span class="host-topo-field-label">连接模式</span>
              <div class="isa-pill-track cols-3 host-topo-pill-track">
                <button type="button" class="isa-pill-btn ${activeMode === 'Bridge' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:Bridge" ${readOnly ? 'disabled' : ''}>桥接</button>
                <button type="button" class="isa-pill-btn ${activeMode === 'NAT' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:NAT" ${readOnly ? 'disabled' : ''}>NAT</button>
                <button type="button" class="isa-pill-btn ${activeMode === 'Isolated' ? 'active' : ''}" data-sw-edit-mode="${esc(sw.id)}:Isolated" ${readOnly ? 'disabled' : ''}>仅内网</button>
              </div>
            </div>
            ${
              needUpstream
                ? `
            <div class="host-topo-field ${hostState.switchComboOpen === editComboKey ? 'has-open-combo' : ''}" data-sw-edit-target="${esc(sw.id)}">
              <span class="host-topo-field-label">上游物理网卡</span>
              ${
                readOnly
                  ? `<span class="host-sw-readonly-val">${esc(sw.upstream || '--')}</span>`
                  : renderUpstreamComboHtml({
                      comboKey: editComboKey,
                      selectedDesc: draft.upstream,
                      availNics,
                      actionAttr: 'data-sw-edit-upstream-opt'
                    })
              }
            </div>
            `
                : ''
            }
            <div class="host-sw-validation-bar host-topo-val-bar" id="hostSwEditError" ${!readOnly && validation.error ? '' : 'hidden'}>
              <span id="hostSwEditErrorText">${esc(!readOnly ? validation.error : '')}</span>
            </div>
            ${
              confirmingDelete
                ? `<div class="host-topo-note is-warn"><span>删除后已接入的虚拟机网卡将变为未连接状态，且无法撤销</span></div>`
                : ''
            }
          </div>
          ${
            !readOnly
              ? `
          <div class="host-topo-drawer-foot is-split">
            <div class="host-topo-foot-left">
              ${
                confirmingDelete
                  ? `<button type="button" class="winui-btn host-sw-danger-btn" data-sw-delete-confirm="${esc(sw.id)}"><span class="fi" style="font-size:12px;">&#xE74D;</span><span>确认删除</span></button>`
                  : `<button type="button" class="winui-btn host-sw-subtle-danger-btn" data-sw-delete-ask="${esc(sw.id)}"><span class="fi" style="font-size:12px;">&#xE74D;</span><span>删除</span></button>`
              }
            </div>
            <div class="host-topo-foot-right">
              <button type="button" class="winui-btn primary" id="hostSwEditSaveBtn" data-sw-edit-save="${esc(sw.id)}" ${dirty && validation.valid ? '' : 'disabled'}>保存</button>
            </div>
          </div>
          `
              : ''
          }
        </div>
      `;
    }

    return '';
  };

  // Interactive Blender-style node sockets (rendered in top overlay SVG so dots sit crisply on card borders)
  const topoSockets = [];
  if (!hostState.isLive && !hostState.mockNetVms) {
    (topo.nicNodes || []).forEach((n) => {
      if (!n.nic?.canBridge) return;
      topoSockets.push({
        id: `sock:nic:${n.nic.id}`,
        role: 'nic-out',
        nicId: n.nic.id,
        nicName: n.nic.name,
        x: n.portAnchorX,
        y: n.portAnchorY,
        color: n.mediaColor || '#3898EC',
        connected: true,
        title: '拖拽端点桥接到虚拟交换机'
      });
    });
    const nicByIdMap = new Map((hostState.nics || []).map((n) => [n.id, n]));
    (topo.hostNode?.ports || []).forEach((p) => {
      if (p.role !== 'host-direct') return;
      const nic = nicByIdMap.get(p.interfaceId || p.nicId) || (hostState.nics || []).find((n) => n.name === p.name && n.description === p.subText);
      if (!nic || !nic.canBridge) return;
      topoSockets.push({
        id: `sock:nic:${nic.id}`,
        role: 'nic-out',
        nicId: nic.id,
        nicName: nic.name,
        x: p.anchorX,
        y: p.anchorY,
        color: p.accentColor || '#3898EC',
        connected: false,
        title: '拖拽端点桥接到虚拟交换机'
      });
    });
    (topo.switchNodes || []).forEach((s) => {
      const isHcn = isHcnSwitch(s.sw);
      if (!isHcn && s.sw.mode === 'Bridge') {
        topoSockets.push({
          id: `sock:sw-in:${s.sw.id}`,
          role: 'sw-in',
          switchId: s.sw.id,
          switchName: s.sw.name,
          x: s.portInX,
          y: s.portInY,
          color: s.modeColor || '#3898EC',
          connected: true,
          title: '拖拽端点更换桥接物理网卡'
        });
      }
      topoSockets.push({
        id: `sock:sw-out:${s.sw.id}`,
        role: 'sw-out',
        switchId: s.sw.id,
        switchName: s.sw.name,
        x: s.portOutX,
        y: s.portOutY,
        color: s.modeColor || '#3898EC',
        connected: (s.sw.endpoints || []).length > 0,
        title: '拖拽端点连接到虚拟机网卡或宿主机 OS'
      });
    });
    (topo.rightNodes || []).forEach((r) => {
      (r.ports || []).forEach((p) => {
        topoSockets.push({
          id: `sock:vm-in:${p.id}`,
          role: 'vm-in',
          portId: p.id,
          vmName: r.name,
          portName: p.name,
          switchId: p.switchId || null,
          x: p.anchorX,
          y: p.anchorY,
          color: p.isConnected ? (p.accentColor || r.color) : '#94A3B8',
          connected: Boolean(p.isConnected),
          title: '拖拽端点接入或更换交换机，拉空拆线'
        });
      });
    });
  }
  topo.sockets = topoSockets;

  const socketsSvg = topoSockets
    .map((sk) => {
      const cls = ['host-topo-socket', `is-${sk.role}`, sk.connected ? 'is-connected' : 'is-disconnected'].join(' ');
      return `
        <g class="${cls}" data-topo-socket="${esc(sk.id)}" style="--sock-color:${sk.color};">
          <circle class="host-topo-socket-hit" cx="${sk.x}" cy="${sk.y}" r="11"><title>${esc(sk.title)}</title></circle>
          <circle class="host-topo-socket-ring" cx="${sk.x}" cy="${sk.y}" r="6.5" />
          <circle class="host-topo-socket-core" cx="${sk.x}" cy="${sk.y}" r="3.6" />
        </g>
      `;
    })
    .join('');

  const topoInspectorHtml = renderHostTopoInspectorHtml();
  const isCreateDrawerOpen = hostState.topoInspector?.kind === 'create-switch';
  const topoAddBtnHtml = `<button type="button" class="host-topo-add-btn ${isCreateDrawerOpen ? 'is-active' : ''}" id="hostTopoCreateSwitchBtn" data-topo-keep-open="1" title="新建交换机" aria-label="新建交换机"><span class="fi">&#xE710;</span></button>`;

  const stageHtml = `
    <div class="host-topo-stage ${styleCls} ${chromeCls}" id="hostTopoStage">
      <div class="host-topo-pan-layer" id="hostTopoPanLayer" data-topo-w="${topo.canvasW}" data-topo-h="${topo.canvasH}" data-topo-minx="${topo.bounds.minX}" data-topo-maxx="${topo.bounds.maxX}" data-topo-miny="${topo.bounds.minY}" data-topo-maxy="${topo.bounds.maxY}" style="width:${topo.canvasW}px;height:${topo.canvasH}px;transform:translate3d(${panX}px, ${panY}px, 0) scale(${zoomVal});">
        ${colHeadersHtml}
        <svg class="host-topo-svg" width="${topo.canvasW}" height="${topo.canvasH}">${pathsSvg}</svg>
        ${nicsHtml}
        ${centerHostHtml}
        ${switchesHtml}
        ${rightHtml}
        ${placeholdersHtml}
        <svg class="host-topo-overlay-svg" id="hostTopoOverlaySvg" width="${topo.canvasW}" height="${topo.canvasH}">
          <g class="host-topo-pending-layer" id="hostTopoPendingLayer"></g>
          <g class="host-topo-sockets-layer">${socketsSvg}</g>
          <path class="host-topo-drag-wire" id="hostTopoDragWire" d="" style="display:none" />
          <circle class="host-topo-drag-dot" id="hostTopoDragDot" cx="0" cy="0" r="4.5" style="display:none" />
          <polyline class="host-topo-knife-line" id="hostTopoKnifeLine" points="" style="display:none" />
          <g class="host-topo-particle-layer" id="hostTopoParticleLayer"></g>
        </svg>
      </div>
      ${topoInspectorHtml}
      ${topoAddBtnHtml}
      <div class="host-topo-controls ${topo.isFluent ? 'is-fluent' : ''}" data-topo-keep-open="1">
        <button type="button" class="host-topo-ctrl-btn" id="hostTopoZoomOutBtn" data-topo-keep-open="1" title="缩小" aria-label="缩小"><span class="fi">&#xE738;</span></button>
        <button type="button" class="host-topo-ctrl-btn is-readout" id="hostTopoZoomResetBtn" data-topo-keep-open="1" title="重置缩放并居中" aria-label="重置缩放">${zoomPct}%</button>
        <button type="button" class="host-topo-ctrl-btn" id="hostTopoZoomInBtn" data-topo-keep-open="1" title="放大" aria-label="放大"><span class="fi">&#xE710;</span></button>
        <div class="host-topo-ctrl-sep"></div>
        <button type="button" class="host-topo-ctrl-btn is-fullscreen" id="hostTopoFullscreenBtn" data-topo-keep-open="1" title="${isFullscreen ? '退出全屏' : '全屏'}" aria-label="${isFullscreen ? '退出全屏' : '全屏'}"><span class="fi">${isFullscreen ? '&#xE73F;' : '&#xE740;'}</span></button>
      </div>
    </div>
  `;

  if (cardStyle === 'fluent-legend') {
    return `
      <div class="host-rel-wrap is-legend-right is-topo-legend-layout">
        ${stageHtml}
        ${renderHostNetworkLegendSidebar(topo, focusSets)}
      </div>
    `;
  }
  return stageHtml;
}
function renderResourceTab() {
  const sel = { kind: hostState.overviewResource || 'env' };
  let bodyHtml = '';

  if (sel.kind === 'env') {
    bodyHtml = renderEnvSectionHtml();
  } else if (sel.kind === 'cpu') {
      const liveReport = hostState.liveHostThreadReport;
      const liveThreads = Array.isArray(liveReport?.threads) ? liveReport.threads : null;
      const parsedSys = parseHostSysCpuInfo(HOST_SYS.cpu);
      const hostThreads = liveThreads && liveThreads.length > 0
        ? liveThreads.length
        : Math.max(1, Number(hostState.mockThreads) || HOST_SYS.threads || HOST_SYS.coreHistories.length || 12);
      const mockSocketCount = Math.max(1, Math.min(2, Number(hostState.mockSocketCount) || 1));
      const mockNumaCount = Math.max(mockSocketCount, Math.min(8, Number(hostState.mockNumaCount) || 1));

      const hostColor = getHostColor();
      const guestColor = getHostGuestColor();
      const colorOrder = getHostColorOrderMode();

      let runningVms;
      let lpRows;
      let summaryModelTitle = parsedSys.displayTitle;
      let socketBaseModel = parsedSys.baseModel;

      if (liveThreads && liveThreads.length > 0) {
        const discoveredNames = [];
        liveThreads.forEach((snap) => {
          (snap.consumers || []).forEach((c) => {
            if (!c.isHost && c.name && !discoveredNames.includes(c.name)) {
              discoveredNames.push(c.name);
            }
          });
        });
        discoveredNames.sort((a, b) => a.localeCompare(b));
        const vmColorMap = new Map();
        discoveredNames.forEach((name, slotIdx) => {
          vmColorMap.set(name, { name, slotIdx, running: true, vcpu: 1, pct: 0, color: getHostVmPaletteColor(slotIdx) });
        });
        runningVms = Array.from(vmColorMap.values());
        const rawPkgList = liveThreads
          .map((snap) => snap.packageId ?? snap.socketIndex ?? null)
          .filter((v) => v !== null && v !== undefined && Number.isFinite(Number(v)))
          .map((v) => Number(v));
        const hasPkgIds = rawPkgList.length > 0;
        const pkgToIdx = new Map(
          Array.from(new Set(rawPkgList)).sort((a, b) => a - b).map((pkg, idx) => [pkg, idx])
        );
        const sortedLiveNumas = Array.from(
          new Set(liveThreads.map((snap) => Math.max(0, Number(snap.nodeNumber ?? snap.numaNode ?? 0) || 0)))
        ).sort((a, b) => a - b);
        const numaRankMap = new Map(sortedLiveNumas.map((n, i) => [n, i]));
        const fallbackSockets = parsedSys.socketCount;

        lpRows = liveThreads.map((snap, idx) => {
          const lp = typeof snap.logicalProcessorIndex === 'number' ? snap.logicalProcessorIndex : idx;
          const nodeIdx = Math.max(0, Number(snap.nodeNumber ?? snap.numaNode ?? 0) || 0);
          const rawPkg = snap.packageId ?? snap.socketIndex ?? null;
          const socketIdx = hasPkgIds && rawPkg !== null && pkgToIdx.has(Number(rawPkg))
            ? pkgToIdx.get(Number(rawPkg))
            : Math.min(fallbackSockets - 1, Math.floor(((numaRankMap.get(nodeIdx) || 0) * fallbackSockets) / Math.max(1, sortedLiveNumas.length)));
          const totalPct = Math.min(100, Math.max(0, Math.round(snap.totalUsagePercent || 0)));
          const hostPct = Math.round(snap.hostUsagePercent ?? snap.unattributedUsagePercent ?? 0);
          const hostSlice = (hostPct > 0 || (snap.consumers || []).length === 0)
            ? { vm: '__host__', label: '宿主', pct: Math.max(0, hostPct), color: hostColor }
            : null;
          const vmSlices = [];
          let vmUsed = 0;
          (snap.consumers || []).forEach((c) => {
            if (c.isHost) return;
            const p = Math.max(0, Math.round(c.usagePercent || 0));
            if (p <= 0) return;
            const meta = vmColorMap.get(c.name);
            vmSlices.push({ vm: c.name, label: c.name, slotIdx: meta?.slotIdx ?? 0, pct: p, color: meta?.color || HOST_LED_OTHER_COLOR });
            vmUsed += p;
          });
          const unattrGuest = Math.round(snap.unattributedGuestUsagePercent || 0);
          const tailSlices = [];
          if (unattrGuest > 0) {
            tailSlices.push({ vm: '__guest__', label: '虚拟机', pct: unattrGuest, color: guestColor });
            vmUsed += unattrGuest;
          }
          const slices = arrangeHostConsumers({
            hostItem: hostSlice,
            vmItems: vmSlices,
            tailItems: tailSlices,
            valueKey: 'pct',
            colorOrder
          });
          const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0] || { vm: '__host__', label: '宿主', pct: totalPct, color: hostColor };
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed, hostPct, slices, dominant, coreMeta: getCpuCoreTypeMeta(lp, hostThreads, snap.coreType, null) };
        });
        const actualSockCount = Math.max(1, new Set(lpRows.map((r) => r.socketIdx)).size);
        summaryModelTitle = actualSockCount > 1 && !/×|x\d+$/i.test(parsedSys.displayTitle)
          ? `${socketBaseModel} × ${actualSockCount}`
          : parsedSys.displayTitle;
      } else if (hostState.isLive) {
        const liveSockets = parsedSys.socketCount;
        const liveNumas = Math.max(liveSockets, Number(HOST_SYS.numaNodes) || 1);
        runningVms = [...(hostState.liveVms || []).filter((v) => v.running)]
          .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')))
          .map((v, i) => ({
            name: v.name,
            slotIdx: i,
            running: true,
            vcpu: v.cores || 1,
            pct: Math.round(v.telemetry?.cpuPct || 0),
            color: getHostVmPaletteColor(i)
          }));
        lpRows = Array.from({ length: hostThreads }, (_, lp) => {
          const nodeIdx = Math.min(liveNumas - 1, Math.floor((lp * liveNumas) / Math.max(1, hostThreads)));
          const socketIdx = Math.min(liveSockets - 1, Math.floor((nodeIdx * liveSockets) / liveNumas));
          const hist = HOST_SYS.coreHistories[lp] || [0];
          const totalPct = Math.max(0, Math.min(100, Math.round(hist[hist.length - 1] ?? 0)));
          const slices = [{ vm: '__host__', label: '宿主', pct: totalPct, color: hostColor }];
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed: 0, hostPct: totalPct, slices, dominant: slices[0], coreMeta: getCpuCoreTypeMeta(lp, hostThreads, null, null) };
        });
      } else {
        const mockThreadCount = Math.max(mockNumaCount, hostThreads);
        const hwProfile = getMockCpuHardwareProfile(mockSocketCount, mockNumaCount, mockThreadCount);
        socketBaseModel = hwProfile.model;
        summaryModelTitle = mockSocketCount > 1 ? `${hwProfile.model} × ${mockSocketCount}` : hwProfile.model;
        runningVms = getRunningLedVms(mockThreadCount, mockNumaCount).map((vm, slotIdx) => ({ ...vm, slotIdx }));
        lpRows = Array.from({ length: mockThreadCount }, (_, lp) => {
          const nodeIdx = Math.min(mockNumaCount - 1, Math.floor((lp * mockNumaCount) / mockThreadCount));
          const socketIdx = Math.min(mockSocketCount - 1, Math.floor((nodeIdx * mockSocketCount) / mockNumaCount));
          const hist = HOST_SYS.coreHistories[lp] || HOST_SYS.coreHistories[lp % Math.max(1, HOST_SYS.coreHistories.length)] || [12];
          const eligibleVms = runningVms.filter((v) => !v.allowedLps || v.allowedLps.includes(lp));
          const vmBoost = Math.min(38, Math.max(0, eligibleVms.length - 2) * 4);
          const rawTotal = Math.max(6, Math.min(96, Math.round((hist[hist.length - 1] ?? 12) + ((lp * 5) % 14) + vmBoost)));
          const hostPct = Math.max(2, Math.min(18, Math.round(rawTotal * 0.16)));
          const vmBudget = Math.max(0, rawTotal - hostPct);
          const vmSlices = [];
          let vmUsed = 0;

          if (eligibleVms.length > 0 && vmBudget > 0) {
            const weights = eligibleVms.map((_, idx) => ((lp + idx * 2) % 4) + 1.5);
            const weightSum = weights.reduce((s, w) => s + w, 0) || 1;
            eligibleVms.forEach((vm, idx) => {
              if (vmUsed >= vmBudget) return;
              const remain = vmBudget - vmUsed;
              const rawShare = Math.round((vmBudget * weights[idx]) / weightSum);
              const share = idx === eligibleVms.length - 1
                ? remain
                : Math.min(remain, Math.max(1, rawShare));
              if (share > 0) {
                vmSlices.push({ vm: vm.name, label: vm.name, slotIdx: vm.slotIdx, pct: share, color: vm.color });
                vmUsed += share;
              }
            });
          }

          const finalHostPct = Math.max(2, rawTotal - vmUsed);
          const slices = arrangeHostConsumers({
            hostItem: { vm: '__host__', label: '宿主', pct: finalHostPct, color: hostColor },
            vmItems: vmSlices,
            valueKey: 'pct',
            colorOrder
          });
          const totalPct = Math.min(100, vmUsed + finalHostPct);
          const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0];
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed, hostPct: finalHostPct, slices, dominant, coreMeta: getCpuCoreTypeMeta(lp, mockThreadCount, null, hwProfile) };
        });
      }

    const isMockSharedDemo = !liveReport && !hostState.isLive && runningVms.length >= 2;
    const mockSharedVmNames = isMockSharedDemo
      ? runningVms.map((v) => String(v.name || '').trim()).filter(Boolean)
      : [];
    if (isMockSharedDemo) {
      lpRows = lpRows.map((row) => {
        const guestPct = Math.max(0, Math.min(98, row.vmUsed));
        const hostPct = Math.max(2, row.totalPct - guestPct);
        const guestItems = guestPct > 0 ? [{ vm: '__guest__', label: '虚拟机', pct: guestPct, color: guestColor }] : [];
        const slices = arrangeHostConsumers({
          hostItem: { vm: '__host__', label: '宿主', pct: hostPct, color: hostColor },
          vmItems: guestItems,
          valueKey: 'pct',
          colorOrder
        });
        const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0] || { vm: '__host__', label: '宿主', pct: hostPct, color: hostColor };
        return { ...row, hostPct, vmUsed: guestPct, slices, dominant };
      });
      runningVms = [];
    }

    const hasUnattributedGuest = lpRows.some((r) => r.slices.some((s) => s.vm === '__guest__' && s.pct > 0));
    const attributedNames = new Set(runningVms.map((v) => v.name));
    const sharedVmNames = Array.from(new Set(
      isMockSharedDemo
        ? mockSharedVmNames
        : (hostState.liveVms || [])
            .filter((v) => v.running && v.name && !attributedNames.has(v.name))
            .map((v) => String(v.name).trim())
    )).sort((a, b) => a.localeCompare(b));
    const isRootSched = liveReport?.schedulerType === 'Root' || liveReport?.schedulerType === 3;
    const showGuestGroup = hasUnattributedGuest || (sharedVmNames.length >= 2 && !isRootSched);
    const validVmSet = new Set(['__host__', ...(showGuestGroup ? ['__guest__'] : []), ...runningVms.map((v) => v.name)]);
    const selectedVmSet = new Set((hostState.selectedLedVms || []).filter((k) => validVmSet.has(k)));
    const hoveredVmKey = hostState.hoveredLedVm && validVmSet.has(hostState.hoveredLedVm) ? hostState.hoveredLedVm : null;
    const focusVmSet = buildActiveFocusSet(hostState.selectedLedVms, hoveredVmKey, validVmSet);
    const isRightLegend = hostState.legendPlacement !== 'bottom';
    const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;
    if (hostState.selectedLedLp !== null && !lpRows.some((r) => r.lp === hostState.selectedLedLp)) {
      hostState.selectedLedLp = null;
    }

    const hostChipHtml = `
      <button type="button" class="host-led-chip ${selectedVmSet.has('__host__') ? 'is-selected' : ''} ${hoveredVmKey === '__host__' ? 'is-hovered' : ''}" data-host-led-vm="__host__" style="--led-color:${hostColor};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">宿主</span>
      </button>
    `;
    const guestLimitationTip = '仅根调度器支持查看每台虚拟机占用线程的情况。';
    const guestInfoIconHtml = `<span class="fi host-led-group-info" data-guest-limit-info="1" data-guest-limit-tip="${esc(guestLimitationTip)}" aria-label="${esc(guestLimitationTip)}">&#xE946;</span>`;
    const guestInnerHtml = sharedVmNames.length > 0
      ? `<div class="host-led-pack-well">${sharedVmNames.map((name) => `<span class="host-led-pack-well-item">${esc(name)}</span>`).join('')}</div>`
      : '';
    const guestChipHtml = showGuestGroup ? `
      <button type="button" class="host-led-chip ${sharedVmNames.length > 0 ? 'is-grouped is-pack-recessed-well' : ''} ${selectedVmSet.has('__guest__') ? 'is-selected' : ''} ${hoveredVmKey === '__guest__' ? 'is-hovered' : ''}" data-host-led-vm="__guest__" style="--led-color:${guestColor};">
        <div class="host-led-chip-head">
          <span class="host-led-chip-head-left">
            <span class="host-led-swatch"></span>
            <span class="host-led-chip-name">虚拟机</span>
          </span>
          ${guestInfoIconHtml}
        </div>
        ${guestInnerHtml}
      </button>
    ` : '';

    const aggregateCpuRows = (rows) => {
      const consumerTotals = new Map();
      rows.forEach((r) => {
        r.slices.forEach((s) => {
          if (s.pct <= 0) return;
          const prev = consumerTotals.get(s.vm);
          if (!prev) {
            consumerTotals.set(s.vm, { key: s.vm, name: s.label, slotIdx: s.slotIdx ?? 0, color: s.color, sum: s.pct });
          } else {
            prev.sum += s.pct;
          }
        });
      });
      const denom = Math.max(1, rows.length);
      const allList = Array.from(consumerTotals.values())
        .map((c) => ({
          key: c.key,
          name: c.name,
          slotIdx: c.slotIdx,
          kind: c.key === '__host__' ? 'host' : c.key === '__guest__' ? 'guest' : 'vm',
          color: c.color,
          pct: Math.round(c.sum / denom)
        }))
        .filter((c) => c.pct > 0);
      const hostEntry = allList.find((c) => c.kind === 'host') || null;
      const vmEntries = allList.filter((c) => c.kind === 'vm');
      const tailEntries = allList.filter((c) => c.kind === 'guest');
      const consumers = arrangeHostConsumers({
        hostItem: hostEntry,
        vmItems: vmEntries,
        tailItems: tailEntries,
        valueKey: 'pct',
        colorOrder
      });
      let totalPct = Math.min(100, consumers.reduce((acc, c) => acc + c.pct, 0));
      if (totalPct === 0 && rows.length > 0) {
        totalPct = Math.min(100, Math.round(rows.reduce((acc, r) => acc + r.totalPct, 0) / denom));
      }
      return { consumers, totalPct };
    };

    const globalCpuTotals = new Map();
    lpRows.forEach((r) => {
      r.slices.forEach((s) => {
        if (s.vm === '__host__' || s.vm === '__guest__') return;
        globalCpuTotals.set(s.vm, (globalCpuTotals.get(s.vm) || 0) + (s.pct || 0));
      });
    });
    const legendVms = arrangeHostConsumers({
      hostItem: null,
      vmItems: runningVms.map((v) => ({ ...v, totalPct: globalCpuTotals.get(v.name) || v.pct || 0 })),
      valueKey: 'totalPct',
      colorOrder
    });
    const vmChipsHtml = legendVms.map((v) => `
      <button type="button" class="host-led-chip ${selectedVmSet.has(v.name) ? 'is-selected' : ''} ${hoveredVmKey === v.name ? 'is-hovered' : ''}" data-host-led-vm="${esc(v.name)}" title="${esc(v.name)}" style="--led-color:${v.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(v.name)}</span>
      </button>
    `).join('');

    const hasIndividualVms = Boolean(vmChipsHtml && vmChipsHtml.trim());
    const legendHtml = isRightLegend
      ? `
        <div class="host-led-pin-host ${hasIndividualVms ? '' : 'is-no-individual'}">
          ${hostChipHtml}
          ${guestChipHtml}
        </div>
        ${hasIndividualVms ? `<div class="host-led-legend host-led-vm-scroll">${vmChipsHtml}</div>` : ''}
      `
      : `
        <div class="host-led-legend">
          ${hostChipHtml}
          ${guestChipHtml}
          ${vmChipsHtml}
        </div>
      `;

    const nodeGroupsMap = new Map();
    lpRows.forEach((r) => {
      const nIdx = Number.isFinite(r.nodeIdx) ? r.nodeIdx : 0;
      if (!nodeGroupsMap.has(nIdx)) nodeGroupsMap.set(nIdx, []);
      nodeGroupsMap.get(nIdx).push(r);
    });
    const numaNodes = Array.from(nodeGroupsMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([nodeIdx, rows]) => {
        const sIdx = Number.isFinite(rows[0]?.socketIdx) ? rows[0].socketIdx : 0;
        const agg = aggregateCpuRows(rows);
        return {
          nodeIdx,
          socketIdx: sIdx,
          socketLabel: `CPU ${sIdx}`,
          label: `NUMA ${nodeIdx}`,
          rows,
          consumers: agg.consumers,
          totalPct: agg.totalPct
        };
      });

    const socketGroupsMap = new Map();
    numaNodes.forEach((node) => {
      if (!socketGroupsMap.has(node.socketIdx)) socketGroupsMap.set(node.socketIdx, []);
      socketGroupsMap.get(node.socketIdx).push(node);
    });
    const socketsList = Array.from(socketGroupsMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([socketIdx, numas]) => {
        const rows = numas.flatMap((n) => n.rows);
        const agg = aggregateCpuRows(rows);
        return {
          socketIdx,
          label: `CPU ${socketIdx}`,
          model: socketBaseModel,
          numas,
          rows,
          consumers: agg.consumers,
          totalPct: agg.totalPct
        };
      });

    const coreFocused = hostState.selectedLedLp !== null;

    const getFocusedReadingMeta = (aggConsumers, fallbackPct, rows) => {
      if (!focusVmSet) {
        return { hasFocus: true, readingText: `${fallbackPct}%` };
      }
      const denom = Math.max(1, rows.length);
      const rawSum = rows.reduce(
        (acc, r) => acc + r.slices.reduce((sAcc, s) => (focusVmSet.has(s.vm) && s.pct > 0 ? sAcc + s.pct : sAcc), 0),
        0
      );
      const focusedPct = Math.min(100, Math.round(rawSum / denom));
      const matchedConsumers = aggConsumers.filter((c) => focusVmSet.has(c.key));
      const hasFocus = rawSum > 0 || matchedConsumers.length > 0;
      return { hasFocus, readingText: `${focusedPct}%` };
    };

    const renderThreadTile = (row) => {
      const isCoreSelected = hostState.selectedLedLp === row.lp;
      const matchedSlices = focusVmSet ? row.slices.filter((s) => focusVmSet.has(s.vm) && s.pct > 0) : [];
      const hasHovered = !focusVmSet || matchedSlices.length > 0;
      const isTileHighlighted = coreFocused ? isCoreSelected : (Boolean(focusVmSet) && hasHovered);
      const isTileDimmed = coreFocused ? !isCoreSelected : (Boolean(focusVmSet) && !hasHovered);
      const focusSlice = focusVmSet ? (matchedSlices[0] || null) : row.dominant;
      const focusColor = focusSlice?.color || row.dominant.color;
      const displayPct = focusVmSet
        ? Math.min(100, matchedSlices.reduce((sum, s) => sum + s.pct, 0))
        : row.totalPct;
      const tipSub = row.coreMeta.label || (socketsList.length > 1 || numaNodes.length > 1 ? `CPU ${row.socketIdx} / NUMA ${row.nodeIdx}` : '');
      const fullTipJson = JSON.stringify({
        lp: row.lp,
        totalPct: row.totalPct,
        coreTypeLabel: tipSub,
        slices: row.slices.filter((s) => s.pct > 0).map((s) => ({ key: s.vm, label: s.label, pct: s.pct, color: s.color }))
      });

      const tileCls = [
        'host-cpu-bar-tile',
        isTileDimmed ? 'is-dimmed' : '',
        isTileHighlighted ? 'is-highlighted' : '',
        isCoreSelected ? 'is-core-selected' : ''
      ].filter(Boolean).join(' ');
      const barHtml = renderHostSegmentedBarHtml({
        slices: row.slices,
        focusKeys: focusVmSet,
        attrName: 'data-host-led-vm',
        getKey: (s) => s.vm,
        getVal: (s) => s.pct
      });
      return `
        <div class="${tileCls}" style="--led-color:${focusColor};" data-led-lp="${row.lp}" data-led-tip="${esc(fullTipJson)}">
          <div class="host-led-tile-head">
            <span class="host-led-lp-wrap">
              <span class="host-led-lp">线程 ${row.lp}</span>
              ${row.coreMeta.badgeHtml}
            </span>
            <span class="host-led-pct">${displayPct}%</span>
          </div>
          ${barHtml}
        </div>
      `;
    };

    const renderThreadGridHtml = (rows, inNuma = false) => {
      const len = rows.length;
      const colCls = 'is-cols-4';
      const denseCls = len > 16 || inNuma ? 'is-cpu-dense' : '';
      const numaCls = inNuma ? 'is-in-numa' : '';
      return `<div class="host-cpu-subgrid ${colCls} ${denseCls} ${numaCls}">${rows.map(renderThreadTile).join('')}</div>`;
    };

    const isMultiSocket = socketsList.length > 1;
    const stageInnerHtml = socketsList
      .map((sock) => {
        const sockMeta = getFocusedReadingMeta(sock.consumers, sock.totalPct, sock.rows);
        const hasMultipleNumasInSocket = sock.numas.length > 1;
        const inlineNumaHtml = isMultiSocket && !hasMultipleNumasInSocket
          ? `<span class="host-cpu-head-numa">${esc(sock.numas[0].label)}</span>`
          : '';
        const headTitleHtml = isMultiSocket
          ? `<span class="host-gpu-head-idx">${esc(sock.label)}</span><span class="host-gpu-head-model" title="${esc(sock.model)}">${esc(sock.model)}</span>`
          : `<span class="host-gpu-head-idx host-cpu-single-model" title="${esc(sock.model)}">${esc(sock.model)}</span>`;
        const bodyHtmlInner = hasMultipleNumasInSocket
          ? `<div class="host-cpu-numa-list">${sock.numas
              .map((node) => {
                const nMeta = getFocusedReadingMeta(node.consumers, node.totalPct, node.rows);
                return `
                  <div class="host-cpu-numa-sub ${nMeta.hasFocus ? '' : 'is-dimmed'}" data-cpu-node="${node.nodeIdx}" data-cpu-socket="${sock.socketIdx}">
                    <div class="host-cpu-numa-subhead">
                      <span class="host-cpu-numa-title">${esc(node.label)}</span>
                      <span class="host-cpu-numa-pct">${esc(nMeta.readingText)}</span>
                    </div>
                    ${renderThreadGridHtml(node.rows, true)}
                  </div>
                `;
              })
              .join('')}</div>`
          : renderThreadGridHtml(sock.rows, false);

        return `
          <div class="host-cpu-section ${sockMeta.hasFocus ? '' : 'is-dimmed'}" data-cpu-socket="${sock.socketIdx}">
            <div class="host-cpu-head">
              <div class="host-gpu-head-left">
                <div class="host-gpu-head-icon"><span class="fi" style="transform:rotate(90deg);display:inline-block;">&#xF58E;</span></div>
                <div class="host-gpu-head-title-row">
                  ${headTitleHtml}
                  ${inlineNumaHtml}
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(sockMeta.readingText)}</span>
              </div>
            </div>
            ${bodyHtmlInner}
          </div>
        `;
      })
      .join('');

    const stageHtml = `<div class="host-share-stage is-cpu-stage">${stageInnerHtml}</div>`;

      bodyHtml = `
        <div class="host-rel-wrap ${isRightLegend ? 'is-legend-right' : ''} ${hlCls}">
          ${stageHtml}
          <div class="host-rel-summary-box">
            ${legendHtml}
          </div>
        </div>
      `;
  } else if (sel.kind === 'mem') {
    const mem = buildHostMemoryBreakdown();
    const validMemKeys = new Set(mem.orderedItems.map((it) => it.key));
    const hoveredMem = hostState.hoveredMemKey && validMemKeys.has(hostState.hoveredMemKey) ? hostState.hoveredMemKey : null;
    const focusMemSet = buildActiveFocusSet(hostState.selectedMemKeys, hoveredMem, validMemKeys);
    const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;

    bodyHtml = renderHostMemoryOverview(mem, focusMemSet, hoveredMem, hlCls);
  } else if (sel.kind === 'gpu' || sel.kind === 'npu') {
    const gpuData = buildHostGpuBreakdown(sel.kind);
    const validGpuKeys = new Set(gpuData.orderedItems.map((it) => it.key));
    const hoveredGpu = hostState.hoveredGpuKey && validGpuKeys.has(hostState.hoveredGpuKey) ? hostState.hoveredGpuKey : null;
    const focusGpuSet = buildActiveFocusSet(hostState.selectedGpuKeys, hoveredGpu, validGpuKeys);
    bodyHtml = renderHostGpuOverview(gpuData, focusGpuSet, hoveredGpu);
  } else if (sel.kind === 'storage') {
    const storageData = buildHostStorageBreakdown();
    const validStorageKeys = new Set(storageData.orderedItems.map((it) => it.key));
    const hoveredStorage = hostState.hoveredStorageKey && validStorageKeys.has(hostState.hoveredStorageKey) ? hostState.hoveredStorageKey : null;
    const focusStorageSet = buildActiveFocusSet(hostState.selectedStorageKeys, hoveredStorage, validStorageKeys);
    bodyHtml = renderHostStorageOverview(storageData, focusStorageSet, hoveredStorage);
  } else if (sel.kind === 'net') {
    bodyHtml = renderHostNetworkOverview();
  }

  const overviewNav = [
    { key: 'env', label: '环境', glyph: '&#xE9D5;' },
    { key: 'cpu', label: 'CPU', glyph: '&#xF58E;', rotate: 90 },
    { key: 'mem', label: '内存', glyph: '&#xEEA0;' },
    { key: 'gpu', label: 'GPU', glyph: '&#xF211;' },
    { key: 'npu', label: 'NPU', customIcon: 'npu' },
    { key: 'storage', label: '存储', glyph: '&#xEDA2;' },
    { key: 'net', label: '网络', glyph: '&#xE839;' }
  ];
  const activeOverviewKey = overviewNav.some((item) => item.key === sel.kind) ? sel.kind : 'env';
  const isTopo = activeOverviewKey === 'net';
  const overviewNavHtml = overviewNav
    .map((item) => {
      const iconHtml = item.customIcon === 'npu'
        ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;">${renderNpuIconSvg(16)}</span>`
        : item.rotate
          ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;"><span class="fi" style="transform:rotate(${item.rotate}deg);display:inline-block;">${item.glyph}</span></span>`
          : `<span class="fi subnav-icon" style="flex-shrink:0;">${item.glyph}</span>`;
      return `<button type="button" class="subnav-btn ${activeOverviewKey === item.key ? 'selected' : ''}" aria-pressed="${activeOverviewKey === item.key}" data-overview-resource="${item.key}">${iconHtml}<span>${item.label}</span></button>`;
    })
    .join('');
  return `
    <div class="vm-settings-area${isTopo ? ' is-host-topo-mode' : ''}">
      <div class="settings-subnav">${overviewNavHtml}</div>
      <div class="vm-settings-right">
        <div class="settings-host-scroll">${bodyHtml}</div>
      </div>
    </div>`;
}

// ============================================================================
// Tab 2: 宿主网络（虚拟交换机主从管理 + 网络策略）
// ============================================================================
const SWITCH_SCENARIO_CANDIDATES = ['standard', 'minimal', 'dense', 'empty'];

function isDefaultVirtualSwitch(sw) {
  if (!sw) return false;
  const id = String(sw.id || '').replace(/[{}]/g, '').toLowerCase();
  return id === 'sw-default' || id === 'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444' || String(sw.name || '').toLowerCase() === 'default switch';
}

function getSwitchProvider(sw) {
  if (!sw) return 'WMI';
  if (sw.provider === 'HCN' || sw.provider === 'WMI') return sw.provider;
  if (sw.natEngine === 'HcnManaged' || isDefaultVirtualSwitch(sw)) return 'HCN';
  return 'WMI';
}

function isHcnSwitch(sw) {
  return getSwitchProvider(sw) === 'HCN';
}

function getSwitchHcnTypeLabel(sw) {
  if (!sw) return '';
  if (sw.hcnType) return String(sw.hcnType);
  if (isDefaultVirtualSwitch(sw)) return 'ICS';
  if (sw.mode === 'Bridge') return 'Transparent';
  if (sw.mode === 'NAT') return 'NAT';
  if (sw.switchKind === 'Private') return 'Private';
  return 'Internal';
}

function getSwitchEngineBadge(sw) {
  if (!sw) return '';
  if (isHcnSwitch(sw)) return getSwitchHcnTypeLabel(sw);
  if (sw.natEngine === 'WinNat') return 'WinNAT';
  if (sw.natEngine === 'IcsShared') return 'ICS';
  return '';
}

function getSwitchReadOnlyReason(sw) {
  if (!sw) return '';
  if (isHcnSwitch(sw)) return '该交换机由 Windows HCN 网络服务管理，仅支持查看配置与已接入虚拟机，不支持在此编辑或删除。';
  return '';
}

function getOccupiedUpstreamSet(excludeSwitchId = null) {
  const occupied = new Set();
  (hostState.switches || []).forEach((s) => {
    if (!s || (excludeSwitchId && s.id === excludeSwitchId)) return;
    if (s.mode === 'Bridge' || (s.mode === 'NAT' && s.natEngine === 'IcsShared')) {
      const up = String(s.upstream || '').trim();
      if (up) occupied.add(up);
    }
  });
  return occupied;
}

function getAvailableUpstreamNics(mode, excludeSwitchId = null) {
  if (mode !== 'Bridge' && mode !== 'NAT') return [];
  const occupied = getOccupiedUpstreamSet(excludeSwitchId);
  const filtered = (hostState.nics || []).filter((nic) => {
    if (!nic || nic.media === 'tunnel') return false;
    if (mode === 'Bridge' && !nic.canBridge) return false;
    const desc = String(nic.description || '').trim();
    const name = String(nic.name || '').trim();
    return !occupied.has(desc) && !occupied.has(name);
  });
  if (!hostState.isLive) return filtered;
  return [...filtered].sort((a, b) =>
    (b.isPrimaryExit ? 1 : 0) - (a.isPrimaryExit ? 1 : 0) ||
    (b.linkUp ? 1 : 0) - (a.linkUp ? 1 : 0)
  );
}

function getSwitchDraftFor(sw) {
  if (!sw) return null;
  if (!hostState.switchEditDrafts[sw.id]) {
    hostState.switchEditDrafts[sw.id] = {
      name: String(sw.name || ''),
      mode: sw.mode || 'Isolated',
      upstream: sw.mode === 'Bridge' || sw.mode === 'NAT' ? String(sw.upstream || '') : '',
      allowManagementOs: Boolean(sw.allowManagementOs)
    };
  }
  return hostState.switchEditDrafts[sw.id];
}

function isSwitchDraftDirty(sw) {
  if (!sw) return false;
  const draft = hostState.switchEditDrafts[sw.id];
  if (!draft) return false;
  if (String(draft.name ?? sw.name ?? '').trim() !== String(sw.name || '')) return true;
  if (draft.mode !== (sw.mode || 'Isolated')) return true;
  const keepWinNat = sw.natEngine === 'WinNat' && draft.mode === 'NAT';
  if (!keepWinNat && (draft.mode === 'Bridge' || draft.mode === 'NAT') && String(draft.upstream || '') !== String(sw.upstream || '')) return true;
  return false;
}

function validateSwitchConfig(draft, { isCreate = false, targetId = null, targetSwitch = null } = {}) {
  const mode = draft.mode || 'Isolated';
  const keepWinNat = Boolean(targetSwitch && targetSwitch.natEngine === 'WinNat' && mode === 'NAT');
  if (isCreate || targetSwitch) {
    const trimmed = String(draft.name ?? targetSwitch?.name ?? '').trim();
    if (!trimmed) return { valid: false, error: '请输入交换机名称。' };
    if (
      (hostState.switches || []).some(
        (s) => s.id !== targetId && String(s.name || '').trim().toLowerCase() === trimmed.toLowerCase()
      )
    ) {
      return { valid: false, error: `已存在同名交换机“${trimmed}”。` };
    }
  }
  if (mode === 'NAT' && !keepWinNat) {
    const existingIcs = (hostState.switches || []).find(
      (s) => s.id !== targetId && !isHcnSwitch(s) && s.mode === 'NAT' && s.natEngine !== 'WinNat'
    );
    if (existingIcs) {
      return { valid: false, error: `同一时间仅允许存在一个自定义 ICS NAT 交换机（当前已被“${existingIcs.name}”占用）。` };
    }
  }
  if (!keepWinNat && (mode === 'Bridge' || mode === 'NAT')) {
    const avail = getAvailableUpstreamNics(mode, targetId);
    if (avail.length === 0) {
      return {
        valid: false,
        error: mode === 'Bridge' ? '当前没有空闲的可桥接物理网卡，可切换为仅内网或先释放已有桥接交换机。' : '当前没有可用的上游物理网卡。'
      };
    }
    const up = String(draft.upstream || '').trim();
    const matched = avail.some((n) => n.description === up || n.name === up);
    if (!up || !matched) {
      return { valid: false, error: '请先选择一个未被占用的上游物理网卡。' };
    }
  }
  return { valid: true, error: '' };
}

function generateDefaultSwitchName() {
  const baseName = 'NewSwitch';
  const existing = new Set((hostState.switches || []).map((s) => String(s.name || '').trim().toLowerCase()));
  if (!existing.has(baseName.toLowerCase())) return baseName;
  for (let i = 2; ; i++) {
    const candidate = `${baseName} (${i})`;
    if (!existing.has(candidate.toLowerCase())) return candidate;
  }
}

function resetSwitchCreateDraft(preferredMode = 'Bridge') {
  const availBridge = getAvailableUpstreamNics('Bridge', null);
  const availNat = getAvailableUpstreamNics('NAT', null);
  let mode = preferredMode;
  if (mode === 'Bridge' && availBridge.length === 0) mode = 'Isolated';
  const list = mode === 'Bridge' ? availBridge : mode === 'NAT' ? availNat : [];
  hostState.switchCreateDraft = {
    name: generateDefaultSwitchName(),
    mode,
    upstream: list[0]?.description || '',
    allowManagementOs: mode === 'Bridge'
  };
}

function applySwitchScenarioPreset(scenario) {
  if (!SWITCH_SCENARIO_CANDIDATES.includes(scenario)) return;
  hostState.switchScenario = scenario;
  hostState.switchViewMode = 'detail';
  hostState.switchDeleteConfirmId = null;
  hostState.switchEditDrafts = {};
  hostState.switchSearch = '';
  hostState.mockVmAdapters = null;
  hostState.topoInspector = null;

  const base = structuredClone(INITIAL_SWITCHES);
  if (scenario === 'minimal') {
    hostState.switches = base.filter((s) => s.id === 'sw-default');
  } else if (scenario === 'empty') {
    hostState.switches = [];
  } else if (scenario === 'dense') {
    const extra = [
      {
        id: 'sw-hcn-docker-nat',
        name: 'nat',
        provider: 'HCN',
        hcnType: 'NAT',
        hcnFeatures: 'WinNAT 容器网络',
        switchKind: 'Internal',
        mode: 'NAT',
        natEngine: 'HcnManaged',
        subnetPrefix: '172.28.0.0/20',
        allowManagementOs: true,
        upstream: '宿主 HCN NAT 路由出口',
        hostIpv4: '172.28.0.1',
        sendRate: '1.8 Mbps',
        recvRate: '4.6 Mbps',
        sendPts: [10, 14, 12, 18, 15, 16, 14],
        recvPts: [18, 24, 20, 28, 24, 26, 22],
        endpoints: ['docker-desktop'],
        expanded: false
      },
      {
        id: 'sw-vlan-dmz',
        name: 'DMZ Isolated Net',
        provider: 'WMI',
        switchKind: 'Private',
        mode: 'Isolated',
        natEngine: 'None',
        subnetPrefix: '10.40.0.0/24',
        allowManagementOs: false,
        upstream: '仅虚拟机之间二层互通',
        hostIpv4: '',
        sendRate: '1.2 Mbps',
        recvRate: '1.5 Mbps',
        sendPts: [8, 12, 10, 14, 11, 13, 12],
        recvPts: [10, 14, 12, 16, 13, 15, 14],
        endpoints: ['edge-gateway', 'waf-proxy'],
        expanded: false
      },
      {
        id: 'sw-k8s-pod',
        name: 'K8s Cluster Internal',
        provider: 'WMI',
        switchKind: 'Internal',
        mode: 'Isolated',
        natEngine: 'None',
        subnetPrefix: '10.96.0.0/16',
        allowManagementOs: true,
        upstream: '宿主与虚拟机二层互通',
        hostIpv4: '10.96.0.1',
        sendRate: '6.4 Mbps',
        recvRate: '5.8 Mbps',
        sendPts: [22, 26, 24, 30, 28, 25, 27],
        recvPts: [20, 24, 22, 28, 26, 23, 25],
        endpoints: ['k8s-ctrl-01', 'k8s-work-01', 'k8s-work-02'],
        expanded: false
      },
      {
        id: 'sw-storage-iscsi',
        name: 'Storage iSCSI Fabric',
        provider: 'WMI',
        switchKind: 'Private',
        mode: 'Isolated',
        natEngine: 'None',
        subnetPrefix: '10.80.10.0/24',
        allowManagementOs: false,
        upstream: '仅虚拟机之间二层互通',
        hostIpv4: '',
        sendRate: '42.0 Mbps',
        recvRate: '38.4 Mbps',
        sendPts: [40, 48, 44, 52, 46, 50, 48],
        recvPts: [36, 44, 40, 48, 42, 46, 44],
        endpoints: ['truenas-core', 'sql-node-01'],
        expanded: false
      },
      {
        id: 'sw-ci-sandbox',
        name: 'CI Build Sandbox',
        provider: 'WMI',
        switchKind: 'Internal',
        mode: 'Isolated',
        natEngine: 'None',
        subnetPrefix: '10.60.0.0/24',
        allowManagementOs: true,
        upstream: '宿主与虚拟机二层互通',
        hostIpv4: '10.60.0.1',
        sendRate: '820 Kbps',
        recvRate: '2.4 Mbps',
        sendPts: [5, 7, 6, 9, 8, 7, 6],
        recvPts: [12, 16, 14, 18, 15, 17, 15],
        endpoints: ['ubuntu-build-runner-01'],
        expanded: false
      },
      {
        id: 'sw-mirror-lab',
        name: 'Packet Mirror Lab',
        provider: 'WMI',
        switchKind: 'Private',
        mode: 'Isolated',
        natEngine: 'None',
        subnetPrefix: null,
        allowManagementOs: false,
        upstream: '仅虚拟机之间二层互通',
        hostIpv4: '',
        sendRate: '0 Kbps',
        recvRate: '0 Kbps',
        sendPts: [0, 0, 0, 0, 0, 0, 0],
        recvPts: [0, 0, 0, 0, 0, 0, 0],
        endpoints: [],
        expanded: false
      }
    ];
    hostState.switches = [...base, ...extra];
  } else {
    hostState.switches = base;
  }

  hostState.selectedSwitchId = hostState.switches[0]?.id || null;
  if (hostState.switches[0]) hostState.switches[0].expanded = true;
}

function getSwitchModeToneClass(sw) {
  if (!sw) return 'is-iso';
  if (sw.mode === 'Bridge') return 'is-bridge';
  if (sw.mode === 'NAT') return 'is-nat';
  return 'is-iso';
}

function getSwitchSubtitleLine(sw) {
  if (!sw) return '';
  if (sw.mode === 'Bridge') return sw.upstream || '外部物理网卡';
  if (sw.mode === 'NAT') return sw.subnetPrefix || sw.upstream || 'NAT 网络';
  return sw.allowManagementOs ? '宿主与虚拟机互通' : '仅虚拟机之间隔离互通';
}

const MOCK_SWITCH_ENDPOINT_DETAILS = {
  'sw-ext': [
    { vm: 'ubuntu-dev', nic: '网络适配器', running: false, ip: '--', mac: '00:15:5D:01:2A:01', vlan: '' },
    { vm: 'win11-arm64', nic: '网络适配器', running: true, ip: '192.168.1.115', mac: '00:15:5D:01:2A:11', vlan: '' }
  ],
  'sw-ext-vm': [
    { vm: 'win11-arm64', nic: '万兆网口', running: true, ip: '10.10.2.21', mac: '00:15:5D:01:2A:12', vlan: '' }
  ],
  'sw-default': [
    { vm: 'ubuntu-dev', nic: '旧版网口', running: false, ip: '--', mac: '00:15:5D:01:2A:02', vlan: '' },
    { vm: 'win11-arm64', nic: '默认网口', running: true, ip: '172.30.240.12', mac: '00:15:5D:01:2A:13', vlan: '' }
  ],
  'sw-winnat': [
    { vm: 'test', nic: 'WinNat 网口', running: true, ip: '192.168.50.11', mac: '00:15:5D:01:2A:21', vlan: '' }
  ],
  'sw-ics': [
    { vm: 'test', nic: 'NAT 共享口', running: true, ip: '192.168.137.11', mac: '00:15:5D:01:2A:22', vlan: '' }
  ],
  'sw-internal': [
    { vm: 'test', nic: '宿主内网口', running: true, ip: '10.20.0.11', mac: '00:15:5D:01:2A:23', vlan: '' }
  ],
  'sw-iso': [
    { vm: 'win11-arm64', nic: '隔离专网', running: true, ip: '10.10.0.12', mac: '00:15:5D:01:2A:14', vlan: 'VLAN 10' },
    { vm: 'test', nic: '隔离专网', running: true, ip: '10.10.0.11', mac: '00:15:5D:01:2A:24', vlan: 'VLAN 10' }
  ]
};

function getNicMediaGlyph(media) {
  if (media === 'wifi') return '&#xE701;';
  if (media === 'cellular') return '&#xEC3B;';
  if (media === 'tunnel') return '&#xE704;';
  return '&#xE839;';
}

function getSwitchEndpointDetails(sw) {
  if (!sw) return [];
  if (Array.isArray(sw.endpointDetails) && sw.endpointDetails.length > 0) return sw.endpointDetails;
  if (!hostState.isLive && MOCK_SWITCH_ENDPOINT_DETAILS[sw.id]) {
    return MOCK_SWITCH_ENDPOINT_DETAILS[sw.id];
  }
  const eps = Array.isArray(sw.endpoints) ? sw.endpoints : [];
  return eps.map((name, idx) => ({
    vm: String(name),
    nic: '网络适配器',
    running: true,
    ip: sw.subnetPrefix ? sw.subnetPrefix.replace(/0\/\d+$/, String(11 + idx)) : '--',
    mac: `00:15:5D:01:30:${(0x10 + idx).toString(16).toUpperCase().padStart(2, '0')}`,
    vlan: ''
  }));
}

function renderUpstreamComboHtml({ comboKey, selectedDesc, availNics, actionAttr, disabled = false }) {
  const list = Array.isArray(availNics) ? availNics : [];
  const selected = list.find((n) => n.description === selectedDesc || n.name === selectedDesc) || list[0] || null;
  const isOpen = !disabled && hostState.switchComboOpen === comboKey;
  const isEmpty = list.length === 0;
  const triggerMainText = selected ? selected.name : '暂无空闲可用网卡';
  const triggerSubText = selected ? selected.description : '';

  const itemsHtml = list
    .map((n) => {
      const isSel = selected && n.description === selected.description;
      return `
        <button type="button" class="winui-combo-item host-sw-combo-item ${isSel ? 'is-selected' : ''}" ${actionAttr}="${esc(n.description)}" role="option" aria-selected="${isSel}">
          <span class="fi host-sw-combo-item-icon">${getNicMediaGlyph(n.media)}</span>
          <span class="host-sw-combo-item-body">
            <span class="host-sw-combo-item-top">
              <span class="host-sw-combo-item-name">${esc(n.name)}</span>
            </span>
            <span class="host-sw-combo-item-desc">${esc(n.description)}</span>
          </span>
        </button>
      `;
    })
    .join('');

  return `
    <div class="winui-combo host-sw-combo ${isOpen ? 'is-open' : ''}" data-sw-combo="${esc(comboKey)}">
      <button type="button" class="winui-combo-trigger host-sw-combo-trigger" data-sw-combo-trigger="${esc(comboKey)}" aria-haspopup="listbox" aria-expanded="${isOpen}" ${disabled || isEmpty ? 'disabled' : ''} title="${esc(selected ? `${selected.name} (${selected.description})` : '暂无空闲可用网卡')}">
        <span class="host-sw-combo-val">
          ${selected ? `<span class="fi host-sw-combo-val-icon">${getNicMediaGlyph(selected.media)}</span>` : ''}
          <span class="host-sw-combo-val-name">${esc(triggerMainText)}</span>
          ${triggerSubText ? `<span class="host-sw-combo-val-desc">${esc(triggerSubText)}</span>` : ''}
        </span>
        <span class="fi winui-combo-chevron">&#xE70D;</span>
      </button>
      <div class="winui-combo-flyout host-sw-combo-flyout" role="listbox" ${isOpen ? '' : 'hidden'}>
        ${itemsHtml}
      </div>
    </div>
  `;
}

// ============================================================================
// 环境要求自检（嵌入总览左侧第一项）
// ============================================================================
const HOST_ENV_HYPERV_STATES = [
  {
    key: 'ready',
    group: '运行与就绪',
    label: '正常就绪',
    kvLabel: '已启用',
    status: 'ok',
    hvActive: true,
    infoText: 'Hypervisor 监控程序、VMMS 服务与 WMI 管理接口均运行正常。',
    action: { label: '禁用', cls: '', disabled: false, op: 'disable' }
  },
  {
    key: 'pending-enable',
    group: '待重启过渡',
    label: '待重启启用',
    kvLabel: '待重启启用',
    status: 'warn',
    hvActive: false,
    infoText: 'Hyper-V 组件或引导启动项已启用，当前监控程序尚未接管，重启宿主后生效。',
    action: { label: '待重启', cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'pending-disable',
    group: '待重启过渡',
    label: '待重启停用',
    kvLabel: '待重启停用',
    status: 'warn',
    hvActive: true,
    infoText: '已配置停用 Hypervisor 引导启动项，当前会话仍在运行，重启宿主后彻底关闭。',
    action: { label: '待重启', cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'not-installed',
    group: '未启用或未安装',
    label: '组件未安装',
    kvLabel: '未启用',
    status: 'fail',
    hvActive: false,
    infoText: 'Hyper-V 组件尚未安装或启用，启用后需重启宿主完成配置。',
    action: { label: '启用', cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'bcd-off',
    group: '未启用或未安装',
    label: 'BCD 启动项已关闭',
    kvLabel: '未启用',
    status: 'fail',
    hvActive: false,
    infoText: 'Hypervisor 引导启动项已关闭，开启后需重启宿主生效。',
    action: { label: '启用', cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'vmms-stopped',
    group: '仅服务 / WMI 异常',
    label: 'VMMS 服务已停止',
    kvLabel: '服务未运行',
    status: 'fail',
    hvActive: true,
    infoText: 'VMMS 服务未运行，可直接尝试启动服务恢复。',
    action: { label: '启动服务', cls: 'accent', disabled: false, op: 'start-vmms' }
  },
  {
    key: 'vmms-disabled',
    group: '仅服务 / WMI 异常',
    label: 'VMMS 服务被禁用',
    kvLabel: '服务已禁用',
    status: 'fail',
    hvActive: true,
    infoText: 'VMMS 服务启动类型已被设为禁用，请恢复后启动。',
    action: null
  },
  {
    key: 'vmms-exe-missing',
    group: '仅服务 / WMI 异常',
    label: 'vmms 程序缺失',
    kvLabel: '组件文件缺失',
    status: 'fail',
    hvActive: true,
    infoText: '未找到 vmms 服务程序文件，请修复系统组件。',
    action: null
  },
  {
    key: 'wmi-error',
    group: '仅服务 / WMI 异常',
    label: 'WMI 接口异常',
    kvLabel: 'WMI 接口异常',
    status: 'fail',
    hvActive: true,
    infoText: 'VMMS 服务已运行，但 Hyper-V WMI 管理接口不可用。',
    action: null
  },
  {
    key: 'unsupported',
    group: '不支持与未知',
    label: '系统不支持',
    kvLabel: '系统不支持',
    status: 'fail',
    hvActive: false,
    infoText: '当前系统缺少可用的 Hyper-V 安装组件。',
    action: null
  },
  {
    key: 'unknown',
    group: '不支持与未知',
    label: '状态未知',
    kvLabel: '状态未知',
    status: 'unknown',
    hvActive: false,
    infoText: '无法确认当前状态（权限不足、查询超时或系统不支持探测）。',
    action: null
  }
];

function getHyperVServiceStateMeta(key) {
  return HOST_ENV_HYPERV_STATES.find((item) => item.key === key) || HOST_ENV_HYPERV_STATES[0];
}

function renderEnvSectionHtml() {
  const statusRowHtml = (status, label, { infoText = '', actionHtml = '' } = {}) => {
    const norm = status === true ? 'ok' : status === false ? 'fail' : status == null ? 'unknown' : status;
    const iconCls = norm === 'ok' ? 'is-ok' : norm === 'warn' ? 'is-warn' : norm === 'fail' ? 'is-fail' : 'is-muted';
    const iconHtml =
      norm === 'warn'
        ? `<span class="host-platform-status-icon ${iconCls}" aria-hidden="true"><span class="fi-warn-circle"><span class="fi fi-warn-circle-bg">&#xF136;</span><span class="fi fi-warn-circle-fg">&#xF13C;</span></span></span>`
        : `<span class="fi host-platform-status-icon ${iconCls}">${
            norm === 'ok' ? '&#xEC61;' : norm === 'fail' ? '&#xEB90;' : '&#xE9CE;'
          }</span>`;
    const infoBtnHtml = infoText
      ? `<button type="button" class="setting-info-btn" data-info-desc="${esc(infoText)}" title="${esc(infoText)}"><span class="fi" style="font-size:15px;">&#xE946;</span></button>`
      : '';
    return `
      <div class="isa-card">
        <div class="host-platform-row">
          <div class="host-platform-left">
            ${iconHtml}
            <div class="setting-label-grid">
              <span class="host-platform-label">${esc(label)}</span>
              ${infoBtnHtml}
            </div>
          </div>
          ${actionHtml}
        </div>
      </div>
    `;
  };
  const pendingServer = Boolean(hostState.saved.serverProductTypeSpoof) && !hostState.isWindowsServer;
  const hvMeta = getHyperVServiceStateMeta(hostState.hyperVServiceState);
  const cpuVirtInfo = hostState.cpuVirtOk
    ? '硬件虚拟化已启用，CPU 支持运行 Hyper-V 虚拟机'
    : '未检测到硬件虚拟化支持。请在 BIOS 或 UEFI 中启用虚拟化。如果宿主机本身是虚拟机，请启用嵌套虚拟化。';
  const gpuPvInfo = hostState.gpuPvOk
    ? 'GPU-PV 需要 Windows 10 1803 (Build 17134) 及以上版本'
    : '当前系统版本低于 GPU-PV 所需的 Windows 10 1803 (Build 17134)';
  const iommuInfo = hostState.iommuOk
    ? '宿主机检测到硬件 DMA 保护，满足 PCIe 设备直通的地址隔离要求'
    : '未检测到硬件 DMA 保护，请在宿主机固件中启用 IOMMU 或 SMMU';
  const serverInfo = hostState.isWindowsServer
    ? '当前宿主机属于 Windows Server 产品类型，支持原生 PCIe 设备直通 (DDA)'
    : pendingServer
      ? '原生 PCIe 设备直通 (DDA) 需要 Windows Server。宿主机已配置切换为 ServerNT，重启后生效。'
      : '当前宿主机属于工作站产品类型，原生 PCIe 设备直通 (DDA) 需要 Windows Server';
  const hypervActionHtml = hvMeta.action
    ? `<button type="button" class="winui-btn ${hvMeta.action.cls || ''}" id="hostToggleHyperVBtn"${hvMeta.action.disabled ? ' disabled' : ''} style="flex-shrink:0;">${esc(hvMeta.action.label)}</button>`
    : '';
  return `
    <div class="proc-group-stack">
      <div class="host-platform-group">
        <div class="host-platform-group-title">基本要求</div>
        ${statusRowHtml(hostState.cpuVirtOk, 'CPU 虚拟化', { infoText: cpuVirtInfo })}
        ${statusRowHtml(hvMeta.status, 'Hyper-V 服务', {
          infoText: hvMeta.infoText,
          actionHtml: hypervActionHtml
        })}
      </div>
      <div class="host-platform-group">
        <div class="host-platform-group-title">GPU-PV 要求</div>
        ${statusRowHtml(hostState.gpuPvOk, `系统版本：${HOST_SYS.os}`, {
          infoText: gpuPvInfo
        })}
      </div>
      <div class="host-platform-group">
        <div class="host-platform-group-title">PCIe 直通要求</div>
        ${statusRowHtml(hostState.iommuOk, HOST_SYS.arch === 'ARM64' ? 'SMMU 状态' : 'IOMMU 状态', {
          infoText: iommuInfo
        })}
        ${statusRowHtml(hostState.isWindowsServer, '属于 Windows Server 系统', {
          infoText: serverInfo
        })}
      </div>
    </div>
  `;
}

// ============================================================================
// Tab 4: 设置 (Left Subnav + Single-Row WinUI Settings Cards)
// ============================================================================
function policySwitchCardHtml(key, title, desc, { disabled = false } = {}) {
  const on = Boolean(hostState.draft[key]);
  return `
    <div class="isa-card uniform-1row ${disabled ? 'is-disabled' : ''}">
      <div class="isa-card-row">
        ${labelHtml(title, desc)}
        <div class="winui-switch ${on ? 'on' : ''} ${disabled ? 'disabled' : ''}" data-host-draft-switch="${key}" role="switch" aria-checked="${on}" tabindex="${disabled ? -1 : 0}">
          <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        </div>
      </div>
    </div>
  `;
}

function renderPolicyTab() {
  const subnav = [
    { key: 'general', label: '常规', glyph: '&#xE713;' },
    { key: 'scheduler', label: 'CPU 调度', glyph: '&#xF58E;', rotate: 90 },
    { key: 'compat', label: '高级', glyph: '&#xEC7A;' }
  ];

  const activeSub = subnav.some((s) => s.key === hostState.policySub) ? hostState.policySub : 'general';
  const subHtml = subnav
    .map((s) => {
      const iconHtml = s.rotate
        ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;"><span class="fi" style="transform:rotate(${s.rotate}deg);display:inline-block;">${s.glyph}</span></span>`
        : `<span class="fi subnav-icon" style="flex-shrink:0;">${s.glyph}</span>`;
      return `
      <button type="button" class="subnav-btn ${activeSub === s.key ? 'selected' : ''}" aria-pressed="${activeSub === s.key}" data-host-policy-sub="${s.key}">
        ${iconHtml}<span>${esc(s.label)}</span>
      </button>
    `;
    })
    .join('');

  let contentHtml = '';
  if (activeSub === 'general') {
    const macDirty = isGroupDirty(['macMin', 'macMax']);
    const isDefaultMac =
      hostState.draft.macMin === '00-15-5D-01-00-00' &&
      hostState.draft.macMax === '00-15-5D-01-FF-FF' &&
      hostState.saved.macMin === '00-15-5D-01-00-00' &&
      hostState.saved.macMax === '00-15-5D-01-FF-FF';
    contentHtml = `
      <div class="proc-group-stack">
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml('虚拟机默认位置', '新建虚拟机配置文件 (.vmcx) 的默认存放目录')}
            <div class="host-path-row" style="width:390px;flex-shrink:0;">
              <input type="text" class="winui-textbox" id="hostDefaultVmPathInput" style="height:36px;" value="${esc(hostState.draft.defaultVmPath)}" ${hostState.isLive ? '' : 'readonly'} />
              ${hostState.isLive ? `<button type="button" class="winui-btn primary" id="hostSaveVmPathBtn" ${String(hostState.draft.defaultVmPath || '').trim() === String(hostState.saved.defaultVmPath || '').trim() || !String(hostState.draft.defaultVmPath || '').trim() ? 'disabled' : ''}>保存</button>` : ''}
              <button type="button" class="winui-btn" data-host-pick="vm">选择</button>
            </div>
          </div>
        </div>
        ${policySwitchCardHtml('enhancedSession', '增强会话模式', '主机侧许可：允许虚拟机控制台通过增强会话连接')}
        ${policySwitchCardHtml('volumeAutoMount', '插入磁盘自动挂载盘符', '控制 Windows 检测到新磁盘或新分区时是否自动分配盘符并挂载。关闭后，新接入的卷不会自动显示盘符，需要手动分配。')}
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml('全局动态 MAC 地址池', '设置虚拟机使用动态 MAC 地址时的分配范围。局域网内有多台 Hyper-V 宿主机时，建议错开号段避免地址冲突。')}
            <div class="host-mac-row" style="flex-shrink:0;">
              <input type="text" class="winui-textbox host-mac-input" style="height:36px;" id="hostMacMinInput" maxlength="17" value="${esc(hostState.draft.macMin)}" />
              <span class="host-mac-arrow">→</span>
              <input type="text" class="winui-textbox host-mac-input" style="height:36px;" id="hostMacMaxInput" maxlength="17" value="${esc(hostState.draft.macMax)}" />
              <button type="button" class="winui-btn" id="hostResetMacBtn" ${isDefaultMac ? 'disabled' : ''}>恢复默认</button>
              <button type="button" class="winui-btn primary" id="hostSaveMacBtn" ${macDirty ? '' : 'disabled'}>保存</button>
            </div>
          </div>
        </div>
      </div>
    `;
  } else if (activeSub === 'scheduler') {
    const schedBtns = SCHEDULER_OPTIONS.map(
      (o) => `<button type="button" class="isa-pill-btn ${hostState.draft.scheduler === o.value ? 'active' : ''}" data-host-sched="${o.value}">${esc(o.label)}</button>`
    ).join('');
    const schedGuides = [
      {
        value: 'Classic',
        title: '经典调度器',
        selectedCores: [0, 1, 2, 3],
        isAuto: false,
        body: '由 Hypervisor 调度，可自由分配所有线程，多个虚拟机可能会共用同一个线程。适合个人高性能场景，支持 CPU 组、CPU 配额、权重和预留。'
      },
      {
        value: 'Core',
        title: '核心调度器',
        selectedCores: [0, 2],
        isAuto: false,
        body: '由 Hypervisor 调度，同一个物理核心的所有线程只分给同一台虚拟机。适合多机隔离、服务器场景，支持 CPU 组、CPU 配额、权重和预留。'
      },
      {
        value: 'Root',
        title: '根调度器',
        selectedCores: [],
        isAuto: true,
        body: '由系统内核调度，能识别大小核并动态调节功耗与性能。不支持 CPU 组、CPU 配额、权重和预留，核心绑定通过宿主机进程亲和性实现。'
      }
    ];
    const schedGuideHtml = schedGuides
      .map((g) => {
        const tilesHtml = [0, 1, 2, 3]
          .map(
            (core) => `
            <button type="button" class="cpu-affinity-tile is-demo ${g.selectedCores.includes(core) ? 'selected' : ''}" tabindex="-1">
              <span class="cpu-affinity-num">${core}</span>
            </button>
          `
          )
          .join('');
        return `
        <div class="host-sched-guide-item ${hostState.draft.scheduler === g.value ? 'is-active' : ''}">
          <div class="host-sched-guide-title">${esc(g.title)}</div>
          <div class="host-sched-demo-wrap ${g.isAuto ? 'is-auto' : ''}">
            <div class="host-sched-demo-grid">${tilesHtml}</div>
            ${g.isAuto ? '<span class="host-sched-demo-auto">Auto</span>' : ''}
          </div>
          <p class="host-sched-guide-body">${esc(g.body)}</p>
        </div>
      `;
      })
      .join('');
    contentHtml = `
      <div class="proc-group-stack">
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml('调度器', '经典 / 核心 / 根三种 Hyper-V CPU 调度模式，更改后需重启宿主机生效')}
            <div class="isa-pill-track cols-3" style="width:310px;flex-shrink:0;">${schedBtns}</div>
          </div>
          ${
            hostState.runningScheduler && hostState.runningScheduler !== hostState.saved.scheduler
              ? `<div style="margin-top:8px;font-size:12px;color:var(--SystemFillColorCautionBrush);">下次启动配置：${esc(getSchedulerLabel(hostState.saved.scheduler, true))}（当前正在运行：${esc(getSchedulerLabel(hostState.runningScheduler, true))}）</div>`
              : ''
          }
        </div>
        <div class="isa-card">
          <div class="host-sched-guide">${schedGuideHtml}</div>
        </div>
        ${policySwitchCardHtml('numaSpanning', 'NUMA 跨越', '仅对多 NUMA 节点 CPU 生效。开启后允许虚拟机跨节点分配内存，但会增加内存延迟。')}
      </div>
    `;
  } else {
    contentHtml = `
      <div class="proc-group-stack">
        ${policySwitchCardHtml('pciePolicyUnlocked', '解锁消费级硬件限制', '关闭安全与受支持设备分配检查，使消费级或未认证硬件也能启用 GPU 分区或设备直通')}
        ${policySwitchCardHtml('nativeNvme', '宿主机原生 NVMe', '绕过传统的 SCSI 转换层，用原生 NVMe 驱动访问固态硬盘以提升随机读写性能。需重启宿主机生效，部分设备可能不兼容。')}
        ${policySwitchCardHtml('openHclFirmware', '从文件加载 OpenHCL 固件', '允许 Hyper-V 从本地文件加载自定义的 OpenHCL 或 IGVM 固件，用于自定义虚拟机引导环境')}
        ${policySwitchCardHtml('serverProductTypeSpoof', '切换系统为服务器版本', '')}
      </div>
    `;
  }

  return `
    <div class="vm-settings-area">
      <div class="settings-subnav">${subHtml}</div>
      <div class="vm-settings-right"><div class="settings-host-scroll">${contentHtml}</div></div>
    </div>
  `;
}

function getHostTabs() {
  return HOST_TABS_BASE;
}

function renderBodyByActiveTab() {
  switch (hostState.activeTab) {
    case 'policy':
      return renderPolicyTab();
    case 'overview':
    default:
      return renderResourceTab();
  }
}

let onHostRenderCallback = null;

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
        const firstVm = getMockRunningVms(hostState.mockVmCount)[0];
        hostState.selectedLedVms = [firstVm ? firstVm.name : '__host__'];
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

function buildHostNoticeOverlaysHtml() {
  if (hostNoticeTimer) {
    clearTimeout(hostNoticeTimer);
    hostNoticeTimer = null;
  }

  let toastHtml = '';
  let bannerHtml = '';
  if (hostState.notice) {
    const sev = hostState.notice.severity || 'info';
    if (sev === 'success') {
      const expiresAt = hostState.notice._expiresAt ?? (hostState.notice._expiresAt = Date.now() + 2600);
      const remainMs = expiresAt - Date.now();
      if (remainMs <= 0) {
        hostState.notice = null;
      } else {
        toastHtml = `
          <div class="winui-floating-toast" role="status">
            <span class="winui-floating-toast-badge"><span class="fi">&#xE73E;</span></span>
            <span>${esc(hostState.notice.text)}</span>
          </div>
        `;
        if (typeof setTimeout === 'function') {
          hostNoticeTimer = setTimeout(() => {
            if (hostState.notice && hostState.notice.severity === 'success') {
              hostState.notice = null;
              renderHostPage();
            }
          }, remainMs);
        }
      }
    } else {
      const rawNotice = String(hostState.notice.text || '');
      const hasOverflow = rawNotice.includes('\n') || rawNotice.length > 60;
      const iconMap = { warning: '&#xF13C;', info: '&#xE946;', error: '&#xE711;' };
      bannerHtml = `
        <div class="winui-floating-banner is-${sev}" role="alert">
          <span class="winui-floating-banner-badge"><span class="fi">${iconMap[sev] || '&#xE946;'}</span></span>
          <span class="winui-floating-banner-text">${esc(rawNotice)}</span>
          <div class="winui-floating-banner-actions">
            ${hasOverflow ? `<button type="button" class="winui-btn winui-floating-banner-details" id="hostNoticeDetailsBtn">查看详情</button>` : ''}
            <button type="button" class="winui-floating-banner-close" id="hostNoticeCloseBtn" title="关闭">
              <span class="fi" style="font-size:11px;">&#xE711;</span>
            </button>
          </div>
        </div>
      `;
    }
  }
  return { toastHtml, bannerHtml };
}

function renderHostAndNetworkPages() {
  const pageHost = typeof document !== 'undefined' ? document.getElementById('pageHost') : null;
  if (pageHost && !pageHost.hidden) renderHostPage();
}

export function renderHostPage() {
  const page = document.getElementById('pageHost');
  if (!page) return;

  const scrollSelectors = ['.tc-left-rail', '.tc-right-card', '.tc-canvas-body', '.vm-overview-scroll', '.settings-host-scroll', '.host-flat-scroll', '.host-sw-list-scroll', '.host-sw-detail-scroll', '.host-topo-drawer-body', '.host-led-legend', '.host-led-vm-scroll', '.host-led-tile-grid', '.host-share-stage', '.host-gpu-stage'];
  const focusedNode = document.activeElement?.getAttribute?.('data-topo-node');
  const savedScrolls = scrollSelectors.map((sel) => {
    const el = page.querySelector?.(sel);
    return el ? { sel, top: el.scrollTop, left: el.scrollLeft } : null;
  });

  const isTopoActive = hostState.activeTab === 'overview' && hostState.overviewResource === 'net';
  const isTopoFullscreen = Boolean(hostState.topoFullscreen) && isTopoActive;
  if (!isTopoActive) {
    hostState.topoFullscreen = false;
  }
  const winEl = typeof document !== 'undefined' ? document.getElementById('winuiWindow') : null;
  if (winEl && typeof winEl.classList?.toggle === 'function') {
    winEl.classList.toggle('is-host-topo-fullscreen', isTopoFullscreen);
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

  const { toastHtml, bannerHtml } = buildHostNoticeOverlaysHtml();

  page.innerHTML = `
    <div class="vm-pagetabs host-pagetabs">${tabsHtml}</div>
    ${renderBodyByActiveTab()}
    ${bannerHtml}
    ${toastHtml}
  `;

  if (focusedNode) page.querySelector(`[data-topo-node="${CSS.escape(focusedNode)}"]`)?.focus({ preventScroll: true });
  savedScrolls.forEach((entry) => {
    if (!entry) return;
    const el = page.querySelector?.(entry.sel);
    if (el) {
      el.scrollTop = entry.top;
      el.scrollLeft = entry.left;
    }
  });

  if (onHostRenderCallback) {
    requestAnimationFrame(() => onHostRenderCallback());
  }
  syncHostLedTooltip(page);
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
  return tip;
}

function renderLedTooltipRowsHtml(slices, activeKeys = null, labelProp = 'name', emptyText = '暂无负载') {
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

function syncHostLedTooltip(page) {
  const tip = getHostLedTooltipEl();
  if (!tip) return;
  if (hostState.activeTab !== 'overview' || !['cpu', 'mem', 'gpu', 'npu', 'storage', 'net'].includes(hostState.overviewResource)) {
    tip.hidden = true;
    tip.classList.remove('is-pinned');
    return;
  }

  if (hostState.overviewResource === 'gpu' || hostState.overviewResource === 'npu') {
    const activeEng = hostState.hoveredGpuEngine !== null ? hostState.hoveredGpuEngine : hostState.selectedGpuEngine;
    if (!activeEng) {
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
    tip.classList.toggle('is-pinned', hostState.hoveredGpuEngine === null && hostState.selectedGpuEngine !== null);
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
        parsed.emptyText || '暂无负载'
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
      ? `<span class="host-led-tip-left"><span>线程 ${parsed.lp}</span><span class="host-led-tip-core">${esc(parsed.coreTypeLabel)}</span></span>`
      : `<span>线程 ${parsed.lp}</span>`;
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

function showFlyout(anchorBtn) {
  const flyout = document.getElementById('settingInfoFlyout');
  const winEl = document.getElementById('winuiWindow');
  if (!flyout || !winEl) return;
  const desc = anchorBtn.getAttribute('data-info-desc') || '';
  const winRect = winEl.getBoundingClientRect();
  const btnRect = anchorBtn.getBoundingClientRect();
  flyout.textContent = desc;
  flyout.hidden = false;
  const left = Math.max(12, Math.min(winRect.width - 352, btnRect.left - winRect.left - 8));
  const top = btnRect.bottom - winRect.top + 6;
  flyout.style.left = `${left}px`;
  flyout.style.top = `${top}px`;
}

function applyKeys(keys) {
  keys.forEach((k) => {
    hostState.saved[k] = hostState.draft[k];
  });
}

function revertKeys(keys) {
  keys.forEach((k) => {
    hostState.draft[k] = hostState.saved[k];
  });
}

export function initHostPage(options = {}) {
  onHostRenderCallback = options.onRender || null;
  const page = document.getElementById('pageHost');
  if (!page || page.dataset.bound === 'true') return;
  page.dataset.bound = 'true';

  page.addEventListener('keydown', e => {
    if (e.key === 'Escape' && hostState.topoInspector) {
      if (hostState.topoInspector.kind === 'switch' && hostState.topoInspector.switchId) {
        delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
      }
      hostState.topoInspector = null;
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      hostState.topoRightInset = 0;
      renderHostPage();
      return;
    }
    if (['Enter', ' '].includes(e.key) && e.target.matches('[data-topo-node]')) {
      e.preventDefault();
      if (!e.repeat) e.target.click();
    }
  });
  let topoDragging = false;
  let topoJustDragged = false;
  let topoPointerId = null;
  let topoDragStartX = 0;
  let topoDragStartY = 0;
  let topoDragOrigX = 0;
  let topoDragOrigY = 0;

  let topoKnifeActive = false;
  let topoKnifePointerId = null;
  let topoKnifePoints = [];
  let topoKnifeHitEdgeIds = new Set();

  let topoWireDrag = null;

  const clientToTopoCanvas = (stage, clientX, clientY) => {
    const rect = stage.getBoundingClientRect();
    const z = Number(hostState.topoZoom) || 1;
    const px = Number(hostState.topoPanX) || 0;
    const py = Number(hostState.topoPanY) || 0;
    return {
      x: (clientX - rect.left - px) / z,
      y: (clientY - rect.top - py) / z
    };
  };

  const getValidTargetSockets = (sourceSock) => {
    const allSocks = latestHostTopo?.sockets || [];
    if (!sourceSock) return [];
    if (sourceSock.role === 'vm-in') return allSocks.filter((s) => s.role === 'sw-out');
    if (sourceSock.role === 'sw-out') return allSocks.filter((s) => s.role === 'vm-in');
    if (sourceSock.role === 'nic-out') {
      if (sourceSock.connected) return [];
      return allSocks.filter((s) => s.role === 'sw-in');
    }
    if (sourceSock.role === 'sw-in') {
      return allSocks.filter((s) => s.role === 'nic-out' && !s.connected);
    }
    return [];
  };

  const findSnapTargetSocket = (sourceSock, cx, cy, validTargets) => {
    const z = Number(hostState.topoZoom) || 1;
    const snapRadius = Math.max(24, 28 / z);
    let best = null;
    let bestDist = snapRadius;
    for (const cand of validTargets) {
      const d = Math.hypot(cand.x - cx, cand.y - cy);
      if (d < bestDist) {
        bestDist = d;
        best = cand;
      }
    }
    if (best) return best;
    // Also allow dropping directly on the target node body (just like Blender node auto-snap)
    if (sourceSock.role === 'vm-in') {
      const swNode = (latestHostTopo?.switchNodes || []).find(
        (s) => cx >= s.x && cx <= s.x + s.w && cy >= s.y && cy <= s.y + s.h
      );
      if (swNode) return validTargets.find((t) => t.switchId === swNode.sw.id) || null;
    } else if (sourceSock.role === 'nic-out') {
      const swNode = (latestHostTopo?.switchNodes || []).find(
        (s) => !isHcnSwitch(s.sw) && s.sw.mode === 'Bridge' && cx >= s.x && cx <= s.x + s.w && cy >= s.y && cy <= s.y + s.h
      );
      if (swNode) return validTargets.find((t) => t.switchId === swNode.sw.id) || null;
    } else if (sourceSock.role === 'sw-out' || sourceSock.role === 'sw-in') {
      if (sourceSock.role === 'sw-out') {
        for (const r of latestHostTopo?.rightNodes || []) {
          if (cx < r.x || cx > r.x + r.w || cy < r.y || cy > r.y + r.h) continue;
          let closestPort = null;
          let minDy = 36;
          for (const p of r.ports || []) {
            const dy = Math.abs(p.anchorY - cy);
            if (dy < minDy) {
              minDy = dy;
              closestPort = p;
            }
          }
          if (closestPort) return validTargets.find((t) => t.portId === closestPort.id) || null;
        }
      }
      const hostNode = latestHostTopo?.hostNode;
      if (hostNode && canSwitchAttachHost(sourceSock.switchId)) {
        const pad = 14;
        if (cx >= hostNode.x - pad && cx <= hostNode.x + hostNode.w + pad && cy >= hostNode.y - pad && cy <= hostNode.y + hostNode.h + pad) {
          const clampedY = Math.max(hostNode.y + 46, Math.min(hostNode.y + hostNode.h - 16, cy));
          return {
            id: 'host:drop',
            role: 'host-drop',
            x: hostNode.x + hostNode.w,
            y: clampedY,
            color: hostNode.color || '#3898EC'
          };
        }
      }
    }
    return null;
  };

  const canSwitchAttachHost = (switchId) => {
    const sw = (hostState.switches || []).find((s) => s.id === switchId);
    return Boolean(sw && !isHcnSwitch(sw) && sw.mode !== 'NAT' && !sw.allowManagementOs);
  };

  const spawnTopoWirePowderDissolve = (stage, pathD, baseColor = '#3898EC') => {
    if (!stage || !pathD) return;
    const svgNs = 'http://www.w3.org/2000/svg';
    const layer = stage.querySelector('#hostTopoParticleLayer');
    if (!layer) return;

    const crit = document.documentElement.classList.contains('theme-light') ? '#c42b1c' : '#f87171';
    const ember = document.documentElement.classList.contains('theme-light') ? '#e05252' : '#fca5a5';
    const flash = document.createElementNS(svgNs, 'path');
    flash.setAttribute('d', pathD);
    flash.setAttribute('fill', 'none');
    flash.setAttribute('stroke', crit);
    flash.setAttribute('stroke-width', '2.6');
    flash.setAttribute('stroke-dasharray', '4 3');
    flash.setAttribute('stroke-linecap', 'round');
    layer.appendChild(flash);

    let totalLen = 0;
    try {
      totalLen = flash.getTotalLength();
    } catch {
      totalLen = 0;
    }
    if (!Number.isFinite(totalLen) || totalLen < 4) {
      flash.remove();
      return;
    }

    const count = Math.max(48, Math.min(105, Math.round(totalLen / 3.8)));
    const particles = [];
    for (let i = 0; i < count; i++) {
      const u = count === 1 ? 0.5 : i / (count - 1);
      const dist = u * totalLen;
      const p0 = flash.getPointAtLength(Math.max(0, dist - 1));
      const p1 = flash.getPointAtLength(Math.min(totalLen, dist + 1));
      const segLen = Math.max(0.001, Math.hypot(p1.x - p0.x, p1.y - p0.y));
      const tx = (p1.x - p0.x) / segLen;
      const ty = (p1.y - p0.y) / segLen;
      const nx = -ty;
      const ny = tx;
      const side = (Math.random() - 0.5) * 2;
      const burst = 22 + Math.random() * 68;
      const roll = Math.random();
      const fill = roll < 0.48 ? crit : roll < 0.78 ? baseColor : ember;
      const r = 0.8 + Math.random() * 1.25;
      const el = document.createElementNS(svgNs, 'circle');
      el.setAttribute('r', r.toFixed(2));
      el.setAttribute('fill', fill);
      el.setAttribute('opacity', '0');
      layer.appendChild(el);
      particles.push({
        el,
        x: p0.x + (Math.random() - 0.5) * 3.6,
        y: p0.y + (Math.random() - 0.5) * 3.6,
        vx: nx * side * burst + tx * (Math.random() - 0.5) * 26 + (Math.random() - 0.5) * 14,
        vy: ny * side * burst + ty * (Math.random() - 0.5) * 26 - (6 + Math.random() * 24),
        r,
        delay: Math.abs(u - 0.5) * 0.28 + Math.random() * 0.06,
        life: 0.48 + Math.random() * 0.34,
        age: 0,
        wobblePhase: Math.random() * Math.PI * 2,
        wobbleAmp: 6 + Math.random() * 14
      });
    }

    let flashAge = 0;
    let lastTs = performance.now();
    const step = (ts) => {
      if (!layer.isConnected) return;
      const dt = Math.min(0.05, Math.max(0, (ts - lastTs) / 1000));
      lastTs = ts;
      let alive = false;
      if (flash.parentNode) {
        flashAge += dt;
        const fp = flashAge / 0.16;
        if (fp >= 1) flash.remove();
        else {
          flash.setAttribute('opacity', ((1 - fp) * 0.9).toFixed(3));
          flash.setAttribute('stroke-width', (2.6 * (1 - fp * 0.65)).toFixed(2));
          alive = true;
        }
      }
      const drag = Math.exp(-2.4 * dt);
      for (let i = particles.length - 1; i >= 0; i--) {
        const pt = particles[i];
        pt.age += dt;
        if (pt.age < pt.delay) {
          alive = true;
          continue;
        }
        const liveAge = pt.age - pt.delay;
        const prog = liveAge / pt.life;
        if (prog >= 1) {
          pt.el.remove();
          particles.splice(i, 1);
          continue;
        }
        alive = true;
        pt.vx *= drag;
        pt.vy = pt.vy * drag + 18 * dt;
        pt.x += pt.vx * dt + Math.sin(pt.wobblePhase + liveAge * 9) * pt.wobbleAmp * dt;
        pt.y += pt.vy * dt;
        const ease = 1 - prog;
        pt.el.setAttribute('cx', pt.x.toFixed(1));
        pt.el.setAttribute('cy', pt.y.toFixed(1));
        pt.el.setAttribute('r', Math.max(0.35, pt.r * (0.35 + 0.65 * ease)).toFixed(2));
        pt.el.setAttribute('opacity', (ease * ease * 0.94).toFixed(3));
      }
      if (alive) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  };

  const distPointToSeg = (px, py, x1, y1, x2, y2) => {
    const dx = x2 - x1;
    const dy = y2 - y1;
    const lenSq = dx * dx + dy * dy;
    if (lenSq === 0) return Math.hypot(px - x1, py - y1);
    const t = Math.max(0, Math.min(1, ((px - x1) * dx + (py - y1) * dy) / lenSq));
    return Math.hypot(px - (x1 + t * dx), py - (y1 + t * dy));
  };

  const activeTouchPointers = new Map();
  let topoPinchState = null;

  const startTopoPinch = (stage) => {
    const pts = [...activeTouchPointers.values()];
    if (pts.length < 2) return;
    const rect = stage.getBoundingClientRect();
    const p1 = pts[0];
    const p2 = pts[1];
    const dist = Math.max(12, Math.hypot(p2.x - p1.x, p2.y - p1.y));
    const midX = (p1.x + p2.x) / 2 - rect.left;
    const midY = (p1.y + p2.y) / 2 - rect.top;
    const startZoom = Number(hostState.topoZoom) || 1;
    const startPanX = Number(hostState.topoPanX) || 0;
    const startPanY = Number(hostState.topoPanY) || 0;
    topoPinchState = {
      startDist: dist,
      startZoom,
      worldX: (midX - startPanX) / startZoom,
      worldY: (midY - startPanY) / startZoom
    };
    topoDragging = false;
    topoPointerId = null;
    topoJustDragged = true;
    stage.classList.remove('is-dragging');
  };

  const resetTopoWireVisuals = (stage) => {
    if (!stage) return;
    stage.classList.remove('is-wiring');
    const dragWire = stage.querySelector('#hostTopoDragWire');
    if (dragWire) {
      dragWire.setAttribute('d', '');
      dragWire.style.display = 'none';
      dragWire.classList.remove('is-snapped');
    }
    const dragDot = stage.querySelector('#hostTopoDragDot');
    if (dragDot) {
      dragDot.style.display = 'none';
    }
    stage.querySelectorAll('.is-detaching').forEach((el) => el.classList.remove('is-detaching'));
    stage.querySelectorAll('.is-host-drop-ready, .is-host-drop-target').forEach((el) => {
      el.classList.remove('is-host-drop-ready', 'is-host-drop-target');
    });
    stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
      el.classList.remove('is-source', 'is-valid-target', 'is-snap-target');
    });
  };

  const buildHostAttachDragPath = (swNode, tx, ty) => {
    if (!swNode) return '';
    const ax = swNode.x;
    const ay = swNode.sw?.mode === 'Bridge'
      ? swNode.y + Math.round(swNode.h * 0.78)
      : swNode.y + swNode.h / 2;
    const dx = Math.max(40, Math.abs(ax - tx) * 0.48);
    return `M ${tx} ${ty} C ${tx + dx} ${ty}, ${ax - dx} ${ay}, ${ax} ${ay}`;
  };

  const updateTopoWireVisuals = (stage, drag, clientX, clientY) => {
    const pt = clientToTopoCanvas(stage, clientX, clientY);
    const snap = findSnapTargetSocket(drag.sourceSock, pt.x, pt.y, drag.validTargets);
    drag.snapTarget = snap;
    const tx = snap ? snap.x : pt.x;
    const ty = snap ? snap.y : pt.y;
    const sx = drag.sourceSock.x;
    const sy = drag.sourceSock.y;
    let d;
    if (snap?.role === 'host-drop') {
      const swNode = (latestHostTopo?.switchNodes || []).find((s) => s.sw.id === drag.sourceSock.switchId);
      d = buildHostAttachDragPath(swNode, tx, ty);
    } else if (drag.sourceSock.role === 'sw-out' && drag.canDropHost) {
      const swNode = (latestHostTopo?.switchNodes || []).find((s) => s.sw.id === drag.sourceSock.switchId);
      if (swNode && tx < swNode.x) {
        d = buildHostAttachDragPath(swNode, tx, ty);
      }
    }
    if (!d) {
      const isLeftward = drag.sourceSock.role === 'vm-in' || drag.sourceSock.role === 'sw-in';
      const dx = Math.max(42, Math.abs(tx - sx) * 0.48);
      const c1x = isLeftward ? sx - dx : sx + dx;
      const c2x = isLeftward ? tx + dx : tx - dx;
      d = `M ${sx} ${sy} C ${c1x} ${sy}, ${c2x} ${ty}, ${tx} ${ty}`;
    }
    drag.lastPathD = d;
    const wireColor = snap ? snap.color || drag.sourceSock.color : drag.sourceSock.color;
    drag.lastWireColor = wireColor;
    const dragWire = stage.querySelector('#hostTopoDragWire');
    if (dragWire) {
      dragWire.setAttribute('d', d);
      dragWire.setAttribute('stroke', wireColor);
      dragWire.classList.toggle('is-snapped', Boolean(snap));
      dragWire.style.display = '';
    }
    const dragDot = stage.querySelector('#hostTopoDragDot');
    if (dragDot) {
      dragDot.setAttribute('cx', tx.toFixed(1));
      dragDot.setAttribute('cy', ty.toFixed(1));
      dragDot.setAttribute('fill', wireColor);
      dragDot.style.display = '';
    }
    stage.querySelector('[data-topo-node="host-os"]')?.classList.toggle('is-host-drop-target', snap?.role === 'host-drop');
    stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
      el.classList.toggle('is-snap-target', Boolean(snap && el.getAttribute('data-topo-socket') === snap.id));
    });
  };

  page.addEventListener('contextmenu', (e) => {
    if (e.target.closest?.('#hostTopoStage') && !e.target.closest('[data-topo-keep-open]')) {
      e.preventDefault();
    }
  });

  page.addEventListener('pointerdown', (e) => {
    const stage = e.target.closest?.('#hostTopoStage');
    if (!stage) return;

    // Multi-touch tracking for pinch-to-zoom & two-finger pan
    if (e.pointerType === 'touch' && !e.target.closest('[data-topo-keep-open]')) {
      activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (activeTouchPointers.size >= 2) {
        if (topoWireDrag) {
          topoWireDrag = null;
          resetTopoWireVisuals(stage);
        }
        startTopoPinch(stage);
        try {
          stage.setPointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    // Right-click: Blender-style scissors knife cut
    if (e.button === 2) {
      if (hostState.isLive || hostState.mockNetVms || e.target.closest('[data-topo-keep-open]')) return;
      e.preventDefault();
      topoKnifeActive = true;
      topoKnifePointerId = e.pointerId;
      topoKnifeHitEdgeIds = new Set();
      const pt = clientToTopoCanvas(stage, e.clientX, e.clientY);
      topoKnifePoints = [pt];
      stage.classList.add('is-knife-cutting');
      try {
        stage.setPointerCapture(e.pointerId);
      } catch {}
      return;
    }

    if (e.button !== 0 && e.button !== 1) return;

    // Left-click on a socket dot: Blender-style wire drag-to-connect
    const sockEl = e.button === 0 ? e.target.closest?.('[data-topo-socket]') : null;
    if (sockEl && !hostState.isLive && !hostState.mockNetVms) {
      const sockId = sockEl.getAttribute('data-topo-socket');
      const sourceSock = (latestHostTopo?.sockets || []).find((s) => s.id === sockId);
      if (sourceSock) {
        e.preventDefault();
        e.stopPropagation();
        const validTargets = getValidTargetSockets(sourceSock);
        const validSet = new Set(validTargets.map((s) => s.id));
        const canDropHost = (sourceSock.role === 'sw-out' || sourceSock.role === 'sw-in') && canSwitchAttachHost(sourceSock.switchId);
        topoWireDrag = {
          sourceSock,
          validTargets,
          canDropHost,
          pointerId: e.pointerId,
          startClientX: e.clientX,
          startClientY: e.clientY,
          moved: false,
          snapTarget: null,
          lastPathD: '',
          lastWireColor: sourceSock.color || '#3898EC'
        };
        stage.classList.add('is-wiring');
        if (canDropHost) {
          stage.querySelector('[data-topo-node="host-os"]')?.classList.add('is-host-drop-ready');
        }
        stage.querySelectorAll('[data-topo-socket]').forEach((el) => {
          const id = el.getAttribute('data-topo-socket');
          el.classList.toggle('is-source', id === sourceSock.id);
          el.classList.toggle('is-valid-target', validSet.has(id));
          el.classList.remove('is-snap-target');
        });
        if (sourceSock.role === 'vm-in' && sourceSock.connected && sourceSock.switchId) {
          const oldEdgeId = `edge:sw:${sourceSock.switchId}:${sourceSock.portId}`;
          stage.querySelector(`[data-topo-edge="${CSS.escape(oldEdgeId)}"]`)?.classList.add('is-detaching');
        }
        updateTopoWireVisuals(stage, topoWireDrag, e.clientX, e.clientY);
        try {
          stage.setPointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    if (
      e.target.closest('button') ||
      e.target.closest('input') ||
      e.target.closest('[data-topo-keep-open]') ||
      e.target.closest('[data-topo-socket]') ||
      e.target.closest('[data-topo-node]')
    ) {
      return;
    }
    topoDragging = true;
    topoJustDragged = false;
    topoPointerId = e.pointerId;
    topoDragStartX = e.clientX;
    topoDragStartY = e.clientY;
    topoDragOrigX = Number(hostState.topoPanX) || 0;
    topoDragOrigY = Number(hostState.topoPanY) || 0;
  });

  page.addEventListener('pointermove', (e) => {
    const stage = page.querySelector?.('#hostTopoStage');
    if (!stage) return;

    if (e.pointerType === 'touch' && activeTouchPointers.has(e.pointerId)) {
      activeTouchPointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (topoPinchState && activeTouchPointers.size >= 2) {
        const pts = [...activeTouchPointers.values()];
        const rect = stage.getBoundingClientRect();
        const p1 = pts[0];
        const p2 = pts[1];
        const dist = Math.max(12, Math.hypot(p2.x - p1.x, p2.y - p1.y));
        const midX = (p1.x + p2.x) / 2 - rect.left;
        const midY = (p1.y + p2.y) / 2 - rect.top;
        const nextZoom = Math.min(1.85, Math.max(0.18, Number((topoPinchState.startZoom * (dist / topoPinchState.startDist)).toFixed(3))));
        hostState.topoAutoFit = false;
        hostState.topoZoom = nextZoom;
        hostState.topoPanX = midX - topoPinchState.worldX * nextZoom;
        hostState.topoPanY = midY - topoPinchState.worldY * nextZoom;
        syncHostTopoViewport(page);
        return;
      }
    }

    if (topoKnifeActive) {
      const pt = clientToTopoCanvas(stage, e.clientX, e.clientY);
      const last = topoKnifePoints[topoKnifePoints.length - 1];
      if (!last || Math.hypot(pt.x - last.x, pt.y - last.y) >= 3) {
        topoKnifePoints.push(pt);
        const knifeLine = stage.querySelector('#hostTopoKnifeLine');
        if (knifeLine) {
          knifeLine.setAttribute('points', topoKnifePoints.map((p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' '));
          knifeLine.style.display = '';
        }
        const hitIds = new Set();
        (latestHostTopo?.edges || []).forEach((edge) => {
          if (isCuttableTopoEdge(edge) && topoPolylineCrossesEdge(topoKnifePoints, edge)) {
            hitIds.add(edge.id);
          }
        });
        topoKnifeHitEdgeIds = hitIds;
        stage.querySelectorAll('[data-topo-edge]').forEach((el) => {
          el.classList.toggle('is-knife-hit', hitIds.has(el.getAttribute('data-topo-edge')));
        });
      }
      return;
    }

    if (topoWireDrag) {
      const distMoved = Math.hypot(e.clientX - topoWireDrag.startClientX, e.clientY - topoWireDrag.startClientY);
      if (distMoved > 4) topoWireDrag.moved = true;
      updateTopoWireVisuals(stage, topoWireDrag, e.clientX, e.clientY);
      return;
    }

    if (!topoDragging) return;
    const panLayer = page.querySelector?.('#hostTopoPanLayer');
    if (!panLayer) return;
    const dx = e.clientX - topoDragStartX;
    const dy = e.clientY - topoDragStartY;
    if (!topoJustDragged && Math.hypot(dx, dy) > 4) {
      topoJustDragged = true;
      stage.classList.add('is-dragging');
      try {
        if (topoPointerId != null) stage.setPointerCapture(topoPointerId);
      } catch {}
    }
    if (topoJustDragged) {
      hostState.topoAutoFit = false;
      hostState.topoPanX = topoDragOrigX + dx;
      hostState.topoPanY = topoDragOrigY + dy;
      const z = Number(hostState.topoZoom) || 1;
      panLayer.style.transform = `translate3d(${hostState.topoPanX}px, ${hostState.topoPanY}px, 0) scale(${z})`;
    }
  });

  const endTopoDrag = (e) => {
    const stage = page.querySelector?.('#hostTopoStage');

    if (e.pointerType === 'touch' && activeTouchPointers.has(e.pointerId)) {
      activeTouchPointers.delete(e.pointerId);
      if (topoPinchState) {
        if (activeTouchPointers.size < 2) {
          topoPinchState = null;
          if (activeTouchPointers.size === 1) {
            const [remId, remPt] = [...activeTouchPointers.entries()][0];
            topoDragging = true;
            topoPointerId = remId;
            topoDragStartX = remPt.x;
            topoDragStartY = remPt.y;
            topoDragOrigX = Number(hostState.topoPanX) || 0;
            topoDragOrigY = Number(hostState.topoPanY) || 0;
          }
        }
        try {
          stage?.releasePointerCapture(e.pointerId);
        } catch {}
        return;
      }
    }

    if (topoKnifeActive) {
      topoKnifeActive = false;
      const hitIds = new Set(topoKnifeHitEdgeIds);
      // Also allow quick right-click directly on a wire to snip it
      if (hitIds.size === 0 && topoKnifePoints.length > 0) {
        const clickPt = topoKnifePoints[0];
        const z = Number(hostState.topoZoom) || 1;
        const clickTol = Math.max(8, 11 / z);
        for (const edge of latestHostTopo?.edges || []) {
          if (!isCuttableTopoEdge(edge)) continue;
          const pts = edge._samplePts || (edge._samplePts = sampleTopoEdgePoints(edge));
          let hit = false;
          for (let i = 0; i < pts.length - 1; i++) {
            if (distPointToSeg(clickPt.x, clickPt.y, pts[i].x, pts[i].y, pts[i + 1].x, pts[i + 1].y) <= clickTol) {
              hit = true;
              break;
            }
          }
          if (hit) {
            hitIds.add(edge.id);
            break;
          }
        }
      }
      topoKnifePoints = [];
      topoKnifeHitEdgeIds = new Set();
      if (stage) {
        stage.classList.remove('is-knife-cutting');
        const knifeLine = stage.querySelector('#hostTopoKnifeLine');
        if (knifeLine) {
          knifeLine.setAttribute('points', '');
          knifeLine.style.display = 'none';
        }
        stage.querySelectorAll('.is-knife-hit').forEach((el) => el.classList.remove('is-knife-hit'));
        try {
          if (topoKnifePointerId != null) stage.releasePointerCapture(topoKnifePointerId);
        } catch {}
      }
      topoKnifePointerId = null;

      if (hitIds.size > 0) {
        let cutCount = 0;
        (latestHostTopo?.edges || []).forEach((edge) => {
          if (hitIds.has(edge.id) && applyTopoEdgeCut(edge)) cutCount++;
        });
        if (cutCount > 0) {
          hostState.notice = { severity: 'success', text: cutCount === 1 ? '已剪断 1 条连线' : `已剪断 ${cutCount} 条连线` };
          renderHostAndNetworkPages();
        }
      }
      return;
    }

    if (topoWireDrag) {
      const drag = topoWireDrag;
      topoWireDrag = null;
      resetTopoWireVisuals(stage);
      if (stage) {
        try {
          stage.releasePointerCapture(drag.pointerId);
        } catch {}
      }
      if (drag.moved) topoJustDragged = true;

      const src = drag.sourceSock;
      const dst = drag.snapTarget;
      if (dst) {
        if (dst.role === 'host-drop' && (src.role === 'sw-out' || src.role === 'sw-in')) {
          const res = attachWmiSwitchToHost(src.switchId);
          if (res.ok) {
            hostState.notice = {
              severity: 'success',
              text: `已将“${res.sw.name}”接入宿主 OS`
            };
            renderHostAndNetworkPages();
          } else if (res.reason) {
            hostState.notice = { severity: 'error', text: res.reason };
            renderHostPage();
            const freshStage = page.querySelector?.('#hostTopoStage');
            spawnTopoWirePowderDissolve(freshStage, drag.lastPathD, drag.lastWireColor);
          }
        } else if ((src.role === 'vm-in' && dst.role === 'sw-out') || (src.role === 'sw-out' && dst.role === 'vm-in')) {
          const vmSock = src.role === 'vm-in' ? src : dst;
          const swSock = src.role === 'sw-out' ? src : dst;
          if (connectVmPortToSwitch(vmSock.portId, swSock.switchId)) {
            hostState.notice = {
              severity: 'success',
              text: `已将“${vmSock.vmName} / ${vmSock.portName}”接入“${swSock.switchName}”`
            };
            renderHostAndNetworkPages();
          }
        } else if ((src.role === 'nic-out' && dst.role === 'sw-in') || (src.role === 'sw-in' && dst.role === 'nic-out')) {
          const nicSock = src.role === 'nic-out' ? src : dst;
          const swSock = src.role === 'sw-in' ? src : dst;
          const res = bindWmiSwitchToNic(swSock.switchId, nicSock.nicId);
          if (res.ok) {
            hostState.notice = {
              severity: 'success',
              text: `已将“${res.sw.name}”桥接到物理网卡“${res.nic.name}”`
            };
            renderHostAndNetworkPages();
          } else if (res.reason) {
            hostState.notice = { severity: 'error', text: res.reason };
            renderHostPage();
            const freshStage = page.querySelector?.('#hostTopoStage');
            spawnTopoWirePowderDissolve(freshStage, drag.lastPathD, drag.lastWireColor);
          }
        }
      } else if (drag.moved && src.role === 'vm-in' && src.connected) {
        // Blender-style pull-off input socket to disconnect
        if (connectVmPortToSwitch(src.portId, null)) {
          hostState.notice = {
            severity: 'success',
            text: `已断开“${src.vmName} / ${src.portName}”的连线`
          };
          renderHostAndNetworkPages();
        }
      }
      return;
    }

    if (!topoDragging) return;
    topoDragging = false;
    topoPointerId = null;
    if (stage) {
      stage.classList.remove('is-dragging');
      try {
        stage.releasePointerCapture(e.pointerId);
      } catch {}
    }
  };
  page.addEventListener('pointerup', endTopoDrag);
  page.addEventListener('pointercancel', endTopoDrag);

  page.addEventListener(
    'wheel',
    (e) => {
      const stage = e.target.closest?.('#hostTopoStage');
      if (!stage || e.target.closest('[data-topo-keep-open]')) return;
      e.preventDefault();
      const rect = stage.getBoundingClientRect();
      const curZoom = Number(hostState.topoZoom) || 1;
      let nextZoom;
      if (e.ctrlKey) {
        // Precision touchpad pinch-to-zoom
        const factor = Math.exp(-e.deltaY * 0.01);
        nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom * factor).toFixed(3))));
      } else {
        const step = e.deltaY < 0 ? 0.1 : -0.1;
        nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom + step).toFixed(2))));
      }
      if (nextZoom === curZoom) return;
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      const curX = Number(hostState.topoPanX) || 0;
      const curY = Number(hostState.topoPanY) || 0;
      const ratio = nextZoom / curZoom;
      hostState.topoAutoFit = false;
      hostState.topoPanX = mx - (mx - curX) * ratio;
      hostState.topoPanY = my - (my - curY) * ratio;
      hostState.topoZoom = nextZoom;
      syncHostTopoViewport(page);
    },
    { passive: false }
  );

  page.addEventListener('dblclick', (e) => {
    const stage = e.target.closest?.('#hostTopoStage');
    if (!stage) return;
    if (e.target.closest('[data-topo-node]') || e.target.closest('[data-topo-keep-open]')) return;
    hostState.topoAutoFit = true;
    syncHostTopoViewport(page, true);
  });

  page.addEventListener(
    'scroll',
    () => {
      if (
        hostState.hoveredLedLp !== null ||
        hostState.selectedLedLp !== null ||
        hostState.hoveredMemSeg !== null ||
        hostState.hoveredStorageSeg !== null ||
        hostState.hoveredGpuEngine !== null ||
        hostState.selectedGpuEngine !== null
      ) {
        syncHostLedTooltip(page);
      }
    },
    true
  );

  page.addEventListener('mouseover', (e) => {
    if (topoDragging || topoWireDrag || topoKnifeActive || topoPinchState) return;
    let tipDirty = false;
    let pageDirty = false;

    const memSeg = e.target.closest?.('[data-mem-seg]');
    const nextMemSeg = memSeg ? memSeg.getAttribute('data-mem-seg') : null;
    if (hostState.hoveredMemSeg !== nextMemSeg) {
      hostState.hoveredMemSeg = nextMemSeg;
      tipDirty = true;
    }
    const storageSeg = e.target.closest?.('[data-storage-seg]');
    const nextStorageSeg = storageSeg ? storageSeg.getAttribute('data-storage-seg') : null;
    if (hostState.hoveredStorageSeg !== nextStorageSeg) {
      hostState.hoveredStorageSeg = nextStorageSeg;
      tipDirty = true;
    }
    const lpTile = e.target.closest?.('[data-led-lp]');
    const nextLp = lpTile ? lpTile.getAttribute('data-led-lp') : null;
    if (hostState.hoveredLedLp !== nextLp) {
      hostState.hoveredLedLp = nextLp;
      tipDirty = true;
    }
    const gpuEngCard = e.target.closest?.('[data-gpu-eng-card]');
    const nextGpuEng = gpuEngCard ? gpuEngCard.getAttribute('data-gpu-eng-card') : null;
    if (hostState.hoveredGpuEngine !== nextGpuEng) {
      hostState.hoveredGpuEngine = nextGpuEng;
      tipDirty = true;
    }

    const infoTarget = e.target.closest?.('[data-guest-limit-info]');
    const target = e.target.closest?.('[data-host-led-vm]');
    const nextVm = target ? target.getAttribute('data-host-led-vm') : null;
    const nextLedLegend = Boolean(infoTarget);
    if (hostState.hoveredLedVm !== nextVm) {
      hostState.hoveredLedVm = nextVm;
      pageDirty = true;
    }
    if (Boolean(hostState.hoveredLedLegend) !== nextLedLegend) {
      hostState.hoveredLedLegend = nextLedLegend;
      tipDirty = true;
    }
    const memTarget = e.target.closest?.('[data-mem-key]');
    const nextMem = memTarget ? memTarget.getAttribute('data-mem-key') : null;
    if (hostState.hoveredMemKey !== nextMem) {
      hostState.hoveredMemKey = nextMem;
      pageDirty = true;
    }
    const gpuTarget = e.target.closest?.('[data-gpu-key]');
    const nextGpu = gpuTarget ? gpuTarget.getAttribute('data-gpu-key') : null;
    if (hostState.hoveredGpuKey !== nextGpu) {
      hostState.hoveredGpuKey = nextGpu;
      pageDirty = true;
    }
    const storageTarget = e.target.closest?.('[data-storage-key]');
    const nextStorage = storageTarget ? storageTarget.getAttribute('data-storage-key') : null;
    if (hostState.hoveredStorageKey !== nextStorage) {
      hostState.hoveredStorageKey = nextStorage;
      pageDirty = true;
    }

    const topoTarget = e.target.closest?.('[data-topo-node], [data-topo-legend]');
    const nextTopo = topoTarget ? (topoTarget.getAttribute('data-topo-node') || topoTarget.getAttribute('data-topo-legend')) : null;
    if (hostState.suppressedHoverTopoNode && nextTopo !== hostState.suppressedHoverTopoNode) {
      hostState.suppressedHoverTopoNode = null;
    }
    if (hostState.hoveredTopoNode !== nextTopo) {
      hostState.hoveredTopoNode = nextTopo;
      applyHostTopoFocusDom(page);
    }

    if (pageDirty) {
      renderHostPage();
    }
    if (pageDirty || tipDirty) {
      syncHostLedTooltip(page);
    }
  });

  page.addEventListener('mouseleave', () => {
    let changed = false;
    if (hostState.hoveredLedVm || hostState.hoveredLedLegend) {
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLegend = false;
      changed = true;
    }
    if (hostState.hoveredMemKey) {
      hostState.hoveredMemKey = null;
      changed = true;
    }
    if (hostState.hoveredGpuKey) {
      hostState.hoveredGpuKey = null;
      changed = true;
    }
    if (hostState.hoveredStorageKey) {
      hostState.hoveredStorageKey = null;
      changed = true;
    }
    hostState.suppressedHoverTopoNode = null;
    if (hostState.hoveredTopoNode) {
      hostState.hoveredTopoNode = null;
      applyHostTopoFocusDom(page);
    }
    if (hostState.hoveredMemSeg !== null) {
      hostState.hoveredMemSeg = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredStorageSeg !== null) {
      hostState.hoveredStorageSeg = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredLedLp !== null) {
      hostState.hoveredLedLp = null;
      syncHostLedTooltip(page);
    }
    if (hostState.hoveredGpuEngine !== null) {
      hostState.hoveredGpuEngine = null;
      syncHostLedTooltip(page);
    }
    if (changed) renderHostPage();
  });

  page.addEventListener('click', (e) => {
    const copyBtn = e.target.closest('[data-copy]');
    if (copyBtn) {
      e.stopPropagation();
      const val = copyBtn.getAttribute('data-copy') || '';
      if (val) {
        navigator.clipboard?.writeText(val).catch(() => {});
        hostState.notice = { severity: 'success', text: `已复制到剪贴板：${val}` };
        renderHostPage();
      }
      return;
    }

    const infoBtn = e.target.closest('[data-info-desc]');
    if (infoBtn) {
      e.stopPropagation();
      showFlyout(infoBtn);
      return;
    }

    if (e.target.closest('#hostNoticeDetailsBtn')) {
      const modal = document.getElementById('vmNoticeDetailsModal');
      const titleEl = document.getElementById('vmNoticeDetailsTitle');
      const textEl = document.getElementById('vmNoticeDetailsText');
      if (titleEl) titleEl.textContent = '详细信息';
      if (textEl) textEl.textContent = String(hostState.notice?.text || '');
      if (modal) modal.hidden = false;
      return;
    }
    if (e.target.closest('#hostNoticeCloseBtn')) {
      hostState.notice = null;
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostTopoFullscreenBtn')) {
      e.stopPropagation();
      hostState.topoFullscreen = !hostState.topoFullscreen;
      hostState.topoAutoFit = true;
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostTopoZoomInBtn') || e.target.closest('#hostTopoZoomOutBtn')) {
      e.stopPropagation();
      const stage = page.querySelector?.('#hostTopoStage');
      const curZoom = Number(hostState.topoZoom) || 1;
      const step = e.target.closest('#hostTopoZoomInBtn') ? 0.15 : -0.15;
      const nextZoom = Math.min(1.85, Math.max(0.18, Number((curZoom + step).toFixed(2))));
      if (stage && nextZoom !== curZoom) {
        const cx = (stage.clientWidth || 0) / 2;
        const cy = (stage.clientHeight || 0) / 2;
        const curX = Number(hostState.topoPanX) || 0;
        const curY = Number(hostState.topoPanY) || 0;
        const ratio = nextZoom / curZoom;
        hostState.topoAutoFit = false;
        hostState.topoPanX = cx - (cx - curX) * ratio;
        hostState.topoPanY = cy - (cy - curY) * ratio;
        hostState.topoZoom = nextZoom;
        syncHostTopoViewport(page);
      }
      return;
    }

    if (e.target.closest('#hostTopoZoomResetBtn')) {
      e.stopPropagation();
      hostState.topoAutoFit = true;
      syncHostTopoViewport(page, true);
      return;
    }

    const discardTopoSwitchDraft = () => {
      if (hostState.topoInspector?.kind === 'switch' && hostState.topoInspector.switchId) {
        delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
      }
    };

    if (e.target.closest('#hostTopoCreateSwitchBtn')) {
      e.stopPropagation();
      discardTopoSwitchDraft();
      if (hostState.topoInspector?.kind === 'create-switch') {
        hostState.topoInspector = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      resetSwitchCreateDraft('Bridge');
      hostState.topoInspector = { kind: 'create-switch' };
      hostState.topoRightInset = 316;
      renderHostPage();
      requestAnimationFrame(() => {
        const input = page.querySelector('#hostSwCreateNameInput');
        input?.focus();
        input?.select();
      });
      return;
    }

    if (e.target.closest('[data-topo-drawer-close]')) {
      e.stopPropagation();
      discardTopoSwitchDraft();
      hostState.topoInspector = null;
      hostState.selectedTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      hostState.topoRightInset = 0;
      renderHostPage();
      return;
    }

    if (e.target.closest('[data-topo-socket]')) {
      topoJustDragged = false;
      return;
    }

    const topoNode = e.target.closest?.('[data-topo-node], [data-topo-legend]');
    if (topoNode) {
      if (topoJustDragged) {
        topoJustDragged = false;
        return;
      }
      e.stopPropagation();
      const nodeId = topoNode.getAttribute('data-topo-node') || topoNode.getAttribute('data-topo-legend');
      const isSwNode = nodeId && nodeId.startsWith('sw:');
      if (hostState.selectedTopoNode === nodeId) {
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = nodeId;
        if (hostState.topoInspector) {
          discardTopoSwitchDraft();
          hostState.topoInspector = null;
          hostState.switchDeleteConfirmId = null;
          hostState.switchComboOpen = null;
          hostState.topoRightInset = 0;
          renderHostPage();
          return;
        }
      } else {
        discardTopoSwitchDraft();
        hostState.selectedTopoNode = nodeId;
        hostState.suppressedHoverTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        if (isSwNode) {
          const clickedSw = (hostState.switches || []).find((s) => s.id === nodeId.slice(3));
          if (clickedSw && !isHcnSwitch(clickedSw)) {
            hostState.topoInspector = { kind: 'switch', switchId: clickedSw.id };
            hostState.topoRightInset = 316;
            renderHostPage();
            return;
          }
        }
        if (hostState.topoInspector) {
          hostState.topoInspector = null;
          hostState.topoRightInset = 0;
          renderHostPage();
          return;
        }
      }
      applyHostTopoFocusDom(page);
      return;
    }

    if (e.target.closest('[data-topo-keep-open]')) {
      return;
    }

    if (e.target.closest('#hostTopoStage')) {
      if (topoJustDragged) {
        topoJustDragged = false;
        return;
      }
      if (hostState.topoInspector) {
        discardTopoSwitchDraft();
        hostState.topoInspector = null;
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      if (hostState.selectedTopoNode || hostState.suppressedHoverTopoNode) {
        hostState.selectedTopoNode = null;
        hostState.suppressedHoverTopoNode = null;
        applyHostTopoFocusDom(page);
      }
      return;
    }

    const ledChip = e.target.closest('[data-host-led-vm]');
    if (ledChip) {
      const vmKey = ledChip.getAttribute('data-host-led-vm');
      hostState.selectedLedVms = toggleSelectionKey(hostState.selectedLedVms, vmKey);
      hostState.selectedLedLp = null;
      if (hostState.hoveredLedVm !== vmKey) hostState.hoveredLedVm = null;
      renderHostPage();
      return;
    }

    const lpTile = e.target.closest('[data-led-lp]');
    if (lpTile) {
      const lpNum = Number(lpTile.getAttribute('data-led-lp'));
      if (Number.isFinite(lpNum)) {
        hostState.selectedLedLp = hostState.selectedLedLp === lpNum ? null : lpNum;
        hostState.selectedLedVms = [];
        renderHostPage();
        return;
      }
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'cpu' &&
      (hostState.selectedLedLp !== null || (hostState.selectedLedVms || []).length > 0) &&
      !e.target.closest('button') &&
      !e.target.closest('[data-led-lp]') &&
      !e.target.closest('[data-host-led-vm]')
    ) {
      hostState.selectedLedLp = null;
      hostState.selectedLedVms = [];
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLp = null;
      renderHostPage();
      return;
    }

    const memChip = e.target.closest('[data-mem-key]');
    if (memChip) {
      const memKey = memChip.getAttribute('data-mem-key');
      hostState.selectedMemKeys = toggleSelectionKey(hostState.selectedMemKeys, memKey);
      if (hostState.hoveredMemKey !== memKey) hostState.hoveredMemKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'mem' &&
      (hostState.selectedMemKeys || []).length > 0 &&
      !e.target.closest('button') &&
      !e.target.closest('[data-mem-key]') &&
      !e.target.closest('[data-mem-seg]')
    ) {
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      renderHostPage();
      return;
    }

    const gpuChip = e.target.closest('[data-gpu-key]');
    if (gpuChip) {
      const gpuKey = gpuChip.getAttribute('data-gpu-key');
      hostState.selectedGpuKeys = toggleSelectionKey(hostState.selectedGpuKeys, gpuKey);
      hostState.selectedGpuEngine = null;
      if (hostState.hoveredGpuKey !== gpuKey) hostState.hoveredGpuKey = null;
      renderHostPage();
      return;
    }

    const gpuEngCard = e.target.closest('[data-gpu-eng-card]');
    if (gpuEngCard) {
      const engId = gpuEngCard.getAttribute('data-gpu-eng-card');
      hostState.selectedGpuEngine = hostState.selectedGpuEngine === engId ? null : engId;
      hostState.selectedGpuKeys = [];
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      (hostState.overviewResource === 'gpu' || hostState.overviewResource === 'npu') &&
      (hostState.selectedGpuEngine !== null || (hostState.selectedGpuKeys || []).length > 0) &&
      !e.target.closest('button') &&
      !e.target.closest('[data-gpu-key]') &&
      !e.target.closest('[data-gpu-eng-card]')
    ) {
      hostState.selectedGpuEngine = null;
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.hoveredGpuEngine = null;
      renderHostPage();
      return;
    }

    const storageChip = e.target.closest('[data-storage-key]');
    if (storageChip) {
      const storageKey = storageChip.getAttribute('data-storage-key');
      hostState.selectedStorageKeys = toggleSelectionKey(hostState.selectedStorageKeys, storageKey);
      if (hostState.hoveredStorageKey !== storageKey) hostState.hoveredStorageKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      hostState.overviewResource === 'storage' &&
      (hostState.selectedStorageKeys || []).length > 0 &&
      !e.target.closest('button') &&
      !e.target.closest('[data-storage-key]')
    ) {
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      renderHostPage();
      return;
    }

    const tabBtn = e.target.closest('[data-host-tab]');
    if (tabBtn) {
      hostState.activeTab = tabBtn.getAttribute('data-host-tab') || 'overview';
      if (hostState.activeTab !== 'overview') hostState.topoFullscreen = false;
      renderHostPage();
      return;
    }

    const resourceButton = e.target.closest('[data-overview-resource]');
    if (resourceButton) {
      hostState.overviewResource = resourceButton.dataset.overviewResource;
      hostState.selectedLedLp = null;
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLp = null;
      hostState.hoveredMemKey = null;
      hostState.hoveredMemSeg = null;
      hostState.hoveredGpuKey = null;
      hostState.hoveredGpuEngine = null;
      hostState.selectedGpuKeys = [];
      hostState.selectedGpuEngine = null;
      hostState.hoveredStorageKey = null;
      hostState.hoveredStorageSeg = null;
      hostState.hoveredTopoNode = null;
      hostState.suppressedHoverTopoNode = null;
      if (hostState.overviewResource !== 'net') hostState.topoFullscreen = false;
      else hostState.topoAutoFit = true;
      syncHostLedTooltip(page);
      renderHostPage();
      return;
    }

    const jumpBtn = e.target.closest('[data-host-jump]');
    if (jumpBtn) {
      const [tab, section] = (jumpBtn.getAttribute('data-host-jump') || 'policy:general').split(':');
      hostState.activeTab = tab === 'switches' ? 'switches' : 'policy';
      if (hostState.activeTab === 'policy' && section) {
        hostState.policySub = section;
      }
      renderHostPage();
      return;
    }

    const policySubBtn = e.target.closest('[data-host-policy-sub]');
    if (policySubBtn) {
      hostState.policySub = policySubBtn.getAttribute('data-host-policy-sub') || 'general';
      renderHostPage();
      return;
    }

    const expHead = e.target.closest('[data-host-expand]');
    if (expHead) {
      const [kind, id] = (expHead.getAttribute('data-host-expand') || '').split(':');
      if (kind === 'switch') {
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw) sw.expanded = !sw.expanded;
      }
      renderHostPage();
      return;
    }

    if (e.target.closest('#hostToggleHyperVBtn')) {
      const cur = getHyperVServiceStateMeta(hostState.hyperVServiceState);
      const op = cur.action?.op;
      if (op === 'disable') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: false },
          () => {
            hostState.hyperVServiceState = 'pending-disable';
            hostState.hyperVEnabled = true;
          },
          { severity: 'warning', text: '已请求关闭 Hypervisor 引导启动项，重启宿主后生效。' }
        );
      } else if (op === 'enable') {
        const wasBcdOff = cur.key === 'bcd-off';
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: true },
          () => {
            hostState.hyperVServiceState = 'pending-enable';
            hostState.hyperVEnabled = false;
          },
          {
            severity: 'warning',
            text: wasBcdOff
              ? '已重新开启 Hypervisor 引导启动项，重启宿主后生效。'
              : '已请求启用 Hyper-V 功能，重启宿主后生效。'
          }
        );
      } else if (op === 'start-vmms') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: true },
          () => {
            hostState.hyperVServiceState = 'ready';
            hostState.hyperVEnabled = true;
          },
          { severity: 'success', text: '已启动 VMMS 服务，Hyper-V 服务现已就绪。' }
        );
      }
      return;
    }

    if (e.target.closest('#hostRefreshSwitchesBtn')) {
      if (hostState.isLive) dispatchHostMutation('refreshNetwork', {}, null, null);
      else renderHostAndNetworkPages();
      return;
    }

    const schedBtn = e.target.closest('[data-host-sched]');
    if (schedBtn) {
      const next = schedBtn.getAttribute('data-host-sched') || 'Core';
      if (hostState.saved.scheduler !== next) {
        dispatchHostMutation(
          'scheduler',
          { type: next },
          () => {
            hostState.draft.scheduler = next;
            hostState.saved.scheduler = next;
          },
          { severity: 'warning', text: `调度器已切换为“${getSchedulerLabel(next, true)}”，需重启宿主机后生效` }
        );
      } else {
        renderHostPage();
      }
      return;
    }

    if (e.target.closest('#hostSaveVmPathBtn')) {
      const next = String(hostState.draft.defaultVmPath || '').trim();
      if (!next) return;
      dispatchHostMutation(
        'defaultUnifiedVmPath',
        { path: next },
        () => {
          hostState.saved.defaultVmPath = next;
          hostState.saved.defaultVhdPath = next;
        },
        { severity: 'success', text: '已同时更新配置与虚拟硬盘默认路径。' }
      );
      return;
    }

    const pickBtn = e.target.closest('[data-host-pick]');
    if (pickBtn) {
      const applyUnified = (nextPath) => {
        if (!nextPath) return;
        dispatchHostMutation(
          'defaultUnifiedVmPath',
          { path: nextPath },
          () => {
            writePersistedUnifiedVmPath(nextPath);
            hostState.draft.defaultVmPath = nextPath;
            hostState.saved.defaultVmPath = nextPath;
            hostState.draft.defaultVhdPath = nextPath;
            hostState.saved.defaultVhdPath = nextPath;
          },
          { severity: 'success', text: '已同时更新配置与虚拟硬盘默认路径。' },
          () => {
            hostState.draft.defaultVmPath = nextPath;
            hostState.saved.defaultVmPath = nextPath;
            hostState.draft.defaultVhdPath = nextPath;
            hostState.saved.defaultVhdPath = nextPath;
          }
        );
      };
      if (hostState.isLive && typeof hostFsPickerHandler === 'function') {
        Promise.resolve(
          hostFsPickerHandler({
            title: '选择宿主机默认虚拟机存储目录',
            mode: 'dir',
            initialPath: hostState.draft.defaultVmPath || hostState.saved.defaultVmPath || ''
          })
        ).then((picked) => {
          if (picked) applyUnified(picked);
        });
        return;
      }
      const current = hostState.draft.defaultVmPath;
      const next = UNIFIED_VM_PATH_PRESETS[(UNIFIED_VM_PATH_PRESETS.indexOf(current) + 1) % UNIFIED_VM_PATH_PRESETS.length];
      applyUnified(next);
      return;
    }

    const draftSw = e.target.closest('[data-host-draft-switch]');
    if (draftSw && !draftSw.classList.contains('disabled')) {
      const key = draftSw.getAttribute('data-host-draft-switch');
      if (key && key in hostState.draft) {
        const next = !hostState.draft[key];
        if (key === 'serverProductTypeSpoof') {
          const confirmed = typeof window !== 'undefined' && typeof window.confirm === 'function'
            ? window.confirm(
                next
                  ? '确认切换系统产品类型\n\n开启后将把宿主机产品类型切换为服务器版本（ServerNT），重启宿主机后生效，以启用原生 PCIe 设备直通 (DDA)。部分依赖工作站产品类型的软件或驱动可能受影响，确定继续吗？'
                  : '确认切换系统产品类型\n\n关闭后将恢复为工作站产品类型（WinNT），重启宿主机后生效。确定继续吗？'
              )
            : true;
          if (!confirmed) return;
        }
        const notice =
          key === 'serverProductTypeSpoof'
            ? { severity: 'warning', text: '已提交，需重启宿主机后生效' }
            : key === 'nativeNvme'
              ? { severity: 'warning', text: '宿主机原生 NVMe 已更新，需重启宿主机后生效' }
              : { severity: 'success', text: '已应用' };
        dispatchHostMutation(
          key,
          { enabled: next },
          () => {
            hostState.draft[key] = next;
            hostState.saved[key] = next;
          },
          notice
        );
      }
      return;
    }

    if (e.target.closest('#hostResetMacBtn')) {
      const minMac = '00-15-5D-01-00-00';
      const maxMac = '00-15-5D-01-FF-FF';
      dispatchHostMutation(
        'macRange',
        { minMac, maxMac },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        },
        { severity: 'success', text: '已恢复默认 MAC 地址池。' }
      );
      return;
    }

    if (e.target.closest('#hostSaveMacBtn')) {
      const norm = (v) => String(v || '').trim().toUpperCase().replace(/:/g, '-');
      const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
      const minMac = norm(hostState.draft.macMin);
      const maxMac = norm(hostState.draft.macMax);
      if (!macRe.test(minMac) || !macRe.test(maxMac)) {
        hostState.notice = {
          severity: 'error',
          text: 'MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）。'
        };
        renderHostPage();
        return;
      }
      if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
        hostState.notice = {
          severity: 'error',
          text: 'MAC 地址范围无效：起始地址不能大于结束地址。'
        };
        renderHostPage();
        return;
      }
      dispatchHostMutation(
        'macRange',
        { minMac, maxMac },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        },
        { severity: 'success', text: '全局动态 MAC 地址池已更新。' }
      );
      return;
    }
  });

  if (typeof document !== 'undefined') {
    document.addEventListener('click', (e) => {
      if (hostState.switchComboOpen && !e.target.closest('[data-sw-combo]')) {
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
      }
    });
    document.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape') return;
      if (hostState.switchComboOpen) {
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }
      if (hostState.topoInspector) {
        if (hostState.topoInspector.kind === 'switch' && hostState.topoInspector.switchId) {
          delete hostState.switchEditDrafts[hostState.topoInspector.switchId];
        }
        hostState.topoInspector = null;
        hostState.selectedTopoNode = null;
        hostState.switchDeleteConfirmId = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      if (hostState.topoFullscreen) {
        hostState.topoFullscreen = false;
        hostState.topoAutoFit = true;
        renderHostPage();
      }
    });
  }

  if (typeof window !== 'undefined') {
    window.addEventListener('resize', () => {
      if (hostState.activeTab === 'overview' && hostState.overviewResource === 'net') {
        syncHostTopoViewport(page, Boolean(hostState.topoAutoFit));
      }
    });
  }

  function bindSwitchWorkspaceEvents(rootEl) {
    if (!rootEl || rootEl.dataset.swBound === 'true') return;
    rootEl.dataset.swBound = 'true';

    rootEl.addEventListener('click', (e) => {
      if (e.target.closest('#hostNoticeDetailsBtn')) {
      const modal = document.getElementById('vmNoticeDetailsModal');
      const titleEl = document.getElementById('vmNoticeDetailsTitle');
      const textEl = document.getElementById('vmNoticeDetailsText');
      if (titleEl) titleEl.textContent = '详细信息';
      if (textEl) textEl.textContent = String(hostState.notice?.text || '');
      if (modal) modal.hidden = false;
      return;
    }
    if (e.target.closest('#hostNoticeCloseBtn')) {
        hostState.notice = null;
        renderHostAndNetworkPages();
        return;
      }

      const comboTrigger = e.target.closest('[data-sw-combo-trigger]');
      if (comboTrigger && !comboTrigger.disabled) {
        e.stopPropagation();
        const key = comboTrigger.getAttribute('data-sw-combo-trigger');
        hostState.switchComboOpen = hostState.switchComboOpen === key ? null : key;
        renderHostAndNetworkPages();
        return;
      }

      const createUpstreamOpt = e.target.closest('[data-sw-create-upstream-opt]');
      if (createUpstreamOpt) {
        hostState.switchCreateDraft.upstream = createUpstreamOpt.getAttribute('data-sw-create-upstream-opt') || '';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const editUpstreamOpt = e.target.closest('[data-sw-edit-upstream-opt]');
      if (editUpstreamOpt) {
        const card = editUpstreamOpt.closest('[data-sw-edit-target]');
        const id = card?.getAttribute('data-sw-edit-target');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          getSwitchDraftFor(sw).upstream = editUpstreamOpt.getAttribute('data-sw-edit-upstream-opt') || '';
        }
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const swSelectBtn = e.target.closest('[data-sw-select]');
      if (swSelectBtn) {
        hostState.selectedSwitchId = swSelectBtn.getAttribute('data-sw-select');
        hostState.switchViewMode = 'detail';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-open-policy]')) {
        hostState.switchViewMode = 'policy';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-open-create]')) {
        hostState.switchViewMode = 'create';
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        resetSwitchCreateDraft('Bridge');
        renderHostAndNetworkPages();
        requestAnimationFrame(() => {
          const input = rootEl.querySelector('#hostSwCreateNameInput');
          input?.focus();
          input?.select();
        });
        return;
      }

      if (e.target.closest('[data-sw-create-cancel]')) {
        hostState.switchViewMode = 'detail';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      const createModeBtn = e.target.closest('[data-sw-create-mode]');
      if (createModeBtn) {
        const nextMode = createModeBtn.getAttribute('data-sw-create-mode') || 'Bridge';
        const avail = getAvailableUpstreamNics(nextMode, null);
        hostState.switchCreateDraft.mode = nextMode;
        hostState.switchCreateDraft.upstream = avail[0]?.description || '';
        hostState.switchCreateDraft.allowManagementOs = nextMode === 'Bridge' || nextMode === 'NAT';
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-create-mgmt]')) {
        hostState.switchCreateDraft.allowManagementOs = !hostState.switchCreateDraft.allowManagementOs;
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-create-submit]')) {
        const draft = hostState.switchCreateDraft;
        const v = validateSwitchConfig(draft, { isCreate: true });
        if (!v.valid) {
          hostState.notice = { severity: 'error', text: v.error };
          renderHostAndNetworkPages();
          return;
        }
        const swName = String(draft.name || '').trim();
        const mode = draft.mode;
        const newId = `sw-custom-${Date.now()}`;
        const allowMgmt = mode === 'Bridge' || mode === 'NAT';
        const upstreamNic = (hostState.nics || []).find(
          (n) => n && (n.description === draft.upstream || n.name === draft.upstream)
        ) || null;
        dispatchHostMutation(
          'createSwitch',
          { name: swName, mode, upstream: upstreamNic, upstreamId: upstreamNic?.id || null, allowManagementOs: allowMgmt },
          () => {
            const newSw = {
              id: newId,
              name: swName,
              provider: 'WMI',
              switchKind: mode === 'Bridge' ? 'External' : allowMgmt ? 'Internal' : 'Private',
              mode,
              natEngine: mode === 'NAT' ? 'IcsShared' : 'None',
              subnetPrefix: mode === 'NAT' ? '192.168.137.0/24' : null,
              allowManagementOs: allowMgmt,
              upstream:
                mode === 'Bridge'
                  ? draft.upstream
                  : mode === 'NAT'
                    ? draft.upstream || '宿主 ICS 共享出口转发'
                    : allowMgmt
                      ? '宿主与虚拟机二层互通'
                      : '仅虚拟机之间二层互通',
              hostIpv4: mode === 'NAT' ? '192.168.137.1' : allowMgmt ? '192.168.1.120' : '',
              sendRate: '0 Kbps',
              recvRate: '0 Kbps',
              sendPts: [0, 0, 0, 0, 0, 0, 0],
              recvPts: [0, 0, 0, 0, 0, 0, 0],
              endpoints: [],
              expanded: true
            };
            hostState.switches.forEach((s) => { s.expanded = false; });
            hostState.switches.unshift(newSw);
            hostState.selectedSwitchId = newId;
            hostState.switchViewMode = 'detail';
            if (hostState.topoInspector?.kind === 'create-switch') {
              hostState.topoInspector = { kind: 'switch', switchId: newId };
              hostState.selectedTopoNode = `sw:${newId}`;
              hostState.topoRightInset = 316;
            }
          },
          { severity: 'success', text: `已创建虚拟交换机“${swName}”` },
          () => {
            hostState.switchViewMode = 'detail';
            const created = (hostState.switches || []).find((s) => s.name === swName);
            if (created) {
              hostState.selectedSwitchId = created.id;
              if (hostState.topoInspector?.kind === 'create-switch') {
                hostState.topoInspector = { kind: 'switch', switchId: created.id };
                hostState.selectedTopoNode = `sw:${created.id}`;
                hostState.topoRightInset = 316;
              }
            } else if (hostState.topoInspector?.kind === 'create-switch') {
              hostState.topoInspector = null;
              hostState.topoRightInset = 0;
            }
          }
        );
        return;
      }

      const editModeBtn = e.target.closest('[data-sw-edit-mode]');
      if (editModeBtn && !editModeBtn.disabled) {
        const [id, nextMode] = (editModeBtn.getAttribute('data-sw-edit-mode') || '').split(':');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          const draft = getSwitchDraftFor(sw);
          draft.mode = nextMode;
          const avail = getAvailableUpstreamNics(nextMode, sw.id);
          if (!avail.some((n) => n.description === draft.upstream)) {
            draft.upstream = avail[0]?.description || '';
          }
          if (nextMode === 'NAT') draft.allowManagementOs = true;
          else if (nextMode === 'Bridge' && sw.mode !== 'Bridge') draft.allowManagementOs = true;
          else draft.allowManagementOs = Boolean(sw.allowManagementOs);
          renderHostAndNetworkPages();
        }
        return;
      }

      const editMgmtSw = e.target.closest('[data-sw-edit-mgmt]');
      if (editMgmtSw && !editMgmtSw.classList.contains('disabled')) {
        const id = editMgmtSw.getAttribute('data-sw-edit-mgmt');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          const draft = getSwitchDraftFor(sw);
          draft.allowManagementOs = !draft.allowManagementOs;
          renderHostAndNetworkPages();
        }
        return;
      }

      const discardBtn = e.target.closest('[data-sw-edit-discard]');
      if (discardBtn) {
        const id = discardBtn.getAttribute('data-sw-edit-discard');
        if (id) delete hostState.switchEditDrafts[id];
        renderHostAndNetworkPages();
        return;
      }

      const saveBtn = e.target.closest('[data-sw-edit-save]');
      if (saveBtn && !saveBtn.disabled) {
        const id = saveBtn.getAttribute('data-sw-edit-save');
        const sw = hostState.switches.find((x) => x.id === id);
        if (!sw || getSwitchReadOnlyReason(sw)) return;
        const draft = getSwitchDraftFor(sw);
        const v = validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
        if (!v.valid) {
          hostState.notice = { severity: 'error', text: v.error };
          renderHostAndNetworkPages();
          return;
        }
        const trimmedName = String(draft.name ?? sw.name ?? '').trim();
        const nameChanged = trimmedName !== String(sw.name || '');
        const keepWinNat = sw.natEngine === 'WinNat' && draft.mode === 'NAT';
        const configChanged =
          draft.mode !== (sw.mode || 'Isolated') ||
          (!keepWinNat && (draft.mode === 'Bridge' || draft.mode === 'NAT') && String(draft.upstream || '') !== String(sw.upstream || ''));
        const targetMgmt =
          draft.mode === 'NAT'
            ? true
            : draft.mode === 'Bridge' && sw.mode !== 'Bridge'
              ? true
              : Boolean(draft.allowManagementOs ?? sw.allowManagementOs);
        const upstreamNic = (hostState.nics || []).find(
          (n) => n && (n.description === draft.upstream || n.name === draft.upstream)
        ) || null;
        dispatchHostMutation(
          'updateSwitch',
          {
            id: sw.id,
            name: trimmedName,
            nameChanged,
            configChanged: configChanged || targetMgmt !== Boolean(sw.allowManagementOs),
            mode: draft.mode,
            upstream: upstreamNic,
            upstreamId: upstreamNic?.id || null,
            allowManagementOs: targetMgmt
          },
          () => {
            sw.name = trimmedName;
            if (configChanged || targetMgmt !== Boolean(sw.allowManagementOs)) {
              sw.mode = draft.mode;
              sw.allowManagementOs = targetMgmt;
              sw.switchKind = sw.mode === 'Bridge' ? 'External' : sw.allowManagementOs ? 'Internal' : 'Private';
              sw.natEngine = sw.mode === 'NAT' ? 'IcsShared' : 'None';
              sw.subnetPrefix = sw.mode === 'NAT' ? '192.168.137.0/24' : null;
              sw.upstream =
                sw.mode === 'Bridge'
                  ? draft.upstream
                  : sw.mode === 'NAT'
                    ? draft.upstream || '宿主 ICS 共享出口转发'
                    : sw.allowManagementOs
                      ? '宿主与虚拟机二层互通'
                      : '仅虚拟机之间二层互通';
            }
            delete hostState.switchEditDrafts[sw.id];
            syncSwitchEndpointsFromAdapters();
          },
          { severity: 'success', text: '已保存' },
          () => {
            delete hostState.switchEditDrafts[sw.id];
          }
        );
        return;
      }

      const delAskBtn = e.target.closest('[data-sw-delete-ask]');
      if (delAskBtn) {
        hostState.switchDeleteConfirmId = delAskBtn.getAttribute('data-sw-delete-ask');
        renderHostAndNetworkPages();
        return;
      }

      if (e.target.closest('[data-sw-delete-cancel]')) {
        hostState.switchDeleteConfirmId = null;
        renderHostAndNetworkPages();
        return;
      }

      const delConfirmBtn = e.target.closest('[data-sw-delete-confirm]');
      if (delConfirmBtn) {
        const id = delConfirmBtn.getAttribute('data-sw-delete-confirm');
        const idx = hostState.switches.findIndex((x) => x.id === id);
        if (idx >= 0 && !isHcnSwitch(hostState.switches[idx])) {
          const removedName = hostState.switches[idx].name;
          dispatchHostMutation(
            'deleteSwitch',
            { id },
            () => {
              hostState.switches.splice(idx, 1);
              delete hostState.switchEditDrafts[id];
              hostState.switchDeleteConfirmId = null;
              hostState.selectedSwitchId = hostState.switches[Math.min(idx, hostState.switches.length - 1)]?.id || null;
              syncSwitchEndpointsFromAdapters();
              if (hostState.topoInspector?.switchId === id) {
                hostState.topoInspector = null;
                hostState.selectedTopoNode = null;
                hostState.topoRightInset = 0;
              }
            },
            { severity: 'success', text: `已删除虚拟交换机“${removedName}”` },
            () => {
              delete hostState.switchEditDrafts[id];
              hostState.switchDeleteConfirmId = null;
              if (hostState.selectedSwitchId === id) {
                hostState.selectedSwitchId = hostState.switches[0]?.id || null;
              }
              if (hostState.topoInspector?.switchId === id) {
                hostState.topoInspector = null;
                hostState.selectedTopoNode = null;
                hostState.topoRightInset = 0;
              }
            }
          );
        }
        return;
      }

      if (rootEl.id === 'pageNetwork') {
        if (e.target.closest('#hostResetMacBtn')) {
          const minMac = '00-15-5D-01-00-00';
          const maxMac = '00-15-5D-01-FF-FF';
          dispatchHostMutation(
            'macRange',
            { minMac, maxMac },
            () => {
              hostState.draft.macMin = minMac;
              hostState.draft.macMax = maxMac;
              applyKeys(['macMin', 'macMax']);
            },
            { severity: 'success', text: '已恢复默认 MAC 地址池。' }
          );
          return;
        }
        if (e.target.closest('#hostSaveMacBtn')) {
          const norm = (v) => String(v || '').trim().toUpperCase().replace(/:/g, '-');
          const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
          const minMac = norm(hostState.draft.macMin);
          const maxMac = norm(hostState.draft.macMax);
          if (!macRe.test(minMac) || !macRe.test(maxMac)) {
            hostState.notice = {
              severity: 'error',
              text: 'MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）。'
            };
            renderHostAndNetworkPages();
            return;
          }
          if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
            hostState.notice = {
              severity: 'error',
              text: 'MAC 地址范围无效：起始地址不能大于结束地址。'
            };
            renderHostAndNetworkPages();
            return;
          }
          dispatchHostMutation(
            'macRange',
            { minMac, maxMac },
            () => {
              hostState.draft.macMin = minMac;
              hostState.draft.macMax = maxMac;
              applyKeys(['macMin', 'macMax']);
            },
            { severity: 'success', text: '全局动态 MAC 地址池已更新。' }
          );
          return;
        }
      }
    });

    rootEl.addEventListener('change', (e) => {
      if (e.target.matches('[data-sw-create-upstream]')) {
        hostState.switchCreateDraft.upstream = e.target.value;
        renderHostAndNetworkPages();
        return;
      }
      if (e.target.matches('[data-sw-edit-upstream]')) {
        const id = e.target.getAttribute('data-sw-edit-upstream');
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw && !getSwitchReadOnlyReason(sw)) {
          getSwitchDraftFor(sw).upstream = e.target.value;
          renderHostAndNetworkPages();
        }
      }
    });

    rootEl.addEventListener('input', (e) => {
      if (e.target.id === 'hostSwCreateNameInput') {
        hostState.switchCreateDraft.name = e.target.value;
        const v = validateSwitchConfig(hostState.switchCreateDraft, { isCreate: true });
        const submitBtn = rootEl.querySelector('#hostSwCreateSubmitBtn');
        const errBox = rootEl.querySelector('#hostSwCreateError');
        const errText = rootEl.querySelector('#hostSwCreateErrorText');
        if (submitBtn) submitBtn.disabled = !v.valid;
        if (errBox) errBox.hidden = !v.error;
        if (errText) errText.textContent = v.error;
        return;
      }
      if (e.target.id === 'hostSwEditNameInput') {
        const swId = e.target.getAttribute('data-sw-edit-name');
        const sw = (hostState.switches || []).find((x) => x.id === swId);
        if (!sw) return;
        const draft = getSwitchDraftFor(sw);
        draft.name = e.target.value;
        const v = validateSwitchConfig(draft, { isCreate: false, targetId: sw.id, targetSwitch: sw });
        const dirty = isSwitchDraftDirty(sw);
        const saveBtn = rootEl.querySelector('#hostSwEditSaveBtn');
        const errBox = rootEl.querySelector('#hostSwEditError');
        const errText = rootEl.querySelector('#hostSwEditErrorText');
        if (saveBtn) saveBtn.disabled = !(dirty && v.valid);
        if (errBox) errBox.hidden = !v.error;
        if (errText) errText.textContent = v.error;
        return;
      }
      if (e.target.id === 'hostSwSearchInput') {
        hostState.switchSearch = e.target.value;
        const listEl = rootEl.querySelector('.host-sw-list-scroll');
        if (listEl) {
          const q = String(hostState.switchSearch || '').trim().toLowerCase();
          const all = hostState.switches || [];
          const filtered = q
            ? all.filter(
                (s) =>
                  String(s.name || '').toLowerCase().includes(q) ||
                  String(s.upstream || '').toLowerCase().includes(q) ||
                  String(getSwitchModeLabel(s)).toLowerCase().includes(q)
              )
            : all;
          listEl.innerHTML = filtered.length
            ? filtered
                .map((sw) => {
                  const isSel = hostState.switchViewMode === 'detail' && hostState.selectedSwitchId === sw.id;
                  const eng = getSwitchEngineBadge(sw);
                  const dirtyDot = isSwitchDraftDirty(sw) ? '<span class="host-sw-item-dot" title="有未保存更改"></span>' : '';
                  return `
                    <button type="button" class="host-sw-list-item ${isSel ? 'selected' : ''}" data-sw-select="${esc(sw.id)}">
                      <div class="host-sw-item-top">
                        <span class="host-sw-item-icon ${getSwitchModeToneClass(sw)}"><span class="fi">&#xE774;</span></span>
                        <span class="host-sw-item-name" title="${esc(sw.name)}">${esc(sw.name)}</span>
                        ${dirtyDot}
                      </div>
                      <div class="host-sw-item-bottom">
                        <div class="host-sw-item-badges">
                          <span class="host-sw-pill is-sm ${getSwitchModeToneClass(sw)}">${esc(getSwitchModeLabel(sw))}</span>
                          ${eng ? `<span class="host-sw-pill is-sm is-engine">${esc(eng)}</span>` : ''}
                        </div>
                        <span class="host-sw-item-count">${sw.endpoints.length} 台 VM</span>
                      </div>
                    </button>
                  `;
                })
                .join('')
            : `<div class="host-sw-list-empty">${q ? '没有匹配的虚拟交换机' : '暂无交换机'}</div>`;
        }
        return;
      }
      if (rootEl.id === 'pageNetwork' && (e.target.id === 'hostMacMinInput' || e.target.id === 'hostMacMaxInput')) {
        if (e.target.id === 'hostMacMinInput') hostState.draft.macMin = e.target.value;
        else hostState.draft.macMax = e.target.value;
        const dirty = isGroupDirty(['macMin', 'macMax']);
        const isDefaultMac =
          hostState.draft.macMin === '00-15-5D-01-00-00' &&
          hostState.draft.macMax === '00-15-5D-01-FF-FF' &&
          hostState.saved.macMin === '00-15-5D-01-00-00' &&
          hostState.saved.macMax === '00-15-5D-01-FF-FF';
        const saveMacBtn = rootEl.querySelector('#hostSaveMacBtn');
        const resetMacBtn = rootEl.querySelector('#hostResetMacBtn');
        if (saveMacBtn) saveMacBtn.disabled = !dirty;
        if (resetMacBtn) resetMacBtn.disabled = isDefaultMac;
      }
    });
  }

  bindSwitchWorkspaceEvents(page);

  page.addEventListener('input', (e) => {
    if (e.target.id === 'hostDefaultVmPathInput') {
      hostState.draft.defaultVmPath = e.target.value;
      const savePathBtn = page.querySelector('#hostSaveVmPathBtn');
      if (savePathBtn) {
        const trimmed = String(e.target.value || '').trim();
        savePathBtn.disabled = !trimmed || trimmed === String(hostState.saved.defaultVmPath || '').trim();
      }
      return;
    }
    if (e.target.id === 'hostMacMinInput' || e.target.id === 'hostMacMaxInput') {
      if (e.target.id === 'hostMacMinInput') hostState.draft.macMin = e.target.value;
      else hostState.draft.macMax = e.target.value;
      const dirty = isGroupDirty(['macMin', 'macMax']);
      const isDefaultMac =
        hostState.draft.macMin === '00-15-5D-01-00-00' &&
        hostState.draft.macMax === '00-15-5D-01-FF-FF' &&
        hostState.saved.macMin === '00-15-5D-01-00-00' &&
        hostState.saved.macMax === '00-15-5D-01-FF-FF';
      const saveMacBtn = page.querySelector('#hostSaveMacBtn');
      const resetMacBtn = page.querySelector('#hostResetMacBtn');
      if (saveMacBtn) saveMacBtn.disabled = !dirty;
      if (resetMacBtn) resetMacBtn.disabled = isDefaultMac;
    }
  });

  renderHostPage();
}

export function getHostDefaultVmPath() {
  return hostState?.draft?.defaultVmPath || hostState?.saved?.defaultVmPath || resolveInitialUnifiedVmPath();
}

export function setHostActionHandler(fn) {
  hostActionHandler = typeof fn === 'function' ? fn : null;
}

export function setHostFsPicker(fn) {
  hostFsPickerHandler = typeof fn === 'function' ? fn : null;
}

export function applyLiveHostSnapshot(snapshot) {
  if (!snapshot) return;
  hostState.isLive = true;
  hostState.networkIssue = snapshot.networkIssue || '';
  if (snapshot.sys) Object.assign(HOST_SYS, snapshot.sys);
  if (snapshot.saved) {
    Object.assign(hostState.saved, snapshot.saved);
    const vmPath = String(snapshot.saved.defaultVmPath || '').trim() || resolveInitialUnifiedVmPath();
    const vhdPath = String(snapshot.saved.defaultVhdPath || '').trim() || vmPath;
    hostState.saved.defaultVmPath = vmPath;
    hostState.saved.defaultVhdPath = vhdPath;
    hostState.draft = structuredClone(hostState.saved);
  }
  if (typeof snapshot.hyperVServiceState === 'string') hostState.hyperVServiceState = snapshot.hyperVServiceState;
  if (typeof snapshot.hyperVEnabled === 'boolean') hostState.hyperVEnabled = snapshot.hyperVEnabled;
  if (typeof snapshot.cpuVirtOk === 'boolean') hostState.cpuVirtOk = snapshot.cpuVirtOk;
  if (typeof snapshot.gpuPvOk === 'boolean') hostState.gpuPvOk = snapshot.gpuPvOk;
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
  if (page && !page.hidden) renderHostPage();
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
  if (page && !page.hidden) renderHostPage();
}

export function resetHostToDemo() {
  hostActionHandler = null;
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
  hostState.cpuVirtOk = DEMO_HOST_SNAPSHOT.cpuVirtOk;
  hostState.gpuPvOk = DEMO_HOST_SNAPSHOT.gpuPvOk;
  hostState.iommuOk = DEMO_HOST_SNAPSHOT.iommuOk;
  hostState.isWindowsServer = DEMO_HOST_SNAPSHOT.isWindowsServer;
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
