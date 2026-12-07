import { t, tf, tk } from '../i18n.js';
import { isVmPoweredOff, isVmPoweredOffOrRunning, isVmRunningState } from '../vm-state.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { createNicAdapterState, formatNicMacColon, networkItemsToVmAdapters } from '../ui-design-data.js';
import {
  ST_PARENT_BADGE_GLYPHS,
  bindSteppedEnergySlider,
  escapeDeviceHtml,
  getSteppedStopPos,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml,
  withFreshVmContext
} from './shared.js';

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

export function ensureNetworkState(state, vm) {
  if (!state.networkAdaptersByVm) state.networkAdaptersByVm = {};
  if (!Array.isArray(state.networkAdaptersByVm[vm.id])) {
    if (Array.isArray(vm?.adapters) && vm.adapters.length > 0) {
      state.networkAdaptersByVm[vm.id] = vm.adapters.map((a, idx) => createNicAdapterState(a, idx));
    } else {
      state.networkAdaptersByVm[vm.id] = buildDefaultNicTemplates(state.nicScenario || 'single');
    }
  }
  if (!state.nicScenario) state.nicScenario = 'single';
  if (!state.nicMode) state.nicMode = 'list';
  state.nicPolicyTab = normalizeNicPolicyTab(state.nicPolicyTab);
  if (!state.nicHostSwitches) state.nicHostSwitches = 'one';
  if (!state.nicAddForm) {
    state.nicAddForm = {
      isLegacy: false,
      targetSwitch: 'Default Switch', // or '__disconnected__'
      isStaticMac: false,
      staticMac: ''
    };
  }
  const activeSwitches = getActiveHostSwitches(state);
  if (activeSwitches.length === 0) {
    state.nicAddForm.targetSwitch = '__disconnected__';
  } else if (
    state.nicAddForm.targetSwitch !== '__disconnected__' &&
    !activeSwitches.some((s) => s.name === state.nicAddForm.targetSwitch)
  ) {
    state.nicAddForm.targetSwitch = activeSwitches[0].name;
  }
  if (getVmGeneration(state, vm) === 2 || !isVmPoweredOff(vm)) {
    state.nicAddForm.isLegacy = false;
  }
  return state.networkAdaptersByVm[vm.id];
}

