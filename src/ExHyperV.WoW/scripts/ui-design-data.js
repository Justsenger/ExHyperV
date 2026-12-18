import { t, tf, tk } from './i18n.js';
import { normalizeBinaryStorageUnitText } from './vm-conditions.js';
import { createFixtureTransport } from './fixture-transport.js';
export const OS_TYPES = [
  'Windows', 'Ubuntu', 'ArchLinux', 'Debian', 'CentOS', 'Kali', 'Linux', 'Android', 'ChromeOS', 'FydeOS',
  'MacOS', 'FreeBSD', 'OpenWrt', 'FnOS', 'iStoreOS', 'TrueNAS', 'Unraid', 'NixOS', 'Manjaro', 'LinuxMint',
  'Fedora', 'Deepin', 'openEuler', 'Kylin', 'openSUSE', 'RockyLinux', 'AlmaLinux', 'RHEL', 'Alpine',
  'Evernight Vista'
];

export const PAGE_TABS = [
  { key: 'overview', get title() { return t('性能'); }, titleEn: 'Performance', titleEnShort: 'Performance', glyph: '\uE9D9', fluent: false, rotate: 0, file: 'VmDashboardView.xaml + Monitoring.cs + Devices.cs' },
  { key: 'processor', title: 'CPU', titleEn: 'CPU', titleEnShort: 'CPU', glyph: '\uF58E', fluent: false, rotate: 90, file: 'Settings/VmProcessorSettingsView.cs + VmCpuAffinitySettingsView.cs' },
  { key: 'memory', get title() { return t('内存'); }, titleEn: 'Memory', titleEnShort: 'RAM', glyph: '\uEEA0', fluent: false, rotate: 0, file: 'Settings/VmMemorySettingsView.cs' },
  { key: 'devices', get title() { return t('设备'); }, titleEn: 'Devices', titleEnShort: 'Devices', glyph: '\uF0E2', fluent: false, rotate: 0, file: 'Settings/VmGpuSettingsView.cs + Storage + Network' },
  { key: 'checkpoints', get title() { return t('快照'); }, titleEn: 'Snapshots', titleEnShort: 'Snapshots', glyph: '\uE1DF', fluent: true, rotate: 0, file: 'Settings/VmCheckpointSettingsView.cs' },
  { key: 'advanced', get title() { return t('高级'); }, titleEn: 'Advanced', titleEnShort: 'Adv', glyph: '\uEC7A', fluent: false, rotate: 0, file: 'Settings/VmBootSettingsView.cs + Security + Console + Power + StoragePolicy' }
];

export const NPU_ICON_SVG_PATH =
  'M7 3.225 H17 A3.775 3.775 0 0 1 20.775 7 V17 A3.775 3.775 0 0 1 17 20.775 H7 A3.775 3.775 0 0 1 3.225 17 V7 A3.775 3.775 0 0 1 7 3.225 Z ' +
  'M7 4.775 A2.225 2.225 0 0 0 4.775 7 V17 A2.225 2.225 0 0 0 7 19.225 H17 A2.225 2.225 0 0 0 19.225 17 V7 A2.225 2.225 0 0 0 17 4.775 Z ' +
  'M8.225 4 L8.225 2 A0.775 0.775 0 0 1 9.775 2 L9.775 4 Z M14.225 4 L14.225 2 A0.775 0.775 0 0 1 15.775 2 L15.775 4 Z ' +
  'M20 8.225 L22 8.225 A0.775 0.775 0 0 1 22 9.775 L20 9.775 Z M20 14.225 L22 14.225 A0.775 0.775 0 0 1 22 15.775 L20 15.775 Z ' +
  'M15.775 20 L15.775 22 A0.775 0.775 0 0 1 14.225 22 L14.225 20 Z M9.775 20 L9.775 22 A0.775 0.775 0 0 1 8.225 22 L8.225 20 Z ' +
  'M4 15.775 L2 15.775 A0.775 0.775 0 0 1 2 14.225 L4 14.225 Z M4 9.775 L2 9.775 A0.775 0.775 0 0 1 2 8.225 L4 8.225 Z ' +
  'M12.765 6.875 C12.979 8.188 13.446 9.15 14.148 9.852 C14.85 10.554 15.812 11.021 17.125 11.235 A0.775 0.775 0 0 1 17.125 12.765 C15.812 12.979 14.85 13.446 14.148 14.148 C13.446 14.85 12.979 15.812 12.765 17.125 A0.775 0.775 0 0 1 11.235 17.125 C11.021 15.812 10.554 14.85 9.852 14.148 C9.15 13.446 8.188 12.979 6.875 12.765 A0.775 0.775 0 0 1 6.875 11.235 C8.188 11.021 9.15 10.554 9.852 9.852 C10.554 9.15 11.021 8.188 11.235 6.875 A0.775 0.775 0 0 1 12.765 6.875 Z ' +
  'M12 9.509 C11.718 10.047 11.366 10.53 10.948 10.948 C10.53 11.366 10.047 11.718 9.509 12 C10.047 12.282 10.53 12.634 10.948 13.052 C11.366 13.47 11.718 13.953 12 14.491 C12.282 13.953 12.634 13.47 13.052 13.052 C13.47 12.634 13.953 12.282 14.491 12 C13.953 11.718 13.47 11.366 13.052 10.948 C12.634 10.53 12.282 10.047 12 9.509 Z';

// 导航版与 AppVectorIcons.NpuNavigationGeometryMarkup 共用相同的轮廓。
const NPU_NAVIGATION_PATH =
  'M7 3.311 H17 A3.689 3.689 0 0 1 20.689 7 V17 A3.689 3.689 0 0 1 17 20.689 H7 A3.689 3.689 0 0 1 3.311 17 V7 A3.689 3.689 0 0 1 7 3.311 Z ' +
  'M7 4.689 A2.311 2.311 0 0 0 4.689 7 V17 A2.311 2.311 0 0 0 7 19.311 H17 A2.311 2.311 0 0 0 19.311 17 V7 A2.311 2.311 0 0 0 17 4.689 Z ' +
  'M8.311 4 L8.311 2 A0.689 0.689 0 0 1 9.689 2 L9.689 4 Z M14.311 4 L14.311 2 A0.689 0.689 0 0 1 15.689 2 L15.689 4 Z ' +
  'M20 8.311 L22 8.311 A0.689 0.689 0 0 1 22 9.689 L20 9.689 Z M20 14.311 L22 14.311 A0.689 0.689 0 0 1 22 15.689 L20 15.689 Z ' +
  'M15.689 20 L15.689 22 A0.689 0.689 0 0 1 14.311 22 L14.311 20 Z M9.689 20 L9.689 22 A0.689 0.689 0 0 1 8.311 22 L8.311 20 Z ' +
  'M4 15.689 L2 15.689 A0.689 0.689 0 0 1 2 14.311 L4 14.311 Z M4 9.689 L2 9.689 A0.689 0.689 0 0 1 2 8.311 L4 8.311 Z ' +
  'M12.68 6.389 C12.919 7.858 13.447 8.953 14.247 9.753 C15.047 10.553 16.142 11.081 17.611 11.32 A0.689 0.689 0 0 1 17.611 12.68 C16.142 12.919 15.047 13.447 14.247 14.247 C13.447 15.047 12.919 16.142 12.68 17.611 A0.689 0.689 0 0 1 11.32 17.611 C11.081 16.142 10.553 15.047 9.753 14.247 C8.953 13.447 7.858 12.919 6.389 12.68 A0.689 0.689 0 0 1 6.389 11.32 C7.858 11.081 8.953 10.553 9.753 9.753 C10.553 8.953 11.081 7.858 11.32 6.389 A0.689 0.689 0 0 1 12.68 6.389 Z ' +
  'M12 8.892 C11.674 9.589 11.249 10.206 10.727 10.727 C10.206 11.249 9.589 11.674 8.892 12 C9.589 12.326 10.206 12.751 10.727 13.273 C11.249 13.794 11.674 14.411 12 15.108 C12.326 14.411 12.751 13.794 13.273 13.273 C13.794 12.751 14.411 12.326 15.108 12 C14.411 11.674 13.794 11.249 13.273 10.727 C12.751 10.206 12.326 9.589 12 8.892 Z';

export function renderNpuNavigationIconSvg() {
  return renderNpuIconSvg(18, '', NPU_NAVIGATION_PATH);
}

export function renderNpuIconSvg(size = 16, extraClass = '', path = NPU_ICON_SVG_PATH) {
  const cls = extraClass ? ` class="${extraClass}"` : '';
  return `<svg${cls} width="${size}" height="${size}" viewBox="0 0 24 24" fill="currentColor" style="display:inline-block;flex-shrink:0;" aria-hidden="true"><path d="${path}"/></svg>`;
}

