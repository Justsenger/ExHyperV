import { t, tf, tk } from '../i18n.js';
import { INITIAL_SWITCHES, esc, hostState } from './state.js';

// ============================================================================
// Tab 2: 宿主网络（虚拟交换机主从管理 + 网络策略）
// ============================================================================
export const SWITCH_SCENARIO_CANDIDATES = ['standard', 'minimal', 'dense', 'empty'];

function isDefaultVirtualSwitch(sw) {
  if (!sw) return false;
  const id = String(sw.id || '').replace(/[{}]/g, '').toLowerCase();
  return id === 'sw-default' || id === 'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444' || String(sw.name || '').toLowerCase() === 'default switch';
}

export function getSwitchProvider(sw) {
  if (!sw) return 'WMI';
  if (sw.provider === 'HCN' || sw.provider === 'WMI') return sw.provider;
  if (sw.natEngine === 'HcnManaged' || isDefaultVirtualSwitch(sw)) return 'HCN';
  return 'WMI';
}

export function isHcnSwitch(sw) {
  return getSwitchProvider(sw) === 'HCN';
}

export function getSwitchHcnTypeLabel(sw) {
  if (!sw) return '';
  return String(sw.name || '').trim().toLowerCase() === 'nat' ? 'NAT' : 'ICS';
}

export function getSwitchEngineBadge(sw) {
  if (!sw) return '';
  if (isHcnSwitch(sw)) return getSwitchHcnTypeLabel(sw);
  if (sw.natEngine === 'WinNat') return 'WinNAT';
  if (sw.natEngine === 'IcsShared') return 'ICS';
  return '';
}