function renderNicAddRowCardHtml(isEmpty = false, { disabled = false, reason = '' } = {}) {
  const titleAttr = disabled && reason ? ` title="${escapeDeviceHtml(reason)}"` : '';
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}${disabled ? ' is-disabled' : ''}" id="nicAddAdapterBtn" type="button"${disabled ? ' disabled aria-disabled="true"' : ''}${titleAttr}>
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${t('添加网卡')}</div>
        </div>
      </div>
    </button>
  `;
}

function nicAddresses(value) {
  return Array.isArray(value) ? value : typeof value === 'string' && value ? [value] : [];
}

function renderNicReadOnlyKvBodyHtml(nic, running, renderTitleFirstKvItemHtml) {
  const typeText = nic.isLegacy ? t('旧版网卡') : t('标准网卡');
  const macFormatted = formatNicMac(nic.macAddress);

  const ipv4List = running && nic.isConnected ? nicAddresses(nic.ipv4) : [];
  const ipv6List = running && nic.isConnected ? nicAddresses(nic.ipv6) : [];
  const ipv4Text = ipv4List.length > 0 ? ipv4List.join(t('，')) : '--';
  const ipv6Text = ipv6List.length > 0 ? ipv6List.join(t('，')) : '--';

  return `
    <div class="dt-kv-grid is-title-first is-2col">
      ${renderTitleFirstKvItemHtml({
        title: t('网卡类型'),
        stateText: escapeDeviceHtml(typeText)
      })}
      ${renderTitleFirstKvItemHtml({
        title: t('MAC 地址'),
        stateText: escapeDeviceHtml(macFormatted || t('尚未分配')),
        copyVal: macFormatted ? escapeDeviceHtml(macFormatted) : ''
      })}
      ${renderTitleFirstKvItemHtml({
        title: t('IPv4 地址'),
        stateText: escapeDeviceHtml(ipv4Text),
        copyVal: ipv4List[0] ? escapeDeviceHtml(ipv4List[0]) : ''
      })}
      ${renderTitleFirstKvItemHtml({
        title: t('IPv6 地址'),
        stateText: escapeDeviceHtml(ipv6Text),
        copyVal: ipv6List[0] ? escapeDeviceHtml(ipv6List[0]) : ''
      })}
    </div>
  `;
}

/* ============================================================================
 * Flat-Expanded Port Policy Editor (Aligned with WinUI SettingsFieldPanel)
 * ============================================================================ */
function renderNicSwitchCardHtml({ title, desc, disabledReason = '', reasonTone = 'action', idx, key, checked, disabled = false, extraCls = '', renderSettingLabelHtml }) {
  const isOn = Boolean(checked);
  return `
    <div class="isa-card uniform-1row ${extraCls} ${disabled ? 'is-disabled' : ''}">
      <div class="isa-card-row">
        ${renderSettingLabelHtml(title, desc, disabledReason, reasonTone)}
        <div
          class="winui-switch ${isOn ? 'on' : ''} ${disabled ? 'disabled is-locked' : ''}"
          data-custom-switch="true"
          data-nic-toggle="${idx}:${key}"
          role="switch"
          aria-checked="${isOn}"
          aria-disabled="${disabled}"
        >
          <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        </div>
      </div>
    </div>
  `;
}

function renderNicVlanSliderCardHtml({ title, desc, idx, field, value, defaultVal = 1, span2 = false, renderSettingLabelHtml }) {
  const min = 1;
  const max = 4094;
  const numVal = Math.max(min, Math.min(max, parseInt(value ?? defaultVal, 10) || defaultVal));
  const ratio = ((numVal - min) / (max - min)).toFixed(4);
  const inputWidth = `${Math.max(1.8, String(numVal).length + 0.5)}ch`;

  return `
    <div class="energy-card compact-head-mode ${span2 ? 'span-2' : ''}" data-nic-slider-card="${idx}:${field}">
      <div class="energy-card-head">
        ${renderSettingLabelHtml(title, desc)}
        <div class="energy-val-group">
          <div class="energy-val-inline">
            <input
              type="text"
              class="energy-num-input compact-num"
              data-nic-slider-input="${idx}:${field}"
              value="${numVal}"
              style="width:${inputWidth};"
            />
          </div>
        </div>
      </div>
      <div
        class="winui-energy-slider mode-fader thumb-slim-bar"
        data-nic-slider="${idx}:${field}"
        data-min="${min}"
        data-max="${max}"
        style="--energy-ratio:${ratio};"
        role="slider"
        aria-valuemin="${min}"
        aria-valuemax="${max}"
        aria-valuenow="${numVal}"
        tabindex="0"
      >
        <div class="winui-energy-tooltip" data-nic-slider-tooltip="${idx}:${field}">VLAN ${numVal}</div>
        <div class="winui-energy-track">
          <div class="winui-energy-fill">
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
            <span class="energy-bubble"></span>
          </div>
          <div class="winui-energy-cells-overlay"></div>
        </div>
        <div class="winui-energy-thumb">
          <span class="thumb-grip"></span>
        </div>
      </div>
    </div>
  `;
}

function renderNicVlanGridHtml(nic, idx, renderSettingLabelHtml) {
  const vlanMode = nic.vlanMode || 'Off';
  let vlanSubHtml = '';

  if (vlanMode === 'Access') {
    vlanSubHtml = renderNicVlanSliderCardHtml({
      title: t('接入 VLAN ID'),
      desc: t('该端口仅收发此单一 VLAN 标签流量，有效范围 1 至 4094'),
      idx,
      field: 'accessVlanId',
      value: nic.accessVlanId,
      defaultVal: 20,
      span2: true,
      renderSettingLabelHtml
    });
  } else if (vlanMode === 'Trunk') {
    vlanSubHtml = `
      ${renderNicVlanSliderCardHtml({
        title: t('本征 VLAN'),
        desc: t('未标记帧所属的默认 VLAN，有效范围 1 至 4094'),
        idx,
        field: 'nativeVlanId',
        value: nic.nativeVlanId,
        defaultVal: 1,
        span2: true,
        renderSettingLabelHtml
      })}
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml(t('允许的 VLAN 列表'), t('支持逗号与区间，例如 10, 20, 30-40'))}
          <input type="text" class="winui-textbox" data-nic-field="${idx}:trunkAllowedVlans" style="width:240px;" value="${escapeDeviceHtml(nic.trunkAllowedVlans ?? '')}" placeholder="10, 20-30" />
        </div>
      </div>
    `;
  } else if (vlanMode === 'Private') {
    const pvRole = nic.pvlanMode || 'Isolated';
    const hideSecondary = pvRole === 'Promiscuous';
    vlanSubHtml = `
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml(t('专用 VLAN 端口角色'), t('隔离端口仅可与混杂端口通信，团体端口可在同团体内互访'))}
          <div class="isa-pill-track cols-3" style="min-width:240px;width:fit-content;max-width:100%;grid-template-columns:repeat(3,minmax(max-content,1fr));flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${pvRole === 'Isolated' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Isolated">${t('隔离')}</button>
            <button type="button" class="isa-pill-btn ${pvRole === 'Community' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Community">${t('团体')}</button>
            <button type="button" class="isa-pill-btn ${pvRole === 'Promiscuous' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Promiscuous">${t('混杂')}</button>
          </div>
        </div>
      </div>
      ${renderNicVlanSliderCardHtml({
        title: t('主 VLAN ID'),
        desc: t('指定主 VLAN 编号，有效范围 1 至 4094'),
        idx,
        field: 'pvlanPrimaryId',
        value: nic.pvlanPrimaryId,
        defaultVal: 100,
        span2: hideSecondary,
        renderSettingLabelHtml
      })}
      ${hideSecondary
          ? ''
          : renderNicVlanSliderCardHtml({
              title: t('辅助 VLAN ID'),
              desc: t('指定次级隔离或团体 VLAN 编号，有效范围 1 至 4094'),
              idx,
              field: 'pvlanSecondaryId',
              value: nic.pvlanSecondaryId,
              defaultVal: 101,
              span2: false,
              renderSettingLabelHtml
            })}
    `;
  } else if (vlanMode !== 'Off') {
    vlanSubHtml = `<div class="span-2">${buildNicInfobarHtml({
      severity: 'warning',
      title: t('无法识别当前 VLAN 模式，选择模式后可以重新配置此端口')
    })}</div>`;
  }

  return `
    <div class="isa-grid-2x2">
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml(t('VLAN 模式'), t('划分虚拟局域网隔离广播域，支持 Access、Trunk 与 PVLAN 模式'))}
          <div class="isa-pill-track cols-4" style="width:320px;flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${vlanMode === 'Off' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Off">${t('关闭')}</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Access' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Access">Access</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Trunk' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Trunk">Trunk</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Private' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Private">PVLAN</button>
          </div>
        </div>
      </div>
      ${vlanSubHtml}
    </div>
  `;
}

const NIC_STEPPED_SLIDER_SPECS = {
  bandwidthLimitMbps: {
    stops: [0, 1, 5, 10, 20, 50, 100, 200, 300, 500, 1000, 2500, 5000, 10000],
    unit: 'Mbps',
    get zeroLabel() { return t('不限速'); },
    get title() { return t('出站带宽上限'); },
    get desc() { return t('限制此网卡向外部发送数据的最大速率，0 表示不限速'); }
  },
  stormLimit: {
    stops: [0, 50, 100, 200, 500, 1000, 2000, 5000, 10000],
    get unit() { return t('包/秒'); },
    get zeroLabel() { return t('不限制'); },
    get title() { return t('风暴限制'); },
    get desc() { return t('限制每秒广播、组播与未知单播风暴流量上限，0 表示不限制'); }
  }
};

function formatNicSteppedSliderDisplay(field, rawVal) {
  const spec = NIC_STEPPED_SLIDER_SPECS[field] || NIC_STEPPED_SLIDER_SPECS.bandwidthLimitMbps;
  let val;
  if (field === 'bandwidthLimitMbps') {
    const num = parseFloat(rawVal ?? 0);
    val = Number.isFinite(num) && num > 0 ? Math.round(num * 1000) / 1000 : 0;
  } else {
    val = Math.max(0, parseInt(rawVal ?? 0, 10) || 0);
  }
  const tooltipText = val === 0 ? spec.zeroLabel : `${val} ${spec.unit}`;
  return { val, tooltipText, spec };
}

function renderNicSteppedSliderCardHtml(nic, idx, field, renderSettingLabelHtml) {
  const { val, tooltipText, spec } = formatNicSteppedSliderDisplay(field, nic[field]);
  const stopPos = getSteppedStopPos(spec.stops, val);
  const ratio = stopPos / Math.max(1, spec.stops.length - 1);
  const inputWidth = `${Math.max(1.8, String(val).length + 0.5)}ch`;

  return `
    <div class="energy-card compact-head-mode span-2" data-nic-stepped-card="${idx}:${field}">
      <div class="energy-card-head">
        ${renderSettingLabelHtml(spec.title, spec.desc)}
        <div class="energy-val-group">
          <div class="energy-val-inline">
            <input
              type="text"
              class="energy-num-input compact-num"
              data-nic-stepped-input="${idx}:${field}"
              value="${val}"
              style="width:${inputWidth};"
            />
            <span class="energy-num-unit">${spec.unit}</span>
          </div>
        </div>
      </div>
      ${renderEnergySliderTrackHtml({
        id: `nicSteppedSlider-${field}-${idx}`,
        max: spec.stops.length - 1,
        value: Math.round(stopPos),
        ratio,
        tooltipText,
        tooltipId: `nicSteppedTooltip-${field}-${idx}`
      })}
    </div>
  `;
}

function renderNicBandwidthCardHtml(nic, idx, renderSettingLabelHtml) {
  return renderNicSteppedSliderCardHtml(nic, idx, 'bandwidthLimitMbps', renderSettingLabelHtml);
}

function resolveNicSriovState(nic) {
  const swObj = nic.isConnected
    ? activeSwitchesCatalog.find((s) => (nic.switchId ? s.id === nic.switchId : s.name === nic.switchName))
    : null;
  const rawCap = swObj?.iovVfRemaining ?? swObj?.iovCapacity ?? swObj?.iovQueuePairsRemaining;
  const hasKnownCap = rawCap !== null && rawCap !== undefined && rawCap !== '' && Number.isFinite(Number(rawCap));
  const capVal = hasKnownCap ? Number(rawCap) : null;

  let lockReason = '';
  let tone = 'action';
  if (nic.isLegacy) {
    lockReason = t('旧版网卡不支持 SR-IOV');
    tone = 'hard';
  } else if (!nic.isConnected || (swObj && swObj.iovEnabled === false)) {
    lockReason = t('请先连接支持 SR-IOV 的虚拟交换机');
  } else if (hasKnownCap && capVal <= 0) {
    lockReason = t('所选交换机报告的虚拟功能容量为 0，无法启用 SR-IOV');
  }

  // A configured synthetic adapter can still turn SR-IOV OFF even after losing a capable switch or capacity.
  const canClear = !nic.isLegacy && Boolean(nic.sriovEnabled) && Boolean(lockReason);
  const unknownHardware =
    !lockReason &&
    Boolean(nic.isConnected) &&
    (!swObj || (swObj.iovEnabled === undefined && !hasKnownCap));
  const reason = canClear
    ? lockReason
    : lockReason || (unknownHardware ? t('无法读取所选交换机的硬件能力，实际支持情况由 Hyper-V 确认') : '');
  if (!lockReason && unknownHardware) {
    tone = 'hard';
  }
  return { disabled: Boolean(lockReason) && !canClear, canClear, reason, tone };
}

function buildNicSriovBandwidthBannerHtml(nic) {
  if (!nic?.sriovEnabled || !(Number(nic.bandwidthLimitMbps || 0) > 0)) return '';
  return buildNicInfobarHtml({
    severity: 'warning',
    title: t('已启用 SR-IOV 硬件直通，出站带宽上限限速可能被硬件通道绕过')
  });
}

function hasNicSriovBypassedPolicy(nic) {
  if (!nic) return false;
  return Boolean(
    nic.macSpoofing ||
    nic.teamingAllowed ||
    nic.dhcpGuard ||
    nic.routerGuard ||
    (nic.monitorMode && nic.monitorMode !== 'None') ||
    Number(nic.stormLimit || 0) > 0 ||
    Number(nic.bandwidthLimitMbps || 0) > 0
  );
}

function buildNicSriovSecurityBannerHtml(nic) {
  if (!nic?.sriovEnabled || !hasNicSriovBypassedPolicy(nic)) return '';
  return buildNicInfobarHtml({
    severity: 'warning',
    title: t('SR-IOV 硬件直通可能绕过虚拟交换机的软件策略、镜像与流量限制')
  });
}

function renderNicSecurityGridHtml(nic, idx, renderSettingLabelHtml, { policyLocked = false, policyLockReason = '', teamingCond = null, sriovCond = null } = {}) {
  const mon = nic.monitorMode || 'None';
  const sriov = resolveNicSriovState(nic);
  const sriovCondLocked = sriovCond ? !sriovCond.canModify : policyLocked;
  const sriovCondReason = sriovCond && sriovCond.source === 'server' && sriovCond.reason
    ? sriovCond.reason
    : (sriovCond && !sriovCond.canModify && sriovCond.reason ? sriovCond.reason : policyLockReason);
  const sriovDisabled = sriov.disabled || sriovCondLocked;
  const sriovReason = sriov.disabled ? sriov.reason : (sriovCondLocked ? sriovCondReason : sriov.reason);
  const sriovTone = sriov.disabled ? sriov.tone : (sriovCondLocked ? (sriovCond?.isHardUnsupported ? 'hard' : 'action') : sriov.tone);
  const sriovSecWarnHtml = buildNicSriovSecurityBannerHtml(nic);
  const isLegacy = Boolean(nic.isLegacy);
  const toggles = [
    { key: 'macSpoofing', title: t('允许 MAC 欺骗'), desc: t('允许虚拟机修改发出帧的源 MAC 地址，软路由、嵌套虚拟化或负载均衡场景需开启') },
    {
      key: 'teamingAllowed',
      title: t('允许网卡组队'),
      desc: t('仅开启组队权限，需进入虚拟机系统内将此网卡与同一台虚拟机的其他网卡绑定聚合，不可在此选择成员'),
      disabled: isLegacy || (teamingCond ? !teamingCond.canModify : policyLocked),
      disabledReason: isLegacy ? t('旧版网卡不支持网卡组队') : (teamingCond && teamingCond.source === 'server' && teamingCond.reason ? teamingCond.reason : (teamingCond && !teamingCond.canModify && teamingCond.reason ? teamingCond.reason : policyLockReason)),
      reasonTone: isLegacy || teamingCond?.isHardUnsupported ? 'hard' : 'action'
    },
    { key: 'dhcpGuard', title: t('DHCP 防护'), desc: t('拦截来自该虚拟机的非法 DHCP 响应报文，防止局域网地址欺骗') },
    { key: 'routerGuard', title: t('路由器防护'), desc: t('拦截来自该虚拟机的非法 IPv6 路由器通告与重定向报文') }
  ];

  return `
    <div class="isa-grid-2x2">
      ${toggles
        .map((item) =>
          renderNicSwitchCardHtml({
            title: item.title,
            desc: item.desc,
            disabled: Boolean(item.disabled || policyLocked),
            disabledReason: item.disabled ? item.disabledReason : (policyLocked ? policyLockReason : ''),
            reasonTone: item.reasonTone || 'action',
            idx,
            key: item.key,
            checked: nic[item.key],
            renderSettingLabelHtml
          })
        )
        .join('')}
      <div class="isa-card uniform-1row span-2${policyLocked ? ' is-disabled' : ''}">
        <div class="isa-card-row">
          ${renderSettingLabelHtml(t('端口镜像'), t('将此网卡设为端口流量抓包监控的源端口或接收镜像的目标端口'), policyLocked ? policyLockReason : '')}
          <div class="isa-pill-track cols-3" style="min-width:240px;width:fit-content;max-width:100%;grid-template-columns:repeat(3,minmax(max-content,1fr));flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${mon === 'None' ? 'active' : ''}" data-nic-mirror-mode="${idx}:None"${policyLocked ? ' disabled' : ''}>${t('禁用')}</button>
            <button type="button" class="isa-pill-btn ${mon === 'Source' ? 'active' : ''}" data-nic-mirror-mode="${idx}:Source"${policyLocked ? ' disabled' : ''}>${t('源端口')}</button>
            <button type="button" class="isa-pill-btn ${mon === 'Destination' ? 'active' : ''}" data-nic-mirror-mode="${idx}:Destination"${policyLocked ? ' disabled' : ''}>${t('目标端口')}</button>
          </div>
        </div>
      </div>
      ${renderNicSteppedSliderCardHtml(nic, idx, 'stormLimit', renderSettingLabelHtml)}
      ${renderNicSwitchCardHtml({
        title: t('SR-IOV 硬件直通'),
        desc: t('为虚拟机直通物理网卡硬件通道，启用后将绕过软交换机策略、镜像与限速'),
        disabledReason: sriovReason,
        reasonTone: sriovTone,
        idx,
        key: 'sriovEnabled',
        checked: nic.sriovEnabled,
        disabled: sriovDisabled,
        extraCls: 'span-2',
        renderSettingLabelHtml
      })}
    </div>
    <div data-nic-sriov-sec-warn="${idx}" ${sriovSecWarnHtml ? '' : 'hidden'}>${sriovSecWarnHtml}</div>
  `;
}

function validateTrunkVlanList(raw) {
  const helpMsg = t('VLAN 列表须使用 1 至 4094 的编号或升序区间，例如 10, 20, 30-40');
  const text = String(raw || '').trim();
  if (!text) return helpMsg;
  const parts = text.split(',').map((s) => s.trim()).filter(Boolean);
  if (parts.length === 0) return helpMsg;
  for (const part of parts) {
    const bounds = part.split('-').map((s) => s.trim());
    if (bounds.length > 2) return helpMsg;
    if (!/^\d+$/.test(bounds[0])) return helpMsg;
    const first = Number(bounds[0]);
    if (!Number.isInteger(first) || first < 1 || first > 4094) return helpMsg;
    if (bounds.length === 2) {
      if (!/^\d+$/.test(bounds[1])) return helpMsg;
      const last = Number(bounds[1]);
      if (!Number.isInteger(last) || last < first || last > 4094) return helpMsg;
    }
  }
  return null;
}

function buildDeviceInlineBannerHtml({ severity = 'info', title, desc = '', actionHtml = '' }) {
  const sevCls = severity === 'error' ? '' : `is-${severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[severity] || ST_PARENT_BADGE_GLYPHS.info;
  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="nic-banner-line">
        <span class="nic-banner-title">${escapeDeviceHtml(title)}</span>
        ${desc ? `<span class="nic-banner-detail">${escapeDeviceHtml(desc)}</span>` : ''}
      </div>
      ${actionHtml}
    </div>
  `;
}

function buildNicInfobarHtml({ severity = 'info', title, desc = '' }) {
  return buildDeviceInlineBannerHtml({ severity, title, desc });
}

function buildNicVlanContextInfobarHtml(nic) {
  const mode = nic.vlanMode || 'Off';
  if (mode === 'Off') return '';

  if (mode === 'Trunk') {
    const syntaxErr = validateTrunkVlanList(nic.trunkAllowedVlans);
    if (syntaxErr) {
      return buildNicInfobarHtml({
        severity: 'error',
        title: syntaxErr
      });
    }
  }

  const pvRole = nic.pvlanMode || 'Isolated';
  if (!nic.isConnected) {
    return buildNicInfobarHtml({
      severity: 'info',
      title: t('未连接虚拟交换机，策略将在接入后生效')
    });
  }

  if (mode !== 'Access' && mode !== 'Trunk' && mode !== 'Private') {
    return '';
  }

  if (mode === 'Private' && pvRole !== 'Promiscuous') {
    const pId = Number(nic.pvlanPrimaryId || 0);
    const sId = Number(nic.pvlanSecondaryId || 0);
    if (pId >= 1 && sId >= 1 && pId === sId) {
      return buildNicInfobarHtml({
        severity: 'error',
        title: t('主 VLAN ID 与辅助 VLAN ID 不能相同')
      });
    }
  }

  const swObj = activeSwitchesCatalog.find((s) => (nic.switchId ? s.id === nic.switchId : s.name === nic.switchName));
  const swMode = String(swObj?.mode || '').trim();

  if (swMode === 'NAT') {
    return buildNicInfobarHtml({
      severity: 'warning',
      title: t('NAT 交换机开启 VLAN 后无法访问外网')
    });
  }

  if (swMode === '外部桥接' || swMode === t('外部桥接')) {
    return buildNicInfobarHtml({
      severity: 'info',
      title: t('需物理网卡与上游交换机放行对应 VLAN')
    });
  }

  if (mode === 'Trunk') {
    return buildNicInfobarHtml({
      severity: 'info',
      title: t('须在虚拟机系统内配置对应 VLAN 子接口')
    });
  }

  if (mode === 'Private' && pvRole !== 'Promiscuous') {
    return buildNicInfobarHtml({
      severity: 'info',
      title: t('隔离与团体端口需同主 VLAN 混杂端口才可通网关')
    });
  }

  return '';
}

function normalizeNicPolicyTab(tab) {
  if (tab === 'vlan') return 'vlan';
  if (tab === 'security' || tab === 'offload' || tab === 'more' || tab === 'advanced') return 'security';
  return 'connection';
}

function toNicTabIconEntity(raw, fallbackHex) {
  const hex = String(raw || '').replace(/[^0-9A-Fa-f]/g, '').toUpperCase();
  return `&#x${/^[0-9A-F]{4,5}$/.test(hex) ? hex : fallbackHex};`;
}