export const MERGED_SUBNAV_GROUPS = {
  devices: [
    { key: 'gpu', title: 'GPU', titleEn: 'GPU', titleEnShort: 'GPU', glyph: '\uF211', file: 'Settings/VmGpuSettingsView.cs + Workflow.cs + Decisions.cs' },
    { key: 'npu', title: 'NPU', titleEn: 'NPU', titleEnShort: 'NPU', customIcon: 'npu', file: 'Settings/VmGpuSettingsView.cs (NPU-PV)' },
    { key: 'storage', get title() { return t('存储'); }, titleEn: 'Storage', titleEnShort: 'Storage', glyph: '\uEDA2', file: 'Settings/VmStorageSettingsView.cs + Add.cs' },
    { key: 'network', get title() { return t('网络'); }, titleEn: 'Network', titleEnShort: 'Network', glyph: '\uE839', file: 'Settings/VmNetworkSettingsView.cs' },
    { key: 'pcie', title: 'PCIe', titleEn: 'PCIe', titleEnShort: 'PCIe', glyph: '\uF0F5', fluent: true, file: 'Settings/VmPcieSettingsView.cs' },
    { key: 'vtpm', title: 'vTPM', titleEn: 'vTPM', titleEnShort: 'TPM', glyph: '\uEAD1', fluent: true, file: 'Settings/VmSecuritySettingsView.cs' },
    { key: 'serial', get title() { return t('串口'); }, titleEn: 'Serial', titleEnShort: 'COM', glyph: '\uF6A3', fluent: true, file: 'Settings/VmSerialPortSettingsView.cs' },
    { key: 'usb', title: 'USB', titleEn: 'USB', glyph: '\uECF0', extension: true, dividerBefore: true, file: 'Settings/VmDeviceOperationsView.Usb.cs' },
    { key: 'camera', get title() { return t('摄像头'); }, titleEn: 'Camera', glyph: '\uE714', extension: true, file: 'Settings/VmDeviceOperationsView.cs' }
  ],
  advanced: [
    { key: 'power', get title() { return t('电源'); }, titleEn: 'Power', titleEnShort: 'Power', file: 'Settings/VmAdvancedSettingsView.cs' },
    { key: 'security', get title() { return t('安全'); }, titleEn: 'Security', titleEnShort: 'Security', file: 'Settings/VmSecuritySettingsView.cs' },
    { key: 'boot', get title() { return t('引导顺序'); }, titleEn: 'Boot Order', titleEnShort: 'Boot', file: 'Settings/VmBootSettingsView.cs' },
    { key: 'console', get title() { return t('控制台'); }, titleEn: 'Console', titleEnShort: 'Console', file: 'Settings/VmAdvancedSettingsView.cs' },
    { key: 'compat', get title() { return t('其他'); }, titleEn: 'Other', titleEnShort: 'Other', file: 'Settings/VmPcieSettingsView.cs + VmAdvancedSettingsView.cs' }
  ]
};

export function parseStorageSizeGb(sizeStr) {
  const raw = String(sizeStr || '').replace(/,/g, '').trim();
  if (!raw) return null;
  const match = raw.match(/(\d+(?:\.\d+)?)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB)/i);
  if (!match) {
    const numOnly = Number.parseFloat(raw);
    return Number.isFinite(numOnly) && numOnly > 0 ? numOnly : null;
  }
  const num = Number.parseFloat(match[1]);
  const unit = match[2].toUpperCase();
  if (!Number.isFinite(num) || num <= 0) return null;
  if (unit === 'TB' || unit === 'TIB') return num * 1024;
  if (unit === 'MB' || unit === 'MIB') return num / 1024;
  if (unit === 'KB' || unit === 'KIB') return num / (1024 * 1024);
  return num;
}

export function normalizeStorageVhdMeta(item) {
  const raw = String(item?.vhdType || item?.vhdFormat || '').trim();
  if (
    raw === 'Differencing' || raw.toLowerCase().includes('differencing') ||
    raw.includes('差异') ||
    raw.includes('差分') ||
    Boolean(item?.parentPath) ||
    /\.(avhdx|avhd)$/i.test(String(item?.path || item?.displayName || ''))
  ) {
    return { vhdType: 'Differencing', label: t('差异') };
  }
  if (raw === 'Fixed' || raw.toLowerCase().includes('fixed') || raw.includes('固定')) {
    return { vhdType: 'Fixed', label: t('固定大小') };
  }
  return { vhdType: 'Dynamic', label: t('动态扩展') };
}

export function formatVmSummaryConfigText(vm) {
  if (!vm) return '';
  const cores = Math.max(0, Number(vm.cores) || 0);
  const memNum = Number(vm.memoryGb) || 0;
  const memText = memNum >= 1
    ? `${Number.isInteger(memNum) ? memNum : memNum.toFixed(1)} GB`
    : memNum > 0
      ? `${Math.max(1, Math.round(memNum * 1024))} MB`
      : '0 GB';
  const disks = Array.isArray(vm.disks) ? vm.disks : [];
  const diskSpecs = disks
    .filter((d) => d && d.driveType !== 'DvdDrive')
    .map((d) => {
      const cap = String(d.capacityText || d.fileSizeText || '').trim();
      return cap && cap !== '--' ? normalizeBinaryStorageUnitText(cap) : '';
    })
    .filter(Boolean)
    .slice(0, 3);
  const parts = [tf('{0} 核', cores), memText];
  if (diskSpecs.length > 0) parts.push(diskSpecs.join(' + '));
  return parts.join(' / ');
}

export function storageItemsToVmDisks(items = [], prevDisks = []) {
  if (!Array.isArray(items)) return [];
  return items.map((item, idx) => {
    const prev =
      prevDisks.find((d) => d.key === item.id || (item.path && d.path === item.path)) ||
      prevDisks[idx] ||
      {};
    const isDvd = item.driveType === 'DvdDrive';
    const isPhysical = item.diskType === 'Physical';
    const vhdMeta = normalizeStorageVhdMeta(item);
    const slotLoc = `${item.controllerType || 'SCSI'} ${item.controllerNumber ?? 0}:${item.controllerLocation ?? idx}`;
    const extLabel = /\.vhd$/i.test(item.path || '') ? 'VHD' : 'VHDX';
    const capGb = parseStorageSizeGb(item.capacityText || item.sizeText) || 0;
    const fileGb = parseStorageSizeGb(item.sizeText) || 0;
    const ratio = capGb > 0 && fileGb > 0 ? Math.min(1, Math.max(0.002, fileGb / capGb)) : prev.ratio || 0.25;
    return {
      ...prev,
      key: item.id || prev.key || `disk-${idx}`,
      title: item.displayName ? t(item.displayName) : (isDvd ? t('光驱') : t('虚拟磁盘.vhdx')),
      subtitle: isDvd ? (item.hasIsoMedia ? t('ISO 映像') : t('空光驱')) : isPhysical ? t('物理直通') : tf('{0}磁盘', vhdMeta.label),
      driveType: item.driveType || 'HardDisk',
      diskType: item.diskType || 'Virtual',
      vhdType: isDvd ? 'ISO' : isPhysical ? 'Physical' : vhdMeta.vhdType,
      controllerType: item.controllerType || 'SCSI',
      controllerNumber: item.controllerNumber ?? 0,
      controllerLocation: item.controllerLocation ?? idx,
      controllerLoc: slotLoc,
      vhdFormat: isDvd || isPhysical ? prev.vhdFormat || '' : `${vhdMeta.vhdType === 'Fixed' ? t('固定') : vhdMeta.vhdType === 'Differencing' ? t('差异') : t('动态')} ${extLabel}`,
      glyph: isDvd ? '\uE958' : '\uEC59',
      fileSizeText: item.sizeText || prev.fileSizeText || '',
      capacityText: item.capacityText || item.sizeText || prev.capacityText || '',
      ratio,
      readRate: item.readRate || prev.readRate || '0 B/s',
      writeRate: item.writeRate || prev.writeRate || '0 B/s',
      readIops: item.readIops ?? prev.readIops ?? 0,
      writeIops: item.writeIops ?? prev.writeIops ?? 0,
      queueLength: item.queueLength ?? prev.queueLength ?? 0,
      diskNumber: item.diskNumber ?? prev.diskNumber,
      serialNumber: item.serialNumber ?? prev.serialNumber,
      physicalInfo: isPhysical
        ? item.physicalInfo || prev.physicalInfo || {
            model: item.displayName || `PhysicalDrive${item.diskNumber ?? idx}`,
            diskNumber: item.diskNumber ?? idx,
            serialNumber: item.serialNumber || '--',
            capacityText: item.sizeText || item.capacityText || '--',
            readRate: item.readRate || prev.readRate || '18.4 MB/s',
            writeRate: item.writeRate || prev.writeRate || '6.2 MB/s',
            readIops: item.readIops ?? 320,
            writeIops: item.writeIops ?? 84,
            queueLength: item.queueLength ?? 1
          }
        : undefined,
      isPassthroughStale: Boolean(item.isPassthroughStale),
      parentPath: item.parentPath || '',
      basePath: item.basePath || prev.basePath || '',
      diffDepth:
        item.diffDepth ??
        prev.diffDepth ??
        (vhdMeta.vhdType === 'Differencing' || Boolean(item.parentPath) || /\.(avhdx|avhd)$/i.test(item.path || '')
          ? 1
          : 0),
      hasIsoMedia: Boolean(item.hasIsoMedia),
      path: item.path || ''
    };
  });
}

export function formatNicMacColon(raw = '') {
  const clean = String(raw).replace(/[^0-9a-fA-F]/g, '').toUpperCase();
  if (clean.length === 12) {
    return clean.match(/.{1,2}/g).join(':');
  }
  return raw ? String(raw) : '';
}

