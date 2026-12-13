import { activeSwitchesCatalog, formatNicMac } from './network-inventory.js';
import {
  ST_PARENT_BADGE_GLYPHS,
  escapeDeviceHtml,
  getSteppedStopPos,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml
} from './shared.js';
import { t, tf } from '../i18n.js';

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
          ? `<div class="isa-card uniform-1row span-2"><div class="isa-card-row">
              ${renderSettingLabelHtml(t('辅助 VLAN 列表'), t('支持逗号与区间，例如 10, 20, 30-40'))}
              <input type="text" class="winui-textbox" data-nic-field="${idx}:pvlanSecondaryVlans" style="width:240px;" value="${escapeDeviceHtml(nic.pvlanSecondaryVlans ?? '')}" placeholder="10, 20-30" />
            </div></div>`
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

export function secondaryListError(nic) {
  if (nic.vlanMode !== 'Private' || nic.pvlanMode !== 'Promiscuous') return null;
  const text = String(nic.pvlanSecondaryVlans || '').trim();
  if (!text) return t('混杂模式必须指定辅助 VLAN 列表。');
  const parts = text.split(',');
  const syntax = validateTrunkVlanList(text);
  if (syntax || parts.some(p => !p.trim())) return syntax || t('VLAN 列表须使用 1 至 4094 的编号或升序区间，例如 10, 20, 30-40');
  const primary = Number(nic.pvlanPrimaryId);
  for (const part of parts) {
    const [first, last = first] = part.split('-').map(Number);
    if (primary >= first && primary <= last) return t('混杂模式的辅助 VLAN 列表不能包含主 VLAN ID。');
  }
  return null;
}

function buildNicVlanContextInfobarHtml(nic) {
  const error = secondaryListError(nic);
  return vlanContext(nic) + (error ? buildNicInfobarHtml({ severity: 'error', title: error }) : '');
}

function vlanContext(nic) {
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
  const switchReason = policyLocked ? policyLockReason : (switchOptions.length <= 1 ? t('未找到可用虚拟交换机') : '');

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

export { normalizeNicPolicyTab, buildNicVlanContextInfobarHtml, NIC_STEPPED_SLIDER_SPECS, formatNicSteppedSliderDisplay, buildNicSriovBandwidthBannerHtml, buildNicSriovSecurityBannerHtml, validateTrunkVlanList, renderNicOneScreenConvergedEditorHtml, renderNicReadOnlyKvBodyHtml };