function renderNicOneScreenConvergedEditorHtml(
  nic,
  idx,
  running,
  renderSettingLabelHtml,
  activePolicyTab = 'connection',
  trailingActionsHtml = '',
  policyIconOverrides = null,
  pivotOpts = {},
  { savedNic = null, activeSwitches = activeSwitchesCatalog, policyLocked = false, policyLockReason = '', staticMacCond = null, teamingCond = null, sriovCond = null } = {}
) {
  const macLocked = staticMacCond ? !staticMacCond.canModify : running;
  const macLockReason = staticMacCond && staticMacCond.source === 'server' && staticMacCond.reason
    ? staticMacCond.reason
    : (staticMacCond && !staticMacCond.canModify && staticMacCond.reason ? staticMacCond.reason : t('关闭虚拟机后可设置静态 MAC 地址'));
  const macLockTone = staticMacCond?.isHardUnsupported ? 'hard' : 'action';
  const tab = normalizeNicPolicyTab(activePolicyTab);
  const switchList = Array.isArray(activeSwitches) ? activeSwitches : [];
  const matchedSwitch = nic.isConnected
    ? switchList.find((sw) => (nic.switchId && sw.id ? sw.id === nic.switchId : sw.name === nic.switchName))
    : null;
  const missingSwitchName =
    nic.isConnected && !matchedSwitch
      ? String(nic.switchName || savedNic?.switchName || '').trim()
      : '';
  const switchOptions = [
    `<option value="__disconnected__" ${!nic.isConnected ? 'selected' : ''}>${t('未连接')}</option>`,
    ...switchList.map(
      (sw) =>
        `<option value="${escapeDeviceHtml(sw.name)}" ${matchedSwitch === sw ? 'selected' : ''}>${escapeDeviceHtml(sw.name)}</option>`
    )
  ];
  if (missingSwitchName) {
    switchOptions.push(
      `<option value="${escapeDeviceHtml(missingSwitchName)}" selected>${escapeDeviceHtml(tf('{0}（当前不可用）', missingSwitchName))}</option>`
    );
  }
  const switchOptionsHtml = switchOptions.join('');
  const switchDisabled = policyLocked || switchOptions.length <= 1;
  const switchReason = policyLocked ? policyLockReason : (switchOptions.length <= 1 ? t('宿主机没有可用的虚拟交换机') : '');

  const hasSavedReportedMac = savedNic?.hasReportedMac !== false && Boolean(formatNicMac(savedNic?.macAddress));
  const reportedDynamicMac =
    savedNic && !savedNic.isStaticMac && hasSavedReportedMac ? formatNicMac(savedNic.macAddress) : '';
  const dynamicMacPreview = reportedDynamicMac || (savedNic?.isStaticMac ? t('自动分配') : t('尚未分配'));

  const advIcon = toNicTabIconEntity(policyIconOverrides?.security, 'E71C');
  const advLabel = t(String(policyIconOverrides?.securityLabel || '').trim() || '策略');

  const policyTabs = [
    { key: 'connection', icon: '&#xE71B;', label: t('连接') },
    { key: 'vlan', icon: '&#xE8EC;', label: 'VLAN' },
    { key: 'security', icon: advIcon, label: advLabel }
  ];

  const tabsHtml = renderPivotTrackHtml(
    policyTabs
      .map(
        (t) => `
          <button class="st-pivot-btn ${tab === t.key ? 'active' : ''}" data-nic-policy-tab="${t.key}" type="button" role="tab" aria-selected="${tab === t.key}">
            <span class="fi" style="font-size:15px;">${t.icon}</span>
            <span>${t.label}</span>
          </button>
        `
      )
      .join(''),
    trailingActionsHtml,
    pivotOpts
  );

  let bodyHtml = '';
  if (tab === 'connection') {
    const sriovBwWarnHtml = buildNicSriovBandwidthBannerHtml(nic);
    bodyHtml = `
      <div class="nic-policy-group">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2 ${switchDisabled ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(t('虚拟交换机'), t('切换网卡接入的虚拟交换机，或设为“未连接”拔出虚拟网线'), switchReason)}
              <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                <select class="winui-select" data-nic-switch-select="${idx}" style="width:240px;" ${switchDisabled ? 'disabled' : ''}>
                  ${switchOptionsHtml}
                </select>
              </div>
            </div>
          </div>

          <div class="isa-card uniform-1row span-2 ${macLocked ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(t('静态 MAC 地址'), t('关闭时由地址池自动分配，开启后可手动指定 12 位十六进制静态 MAC 地址'), macLocked ? macLockReason : '', macLockTone)}
              <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
                ${
                  nic.isStaticMac
                    ? `<input type="text" class="winui-textbox" data-nic-mac-input="${idx}" style="width:156px;height:30px;font-family:Consolas,monospace;font-size:12.5px;" value="${escapeDeviceHtml(formatNicMac(nic.macAddress))}" placeholder="00:15:5D:01:2A:0E" ${macLocked ? 'disabled' : ''} />`
                    : `<span class="nic-mac-preview">${escapeDeviceHtml(dynamicMacPreview)}</span>`
                }
                <div
                  class="winui-switch ${nic.isStaticMac ? 'on' : ''} ${macLocked ? 'disabled is-locked' : ''}"
                  data-nic-static-mac-toggle="${idx}"
                  data-custom-switch="true"
                  role="switch"
                  aria-checked="${Boolean(nic.isStaticMac)}"
                  aria-disabled="${macLocked}"
                >
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
          </div>

          ${renderNicBandwidthCardHtml(nic, idx, renderSettingLabelHtml)}
        </div>
        <div data-nic-sriov-bw-warn="${idx}" ${sriovBwWarnHtml ? '' : 'hidden'}>${sriovBwWarnHtml}</div>
      </div>
    `;
  } else if (tab === 'vlan') {
    const vlanWarnHtml = buildNicVlanContextInfobarHtml(nic);
    bodyHtml = `
      <div class="nic-policy-group">
        ${renderNicVlanGridHtml(nic, idx, renderSettingLabelHtml)}
        <div data-nic-vlan-warn="${idx}" ${vlanWarnHtml ? '' : 'hidden'}>${vlanWarnHtml}</div>
      </div>
    `;
  } else {
    bodyHtml = `
      <div class="nic-policy-group">
        ${renderNicSecurityGridHtml(nic, idx, renderSettingLabelHtml, { policyLocked, policyLockReason, teamingCond, sriovCond })}
      </div>
    `;
  }

  return `
    <div class="nic-section-stack" style="gap:16px;">
      ${tabsHtml}
      ${bodyHtml}
    </div>
  `;
}