export function createNicAdapterState(raw = {}, idx = 0) {
  const macRaw = raw.macAddress || raw.mac || `00:15:5D:01:2A:${(0x0b + idx).toString(16).toUpperCase().padStart(2, '0')}`;
  const isConnected = raw.isConnected !== undefined ? Boolean(raw.isConnected) : Boolean(raw.switchName || (raw.subtitle && raw.subtitle !== '未连接' && raw.subtitle !== t('未连接')));
  const switchName = isConnected ? String(raw.switchName || raw.subtitle || 'Default Switch') : '';
  return {
    id: raw.id || raw.key || `nic-${idx + 1}`,
    deviceId: raw.deviceId || raw.id || raw.key || `nic-${idx + 1}`,
    name: raw.name || raw.title || (idx === 0 ? t('网络适配器') : tf('网络适配器 {0}', idx + 1)),
    isLegacy: Boolean(raw.isLegacy),
    isConnected,
    switchName,
    macAddress: formatNicMacColon(macRaw),
    isStaticMac: Boolean(raw.isStaticMac),
    ipv4: Array.isArray(raw.ipv4) ? raw.ipv4 : raw.ipv4 ? [raw.ipv4] : ['172.24.118.94'],
    ipv6: Array.isArray(raw.ipv6) ? raw.ipv6 : raw.ipv6 ? [raw.ipv6] : ['fe80::215:5dff:fe01:2a0b'],
    vlanMode: raw.vlanMode || 'Off',
    accessVlanId: Number(raw.accessVlanId ?? 20),
    nativeVlanId: Number(raw.nativeVlanId ?? 1),
    trunkAllowedVlans: raw.trunkAllowedVlans || '10, 20, 30-40',
    pvlanMode: raw.pvlanMode || 'Isolated',
    pvlanPrimaryId: Number(raw.pvlanPrimaryId ?? 100),
    pvlanSecondaryId: Number(raw.pvlanSecondaryId ?? 101),
    bandwidthLimitMbps: Number(raw.bandwidthLimitMbps ?? 0),
    stormLimit: Number(raw.stormLimit ?? 0),
    macSpoofing: Boolean(raw.macSpoofing),
    dhcpGuard: Boolean(raw.dhcpGuard),
    routerGuard: Boolean(raw.routerGuard),
    teamingAllowed: Boolean(raw.teamingAllowed),
    monitorMode: raw.monitorMode || 'None',
    vmqEnabled: raw.vmqEnabled !== undefined ? Boolean(raw.vmqEnabled) : true,
    sriovEnabled: Boolean(raw.sriovEnabled),
    ipsecOffloadEnabled: raw.ipsecOffloadEnabled !== undefined ? Boolean(raw.ipsecOffloadEnabled) : true,
    expanded: idx === 0,
    activeSubTab: 'connection',
    advDrawerOpen: false
  };
}

export function networkItemsToVmAdapters(list = [], prevList = []) {
  return (Array.isArray(list) ? list : []).map((nic, i) => {
    const prev = prevList.find((a) => a.key === (nic.id || nic.key)) || prevList[i] || {};
    const connected = Boolean(nic.isConnected);
    const macVal = String(nic.macAddress ?? nic.mac ?? prev.mac ?? '').replace(/[^0-9A-Fa-f]/g, '');
    return {
      ...prev,
      key: nic.id || nic.key || `net-${i}`,
      id: nic.id || nic.key || prev.id || `net-${i}`,
      deviceId: nic.deviceId || nic.id || nic.key || prev.deviceId || `net-${i}`,
      title: nic.name || nic.title || prev.title || t('网络适配器'),
      isLegacy: Boolean(nic.isLegacy ?? prev.isLegacy),
      isConnected: connected,
      subtitle: connected ? (nic.switchName || nic.subtitle || t('虚拟交换机')) : t('未连接'),
      mac: macVal || prev.mac || ''
    };
  });
}

export const BASE_DEMO_VM_TEMPLATES = [
  {
    id: 'vm-test',
    guid: '7A9C4E12-8B3F-4D21-9E6A-0F1B2C3D4E5F',
    deviceGrants: ['camera', 'usb'],
    name: 'test',
    osImage: '/ui-design/os/Windows.svg',
    running: false,
    state: 'PoweredOff',
    stateRaw: 'PoweredOff',
    stateText: tk('已关机'),
    uptime: '00:00:00',
    liveUptime: '00:18:42',
    cores: 12,
    memoryGb: 2.0,
    usedMemoryGb: 1.4,
    configText: tk('12 核 / 2 GB / 128 GB + 128 GB + 1,863.0 GB'),
    generation: 2,
    gen: 2,
    generationText: '',
    versionText: tk('版本 12.3'),
    osText: 'Windows',
    gpuText: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    ipWhenRunning: '172.24.118.94',
    ipv6WhenRunning: 'fe80::215:5dff:fe01:2a0b',
    gpus: [
      {
        key: 'gpu-0',
        deviceKind: 'gpu',
        title: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
        manu: 'Qualcomm Incorporated',
        vendor: 'Qualcomm Incorporated',
        memoryText: '128 MB',
        sharedMemoryText: '7.8 GB',
        memoryUsedText: '1.1 GB',
        driverVersion: '31.0.170.0',
        instanceId: 'ACPI\\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\\0'
      },
      {
        key: 'npu-0',
        deviceKind: 'npu',
        title: 'Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU',
        manu: 'Qualcomm Technologies, Inc.',
        vendor: 'Qualcomm Technologies, Inc.',
        memoryText: '--',
        sharedMemoryText: '7.8 GB',
        memoryUsedText: '128 MB',
        driverVersion: '30.0.225.10000',
        instanceId: 'ACPI\\QCOM0D0A\\2&DABA3FF&0'
      }
    ],
    disks: [
      {
        key: 'disk-0',
        title: tk('新建虚拟磁盘.vhdx'),
        subtitle: tk('动态磁盘'),
        controllerLoc: 'SCSI 0:0',
        vhdFormat: tk('动态 VHDX'),
        glyph: '\uEC59',
        fileSizeText: '196 MB',
        capacityText: '128 GB',
        shrinkFloorGb: 64,
        partitionMode: 'ntfs',
        ratio: 0.002,
        readRate: '1.2 MB/s',
        writeRate: '420 KB/s',
        readIops: 142,
        writeIops: 38,
        queueLength: 1,
        path: tk('C:\\Users\\saniye\\Downloads\\vms\\新建虚拟磁盘.vhdx'),
        physicalInfo: {
          model: 'WDC SN850X 1000GB',
          diskNumber: 2,
          serialNumber: 'WD-WCC6Y4K8921A',
          capacityText: '1.0 TB',
          readRate: '24.6 MB/s',
          writeRate: '8.4 MB/s',
          readIops: 410,
          writeIops: 96,
          queueLength: 2
        }
      },
      {
        key: 'disk-1',
        title: 'test.vhdx',
        subtitle: tk('动态磁盘'),
        controllerLoc: 'SCSI 0:1',
        vhdFormat: tk('固定 VHDX'),
        glyph: '\uEC59',
        fileSizeText: '52.5 GB',
        capacityText: '128 GB',
        ratio: 0.41,
        readRate: '3.8 MB/s',
        writeRate: '1.1 MB/s',
        readIops: 86,
        writeIops: 24,
        queueLength: 0,
        path: 'D:\\Hyper-V\\Virtual Hard Disks\\test.vhdx'
      }
    ],
    adapters: [
      {
        key: 'net-0',
        title: tk('网络适配器'),
        subtitle: 'Default Switch',
        mac: '00155D012A0B'
      }
    ]
  },
  {
    id: 'vm-win11-arm64',
    guid: 'A4C18E09-5D72-4F8B-9124-6E30B7C54A18',
    deviceGrants: ['usb'],
    name: 'Windows11-ARM64',
    osImage: '/ui-design/os/Windows.svg',
    running: false,
    state: 'PoweredOff',
    stateRaw: 'PoweredOff',
    stateText: tk('已关机'),
    uptime: '00:00:00',
    liveUptime: '02:14:38',
    cores: 8,
    memoryGb: 8.0,
    usedMemoryGb: 4.6,
    configText: tk('8 核 / 8 GB / 128 GB'),
    generation: 2,
    gen: 2,
    generationText: '',
    versionText: tk('版本 12.3'),
    osText: 'Windows',
    gpuText: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    ipWhenRunning: '172.24.118.108',
    ipv6WhenRunning: 'fe80::215:5dff:fe2a:9f0c',
    gpus: [
      {
        key: 'gpu-0',
        deviceKind: 'gpu',
        title: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
        manu: 'Qualcomm Incorporated',
        vendor: 'Qualcomm Incorporated',
        memoryText: '128 MB',
        sharedMemoryText: '7.8 GB',
        memoryUsedText: '1.1 GB',
        driverVersion: '31.0.170.0',
        instanceId: 'ACPI\\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\\0'
      },
      {
        key: 'npu-0',
        deviceKind: 'npu',
        title: 'Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU',
        manu: 'Qualcomm Technologies, Inc.',
        vendor: 'Qualcomm Technologies, Inc.',
        memoryText: '--',
        sharedMemoryText: '7.8 GB',
        memoryUsedText: '128 MB',
        driverVersion: '30.0.225.10000',
        instanceId: 'ACPI\\QCOM0D0A\\2&DABA3FF&0'
      }
    ],
    disks: [
      {
        key: 'disk-arm-0',
        title: 'Windows11-ARM64.vhdx',
        subtitle: tk('动态扩展磁盘'),
        controllerType: 'SCSI',
        controllerNumber: 0,
        controllerLocation: 0,
        controllerLoc: 'SCSI 0:0',
        vhdFormat: tk('动态 VHDX'),
        glyph: '\uEDA2',
        fileSizeText: '36.8 GB',
        capacityText: '128 GB',
        shrinkFloorGb: 128,
        partitionMode: 'ntfs',
        ratio: 0.287,
        readRate: '2.4 MB/s',
        writeRate: '640 KB/s',
        readIops: 96,
        writeIops: 28,
        path: 'D:\\Hyper-V\\Virtual Hard Disks\\Windows11-ARM64.vhdx'
      }
    ],
    storageItems: [
      {
        id: 'st-arm-0',
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: 'Dynamic',
        vhdFormat: tk('动态扩展'),
        displayName: 'Windows11-ARM64.vhdx',
        sizeText: '36.8 GB',
        capacityText: '128 GB',
        shrinkFloorGb: 128,
        partitionMode: 'ntfs',
        controllerType: 'SCSI',
        controllerNumber: 0,
        controllerLocation: 0,
        path: 'D:\\Hyper-V\\Virtual Hard Disks\\Windows11-ARM64.vhdx',
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      }
    ],
    adapters: [
      {
        key: 'net-arm-0',
        title: tk('网络适配器'),
        subtitle: 'Default Switch',
        mac: '00155D2A9F0C'
      }
    ]
  },
  {
    id: 'vm-win7-gen1',
    guid: '6F2E91B4-8C35-4A1D-B703-2D94E18F5C62',
    name: 'Win7-Gen1',
    osImage: '/ui-design/os/Windows.svg',
    running: false,
    state: 'PoweredOff',
    stateRaw: 'PoweredOff',
    stateText: tk('已关机'),
    uptime: '00:00:00',
    liveUptime: '00:42:15',
    cores: 4,
    memoryGb: 4.0,
    usedMemoryGb: 0.0,
    configText: tk('4 核 / 4 GB / 64 GB'),
    generation: 1,
    gen: 1,
    generationText: tk('第 1 代'),
    versionText: tk('版本 9.0'),
    osText: 'Windows',
    gpuText: tk('Microsoft 基本显示适配器'),
    ipWhenRunning: '172.24.118.132',
    ipv6WhenRunning: 'fe80::215:5dff:fe01:7101',
    gpus: [],
    disks: [
      {
        key: 'disk-gen1-0',
        title: 'Win7_SP1_x64.vhd',
        subtitle: tk('动态磁盘'),
        controllerType: 'IDE',
        controllerNumber: 0,
        controllerLocation: 0,
        controllerLoc: 'IDE 0:0',
        vhdFormat: tk('动态 VHD'),
        glyph: '\uEDA2',
        fileSizeText: '18.4 GB',
        capacityText: '64 GB',
        ratio: 0.287,
        readRate: '0 B/s',
        writeRate: '0 B/s',
        readIops: 0,
        writeIops: 0,
        queueLength: 0,
        path: 'D:\\Hyper-V\\Virtual Hard Disks\\Win7_SP1_x64.vhd'
      }
    ],
    storageItems: [
      {
        id: 'st-gen1-os',
        driveType: 'HardDisk',
        diskType: 'Virtual',
        vhdType: 'Dynamic',
        vhdFormat: tk('动态扩展'),
        displayName: 'Win7_SP1_x64.vhd',
        sizeText: '18.4 GB',
        capacityText: '64 GB',
        controllerType: 'IDE',
        controllerNumber: 0,
        controllerLocation: 0,
        path: 'D:\\Hyper-V\\Virtual Hard Disks\\Win7_SP1_x64.vhd',
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      },
      {
        id: 'st-gen1-dvd',
        driveType: 'DvdDrive',
        diskType: 'Empty',
        displayName: tk('光驱'),
        sizeText: '',
        controllerType: 'IDE',
        controllerNumber: 1,
        controllerLocation: 0,
        path: '',
        hasIsoMedia: false,
        isPassthroughStale: false,
        expanded: false
      }
    ],
    adapters: [
      {
        key: 'net-gen1-0',
        title: tk('网络适配器'),
        subtitle: 'Default Switch',
        mac: '00155D017101'
      }
    ]
  }
];

