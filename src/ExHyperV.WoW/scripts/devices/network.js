import { hasInvalidVlanId } from './network-vlan-input.js';
import { bindNicEvents } from './network-events.js';
import {
  setActiveSwitchesCatalog,
  buildDefaultNicTemplates,
  formatNicMac,
  getActiveHostSwitches,
  getVmGeneration,
  normalizeStaticMac,
  suggestStaticMac,
  syncVmAdaptersFromNetworkState
} from './network-inventory.js';
import {
  normalizeNicPolicyTab,
  secondaryListError,
  buildNicVlanContextInfobarHtml,
  renderNicOneScreenConvergedEditorHtml,
  renderNicReadOnlyKvBodyHtml,
  validateTrunkVlanList
} from './network-policy-view.js';
import { escapeDeviceHtml, withFreshVmContext } from './shared.js';
import { t, tf } from '../i18n.js';
import { createNicAdapterState } from '../ui-design-data.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { isVmPoweredOff, isVmPoweredOffOrRunning, isVmRunningState } from '../vm-state.js';

export { resetNetworkAdaptersForScenario, syncVmAdaptersFromNetworkState } from './network-inventory.js';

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
  const switchReason = switchLocked ? t('未找到可用虚拟交换机，可以先创建未连接的网卡') : '';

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
        (draft.pvlanMode === 'Promiscuous' && (saved.pvlanSecondaryVlans || '') !== (draft.pvlanSecondaryVlans || '')) ||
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
  if (draft && hasInvalidVlanId(draft)) return true;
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
    if (draftRole === 'Promiscuous' && (saved.pvlanSecondaryVlans || '') !== (draft.pvlanSecondaryVlans || '')) return true;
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
  if (target && hasInvalidVlanId(target)) {
    if (normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
      state.nicPolicyTab = 'vlan';
      rerender();
    }
    showNotice(t('VLAN ID 须为 1 至 4094 的整数'), 'warning');
    return false;
  }
  if (!target) return true;
  if (isVmPoweredOff(vm) && target.isStaticMac) {
    const cleanMac = normalizeStaticMac(target.macAddress);
    if (!cleanMac) {
      if ((state.nicMode === 'policy' || state.nicMode === 'edit') && normalizeNicPolicyTab(state.nicPolicyTab) !== 'connection') {
        state.nicPolicyTab = 'connection';
        rerender();
      }
      showNotice(tf('请输入有效的静态 MAC 地址，例如 {0}', '00:15:5D:01:2A:0E'), 'warning');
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
      showNotice(trunkErr, 'warning');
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
      showNotice(t('主 VLAN ID 须为 1 至 4094 的整数'), 'warning');
      return false;
    }
    const listError = secondaryListError(target);
    if (listError) {
      showNotice(listError, 'warning');
      return false;
    }
    if (pvRole !== 'Promiscuous') {
      if (!Number.isInteger(secondaryId) || secondaryId < 1 || secondaryId > 4094) {
        if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
          state.nicPolicyTab = 'vlan';
          rerender();
        }
        showNotice(t('辅助 VLAN ID 须为 1 至 4094 的整数'), 'warning');
        return false;
      }
      if (primaryId === secondaryId) {
        if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
          state.nicPolicyTab = 'vlan';
          rerender();
        }
        showNotice(t('主 VLAN ID 与辅助 VLAN ID 不能相同'), 'warning');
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

  setActiveSwitchesCatalog(ctx.isLive ? (ctx.AVAILABLE_VSWITCHES || []) : null);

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
    reason: offOrRunning ? '' : t('虚拟机处于关机或运行状态时才能修改此项')
  }));
  const sriovCond = getVmFieldCondition(vm, vmDetail, 'Network.SriovEnabled', () => ({
    canModify: offOrRunning,
    reason: offOrRunning ? '' : t('虚拟机处于关机或运行状态时才能修改此项')
  }));
  const canAddNic = addSyntheticCond.canModify;
  const addNicLockReason = !canAddNic ? ((addSyntheticCond.source === 'server' && addSyntheticCond.reason) ? addSyntheticCond.reason : (addSyntheticCond.reason || (vmGen === 1 ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可添加网卡')))) : '';
  const policyLocked = !offOrRunning;
  const policyLockReason = t('虚拟机处于关机或运行状态时才能修改此项');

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
    if (draftNic.vlanMode === 'Private' && draftNic.pvlanMode === 'Promiscuous' &&
        (modeChangedToPrivate || pvRoleChanged || draftNic.pvlanSecondaryVlans !== savedNic.pvlanSecondaryVlans)) {
      propVals.PvlanSecondaryIds = parseTrunkVlanList(draftNic.pvlanSecondaryVlans.replace(/\s*-\s*/g, '-'));
      vlanProps.push('PvlanSecondaryIds');
    }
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
      if (applyBtn) applyBtn.disabled = policyLocked || !isNicPolicyDirty(savedNic, draftNic) ||
        !!secondaryListError(draftNic) || hasInvalidVlanId(draftNic);
      if (draftNic.vlanMode === 'Private' && draftNic.pvlanMode === 'Promiscuous') {
        const warn = host.querySelector('[data-nic-vlan-warn]');
        if (warn) {
          warn.innerHTML = buildNicVlanContextInfobarHtml(draftNic);
          warn.hidden = !warn.innerHTML;
        }
      }
    };
    syncPolicyApplyBtn();

    const workingAdapters = adapters.map((a, i) => (i === targetIdx ? draftNic : a));
    bindNicEvents(host, workingAdapters, state, vm, rerender, renderDashboardSummary, showNotice, syncPolicyApplyBtn, ctx);

    (document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn'))?.addEventListener('click', async () => {
      if (policyLocked) {
        showNotice?.(policyLockReason, 'warning');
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