export function getSwitchReadOnlyReason(sw) {
  if (!sw) return '';
  if (isHcnSwitch(sw)) return t('该交换机由 Windows HCN 网络服务管理，仅支持查看配置与已接入虚拟机，不支持在此编辑或删除。');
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

export function getAvailableUpstreamNics(mode, excludeSwitchId = null) {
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

export function getSwitchDraftFor(sw) {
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

export function isSwitchDraftDirty(sw) {
  if (!sw) return false;
  const draft = hostState.switchEditDrafts[sw.id];
  if (!draft) return false;
  if (String(draft.name ?? sw.name ?? '').trim() !== String(sw.name || '')) return true;
  if (draft.mode !== (sw.mode || 'Isolated')) return true;
  const keepWinNat = sw.natEngine === 'WinNat' && draft.mode === 'NAT';
  if (!keepWinNat && (draft.mode === 'Bridge' || draft.mode === 'NAT') && String(draft.upstream || '') !== String(sw.upstream || '')) return true;
  return false;
}

export function validateSwitchConfig(draft, { isCreate = false, targetId = null, targetSwitch = null } = {}) {
  const mode = draft.mode || 'Isolated';
  const keepWinNat = Boolean(targetSwitch && targetSwitch.natEngine === 'WinNat' && mode === 'NAT');
  if (isCreate || targetSwitch) {
    const trimmed = String(draft.name ?? targetSwitch?.name ?? '').trim();
    if (!trimmed) return { valid: false, error: t('请输入交换机名称') };
    if (
      (hostState.switches || []).some(
        (s) => s.id !== targetId && String(s.name || '').trim().toLowerCase() === trimmed.toLowerCase()
      )
    ) {
      return { valid: false, error: tf('已存在同名交换机“{0}”', trimmed) };
    }
  }
  if (mode === 'NAT' && !keepWinNat) {
    const existingIcs = (hostState.switches || []).find(
      (s) => s.id !== targetId && !isHcnSwitch(s) && s.mode === 'NAT' && s.natEngine !== 'WinNat'
    );
    if (existingIcs) {
      return { valid: false, error: tf('同一时间仅允许存在一个自定义 ICS NAT 交换机（当前已被“{0}”占用）', existingIcs.name) };
    }
  }
  if (!keepWinNat && (mode === 'Bridge' || mode === 'NAT')) {
    const avail = getAvailableUpstreamNics(mode, targetId);
    const up = String(draft.upstream || '').trim();
    const matched = avail.some((n) => n.description === up || n.name === up);
    if (avail.length === 0 || !up || !matched) {
      return { valid: false, error: t('暂无空闲可用网卡') };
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

export function resetSwitchCreateDraft(preferredMode = 'Bridge') {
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

export function applySwitchScenarioPreset(scenario) {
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
        hcnFeatures: t('WinNAT 容器网络'),
        switchKind: 'Internal',
        mode: 'NAT',
        natEngine: 'HcnManaged',
        subnetPrefix: '172.28.0.0/20',
        allowManagementOs: true,
        upstream: t('宿主 HCN NAT 路由出口'),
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
        upstream: t('仅虚拟机之间二层互通'),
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
        upstream: t('宿主与虚拟机二层互通'),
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
        upstream: t('仅虚拟机之间二层互通'),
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
        upstream: t('宿主与虚拟机二层互通'),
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
        upstream: t('仅虚拟机之间二层互通'),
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

export function getSwitchModeToneClass(sw) {
  if (!sw) return 'is-iso';
  if (sw.mode === 'Bridge') return 'is-bridge';
  if (sw.mode === 'NAT') return 'is-nat';
  return 'is-iso';
}

function getSwitchSubtitleLine(sw) {
  if (!sw) return '';
  if (sw.mode === 'Bridge') return t(sw.upstream) || t('外部物理网卡');
  if (sw.mode === 'NAT') return sw.subnetPrefix || t(sw.upstream) || t('NAT 网络');
  return sw.allowManagementOs ? t('宿主与虚拟机互通') : t('仅虚拟机之间隔离互通');
}

const MOCK_SWITCH_ENDPOINT_DETAILS = {
  'sw-ext': [
    { vm: 'ubuntu-dev', nic: tk('网络适配器'), running: false, ip: '--', mac: '00:15:5D:01:2A:01', vlan: '' },
    { vm: 'win11-arm64', nic: tk('网络适配器'), running: true, ip: '192.168.1.115', mac: '00:15:5D:01:2A:11', vlan: '' }
  ],
  'sw-ext-vm': [
    { vm: 'win11-arm64', nic: tk('万兆网口'), running: true, ip: '10.10.2.21', mac: '00:15:5D:01:2A:12', vlan: '' }
  ],
  'sw-default': [
    { vm: 'ubuntu-dev', nic: tk('旧版网口'), running: false, ip: '--', mac: '00:15:5D:01:2A:02', vlan: '' },
    { vm: 'win11-arm64', nic: tk('默认网口'), running: true, ip: '172.30.240.12', mac: '00:15:5D:01:2A:13', vlan: '' }
  ],
  'sw-winnat': [
    { vm: 'test', nic: tk('WinNat 网口'), running: true, ip: '192.168.50.11', mac: '00:15:5D:01:2A:21', vlan: '' }
  ],
  'sw-ics': [
    { vm: 'test', nic: tk('NAT 共享口'), running: true, ip: '192.168.137.11', mac: '00:15:5D:01:2A:22', vlan: '' }
  ],
  'sw-internal': [
    { vm: 'test', nic: tk('宿主内网口'), running: true, ip: '10.20.0.11', mac: '00:15:5D:01:2A:23', vlan: '' }
  ],
  'sw-iso': [
    { vm: 'win11-arm64', nic: tk('隔离专网'), running: true, ip: '10.10.0.12', mac: '00:15:5D:01:2A:14', vlan: 'VLAN 10' },
    { vm: 'test', nic: tk('隔离专网'), running: true, ip: '10.10.0.11', mac: '00:15:5D:01:2A:24', vlan: 'VLAN 10' }
  ]
};

function getNicMediaGlyph(media) {
  if (media === 'wired') return '&#xE839;';
  if (media === 'wifi') return '&#xE701;';
  if (media === 'cellular') return '&#xEC3B;';
  if (media === 'tunnel') return '&#xE705;';
  return '&#xE774;';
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
    nic: t('网络适配器'),
    running: true,
    ip: sw.subnetPrefix ? sw.subnetPrefix.replace(/0\/\d+$/, String(11 + idx)) : '--',
    mac: `00:15:5D:01:30:${(0x10 + idx).toString(16).toUpperCase().padStart(2, '0')}`,
    vlan: ''
  }));
}

export function renderUpstreamComboHtml({ comboKey, selectedDesc, availNics, actionAttr, disabled = false }) {
  const list = Array.isArray(availNics) ? availNics : [];
  const selected = list.find((n) => n.description === selectedDesc || n.name === selectedDesc) || list[0] || null;
  const isOpen = !disabled && hostState.switchComboOpen === comboKey;
  const isEmpty = list.length === 0;
  const triggerMainText = selected ? t(selected.name) : t('暂无空闲可用网卡');
  const triggerSubText = selected ? selected.description : '';

  const itemsHtml = list
    .map((n) => {
      const isSel = selected && n.description === selected.description;
      return `
        <button type="button" class="winui-combo-item host-sw-combo-item is-single-line ${isSel ? 'is-selected' : ''}" ${actionAttr}="${esc(n.description)}" role="option" aria-selected="${isSel}" title="${esc(n.description ? `${t(n.name)} (${n.description})` : t(n.name))}">
          <span class="fi host-sw-combo-item-icon">${getNicMediaGlyph(n.media)}</span>
          <span class="host-sw-combo-item-name">${esc(t(n.name))}</span>
          ${n.description ? `<span class="host-sw-combo-item-desc">${esc(n.description)}</span>` : ''}
        </button>
      `;
    })
    .join('');

  return `
    <div class="winui-combo host-sw-combo ${isOpen ? 'is-open' : ''}" data-sw-combo="${esc(comboKey)}">
      <button type="button" class="winui-combo-trigger host-sw-combo-trigger" data-sw-combo-trigger="${esc(comboKey)}" aria-haspopup="listbox" aria-expanded="${isOpen}" ${disabled || isEmpty ? 'disabled' : ''} title="${esc(selected ? `${t(selected.name)} (${selected.description})` : t('暂无空闲可用网卡'))}">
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