/* 1:1 VmProcessorSettingsView.cs (9 sections including VmCpuAffinitySettingsView) */
export const PROCESSOR_SECTIONS = [
  {
    get title() { return t('计算资源'); },
    titleEn: 'Compute',
    titleEnShort: 'Compute',
    kind: 'fields',
    fields: [
      { id: 'Count', get title() { return t('核心数 (vCPU)'); }, kind: 'stepper', value: '12', min: 1, max: 12, get desc() { return t('分给虚拟机的逻辑 CPU 数量'); } },
      { id: 'Reservation', get title() { return t('预留 (%)'); }, kind: 'stepper', value: '0', min: 0, max: 100, get desc() { return t('为虚拟机设定的最低处理器资源比例。'); } },
      { id: 'Limit', get title() { return t('限制 (%)'); }, kind: 'stepper', value: '100', min: 0, max: 100, get desc() { return t('为虚拟机设定的最高处理器资源比例。'); } },
      { id: 'RelativeWeight', get title() { return t('权重'); }, kind: 'stepper', value: '100', min: 1, max: 10000, get desc() { return t('多台虚拟机争抢处理器资源时的分配优先级。'); } }
    ]
  },
  {
    get title() { return t('核心绑定'); },
    titleEn: 'CPU Affinity',
    titleEnShort: 'Affinity',
    kind: 'affinity',
    cpuModel: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz',
    get desc() { return t('按住左键拖动可多选物理核。全部取消即恢复由系统自由调度。'); }
  },
  {
    get title() { return t('指令集能力'); },
    titleEn: 'Instruction Set',
    titleEnShort: 'Features',
    kind: 'fields',
    fields: [
      { id: 'ExposeVirtualizationExtensions', get title() { return t('嵌套虚拟化'); }, kind: 'toggle', value: true, get desc() { return t('允许在虚拟机内继续运行虚拟化层（如 Hyper-V、WSL 2 或安卓模拟器）。'); } },
      { id: 'CompatibilityForMigrationEnabled', get title() { return t('跨机迁移兼容'); }, kind: 'toggle', value: false, get desc() { return t('限制虚拟机可见的 CPU 指令集，以提高在不同宿主机间实时迁移的成功率。只在需把虚拟机热迁移到不同型号 CPU 的电脑时开启。'); } },
      { id: 'CompatibilityForMigrationMode', get title() { return t('迁移功能集'); }, kind: 'choice', value: 'MinimumFeatureSet', options: [['MinimumFeatureSet', tk('最小功能集')], ['CommonClusterFeatureSet', tk('群集共同功能集')]], get desc() { return t('选择固定的最小特征集，或群集节点共同支持的特征集'); } },
      { id: 'CompatibilityForOlderOperatingSystemsEnabled', get title() { return t('老旧系统兼容'); }, kind: 'toggle', value: false, get desc() { return t('限制向虚拟机暴露的处理器特性，用于兼容老旧操作系统（如 Windows NT 4.0）。'); } },
      { id: 'CpuBrandString', get title() { return t('自定义 CPU 名称'); }, kind: 'string', value: '', get desc() { return t('覆盖向虚拟机公开的 CPU 型号名称，留空则沿用宿主机型号。'); } }
    ]
  },
  {
    get title() { return t('CPU 拓扑'); },
    titleEn: 'Topology',
    titleEnShort: 'Topology',
    kind: 'fields',
    fields: [
      { id: 'SmtMode', get title() { return t('超线程'); }, kind: 'choice', value: 'Inherit', options: [['Inherit', tk('自动')], ['SingleThread', tk('关闭')], ['MultiThread', tk('开启')]], get desc() { return t('自动：跟随宿主机拓扑。\n关闭：每个虚拟核心 1 个线程。\n开启：每 2 个 vCPU 组成 1 个双线程核心。'); } },
      { id: 'MaxProcessorsPerNumaNode', get title() { return t('单节点最大核心数'); }, kind: 'stepper', value: '16', min: 1, max: 240, get desc() { return t('每个虚拟 NUMA 节点最多容纳的 vCPU 数量。数值越小，拆出的 NUMA 节点越多。'); } },
      { id: 'MaxNumaNodesPerSocket', get title() { return t('单插槽最大节点数'); }, kind: 'stepper', value: '1', min: 1, max: 64, get desc() { return t('每个虚拟 CPU 插槽最多容纳的 NUMA 节点数。数值越小，拆出的 CPU 插槽越多。'); } },
      { id: 'MaxProcessorCountPerL3', get title() { return t('单 L3 最大核心数'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 1, max: 240, get desc() { return t('每个虚拟 L3 缓存域最多容纳的 vCPU 数量，留空为自动。'); } },
      { id: 'MaxClusterCountPerSocket', get title() { return t('单插槽最大簇数'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 1, max: 8, get desc() { return t('每个虚拟 CPU 插槽最多包含的处理器簇数（1～8），留空为自动。'); } },
      { id: 'L3DistributionPolicy', get title() { return t('L3 处理器分布'); }, kind: 'choice', value: 'SmallToLarge', options: [['SmallToLarge', tk('由小到大')], ['LargeToSmall', tk('由大到小')], ['EvenSmallToLarge', tk('均匀小到大')], ['EvenLargeToSmall', tk('均匀大到小')]], get desc() { return t('当 vCPU 除不尽单 L3 最大核心数时（如 22 核按每 L3 最多 6 核分为 4 组）：\n由小到大：4, 6, 6, 6\n由大到小：6, 6, 6, 4\n均匀小到大：5, 5, 6, 6\n均匀大到小：6, 6, 5, 5'); } },
      { id: 'L3CacheWays', get title() { return t('L3 缓存路数'); }, kind: 'stepper', value: '0', min: 0, max: 1024, get desc() { return t('设置虚拟机读取到的 L3 缓存相联路数，0 表示默认（仅改变报告值，不分配物理缓存）。'); } }
    ]
  },
  {
    get title() { return t('中断控制'); },
    titleEn: 'Interrupts',
    titleEnShort: 'Interrupts',
    kind: 'fields',
    fields: [
      { id: 'ApicMode', get title() { return t('中断控制器模式'); }, kind: 'choice', value: 'Default', options: [['Default', tk('默认')], ['Legacy', tk('传统')], ['Apic', 'xAPIC'], ['X2Apic', 'x2APIC']], get desc() { return t('切换虚拟机的 APIC 中断控制器模式'); } },
      { id: 'LpiMode', get title() { return t('局部外设中断'); }, kind: 'choice', value: 'Default', options: [['Default', tk('默认')], ['Disabled', tk('禁用')], ['Enabled', tk('启用')]], get desc() { return t('设置虚拟机接收局部外设中断的方式'); } },
      { id: 'EnableHostResourceProtection', get title() { return t('主机资源保护'); }, kind: 'toggle', value: false, span2: true, get desc() { return t('当虚拟机持续占用过多资源时，限制它的 CPU 使用量，减少对宿主机和其他虚拟机的影响'); } }
    ]
  },
  {
    get title() { return t('性能监控'); },
    titleEn: 'Performance',
    titleEnShort: 'PerfMon',
    kind: 'fields',
    fields: [
      { id: 'AllowAcountMcount', get title() { return t('真实频率计数器'); }, kind: 'toggle', value: true, get desc() { return t('允许虚拟机读取实际与基准频率比值以正确显示主频'); } },
      { id: 'EnablePerfmonPmu', get title() { return t('硬件性能计数器（PMU）'); }, kind: 'toggle', value: false, get desc() { return t('允许虚拟机内的性能分析工具读取指令执行、缓存使用等数据'); } },
      { id: 'EnablePerfmonLbr', get title() { return t('分支跳转记录（LBR）'); }, kind: 'toggle', value: false, get desc() { return t('允许虚拟机内的性能分析工具读取最近的分支跳转记录，帮助找出耗时较多的代码'); } },
      { id: 'EnablePerfmonPebs', get title() { return t('精确事件采样（PEBS）'); }, kind: 'toggle', value: false, get desc() { return t('计数器溢出时记录精确指令地址与寄存器现场'); } },
      { id: 'EnablePerfmonIpt', get title() { return t('指令流跟踪（IPT）'); }, kind: 'toggle', value: false, get desc() { return t('硬件级连续记录指令执行流，用于深度追踪与调试'); } }
    ]
  },
  {
    get title() { return t('频率调节'); },
    titleEn: 'Frequency',
    titleEnShort: 'Freq',
    kind: 'fields',
    fields: [
      { id: 'PerfCpuFreqMinMhz', get title() { return t('最低频率（MHz）'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 0, max: 9000, get desc() { return t('限制处理器的最低运行频率，避免空闲降频过低导致唤醒卡顿。'); } },
      { id: 'PerfCpuFreqCapMhz', get title() { return t('最高频率（MHz）'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 0, max: 9000, get desc() { return t('限制处理器的最高运行频率，可用于控温或限制功耗。'); } },
      { id: 'PerfCpuFreqDesiredMhz', get title() { return t('目标频率（MHz）'); }, kind: 'stepper', value: '', placeholder: '3500', min: 0, max: 9000, get desc() { return t('固定频率模式下希望尽量维持的目标主频。'); } },
      { id: 'PerfCpuEnergyPerformancePreference', get title() { return t('性能倾向'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 0, max: 255, get desc() { return t('智能调频时的调度倾向（对应底层 EPP：性能优先=0，均衡=128，节能优先=255）。'); } },
      { id: 'PerfCpuAutonomousActivityWindow', get title() { return t('负载采样窗口'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 0, max: 10000, get desc() { return t('硬件评估负载变化的时间窗口原始值（一般保持自动即可）。'); } },
      { id: 'PerfCpuIgnoreHostMaxFrequency', get title() { return t('忽略宿主机频率限制'); }, kind: 'toggle', value: false, get desc() { return t('宿主机开启节能模式限频时，允许该虚拟机不受宿主机电源计划封顶（仍受物理极限约束）。'); } }
    ]
  },
  {
    get title() { return t('寻址与分页'); },
    titleEn: 'Addressing',
    titleEnShort: 'Paging',
    kind: 'fields',
    fields: [
      { id: 'PageShatterMode', get title() { return t('大页拆分缓解'); }, kind: 'choice', value: 'Default', options: [['Default', tk('默认')], ['AlwaysEnabled', tk('启用')], ['AlwaysDisabled', tk('禁用')]], get desc() { return t('针对部分老款 Intel CPU 取指缺陷（CVE-2018-12207）的安全缓解，防止虚拟机异常导致宿主机崩溃。保持“默认”即可由系统按 CPU 型号自动决定。'); } },
      { id: 'PhysicalAddressWidth', get title() { return t('物理地址位宽'); }, kind: 'stepper', value: '', get placeholder() { return t('自动'); }, min: 36, max: 52, get desc() { return t('限制虚拟机可见的物理地址总线位宽（决定内存与直通设备 MMIO 的寻址上限，如 40 位约 1 TB、48 位约 256 TB）。日常留空为自动即可。'); } }
    ]
  },
  {
    get title() { return t('安全隔离'); },
    titleEn: 'Isolation',
    titleEnShort: 'Isolation',
    kind: 'fields',
    fields: [
      { id: 'DisableSpeculationControls', get title() { return t('禁用推测执行控制'); }, kind: 'toggle', value: false, get desc() { return t('向虚拟机隐藏推测执行侧信道漏洞缓解控制能力。'); } },
      { id: 'HardwareIsolationExtensionsEnabled', get title() { return t('硬件隔离扩展'); }, kind: 'toggle', value: false, get desc() { return t('允许在虚拟机内嵌套运行硬件隔离子虚拟机'); } },
      { id: 'MaxHwIsolatedGuests', get title() { return t('硬件隔离虚拟机上限'); }, kind: 'stepper', value: '0', min: 0, max: 64, get desc() { return t('允许创建的硬件隔离虚拟机最大数量。'); } }
    ]
  }
];

/* 1:1 VmMemorySettingsView.cs (6 balanced sections) */
export const MEMORY_SECTIONS = [
  {
    get title() { return t('计算资源'); },
    titleEn: 'Compute',
    titleEnShort: 'Memory',
    fields: [
      { id: 'Startup', get title() { return t('启动内存'); }, kind: 'text', value: '2048', unit: 'MiB', get desc() { return t('为虚拟机分配的初始运行内存大小。'); } },
      { id: 'Weight', get title() { return t('内存权重'); }, kind: 'text', value: '5000', unit: '', get desc() { return t('多台虚拟机争抢内存时的分配优先级，数值越大优先级越高。'); } },
      { id: 'DynamicMemoryEnabled', get title() { return t('动态内存'); }, kind: 'toggle', value: false, get desc() { return t('允许 Hyper-V 在虚拟机运行时按实际负载动态增减内存。'); } },
      { id: 'Minimum', get title() { return t('最小内存'); }, kind: 'text', value: '512', unit: 'MiB', get desc() { return t('启用动态内存后，虚拟机运行时至少保留的内存量'); } },
      { id: 'Maximum', get title() { return t('最大内存'); }, kind: 'text', value: '16384', unit: 'MiB', get desc() { return t('启用动态内存后，虚拟机最多可使用的内存量'); } },
      { id: 'Buffer', get title() { return t('内存缓冲'); }, kind: 'text', value: '20', unit: '%', span2: true, get desc() { return t('在当前内存需求之上额外预留的缓冲比例，用于应对突发负载。'); } }
    ]
  },
  {
    get title() { return t('MMIO 空间'); },
    titleEn: 'MMIO Space',
    titleEnShort: 'MMIO',
    fields: [
      { id: 'LowSizeMiB', get title() { return t('32 位空间大小'); }, kind: 'text', value: '512', unit: 'MiB', get desc() { return t('4 GB 以下低位 MMIO 空间大小（MiB），供传统 32 位 PCI 设备映射使用。一般保持默认即可，过大可能挤占低地址可用内存。'); } },
      { id: 'HighSizeMiB', get title() { return t('64 位空间大小'); }, kind: 'text', value: '32768', unit: 'MiB', get desc() { return t('4 GB 以上高位 MMIO 空间大小（MiB），供 64 位 PCIe 设备使用。GPU 直通（DDA）等大显存设备资源不足时主要调大此项。'); } },
      { id: 'HighBaseMiB', get title() { return t('64 位空间起始地址'); }, kind: 'text', value: '65536', unit: 'MiB', get desc() { return t('4 GB 以上高位 MMIO 空间的起始物理地址偏移（MiB，1024² 字节），通常无需手动修改。'); } }
    ]
  },
  {
    get title() { return t('内存页管理'); },
    titleEn: 'Page Sizing',
    titleEnShort: 'Pages',
    fields: [
      { id: 'DynMemOperationAlignment', get title() { return t('动态内存操作对齐'); }, kind: 'choice', value: '1', trackWidth: 400, options: [['0', tk('禁用')], ['1', tk('标准')], ['2', tk('大')], ['3', tk('巨大')]], get desc() { return t('设置动态内存热增减时的边界对齐粒度，用于减少内存碎片，一般保持默认即可。'); } },
      { id: 'MaxMemoryBlocksPerNumaNode', get title() { return t('每个 NUMA 节点的内存块上限'); }, kind: 'text', value: '131072', unit: 'MiB', span2: true, get desc() { return t('设置每个虚拟 NUMA 节点最多可用的内存，通常无需调整'); } }
    ]
  },
  {
    get title() { return t('内存映射'); },
    titleEn: 'Memory Mapping',
    titleEnShort: 'Mapping',
    fields: [
      { id: 'BackingType', get title() { return t('内存后备方式'); }, kind: 'choice', value: '0', trackWidth: 430, options: [['0', tk('物理后备')], ['1', tk('虚拟后备')], ['2', tk('混合（按节点配置）')]], disabledOptions: ['2'], get desc() { return t('选择虚拟机内存由物理内存直接映射还是通过虚拟后备管理，会影响大页、冷热页提示及压缩存储。'); } },
      { id: 'BackingPageSize', get title() { return t('后备页大小'); }, kind: 'choice', value: '0', trackWidth: 390, options: [['0', tk('默认 (4 KB)')], ['1', tk('大页 (2 MB)')], ['2', tk('巨大页 (1 GB)')]], get desc() { return t('设置宿主机分配物理内存的页面大小。大页和巨页可降低地址转换开销，提升大内存负载性能。'); } },
      { id: 'EnableColdHint', get title() { return t('冷页提示'); }, kind: 'toggle', value: false, get desc() { return t('允许向宿主机标记长时间未访问的内存页，便于优先回收或置换。'); } },
      { id: 'EnableHotHint', get title() { return t('热页提示'); }, kind: 'toggle', value: false, get desc() { return t('允许向宿主机标记高频访问的内存页，尽量保留在高速物理内存中。'); } },
      { id: 'EnableEpf', get title() { return t('扩展页错误（EPF）'); }, kind: 'toggle', value: false, get desc() { return t('启用扩展页错误（EPF）机制，辅助虚拟化环境下的内存访问与缺页调度。'); } },
      { id: 'EnablePrivateCompressionStore', get title() { return t('私有压缩存储'); }, kind: 'toggle', value: false, get desc() { return t('为虚拟机启用独立的内存压缩存储区，降低内存紧张时的换出开销。'); } },
      { id: 'EnableGpaPinning', get title() { return t('GPA 固定'); }, kind: 'toggle', value: false, span2: true, get desc() { return t('将虚拟机物理地址（GPA）固定映射，防止被宿主机随意迁移或换出。'); } }
    ]
  },
  {
    get title() { return t('机密计算'); },
    titleEn: 'Confidential',
    titleEnShort: 'Security',
    fields: [
      { id: 'MemoryEncryptionPolicy', get title() { return t('内存加密策略'); }, kind: 'choice', value: '0', trackWidth: 400, options: [['0', tk('禁用')], ['1', tk('支持时启用')], ['2', tk('始终启用')]], get desc() { return t('用硬件加密保护虚拟机内存数据'); } },
      { id: 'SgxEnabled', title: 'SGX', kind: 'toggle', value: false, span2: true, get desc() { return t('为虚拟机启用 Intel SGX 机密计算支持。'); } },
      { id: 'SgxLaunchControlMode', get title() { return t('SGX 启动控制'); }, kind: 'choice', value: '0', trackWidth: 360, options: [['0', tk('拒绝访问')], ['1', tk('只读')], ['2', tk('读写')]], get desc() { return t('控制来宾对 SGX 启动控制寄存器的访问权限。'); } },
      { id: 'SgxSize', get title() { return t('SGX 内存大小'); }, kind: 'text', value: '0', unit: 'MiB', span2: true, min: 2, step: 2, get desc() { return t('为 SGX 安全飞地（EPC）单独划拨的专用内存容量（最小 2 MiB，按 2 MiB 对齐）。'); } },
      { id: 'SgxLaunchControlDefault', get title() { return t('SGX 默认启动控制值'); }, kind: 'string', value: '', span2: true, get placeholder() { return t('自动（默认配置）'); }, get desc() { return t('设置 SGX 默认启动控制密钥的初始配置文本。'); } }
    ]
  },
  {
    get title() { return t('高级扩展'); },
    titleEn: 'Extensions',
    titleEnShort: 'Extensions',
    fields: [
      { id: 'MemoryAccessTrackingState', get title() { return t('访问跟踪'); }, kind: 'choice', value: '0', trackWidth: 430, options: [['0', tk('禁用')], ['1', tk('启用')], ['2', tk('按 NUMA 节点配置')]], disabledOptions: ['2'], get desc() { return t('开启后可追踪虚拟机内存页的读写活跃度，用于热页识别或实时迁移优化。'); } },
      { id: 'MemoryAccessTrackingPolicy', get title() { return t('跟踪粒度'); }, kind: 'choice', value: '0', trackWidth: 400, options: [['0', tk('自动')], ['1', tk('标准')], ['2', tk('大')], ['3', tk('巨大')]], get desc() { return t('设置内存访问跟踪的统计粒度，粒度越粗开销越低。'); } },
      { id: 'CxlEnabled', get title() { return t('CXL 内存扩展'); }, kind: 'toggle', value: false, span2: true, get desc() { return t('实验性设置，需要宿主机具备对应的 CXL 硬件支持'); } }
    ]
  }
];

/* 1:1 VmStorageSettingsView.cs attachments (covers Dynamic VHDX, Differencing VHDX, Physical Disk, Mounted ISO, Empty Optical) */
export const INITIAL_STORAGE_ITEMS = [
  {
    id: 'st-1',
    driveType: 'HardDisk',
    diskType: 'Virtual',
    vhdType: 'Dynamic',
    vhdFormat: tk('动态扩展'),
    displayName: tk('新建虚拟磁盘.vhdx'),
    sizeText: '196.0 MB',
    capacityText: '128 GB',
    shrinkFloorGb: 64,
    partitionMode: 'ntfs',
    controllerType: 'SCSI',
    controllerNumber: 0,
    controllerLocation: 0,
    path: tk('C:\\Users\\saniye\\Downloads\\vms\\新建虚拟磁盘.vhdx'),
    hasIsoMedia: false,
    isPassthroughStale: false,
    expanded: false
  },
  {
    id: 'st-diff',
    driveType: 'HardDisk',
    diskType: 'Virtual',
    vhdType: 'Differencing',
    vhdFormat: tk('差异'),
    diffDepth: 1,
    displayName: 'win11_dev_diff.vhdx',
    sizeText: '4.2 GB',
    capacityText: '128 GB',
    parentPath: 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
    controllerType: 'SCSI',
    controllerNumber: 0,
    controllerLocation: 1,
    path: 'D:\\Hyper-V\\VMs\\win11_dev_diff.vhdx',
    hasIsoMedia: false,
    isPassthroughStale: false,
    expanded: false
  },
  {
    id: 'st-2',
    driveType: 'HardDisk',
    diskType: 'Physical',
    displayName: 'WDC WD_BLACK SN850X 2TB',
    sizeText: '1,863.0 GB',
    diskNumber: 1,
    serialNumber: 'WD-WCC6Y4K8921A',
    controllerType: 'SCSI',
    controllerNumber: 0,
    controllerLocation: 2,
    path: '\\\\.\\PhysicalDrive1',
    hasIsoMedia: false,
    isPassthroughStale: false,
    expanded: false
  },
  {
    id: 'st-3',
    driveType: 'DvdDrive',
    diskType: 'Virtual',
    displayName: 'Win11_24H2_ARM64.iso',
    sizeText: '5.4 GB',
    controllerType: 'SCSI',
    controllerNumber: 0,
    controllerLocation: 3,
    path: 'D:\\ISO\\Win11_24H2_ARM64.iso',
    hasIsoMedia: true,
    isPassthroughStale: false,
    expanded: false
  },
  {
    id: 'st-4',
    driveType: 'DvdDrive',
    diskType: 'Empty',
    displayName: tk('光驱'),
    sizeText: '',
    controllerType: 'SCSI',
    controllerNumber: 0,
    controllerLocation: 4,
    path: '',
    hasIsoMedia: false,
    isPassthroughStale: false,
    expanded: false
  }
];

// Keep base showcase template storage consistent before deriving fixture-backed VM_ITEMS.
BASE_DEMO_VM_TEMPLATES.forEach((vm) => {
  if (vm.id === 'vm-test') {
    vm.storageItems = structuredClone(INITIAL_STORAGE_ITEMS);
  }
  if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
    vm.disks = storageItemsToVmDisks(vm.storageItems, vm.disks);
    vm.configText = formatVmSummaryConfigText(vm);
  }
});

export function createDemoVmsForFixture(presetOrSearch = 'default') {
  const transport = createFixtureTransport(presetOrSearch);
  const vms = transport.listVms(BASE_DEMO_VM_TEMPLATES);
  vms.forEach((vm) => {
    if (transport.presetId === 'default' && vm.id === 'vm-test' && (!Array.isArray(vm.storageItems) || vm.storageItems.length === 0)) {
      vm.storageItems = structuredClone(INITIAL_STORAGE_ITEMS);
    }
    if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
      vm.disks = storageItemsToVmDisks(vm.storageItems, vm.disks);
    }
    vm.configText = formatVmSummaryConfigText(vm);
  });
  return vms;
}

export function getDemoVmDetailFromFixture(vmId, presetOrSearch = 'default') {
  const transport = createFixtureTransport(presetOrSearch);
  const needle = String(vmId ?? '').trim().toLowerCase();
  const baseTemplate = BASE_DEMO_VM_TEMPLATES.find(
    (item) =>
      item.id === vmId ||
      String(item.guid || '').toLowerCase() === needle ||
      String(item.name || '').toLowerCase() === needle
  );
  return transport.getVmDetail(vmId, { baseTemplate });
}

export const VM_ITEMS = createDemoVmsForFixture('default');

export const HOST_PHYSICAL_DISKS = [
  {
    number: 0,
    friendlyName: 'SK hynix PC801 NVMe SSD 1TB',
    busType: 'NVMe',
    sizeText: '953.9 GB',
    status: 'Online',
    serialNumber: 'S64GNX0T801421',
    canPassthrough: false,
    unavailabilityReason: tk('包含系统引导卷，无法脱机直通')
  },
  {
    number: 1,
    friendlyName: 'WDC WD_BLACK SN850X 2TB',
    busType: 'NVMe',
    sizeText: '1,863.0 GB',
    status: 'Offline',
    serialNumber: 'WD-WCC6Y4K8921A',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    number: 2,
    friendlyName: 'Samsung SSD 990 PRO 4TB',
    busType: 'NVMe',
    sizeText: '3,726.0 GB',
    status: 'Offline',
    serialNumber: 'S7DPNJ0W509112K',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    number: 3,
    friendlyName: 'Samsung Portable SSD T7',
    busType: 'USB',
    sizeText: '931.5 GB',
    status: 'Online',
    serialNumber: 'S5T2NJ0NB03819R',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    number: 4,
    friendlyName: 'Crucial T500 NVMe SSD 1TB',
    busType: 'NVMe',
    sizeText: '931.5 GB',
    status: 'Offline',
    serialNumber: '2408E89A1C3F',
    canPassthrough: false,
    unavailabilityReason: tk('已分配给虚拟机 Win11-Dev')
  }
];

export const HOST_OPTICAL_DRIVES = [
  {
    id: 'opt-0',
    number: 0,
    drive: 'E:',
    model: 'HL-DT-ST BD-RE BU40N',
    busType: 'SATA',
    mediaStatus: tk('无光盘'),
    pnpDeviceId: 'SCSI\\CDROM&VEN_HL-DT-ST&PROD_BD-RE_BU40N\\4&28D12A3&0&000000',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    id: 'opt-1',
    number: 1,
    drive: 'G:',
    model: 'ASUS SDRW-08D2S-U',
    busType: 'USB',
    mediaStatus: tk('无光盘'),
    pnpDeviceId: 'USBSTOR\\CDROM&VEN_ASUS&PROD_SDRW-08D2S-U\\R812400192',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    id: 'opt-2',
    number: 2,
    drive: 'F:',
    model: 'Microsoft Virtual DVD-ROM',
    busType: tk('虚拟'),
    mediaStatus: tk('已载入'),
    pnpDeviceId: 'SCSI\\CDROM&VEN_MSFT&PROD_VIRTUAL_DVD-ROM\\2&1F4ADFFE&0&000003',
    canPassthrough: false,
    unavailabilityReason: tk('Windows 挂载的虚拟光驱，不支持物理直通')
  }
];

/* 1:1 VmGpuSettingsView.cs (GPU-PV / NPU-PV) */
export const INITIAL_GPU_ASSIGNMENTS = [
  {
    id: 'gpu-1',
    deviceKind: 'gpu',
    name: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    manu: 'Qualcomm Incorporated',
    vendor: 'Qualcomm Incorporated',
    memoryText: '128 MB',
    sharedMemoryText: '7.8 GB',
    memoryUsedText: '1.1 GB',
    driverVersion: '31.0.170.0',
    instanceId: 'ACPI\\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\\0',
    partitionPath: '\\\\?\\ACPI#VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088#0#{064092b3-625e-43bf-9eb5-dc845897dd59}\\GPUPARAV',
    expanded: false
  },
  {
    id: 'gpu-npu-1',
    deviceKind: 'npu',
    name: 'Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU',
    manu: 'Qualcomm Technologies, Inc.',
    vendor: 'Qualcomm Technologies, Inc.',
    memoryText: '--',
    sharedMemoryText: '7.8 GB',
    memoryUsedText: '128 MB',
    driverVersion: '30.0.225.10000',
    instanceId: 'ACPI\\QCOM0D0A\\2&DABA3FF&0',
    partitionPath: '\\\\?\\ACPI#QCOM0D0A#2&daba3ff&0#{064092b3-625e-43bf-9eb5-dc845897dd59}\\GPUPARAV',
    expanded: false
  }
];

export const HOST_GPUS = [
  {
    id: 'host-gpu-1',
    deviceKind: 'gpu',
    name: 'Qualcomm(R) Adreno(TM) X1-85 GPU',
    manu: 'Qualcomm Incorporated',
    vendor: 'Qualcomm Incorporated',
    memoryText: '128 MB',
    sharedMemoryText: '7.8 GB',
    memoryUsedText: '1.1 GB',
    driverVersion: '31.0.170.0',
    instanceId: 'ACPI\\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\\0',
    partitionPath: '\\\\?\\ACPI#VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088#0#{064092b3-625e-43bf-9eb5-dc845897dd59}\\GPUPARAV',
    partitionable: true
  },
  {
    id: 'host-gpu-nvidia',
    deviceKind: 'gpu',
    name: 'NVIDIA GeForce RTX 4090',
    manu: 'NVIDIA',
    vendor: 'Asustek Computer Inc.',
    memoryText: '24 GB',
    memoryUsedText: '3.2 GB',
    driverVersion: '32.0.15.6636',
    instanceId: 'PCI\\VEN_10DE&DEV_2684&SUBSYS_889C1043&REV_A1\\4&2C8B14A&0&0008',
    partitionPath: '\\\\?\\PCI#VEN_10DE&DEV_2684&SUBSYS_889C1043&REV_A1#4&2c8b14a&0&0008#{064092b3-625e-43bf-9eb5-dc845897dd95}\\GPUPARAV',
    partitionable: true
  },
  {
    id: 'host-gpu-2',
    deviceKind: 'gpu',
    name: 'AMD Radeon(TM) Graphics',
    manu: 'AMD',
    vendor: 'AMD',
    memoryText: '2048 MB',
    memoryUsedText: '512 MB',
    driverVersion: '31.0.24002.92',
    instanceId: 'PCI\\VEN_1002&DEV_164E&SUBSYS_88771043&REV_C1\\4&1A990C2&0&0041',
    partitionPath: '\\\\?\\PCI#VEN_1002&DEV_164E&SUBSYS_88771043&REV_C1#4&1a990c2&0&0041#{064092b3-625e-43bf-9eb5-dc845897dd95}\\GPUPARAV',
    partitionable: true
  },
  {
    id: 'host-npu-1',
    deviceKind: 'npu',
    name: 'Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU',
    manu: 'Qualcomm Technologies, Inc.',
    vendor: 'Qualcomm Technologies, Inc.',
    memoryText: '--',
    sharedMemoryText: '7.8 GB',
    memoryUsedText: '128 MB',
    driverVersion: '30.0.225.10000',
    instanceId: 'ACPI\\QCOM0D0A\\2&DABA3FF&0',
    partitionPath: '\\\\?\\ACPI#QCOM0D0A#2&daba3ff&0#{064092b3-625e-43bf-9eb5-dc845897dd59}\\GPUPARAV',
    partitionable: true
  },
  {
    id: 'host-gpu-3',
    deviceKind: 'gpu',
    name: 'Intel(R) Arc(TM) A770 Graphics',
    manu: 'Intel',
    vendor: 'Intel',
    memoryText: '16 GB',
    driverVersion: '32.0.101.6256',
    instanceId: 'PCI\\VEN_8086&DEV_56A0&SUBSYS_10298086&REV_08\\4&3F91C0B&0&0010',
    partitionPath: '',
    partitionable: false
  }
];

export const INITIAL_GPU_PARTITIONS = [
  {
    id: 'part-win11',
    diskLabel: tk('磁盘 0 分区 1'),
    title: 'Windows 11 Pro (C:)',
    fs: 'NTFS',
    sizeText: '119.2 GB',
    osType: 'Windows',
    locked: false,
    desc: tk('识别到 \\Windows\\System32，可直接通过宿主 DriverStore 注入驱动')
  },
  {
    id: 'part-ubuntu',
    diskLabel: tk('磁盘 0 分区 2'),
    title: 'Ubuntu 24.04.1 LTS (/)',
    fs: 'ext4',
    sizeText: '96.0 GB',
    osType: 'Linux',
    locked: false,
    desc: tk('识别到 Linux 根分区，将通过 linuxpv 部署包与宿主驱动合成 GPUPV 光盘')
  },
  {
    id: 'part-bitlocker',
    diskLabel: tk('磁盘 1 分区 1'),
    title: tk('BitLocker 加密分区'),
    fs: '',
    sizeText: '240.0 GB',
    osType: 'BitLocker',
    locked: true,
    desc: tk('已开启 BitLocker 保护，请先解除 BitLocker')
  }
];

/* 1:1 VmBootSettingsView.cs */
export const INITIAL_BOOT_ENTRIES = [
  { id: 'boot-1', name: tk('固件文件'), description: '\\EFI\\Microsoft\\Boot\\bootmgfw.efi', glyph: '\uE74C' },
  { id: 'boot-2', name: tk('硬盘驱动器'), description: tk('新建虚拟磁盘.vhdx'), glyph: '\uEDA2' },
  { id: 'boot-3', name: tk('硬盘驱动器'), description: 'test.vhdx', glyph: '\uEDA2' },
  { id: 'boot-4', name: tk('网络适配器'), description: 'Default Switch', glyph: '\uE774' }
];

/* 1:1 VmSerialPortSettingsView.cs */
export const INITIAL_SERIAL_PORTS = [
  {
    portNumber: 1,
    name: 'COM 1',
    pipePath: '\\\\.\\pipe\\vm-test-com1',
    debuggerMode: false
  },
  {
    portNumber: 2,
    name: 'COM 2',
    pipePath: '',
    debuggerMode: false
  }
];

/* 1:1 Msvm_SecuritySettingData (vTPM binding & Guest State file) */
export const INITIAL_VTPM_BY_VM = {
  'vm-test': {
    kpConfigured: true,
    hasPreviousKey: true,
    boundHost: tk('当前宿主机 (Saniye)'),
    authorizedHosts: [
      {
        id: 'local',
        name: 'Saniye',
        thumbprint: '839EAFC9E638F592D603684F60CC3514A2288CF5',
        isLocal: true
      }
    ],
    signingThumbprint: '839EAFC9E638F592D603684F60CC3514A2288CF5',
    guestStateFile: 'C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\NewVM\\Virtual Machines\\3B92533F-BB6A-42A1-ABB2-52ED18FD7974.vmgs'
  },
  'vm-win11-arm64': {
    kpConfigured: true,
    hasPreviousKey: true,
    boundHost: tk('当前宿主机 (Saniye)'),
    authorizedHosts: [
      {
        id: 'local',
        name: 'Saniye',
        thumbprint: '839EAFC9E638F592D603684F60CC3514A2288CF5',
        isLocal: true
      },
      {
        id: 'host-workstation-02',
        name: 'Workstation-02',
        thumbprint: '4D19E2A8B7C50129A88F3C10E4B792D18C650412',
        isLocal: false
      }
    ],
    signingThumbprint: '839EAFC9E638F592D603684F60CC3514A2288CF5',
    guestStateFile: 'C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\Windows11-ARM64\\Virtual Machines\\911F5D4D-B477-445B-BF5F-28E17CDECAB4.vmgs'
  },
  'vm-win7-gen1': {
    kpConfigured: false,
    hasPreviousKey: false,
    boundHost: '',
    authorizedHosts: [],
    signingThumbprint: '',
    guestStateFile: ''
  }
};

/* 1:1 VmPcieSettingsView.cs */
export const INITIAL_PCIE_DEVICES = [
  {
    id: 'pcie-1',
    hostId: 'host-pcie-rtx4090',
    name: 'NVIDIA GeForce RTX 4090',
    classType: 'Display',
    glyph: '\uF211',
    guestMode: '0',
    instanceId: 'PCI\\VEN_10DE&DEV_2684\\5&19A02B&0&0001',
    path: 'PCIROOT(0)#PCI(0101)#PCI(0000)',
    vendor: 'NVIDIA Corporation',
    expanded: true
  }
];

export const HOST_PCIE_DEVICES = [
  {
    id: 'host-pcie-rtx4090',
    name: 'NVIDIA GeForce RTX 4090',
    classType: 'Display',
    glyph: '\uF211',
    vendor: 'NVIDIA Corporation',
    instanceId: 'PCI\\VEN_10DE&DEV_2684&SUBSYS_409010DE\\4&19A02B&0&0008',
    path: 'PCIROOT(0)#PCI(0101)#PCI(0000)',
    ownerKind: 'vm',
    ownerVmId: 'vm-win11-arm64',
    ownerVmName: 'Windows11-ARM64',
    canPassthrough: true,
    unavailabilityReason: '',
    companions: [
      {
        id: 'host-pcie-rtx4090-audio',
        name: 'NVIDIA High Definition Audio',
        classType: 'MEDIA',
        glyph: '\uE995',
        vendor: 'NVIDIA Corporation',
        instanceId: 'PCI\\VEN_10DE&DEV_22BA&SUBSYS_409010DE\\4&19A02B&0&0009',
        path: 'PCIROOT(0)#PCI(0101)#PCI(0001)'
      }
    ]
  },
  {
    id: 'host-pcie-usb',
    name: 'AMD USB 3.20 eXtensible Host Controller',
    classType: 'USB',
    glyph: '\uECF0',
    vendor: 'AMD',
    instanceId: 'PCI\\VEN_1022&DEV_43F7&SUBSYS_11421B21\\4&8A12F&0&00A3',
    path: 'PCIROOT(0)#PCI(0801)#PCI(0003)',
    ownerKind: 'unassigned',
    ownerVmId: '',
    ownerVmName: '',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    id: 'host-pcie-nvme',
    name: 'Samsung NVMe SSD 990 PRO 2TB',
    classType: 'DiskDrive',
    glyph: '\uEC59',
    vendor: 'Samsung Electronics',
    instanceId: 'PCI\\VEN_144D&DEV_A80C&SUBSYS_A801144D\\4&19A8F1&0&0009',
    path: 'PCIROOT(0)#PCI(0102)#PCI(0000)',
    ownerKind: 'host',
    ownerVmId: '',
    ownerVmName: '',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    id: 'host-pcie-nic',
    name: 'Intel(R) Ethernet Controller I226-V',
    classType: 'Net',
    glyph: '\uE839',
    vendor: 'Intel Corporation',
    instanceId: 'PCI\\VEN_8086&DEV_125C&SUBSYS_00008086\\6&3B912A&0&0010',
    path: 'PCIROOT(0)#PCI(0201)#PCI(0000)',
    ownerKind: 'vm',
    ownerVmId: 'vm-test',
    ownerVmName: 'test',
    canPassthrough: true,
    unavailabilityReason: ''
  },
  {
    id: 'host-pcie-wifi',
    name: 'Intel(R) Wi-Fi 6E AX211 160MHz',
    classType: 'Net',
    glyph: '\uE839',
    vendor: 'Intel Corporation',
    instanceId: 'PCI\\VEN_8086&DEV_51F0&SUBSYS_00948086\\3&11583659&0&A3',
    path: 'PCIROOT(0)#PCI(1403)',
    ownerKind: 'host',
    ownerVmId: '',
    ownerVmName: '',
    canPassthrough: true,
    unavailabilityReason: '',
    passthroughError: tk('加载 pcip.sys 卸除设备失败（设备不支持功能级复位或依赖宿主机集成总线），已自动回滚至宿主机')
  },
  {
    id: 'host-pcie-sys-nvme',
    name: 'SK hynix PC801 NVMe Controller',
    classType: 'DiskDrive',
    glyph: '\uEC59',
    vendor: 'SK hynix',
    instanceId: 'PCI\\VEN_1C5C&DEV_174A&SUBSYS_174A1C5C\\4&21F30A&0&0000',
    path: 'PCIROOT(0)#PCI(0100)#PCI(0000)',
    ownerKind: 'host',
    ownerVmId: '',
    ownerVmName: '',
    canPassthrough: false,
    unavailabilityReason: tk('关联宿主机系统盘或启动盘，不能从宿主卸下')
  },
  {
    id: 'host-pcie-sdx65',
    name: 'SDX65',
    classType: 'System',
    glyph: '\uF0F5',
    vendor: 'Qualcomm Technologies, Inc.',
    instanceId: 'PCI\\VEN_17CB&DEV_0308&SUBSYS_030817CB&REV_00\\4&2F7DE55&0&0000',
    path: 'PCIROOT(0)#PCI(0100)#PCI(0000)',
    ownerKind: 'host',
    ownerVmId: '',
    ownerVmName: '',
    canPassthrough: true,
    unavailabilityReason: '',
    includedDevices: [
      { name: 'Surface 5G Mobile Broadband', classType: 'Net' },
      { name: 'Qualcomm UDE Device SDX62', classType: 'USB' }
    ]
  }
];

/* Checkpoints Prototype Data (Aligned with VmCheckpointService / CheckpointNode) */
export const CHECKPOINT_NODES = [
  {
    id: 'node-root',
    parentId: null,
    name: tk('初始干净系统 (Win11 24H2)'),
    date: '2026-11-10 14:20:05',
    type: 'Snapshot',
    mode: 'production',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev.vhdx',
    diskSizeGb: 42.4,
    thumbTheme: 'clean',
    note: tk('刚完成系统初始化与基础驱动安装')
  },
  {
    id: 'node-2',
    parentId: 'node-root',
    name: tk('安装 CUDA 与 GPU-P 驱动前'),
    date: '2026-11-12 19:45:12',
    type: 'Snapshot',
    mode: 'production',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev_8A3F21.avhdx',
    diskSizeGb: 6.8,
    thumbTheme: 'desktop',
    note: tk('已配置好开发环境与 WSL2，准备注入显卡驱动')
  },
  {
    id: 'node-3',
    parentId: 'node-root',
    name: tk('测试内核调试分支'),
    date: '2026-11-13 09:12:44',
    type: 'Snapshot',
    mode: 'standard',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev_B19C04.avhdx',
    diskSizeGb: 3.1,
    thumbTheme: 'terminal',
    note: tk('开启了 bcdedit /debug 测试双机调试')
  },
  {
    id: 'node-4',
    parentId: 'node-2',
    name: tk('GPU-P 驱动验证通过'),
    date: '2026-11-14 11:08:33',
    type: 'Snapshot',
    mode: 'standard',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev_C74D19.avhdx',
    diskSizeGb: 9.2,
    thumbTheme: 'gpu',
    note: tk('CUDA 12.6 与 DirectML 基准测试正常')
  },
  {
    id: 'node-5',
    parentId: 'node-3',
    name: tk('内核崩溃转储现场'),
    date: '2026-11-14 16:40:18',
    type: 'Snapshot',
    mode: 'standard',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev_E02A88.avhdx',
    diskSizeGb: 4.7,
    thumbTheme: 'alert',
    note: tk('保留用于 WinDbg 分析内存状态')
  },
  {
    id: 'node-current',
    parentId: 'node-4',
    name: tk('当前运行状态'),
    date: '2026-11-22 12:00:00',
    type: 'Current',
    mode: 'standard',
    historicalDisk: false,
    historicalDiskPort: 'SCSI 0:1',
    diskName: 'Win11-Dev_F91E02.avhdx',
    diskSizeGb: 2.5,
    thumbTheme: 'live',
    note: tk('虚拟机当前所在快照位置')
  }
];