/* ============================================================================
 * Guided Add Network Adapter View (Compact Single WinUI Card + ComboBox Switch)
 * ============================================================================ */
function renderNicGuidedAddViewHtml(state, vm, running, renderSettingLabelHtml, adapters = [], condOverrides = {}) {
  const staticMacCond = condOverrides.staticMacCond || null;
  const addLegacyCond = condOverrides.addLegacyCond || null;
  const form = state.nicAddForm;
  const macLocked = staticMacCond ? !staticMacCond.canModify : running;
  const vmGen = getVmGeneration(state, vm);
  const canUseLegacy = addLegacyCond ? addLegacyCond.canModify : (vmGen === 1 && !running);
  const legacyTooltip =
    t('默认关闭，绝大多数系统请使用标准高速网卡。适合安装 XP 等老旧系统，或需要传统 BIOS PXE 引导的场景，不支持硬件加速。');
  const legacyReason = !canUseLegacy ? ((addLegacyCond?.source === 'server' && addLegacyCond.reason) ? addLegacyCond.reason : (vmGen !== 1 ? t('第 2 代虚拟机不支持旧版网卡') : (addLegacyCond?.reason || t('关闭第 1 代虚拟机后可添加旧版网卡')))) : '';
  const legacyTone = addLegacyCond?.isHardUnsupported || vmGen !== 1 ? 'hard' : 'action';
  const macTooltip =
    t('关闭时由地址池自动分配，开启后可手动指定 12 位十六进制静态 MAC 地址');
  const macReason = macLocked ? ((staticMacCond?.source === 'server' && staticMacCond.reason) ? staticMacCond.reason : (staticMacCond?.reason || t('关闭虚拟机后可设置静态 MAC 地址'))) : '';
  const macTone = staticMacCond?.isHardUnsupported ? 'hard' : 'action';
  const macPlaceholder =
    form.macExample !== undefined
      ? (form.macExample || t('请输入静态 MAC 地址'))
      : (suggestStaticMac(adapters) || t('请输入静态 MAC 地址'));

  const activeSwitches = getActiveHostSwitches(state);
  const switchLocked = activeSwitches.length === 0;
  const switchTooltip = t('选择要连接的宿主机虚拟交换机，或设为“未连接”');
  const switchReason = switchLocked ? t('宿主机没有可用的虚拟交换机，可以先创建未连接的网卡') : '';

  const switchOptionsHtml =
    switchLocked
      ? `<option value="__disconnected__" selected>${t('未连接')}</option>`
      : [
          ...activeSwitches.map(
            (sw) =>
              `<option value="${escapeDeviceHtml(sw.name)}" ${form.targetSwitch === sw.name ? 'selected' : ''}>${escapeDeviceHtml(sw.name)}</option>`
          ),
          `<option value="__disconnected__" ${form.targetSwitch === '__disconnected__' ? 'selected' : ''}>${t('未连接')}</option>`
        ].join('');

  return `
    <div class="dev-stack">
      <div class="winui-card" style="margin-bottom:0;">
        <div class="winui-card-row">
          <div style="${switchLocked ? 'opacity:0.48;' : ''}">
            ${renderSettingLabelHtml(t('虚拟交换机'), switchTooltip, switchReason)}
          </div>
          <select
            class="winui-select"
            id="nicAddSwitchSelect"
            style="width:240px;"
            ${switchLocked ? 'disabled' : ''}
          >
            ${switchOptionsHtml}
          </select>
        </div>

        <div class="winui-card-row">
          <div style="${macLocked ? 'opacity:0.48;' : ''}">
            ${renderSettingLabelHtml(t('静态 MAC 地址'), macTooltip, macReason, macTone)}
          </div>
          <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
            ${
              form.isStaticMac && !macLocked
                ? `<input type="text" class="winui-textbox" id="nicAddMacInput" style="width:158px;height:30px;font-family:Consolas,monospace;font-size:12.5px;" value="${escapeDeviceHtml(form.staticMac || '')}" placeholder="${escapeDeviceHtml(macPlaceholder)}" />`
                : ''
            }
            <div
              class="winui-switch ${form.isStaticMac && !macLocked ? 'on' : ''} ${macLocked ? 'disabled is-locked' : ''}"
              id="nicAddStaticMacSwitch"
              data-custom-switch="true"
              role="switch"
              aria-checked="${form.isStaticMac && !macLocked}"
              aria-disabled="${macLocked}"
            >
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>

        <div class="winui-card-row">
          <div style="${!canUseLegacy ? 'opacity:0.48;' : ''}">
            ${renderSettingLabelHtml(t('旧版网卡'), legacyTooltip, legacyReason, legacyTone)}
          </div>
          <div
            class="winui-switch ${form.isLegacy && canUseLegacy ? 'on' : ''} ${!canUseLegacy ? 'disabled is-locked' : ''}"
            id="nicAddLegacySwitch"
            data-custom-switch="true"
            role="switch"
            aria-checked="${form.isLegacy && canUseLegacy}"
            aria-disabled="${!canUseLegacy}"
          >
            <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
          </div>
        </div>
      </div>
    </div>
  `;
}

function renderNicCardHeaderHtml(nic, idx, opts = {}) {
  const { showPolicyBtn = false, readOnly = false, removeDisabled = false, removeReason = '' } = opts;
  const expanded = nic.expanded === true;
  const removeTitle = removeDisabled && removeReason ? escapeDeviceHtml(removeReason) : t('移除网卡');

  return `
    <div class="dev-b-head" data-nic-head-click="${idx}">
      <div class="tc-head-icon-box ${nic.isConnected ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
        <span class="fi">&#xE839;</span>
      </div>
      <div class="dev-b-identity">
        <div style="display:flex;align-items:center;gap:8px;min-width:0;flex-wrap:wrap;">
          <span class="dev-b-title">${escapeDeviceHtml(t(nic.name))}</span>
        </div>
      </div>
      <div class="dev-b-actions" data-stop-prop>
        ${
          showPolicyBtn
            ? `<button class="round-icon-btn" title="${t('配置网卡')}" data-nic-open-policy="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF6AA;</span></button>`
            : ''
        }
        ${readOnly ? '' : `<button class="round-icon-btn${removeDisabled ? ' is-disabled' : ''}" title="${removeTitle}" data-nic-remove="${idx}" type="button"${removeDisabled ? ' disabled aria-disabled="true"' : ''}>
          <span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span>
        </button>`}
        <button class="dev-b-chevron" type="button" aria-label="${expanded ? t('折叠网卡详情') : t('展开网卡详情')}" data-nic-chevron="${idx}"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></button>
      </div>
    </div>
  `;
}

function getNicChangedSectionLabels(saved, draft, running = false) {
  if (!saved || !draft) return [];
  const labels = [];
  const connChanged =
    Boolean(saved.isConnected) !== Boolean(draft.isConnected) ||
    (draft.isConnected &&
      (saved.switchId && draft.switchId
        ? saved.switchId !== draft.switchId
        : String(saved.switchName || '') !== String(draft.switchName || '')));
  if (connChanged) labels.push(t('虚拟交换机'));

  const macChanged =
    !running &&
    (Boolean(saved.isStaticMac) !== Boolean(draft.isStaticMac) ||
      (draft.isStaticMac &&
        (normalizeStaticMac(saved.macAddress) ?? String(saved.macAddress || '').trim()) !==
          (normalizeStaticMac(draft.macAddress) ?? String(draft.macAddress || '').trim())));
  if (macChanged) labels.push(t('MAC 地址'));

  const savedVlan = saved.vlanMode || 'Off';
  const draftVlan = draft.vlanMode || 'Off';
  const vlanChanged =
    savedVlan !== draftVlan ||
    (draftVlan === 'Access' && Number(saved.accessVlanId ?? 20) !== Number(draft.accessVlanId ?? 20)) ||
    (draftVlan === 'Trunk' &&
      (Number(saved.nativeVlanId ?? 1) !== Number(draft.nativeVlanId ?? 1) ||
        String(saved.trunkAllowedVlans || '').trim() !== String(draft.trunkAllowedVlans || '').trim())) ||
    (draftVlan === 'Private' &&
      ((saved.pvlanMode || 'Isolated') !== (draft.pvlanMode || 'Isolated') ||
        Number(saved.pvlanPrimaryId ?? 100) !== Number(draft.pvlanPrimaryId ?? 100) ||
        ((draft.pvlanMode || 'Isolated') !== 'Promiscuous' &&
          Number(saved.pvlanSecondaryId ?? 101) !== Number(draft.pvlanSecondaryId ?? 101))));
  if (vlanChanged) labels.push('VLAN');

  if (Math.round(Number(saved.bandwidthLimitMbps || 0) * 1_000_000) !== Math.round(Number(draft.bandwidthLimitMbps || 0) * 1_000_000)) {
    labels.push(t('出站带宽上限'));
  }

  const securityChanged =
    Boolean(saved.macSpoofing) !== Boolean(draft.macSpoofing) ||
    Boolean(saved.teamingAllowed) !== Boolean(draft.teamingAllowed) ||
    Boolean(saved.dhcpGuard) !== Boolean(draft.dhcpGuard) ||
    Boolean(saved.routerGuard) !== Boolean(draft.routerGuard) ||
    (saved.monitorMode || 'None') !== (draft.monitorMode || 'None') ||
    Number(saved.stormLimit || 0) !== Number(draft.stormLimit || 0) ||
    Boolean(saved.sriovEnabled) !== Boolean(draft.sriovEnabled);
  if (securityChanged) labels.push(t('安全与硬件直通设置'));

  return labels;
}

function formatNicPolicyAppliedToast(saved, draft, running = false) {
  const adapterName = saved?.name || t('网络适配器');
  const labels = getNicChangedSectionLabels(saved, draft, running);
  if (labels.length > 0 && labels.length <= 2) {
    return tf('已应用“{0}”的{1}', adapterName, labels.join(t('、')));
  }
  return tf('已保存“{0}”的网卡设置', adapterName);
}

function isNicPolicyDirty(saved, draft) {
  if (!saved || !draft) return false;
  if (Boolean(saved.isConnected) !== Boolean(draft.isConnected)) return true;
  if (
    draft.isConnected &&
    (saved.switchId && draft.switchId
      ? saved.switchId !== draft.switchId
      : String(saved.switchName || '') !== String(draft.switchName || ''))
  ) return true;
  if (Boolean(saved.isStaticMac) !== Boolean(draft.isStaticMac)) return true;
  if (draft.isStaticMac) {
    const cleanSaved = normalizeStaticMac(saved.macAddress) ?? String(saved.macAddress || '').trim();
    const cleanDraft = normalizeStaticMac(draft.macAddress) ?? String(draft.macAddress || '').trim();
    if (cleanSaved !== cleanDraft) return true;
  }
  if (Math.round(Number(saved.bandwidthLimitMbps || 0) * 1_000_000) !== Math.round(Number(draft.bandwidthLimitMbps || 0) * 1_000_000)) return true;
  const savedVlan = saved.vlanMode || 'Off';
  const draftVlan = draft.vlanMode || 'Off';
  if (savedVlan !== draftVlan) return true;
  if (draftVlan === 'Access' && Number(saved.accessVlanId ?? 20) !== Number(draft.accessVlanId ?? 20)) return true;
  if (draftVlan === 'Trunk') {
    if (Number(saved.nativeVlanId ?? 1) !== Number(draft.nativeVlanId ?? 1)) return true;
    if (String(saved.trunkAllowedVlans || '').trim() !== String(draft.trunkAllowedVlans || '').trim()) return true;
  }
  if (draftVlan === 'Private') {
    const savedRole = saved.pvlanMode || 'Isolated';
    const draftRole = draft.pvlanMode || 'Isolated';
    if (savedRole !== draftRole) return true;
    if (Number(saved.pvlanPrimaryId ?? 100) !== Number(draft.pvlanPrimaryId ?? 100)) return true;
    if (draftRole !== 'Promiscuous' && Number(saved.pvlanSecondaryId ?? 101) !== Number(draft.pvlanSecondaryId ?? 101)) return true;
  }
  if (Boolean(saved.macSpoofing) !== Boolean(draft.macSpoofing)) return true;
  if (Boolean(saved.teamingAllowed) !== Boolean(draft.teamingAllowed)) return true;
  if (Boolean(saved.dhcpGuard) !== Boolean(draft.dhcpGuard)) return true;
  if (Boolean(saved.routerGuard) !== Boolean(draft.routerGuard)) return true;
  if ((saved.monitorMode || 'None') !== (draft.monitorMode || 'None')) return true;
  if (Number(saved.stormLimit || 0) !== Number(draft.stormLimit || 0)) return true;
  if (Boolean(saved.sriovEnabled) !== Boolean(draft.sriovEnabled)) return true;
  return false;
}

function validateNicPolicyConfig(target, state, vm, showNotice, rerender) {
  if (!target) return true;
  if (isVmPoweredOff(vm) && target.isStaticMac) {
    const cleanMac = normalizeStaticMac(target.macAddress);
    if (!cleanMac) {
      if ((state.nicMode === 'policy' || state.nicMode === 'edit') && normalizeNicPolicyTab(state.nicPolicyTab) !== 'connection') {
        state.nicPolicyTab = 'connection';
        rerender();
      }
      showNotice(tf('请输入有效的静态 MAC 地址，例如 {0}', '00:15:5D:01:2A:0E'), 'error');
      return false;
    }
    target.macAddress = formatNicMac(cleanMac);
  }
  if (target.vlanMode === 'Trunk') {
    const trunkErr = validateTrunkVlanList(target.trunkAllowedVlans);
    if (trunkErr) {
      if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
        state.nicPolicyTab = 'vlan';
        rerender();
      }
      showNotice(trunkErr, 'error');
      return false;
    }
  }
  if (target.vlanMode === 'Private') {
    const pvRole = target.pvlanMode || 'Isolated';
    const primaryId = Number(target.pvlanPrimaryId || 0);
    const secondaryId = Number(target.pvlanSecondaryId || 0);
    if (!Number.isInteger(primaryId) || primaryId < 1 || primaryId > 4094) {
      if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
        state.nicPolicyTab = 'vlan';
        rerender();
      }
      showNotice(t('主 VLAN ID 须为 1 至 4094 之间的整数'), 'error');
      return false;
    }
    if (pvRole !== 'Promiscuous') {
      if (!Number.isInteger(secondaryId) || secondaryId < 1 || secondaryId > 4094) {
        if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
          state.nicPolicyTab = 'vlan';
          rerender();
        }
        showNotice(t('辅助 VLAN ID 须为 1 至 4094 之间的整数'), 'error');
        return false;
      }
      if (primaryId === secondaryId) {
        if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
          state.nicPolicyTab = 'vlan';
          rerender();
        }
        showNotice(t('主 VLAN ID 与辅助 VLAN ID 不能相同'), 'error');
        return false;
      }
    }
  }
  return true;
}

export function renderNetworkWorkbench(host, ctx) {
  const {
    state,
    vm,
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    notifyParentNicState
  } = ctx;

  activeSwitchesCatalog = ctx.isLive ? (ctx.AVAILABLE_VSWITCHES || []) : AVAILABLE_VSWITCHES;

  const rerender = () => {
    if (!ctx.isLive) syncVmAdaptersFromNetworkState(state, vm);
    renderNetworkWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    notifyParentNicState?.();
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const isLiveReadOnly = Boolean(ctx.isLive && !ctx.serverAdapter);

  if (ctx.isLive) {
    const prevList = (state.networkAdaptersByVm || {})[vm.id] || [];
    const prevState = new Map(prevList.map((a) => [String(a.deviceId || a.id || ''), { expanded: a.expanded, activeSubTab: a.activeSubTab }]));
    (state.networkAdaptersByVm ||= {})[vm.id] = (Array.isArray(vm.adapters) ? vm.adapters : []).map((a, idx) => {
      const ui = createNicAdapterState(a, idx);
      const key = String(a.deviceId || a.id || ui.id || '');
      const keep = prevState.get(key);
      const extExpanded = isLiveReadOnly ? Boolean(state?.liveExpandedNic?.[`${vm.id}/${key}`]) : false;
      return {
        ...ui,
        id: key || ui.id,
        deviceId: a.deviceId || key || '',
        switchId: a.switchId || '',
        expanded: extExpanded || keep?.expanded || false,
        activeSubTab: keep?.activeSubTab || ui.activeSubTab || 'connection',
        _raw: a._raw
      };
    });
  }
  const adapters = ensureNetworkState(state, vm);
  if (!ctx.isLive) syncVmAdaptersFromNetworkState(state, vm);
  ctx.setPageTabsTrailingAction?.('', null);
  const running = isVmRunningState(vm);
  const poweredOff = isVmPoweredOff(vm);
  const offOrRunning = isVmPoweredOffOrRunning(vm);
  const vmGen = getVmGeneration(state, vm);
  const notOff = !poweredOff;
  const vmDetail = ctx.vmDetail ?? (vm?.id ? (ctx.getVmDetail?.(vm.id) ?? ctx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null);
  const addSyntheticCond = getVmFieldCondition(vm, vmDetail, 'Network.AddSynthetic', () => ({
    canModify: vmGen === 1 ? poweredOff : offOrRunning,
    reason: vmGen === 1 ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可添加网卡')
  }));
  const addLegacyCond = getVmFieldCondition(vm, vmDetail, 'Network.AddLegacy', () => ({
    canModify: vmGen === 1 && poweredOff,
    isHardUnsupported: vmGen !== 1,
    reason: vmGen !== 1 ? t('第 2 代虚拟机不支持旧版网卡') : (poweredOff ? '' : t('关闭第 1 代虚拟机后可添加旧版网卡'))
  }));
  const staticMacCond = getVmFieldCondition(vm, vmDetail, 'Network.StaticMac', () => ({
    canModify: poweredOff,
    reason: poweredOff ? '' : t('关闭虚拟机后可设置静态 MAC 地址')
  }));
  const teamingCond = getVmFieldCondition(vm, vmDetail, 'Network.TeamingAllowed', () => ({
    canModify: offOrRunning,
    reason: offOrRunning ? '' : t('仅在虚拟机已关机或正在运行时可修改此项')
  }));
  const sriovCond = getVmFieldCondition(vm, vmDetail, 'Network.SriovEnabled', () => ({
    canModify: offOrRunning,
    reason: offOrRunning ? '' : t('仅在虚拟机已关机或正在运行时可修改此项')
  }));
  const canAddNic = addSyntheticCond.canModify;
  const addNicLockReason = !canAddNic ? ((addSyntheticCond.source === 'server' && addSyntheticCond.reason) ? addSyntheticCond.reason : (addSyntheticCond.reason || (vmGen === 1 ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可添加网卡')))) : '';
  const policyLocked = !offOrRunning;
  const policyLockReason = t('仅在虚拟机已关机或正在运行时可修改此项');

  const parseTrunkVlanList = (raw) => {
    const ids = new Set();
    String(raw || '').split(/[,，\s]+/).forEach((tok) => {
      const t = tok.trim();
      if (!t) return;
      const range = t.match(/^(\d+)-(\d+)$/);
      if (range) {
        const a = Number(range[1]);
        const b = Number(range[2]);
        for (let i = Math.min(a, b); i <= Math.min(4094, Math.max(a, b)); i++) {
          if (i >= 1 && i <= 4094) ids.add(i);
        }
      } else if (/^\d+$/.test(t)) {
        const n = Number(t);
        if (n >= 1 && n <= 4094) ids.add(n);
      }
    });
    return Array.from(ids).sort((a, b) => a - b);
  };

  const applyLiveNicPolicy = async (savedNic, draftNic) => {
    const activeSwitches = getActiveHostSwitches(state);
    let workingNic = savedNic;
    const findSwitchIdByName = (name) => {
      const sw = activeSwitches.find((s) => s.name === name);
      return sw?.id || null;
    };
    const nextConnId = draftNic.isConnected
      ? (findSwitchIdByName(draftNic.switchName) || (draftNic.switchName === savedNic.switchName ? savedNic.switchId : null) || null)
      : null;
    const connChanged = Boolean(savedNic.isConnected) !== Boolean(draftNic.isConnected) || (draftNic.isConnected && savedNic.switchName !== draftNic.switchName);
    const macChanged = Boolean(savedNic.isStaticMac) !== Boolean(draftNic.isStaticMac) ||
      (draftNic.isStaticMac && formatNicMac(savedNic.macAddress) !== formatNicMac(draftNic.macAddress));

    const refreshCurrentHandle = async () => {
      await ctx.refreshVm?.(vm.id);
      const updated = (vm.adapters || []).find((a) => (a.deviceId || a.id) === (savedNic.deviceId || savedNic.id));
      if (updated) workingNic = updated;
    };

    if (connChanged) {
      if (draftNic.isConnected && !nextConnId) {
        throw new Error(t('未找到目标虚拟交换机，请刷新后重试'));
      }
      await ctx.serverAdapter.updateNetworkConnection(vm.id, workingNic, nextConnId);
      await refreshCurrentHandle();
    }
    if (macChanged && isVmPoweredOff(vm)) {
      const nextMac = draftNic.isStaticMac ? formatNicMac(draftNic.macAddress) : '';
      await ctx.serverAdapter.setAdapterMacAddress(vm.id, workingNic, nextMac);
      await refreshCurrentHandle();
    }

    const propVals = {};
    const vlanProps = [];
    const bandwidthProps = [];
    const securityProps = [];

    if ((savedNic.vlanMode || 'Off') !== (draftNic.vlanMode || 'Off')) {
      propVals.VlanMode = draftNic.vlanMode || 'Off';
      vlanProps.push('VlanMode');
    }
    if (Number(savedNic.accessVlanId || 0) !== Number(draftNic.accessVlanId || 0) || (draftNic.vlanMode === 'Access' && vlanProps.includes('VlanMode'))) {
      propVals.AccessVlanId = Number(draftNic.accessVlanId || 0);
      if (!vlanProps.includes('AccessVlanId')) vlanProps.push('AccessVlanId');
    }
    if (Number(savedNic.nativeVlanId || 0) !== Number(draftNic.nativeVlanId || 0) || (draftNic.vlanMode === 'Trunk' && vlanProps.includes('VlanMode'))) {
      propVals.NativeVlanId = Number(draftNic.nativeVlanId || 1);
      if (!vlanProps.includes('NativeVlanId')) vlanProps.push('NativeVlanId');
    }
    if (String(savedNic.trunkAllowedVlans || '') !== String(draftNic.trunkAllowedVlans || '') || (draftNic.vlanMode === 'Trunk' && vlanProps.includes('VlanMode'))) {
      propVals.TrunkAllowedVlanIds = parseTrunkVlanList(draftNic.trunkAllowedVlans);
      if (!vlanProps.includes('TrunkAllowedVlanIds')) vlanProps.push('TrunkAllowedVlanIds');
    }
    if ((savedNic.pvlanMode || 'Isolated') !== (draftNic.pvlanMode || 'Isolated') || (draftNic.vlanMode === 'Private' && vlanProps.includes('VlanMode'))) {
      propVals.PvlanMode = draftNic.pvlanMode || 'Isolated';
      if (!vlanProps.includes('PvlanMode')) vlanProps.push('PvlanMode');
    }
    const modeChangedToPrivate = draftNic.vlanMode === 'Private' && vlanProps.includes('VlanMode');
    const pvRoleChanged = (savedNic.pvlanMode || 'Isolated') !== (draftNic.pvlanMode || 'Isolated');
    if (Number(savedNic.pvlanPrimaryId || 0) !== Number(draftNic.pvlanPrimaryId || 0) || modeChangedToPrivate) {
      propVals.PvlanPrimaryId = Number(draftNic.pvlanPrimaryId || 0);
      if (!vlanProps.includes('PvlanPrimaryId')) vlanProps.push('PvlanPrimaryId');
    }
    if (
      (draftNic.pvlanMode || 'Isolated') !== 'Promiscuous' &&
      (Number(savedNic.pvlanSecondaryId || 0) !== Number(draftNic.pvlanSecondaryId || 0) || modeChangedToPrivate || pvRoleChanged)
    ) {
      propVals.PvlanSecondaryId = Number(draftNic.pvlanSecondaryId || 0);
      if (!vlanProps.includes('PvlanSecondaryId')) vlanProps.push('PvlanSecondaryId');
    }
    if (vlanProps.length > 0 && !vlanProps.includes('VlanMode')) {
      propVals.VlanMode = draftNic.vlanMode || 'Off';
      vlanProps.unshift('VlanMode');
    }

    const prevBps = Math.round(Number(savedNic.bandwidthLimitMbps || 0) * 1_000_000);
    const nextBps = Math.round(Number(draftNic.bandwidthLimitMbps || 0) * 1_000_000);
    if (prevBps !== nextBps) {
      propVals.BandwidthLimitBitsPerSecond = nextBps;
      bandwidthProps.push('BandwidthLimitBitsPerSecond');
    }

    const secChecks = [
      ['macSpoofing', 'MacSpoofingAllowed', Boolean(draftNic.macSpoofing)],
      ['teamingAllowed', 'TeamingAllowed', Boolean(draftNic.teamingAllowed)],
      ['dhcpGuard', 'DhcpGuardEnabled', Boolean(draftNic.dhcpGuard)],
      ['routerGuard', 'RouterGuardEnabled', Boolean(draftNic.routerGuard)],
      ['monitorMode', 'MonitorMode', draftNic.monitorMode || 'None'],
      ['stormLimit', 'StormLimit', Number(draftNic.stormLimit || 0)],
      ['sriovEnabled', 'SriovEnabled', Boolean(draftNic.sriovEnabled)]
    ];
    for (const [uiKey, coreProp, nextVal] of secChecks) {
      if (savedNic[uiKey] !== draftNic[uiKey]) {
        propVals[coreProp] = nextVal;
        securityProps.push(coreProp);
      }
    }

    const prevAdaptersRef = vm.adapters;
    if (vlanProps.length > 0 || bandwidthProps.length > 0 || securityProps.length > 0) {
      await ctx.serverAdapter.applyAdapterPolicy(vm.id, workingNic, propVals, { vlanProps, bandwidthProps, securityProps });
    }
    if (vm.adapters === prevAdaptersRef) {
      await ctx.refreshVm?.(vm.id);
    }
  };

  // =========================================================================
  // Guided Add Network Adapter Sub-View (Like GPU Add & Storage Add)
  // =========================================================================
  if (!isLiveReadOnly && state.nicMode === 'add') {
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="nicAddCancelBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="nicAddConfirmBtn" type="button"${canAddNic ? '' : ` disabled title="${escapeDeviceHtml(addNicLockReason)}"`}>${t('添加')}</button>`,
      null
    );
    host.innerHTML = renderNicGuidedAddViewHtml(state, vm, notOff, renderSettingLabelHtml, adapters, { staticMacCond, addLegacyCond });
    bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, null, ctx);
    return;
  }

  // =========================================================================
  // 1-Screen Converged Port Policy Sub-View
  // =========================================================================
  if (!isLiveReadOnly && (state.nicMode === 'policy' || state.nicMode === 'edit')) {
    let targetIdx = adapters.findIndex((a) => a.id === state.nicEditTargetId);
    if (targetIdx < 0) targetIdx = 0;
    const savedNic = adapters[targetIdx];
    if (!savedNic) {
      state.nicPolicyDraft = null;
      state.nicPolicyDraftVmId = null;
      state.nicMode = 'list';
      rerender();
      return;
    }

    if (!state.nicPolicyDraft || state.nicPolicyDraftVmId !== vm.id || state.nicPolicyDraft.id !== savedNic.id) {
      state.nicPolicyDraft = structuredClone(savedNic);
      state.nicPolicyDraftVmId = vm.id;
    }
    const draftNic = state.nicPolicyDraft;
    const policyDirty = isNicPolicyDirty(savedNic, draftNic);
    const activeSwitches = getActiveHostSwitches(state);

    const policyIconOverrides = {
      security: state.nicAdvIcon,
      securityLabel: state.nicAdvLabel
    };

    host.innerHTML = `
      <div class="dev-stack">
        ${renderNicOneScreenConvergedEditorHtml(
          draftNic,
          targetIdx,
          notOff,
          renderSettingLabelHtml,
          state.nicPolicyTab || 'connection',
          `
            <button class="winui-btn" id="nicSubviewBackBtn" type="button">${t('返回')}</button>
            <button class="winui-btn accent" id="nicSubviewApplyBtn" type="button" ${policyDirty && !policyLocked ? '' : 'disabled'}>${t('应用')}</button>
          `,
          policyIconOverrides,
          { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction: ctx.setPageTabsTrailingAction },
          { savedNic, activeSwitches, policyLocked, policyLockReason, staticMacCond, teamingCond, sriovCond }
        )}
      </div>
    `;

    const syncPolicyApplyBtn = () => {
      const applyBtn = document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn');
      if (applyBtn) applyBtn.disabled = policyLocked || !isNicPolicyDirty(savedNic, draftNic);
    };

    const workingAdapters = adapters.map((a, i) => (i === targetIdx ? draftNic : a));
    bindNicEvents(host, workingAdapters, state, vm, rerender, renderDashboardSummary, showNotice, syncPolicyApplyBtn, ctx);

    (document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn'))?.addEventListener('click', async () => {
      if (policyLocked) {
        showNotice?.(policyLockReason, 'error');
        return;
      }
      if (!validateNicPolicyConfig(draftNic, state, vm, showNotice, rerender)) return;
      const appliedToast = formatNicPolicyAppliedToast(savedNic, draftNic, notOff);
      if (ctx.isLive && ctx.serverAdapter) {
        const applyBtn = document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn');
        if (applyBtn) applyBtn.disabled = true;
        try {
          await applyLiveNicPolicy(savedNic, draftNic);
          state.nicPolicyDraft = null;
          state.nicPolicyDraftVmId = null;
          rerender();
          showNotice(appliedToast);
        } catch (err) {
          if (applyBtn) applyBtn.disabled = false;
          showNotice(err?.message || t('应用网卡策略失败'), 'error');
        }
        return;
      }
      const switchedToDynamic = Boolean(savedNic.isStaticMac) && !Boolean(draftNic.isStaticMac);
      Object.assign(savedNic, structuredClone(draftNic));
      if (switchedToDynamic) {
        savedNic.macAddress = '';
      }
      state.nicPolicyDraft = structuredClone(savedNic);
      state.nicPolicyDraftVmId = vm.id;
      renderDashboardSummary?.();
      showNotice(appliedToast);
      rerender();
    });

    (document.getElementById('nicSubviewBackBtn') || host.querySelector('#nicSubviewBackBtn'))?.addEventListener('click', () => {
      state.nicPolicyDraft = null;
      state.nicPolicyDraftVmId = null;
      state.nicMode = 'list';
      renderDashboardSummary?.();
      rerender();
    });
    return;
  }

  state.nicPolicyDraft = null;
  state.nicPolicyDraftVmId = null;

  // =========================================================================
  // Finalized Unified Read-Only List View (Aligned with WinUI 3)
  // =========================================================================
  let cardsHtml = '';
  if (adapters.length === 0) {
    cardsHtml = isLiveReadOnly
      ? `<div class="dev-b-card"><div class="dev-b-body"><span class="host-exp-muted">${t('此虚拟机暂未配置网络适配器')}</span></div></div>`
      : renderNicAddRowCardHtml(true, { disabled: !canAddNic, reason: addNicLockReason });
  } else {
    cardsHtml = adapters
      .map((nic, idx) => {
        const expanded = nic.expanded === true;
        const needsOffForRemove = vmGen === 1 || Boolean(nic.isLegacy);
        const canRemoveNic = needsOffForRemove ? poweredOff : offOrRunning;
        const removeReason = needsOffForRemove ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可移除网卡');
        const bodyHtml = expanded
          ? `
            <div class="dev-b-body">
              ${renderNicReadOnlyKvBodyHtml(nic, running, renderTitleFirstKvItemHtml)}
            </div>
          `
          : '';

        return `
          <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
            ${renderNicCardHeaderHtml(nic, idx, { showPolicyBtn: !isLiveReadOnly, readOnly: isLiveReadOnly, removeDisabled: !canRemoveNic, removeReason })}
            ${bodyHtml}
          </div>
        `;
      })
      .join('');
  }

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${!isLiveReadOnly && adapters.length > 0 ? renderNicAddRowCardHtml(false, { disabled: !canAddNic, reason: addNicLockReason }) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, null, ctx);
  if (typeof requestAnimationFrame === 'function') {
    requestAnimationFrame(() => onLayoutNeeded?.());
  }
}

function bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, onDraftMutate = null, ctx = {}) {
  host.querySelectorAll?.('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });

  host.querySelectorAll?.('[data-nic-head-click]').forEach((hdr) => {
    hdr.addEventListener('click', () => {
      const idx = Number(hdr.getAttribute('data-nic-head-click'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-chevron]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const idx = Number(btn.getAttribute('data-nic-chevron'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-open-policy]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-nic-open-policy'));
      const target = adapters[idx];
      if (!target) return;
      state.nicEditTargetId = target.id;
      state.nicPolicyDraft = structuredClone(target);
      state.nicPolicyDraftVmId = vm.id;
      state.nicPolicyTab = 'connection';
      state.nicMode = 'policy';
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-policy-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextTab = btn.getAttribute('data-nic-policy-tab');
      if (!nextTab) return;
      state.nicPolicyTab = normalizeNicPolicyTab(nextTab);
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-switch-select]').forEach((sel) => {
    sel.addEventListener('change', (e) => {
      const idx = Number(sel.getAttribute('data-nic-switch-select'));
      const target = adapters[idx];
      if (!target) return;
      const val = e.target.value;
      if (val === '__disconnected__') {
        target.isConnected = false;
        target.switchId = '';
      } else {
        const activeSwitches = getActiveHostSwitches(state);
        const nextSw = activeSwitches.find((s) => s.name === val);
        target.isConnected = true;
        target.switchId = nextSw?.id || (target.switchName === val ? target.switchId : '') || '';
        target.switchName = val;
        if (!ctx.isLive && (!target.ipv4 || target.ipv4.length === 0)) {
          target.ipv4 = val.includes('External') ? ['192.168.1.128'] : ['172.24.118.94'];
          target.ipv6 = ['fe80::215:5dff:fe01:2a0b'];
        }
      }
      if (!ctx.isLive) renderDashboardSummary?.();
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-static-mac-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (!isVmPoweredOff(vm) || sw.classList.contains('disabled') || sw.classList.contains('is-locked') || sw.getAttribute('aria-disabled') === 'true') return;
      const idx = Number(sw.getAttribute('data-nic-static-mac-toggle'));
      const target = adapters[idx];
      if (!target) return;
      target.isStaticMac = !target.isStaticMac;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mac-input]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (target) {
        target.macAddress = e.target.value;
        onDraftMutate?.();
      }
    });
    inp.addEventListener('change', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (!target) return;
      const cleanMac = String(e.target.value || '').replace(/[^0-9A-Fa-f]/g, '');
      if (cleanMac.length === 12) {
        const formatted = formatNicMac(cleanMac);
        target.macAddress = formatted;
        e.target.value = formatted;
        e.target.closest('.isa-card-row')?.querySelector('[data-copy]')?.setAttribute('data-copy', formatted);
        onDraftMutate?.();
      }
    });
  });

  host.querySelectorAll('[data-nic-vlan-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, mode] = (btn.getAttribute('data-nic-vlan-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.vlanMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-pvlan-role]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, role] = (btn.getAttribute('data-nic-pvlan-role') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !role) return;
      target.pvlanMode = role;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-field]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const [idxStr, field] = (inp.getAttribute('data-nic-field') || '').split(':');
      const idx = Number(idxStr);
      const target = adapters[idx];
      if (!target || !field) return;
      target[field] = inp.type === 'number' ? Number(e.target.value) || 0 : e.target.value;

      if (field === 'trunkAllowedVlans') {
        const warnHost = host.querySelector(`[data-nic-vlan-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicVlanContextInfobarHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      }
      onDraftMutate?.();
    });
  });

  const updateNicSliderVisual = (keyStr, rawVal, min, max, syncInput = true) => {
    const [idxStr, field] = (keyStr || '').split(':');
    const target = adapters[Number(idxStr)];
    if (!target || !field) return;
    const clamped = Math.max(min, Math.min(max, parseInt(rawVal || '0', 10) || min));
    target[field] = clamped;
    const ratio = (clamped - min) / Math.max(1, max - min);
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    if (sliderEl) {
      sliderEl.style.setProperty('--energy-ratio', ratio.toFixed(4));
      sliderEl.setAttribute('aria-valuenow', String(clamped));
    }
    const tipEl = host.querySelector(`[data-nic-slider-tooltip="${keyStr}"]`);
    if (tipEl) tipEl.textContent = `VLAN ${clamped}`;
    if (syncInput) {
      const inpEl = host.querySelector(`[data-nic-slider-input="${keyStr}"]`);
      if (inpEl) {
        inpEl.value = String(clamped);
        inpEl.style.width = `${Math.max(1.8, String(clamped).length + 0.5)}ch`;
      }
    }
    onDraftMutate?.();
  };

  host.querySelectorAll('[data-nic-slider]').forEach((sliderEl) => {
    const keyStr = sliderEl.getAttribute('data-nic-slider');
    const min = Number(sliderEl.getAttribute('data-min')) || 1;
    const max = Number(sliderEl.getAttribute('data-max')) || 4094;
    const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;

    const updateFromClientX = (clientX) => {
      const rect = sliderEl.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const r = Math.max(0, Math.min(1, x / usableW));
      const next = Math.round(min + r * (max - min));
      updateNicSliderVisual(keyStr, next, min, max, true);
    };

    sliderEl.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
      e.preventDefault();
      dragging = true;
      sliderEl.classList.add('is-dragging');
      const thumbRect = thumbEl?.getBoundingClientRect();
      if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
        grabOffsetPx = e.clientX - thumbRect.left;
      } else {
        grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
        updateFromClientX(e.clientX);
      }
      sliderEl.setPointerCapture(e.pointerId);
    });
    sliderEl.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      updateFromClientX(e.clientX);
    });
    const endDrag = (e) => {
      if (!dragging) return;
      dragging = false;
      sliderEl.classList.remove('is-dragging');
      try {
        sliderEl.releasePointerCapture(e.pointerId);
      } catch {}
    };
    sliderEl.addEventListener('pointerup', endDrag);
    sliderEl.addEventListener('pointercancel', endDrag);

    sliderEl.addEventListener('keydown', (e) => {
      const cur = Number(sliderEl.getAttribute('aria-valuenow')) || min;
      let delta = 0;
      if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') delta = -1;
      else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') delta = 1;
      else if (e.key === 'PageDown') delta = -10;
      else if (e.key === 'PageUp') delta = 10;
      else if (e.key === 'Home') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, min, min, max, true);
        return;
      } else if (e.key === 'End') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, max, min, max, true);
        return;
      }
      if (delta !== 0) {
        e.preventDefault();
        updateNicSliderVisual(keyStr, cur + delta, min, max, true);
      }
    });
  });

  host.querySelectorAll('[data-nic-slider-input]').forEach((inp) => {
    const keyStr = inp.getAttribute('data-nic-slider-input');
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    const min = Number(sliderEl?.getAttribute('data-min')) || 1;
    const max = Number(sliderEl?.getAttribute('data-max')) || 4094;
    inp.addEventListener('input', () => {
      inp.style.width = `${Math.max(1.8, (inp.value || '0').length + 0.5)}ch`;
      const parsed = parseInt(inp.value.trim(), 10);
      if (!Number.isNaN(parsed)) {
        updateNicSliderVisual(keyStr, parsed, min, max, false);
      }
    });
    inp.addEventListener('change', () => {
      const parsed = parseInt(inp.value.trim(), 10);
      updateNicSliderVisual(keyStr, Number.isNaN(parsed) ? min : parsed, min, max, true);
    });
  });

  host.querySelectorAll('[data-nic-stepped-card]').forEach((cardEl) => {
    const [idxStr, field] = (cardEl.getAttribute('data-nic-stepped-card') || '').split(':');
    const idx = Number(idxStr);
    const target = adapters[idx];
    const spec = NIC_STEPPED_SLIDER_SPECS[field];
    if (!target || !spec) return;
    const sliderEl = cardEl.querySelector(`#nicSteppedSlider-${field}-${idx}`);
    const tipEl = cardEl.querySelector(`#nicSteppedTooltip-${field}-${idx}`);
    const inpEl = cardEl.querySelector(`[data-nic-stepped-input="${idx}:${field}"]`);

    const syncSteppedVisual = (rawVal, syncInput = true) => {
      const { val, tooltipText } = formatNicSteppedSliderDisplay(field, rawVal);
      target[field] = val;
      if (sliderEl) {
        const stopPos = getSteppedStopPos(spec.stops, val);
        sliderEl.style.setProperty('--energy-ratio', (stopPos / Math.max(1, spec.stops.length - 1)).toFixed(4));
        sliderEl.setAttribute('aria-valuenow', String(Math.round(stopPos)));
      }
      if (tipEl) tipEl.textContent = tooltipText;
      if (syncInput && inpEl) {
        inpEl.value = String(val);
        inpEl.style.width = `${Math.max(1.8, String(val).length + 0.5)}ch`;
      }
      if (field === 'bandwidthLimitMbps') {
        const warnHost = host.querySelector?.(`[data-nic-sriov-bw-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicSriovBandwidthBannerHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      } else if (field === 'stormLimit') {
        const warnHost = host.querySelector?.(`[data-nic-sriov-sec-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicSriovSecurityBannerHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      }
      onDraftMutate?.();
    };

    bindSteppedEnergySlider(sliderEl, {
      count: spec.stops.length,
      onStep: (stepIdx) => {
        syncSteppedVisual(spec.stops[stepIdx], true);
      }
    });

    const isBandwidthField = field === 'bandwidthLimitMbps';
    inpEl?.addEventListener('input', () => {
      inpEl.style.width = `${Math.max(1.8, (inpEl.value || '0').length + 0.5)}ch`;
      const raw = inpEl.value.trim();
      if (isBandwidthField) {
        if (/^\d+(?:\.\d*)?$/.test(raw)) {
          const parsed = parseFloat(raw);
          if (Number.isFinite(parsed)) syncSteppedVisual(parsed, false);
        }
      } else if (/^\d+$/.test(raw)) {
        syncSteppedVisual(parseInt(raw, 10), false);
      }
    });

    inpEl?.addEventListener('change', () => {
      const raw = inpEl.value.trim();
      const parsed = isBandwidthField
        ? (/^\d+(?:\.\d+)?$/.test(raw) ? parseFloat(raw) : 0)
        : (/^\d+$/.test(raw) ? parseInt(raw, 10) : 0);
      syncSteppedVisual(Number.isFinite(parsed) ? parsed : 0, true);
    });
  });

  host.querySelectorAll('[data-nic-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (!isVmPoweredOffOrRunning(vm) || sw.classList.contains('disabled') || sw.classList.contains('is-locked') || sw.getAttribute('aria-disabled') === 'true') return;
      const [idxStr, key] = (sw.getAttribute('data-nic-toggle') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !key) return;
      if (target.isLegacy && (key === 'sriovEnabled' || key === 'teamingAllowed')) {
        return;
      }
      target[key] = !target[key];
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mirror-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled || !isVmPoweredOffOrRunning(vm)) return;
      const [idxStr, mode] = (btn.getAttribute('data-nic-mirror-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.monitorMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled) return;
      const idx = Number(btn.getAttribute('data-nic-remove'));
      const target = adapters[idx];
      if (!target) return;
      const needsOff = getVmGeneration(state, vm) === 1 || Boolean(target.isLegacy);
      if (needsOff ? !isVmPoweredOff(vm) : !isVmPoweredOffOrRunning(vm)) {
        showNotice?.(needsOff ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可移除网卡'), 'error');
        return;
      }
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevAdaptersRef = vm.adapters;
          await ctx.serverAdapter.removeNetworkAdapter(vm.id, target);
          if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(tf('已移除“{0}”', target.name || t('网络适配器')));
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || t('移除网络适配器失败'), 'error');
        }
        return;
      }
      const removed = adapters.splice(idx, 1)[0];
      if (adapters.length === 0) state.nicScenario = 'empty';
      else if (adapters.length === 1) state.nicScenario = 'single';
      renderDashboardSummary?.();
      rerender();
      showNotice(tf('已移除“{0}”', removed?.name || t('网络适配器')));
    });
  });

  // Open Guided Add Sub-view when clicking [+ 添加网卡]
  host.querySelector?.('#nicAddAdapterBtn')?.addEventListener('click', () => {
    const curGen = getVmGeneration(state, vm);
    if (curGen === 1 ? !isVmPoweredOff(vm) : !isVmPoweredOffOrRunning(vm)) return;
    const activeSwitches = getActiveHostSwitches(state);
    state.nicAddForm = {
      isLegacy: false,
      targetSwitch: activeSwitches.length > 0 ? activeSwitches[0].name : '__disconnected__',
      isStaticMac: false,
      staticMac: '',
      macExample: suggestStaticMac(adapters)
    };
    state.nicMode = 'add';
    rerender();
  });

  // Guided Add Sub-view Controls
  host.querySelector?.('#nicAddLegacySwitch')?.addEventListener('click', () => {
    const vmGen = getVmGeneration(state, vm);
    if (vmGen === 2 || !isVmPoweredOff(vm)) return;
    state.nicAddForm.isLegacy = !state.nicAddForm.isLegacy;
    rerender();
  });

  host.querySelector?.('#nicAddSwitchSelect')?.addEventListener('change', (e) => {
    state.nicAddForm.targetSwitch = e.target.value || '__disconnected__';
    rerender();
  });

  host.querySelector?.('#nicAddStaticMacSwitch')?.addEventListener('click', () => {
    if (!isVmPoweredOff(vm)) return;
    state.nicAddForm.isStaticMac = !state.nicAddForm.isStaticMac;
    rerender();
  });

  const nicAddMacInputEl = host.querySelector?.('#nicAddMacInput');
  nicAddMacInputEl?.addEventListener('input', (e) => {
    state.nicAddForm.staticMac = e.target.value;
  });
  nicAddMacInputEl?.addEventListener('change', (e) => {
    const normalized = normalizeStaticMac(e.target.value);
    if (normalized) {
      const formatted = formatNicMac(normalized);
      state.nicAddForm.staticMac = formatted;
      e.target.value = formatted;
    }
  });

  if (typeof document !== 'undefined') {
    document.getElementById('nicAddCancelBtn')?.addEventListener('click', () => {
      state.nicMode = 'list';
      rerender();
    });

    document.getElementById('nicAddConfirmBtn')?.addEventListener('click', async () => {
    const curGen = getVmGeneration(state, vm);
    const canAddNow = curGen === 1 ? isVmPoweredOff(vm) : isVmPoweredOffOrRunning(vm);
    if (!canAddNow) {
      showNotice?.(curGen === 1 ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可添加网卡'), 'error');
      return;
    }
    const form = state.nicAddForm || {};
    const nextNum = adapters.length + 1;
    const hexTail = (10 + nextNum).toString(16).toUpperCase().padStart(2, '0');
    const activeSwitches = getActiveHostSwitches(state);
    const isConnected = activeSwitches.length > 0 && form.targetSwitch !== '__disconnected__';
    const switchName = isConnected ? form.targetSwitch || activeSwitches[0].name : '';
    const useStaticMac = isVmPoweredOff(vm) && Boolean(form.isStaticMac);
    let macAddr = `00:15:5D:01:2A:${hexTail}`;
    if (useStaticMac) {
      const normalizedMac = normalizeStaticMac(form.staticMac);
      if (!normalizedMac) {
        const example = form.macExample !== undefined ? form.macExample : suggestStaticMac(adapters);
        showNotice?.(
          example
            ? tf('静态 MAC 地址须为 12 位十六进制字符，例如 {0}', example)
            : t('静态 MAC 地址须为 12 位十六进制字符'),
          'error'
        );
        return;
      }
      macAddr = formatNicMac(normalizedMac);
      form.staticMac = macAddr;
    }
    const isLegacy = getVmGeneration(state, vm) === 1 && isVmPoweredOff(vm) && Boolean(form.isLegacy);
    if (ctx.isLive && ctx.serverAdapter) {
      const addBtn = document.getElementById('nicAddConfirmBtn');
      if (addBtn) addBtn.disabled = true;
      try {
        const targetSw = isConnected ? activeSwitches.find((s) => s.name === switchName) : null;
        const connectedLive = Boolean(isConnected && targetSw?.id);
        const prevAdaptersRef = vm.adapters;
        await ctx.serverAdapter.addNetworkAdapter(vm.id, {
          switchId: targetSw?.id || null,
          isConnected: connectedLive,
          staticMacAddress: useStaticMac ? macAddr : null,
          isLegacy
        });
        state.nicMode = 'list';
        if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.(
          connectedLive
            ? tf('已添加网卡并连接到 {0}', targetSw.name || switchName)
            : t('已添加未连接的网卡')
        );
      } catch (err) {
        if (addBtn) addBtn.disabled = false;
        showNotice?.(err?.message || t('添加网络适配器失败'), 'error');
      }
      return;
    }
    const baseName = t('网络适配器');

    adapters.forEach((a) => {
      a.expanded = false;
    });

    const created = {
      id: `nic-${Date.now()}`,
      name: nextNum === 1 ? baseName : `${baseName} ${nextNum}`,
      isLegacy,
      isConnected,
      switchName: isConnected ? switchName : '',
      macAddress: macAddr,
      isStaticMac: useStaticMac,
      ipv4: isConnected ? [switchName.includes('External') ? `192.168.1.${127 + nextNum}` : `172.24.118.${93 + nextNum}`] : [],
      ipv6: isConnected ? [`fe80::215:5dff:fe01:2a${hexTail.toLowerCase()}`] : [],
      vlanMode: 'Off',
      accessVlanId: 20,
      nativeVlanId: 1,
      trunkAllowedVlans: '10, 20, 30-40',
      pvlanMode: 'Isolated',
      pvlanPrimaryId: 100,
      pvlanSecondaryId: 101,
      bandwidthLimitMbps: 0,
      stormLimit: 0,
      macSpoofing: false,
      dhcpGuard: false,
      routerGuard: false,
      teamingAllowed: false,
      monitorMode: 'None',
      vmqEnabled: !isLegacy,
      sriovEnabled: false,
      ipsecOffloadEnabled: !isLegacy,
      expanded: true,
      activeSubTab: 'connection',
      advDrawerOpen: false
    };

    adapters.push(created);
    state.nicScenario = adapters.length > 1 ? 'multi' : 'single';
    state.nicEditTargetId = created.id;
    state.nicMode = 'list';
    renderDashboardSummary?.();
    rerender();
    showNotice?.(
      isConnected
        ? tf('已添加网卡并连接到 {0}', created.switchName)
        : t('已添加未连接的网卡')
    );
    });
  }
}
