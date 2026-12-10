import { syncSwitchEndpointsFromAdapters } from './network-topology.js';
import { applyKeys, renderHostAndNetworkPages } from './page.js';
import {
  dispatchHostMutation,
  esc,
  getSwitchModeLabel,
  hostState,
  isMacPoolDefault,
  isMacPoolDirty,
  normalizeMacForCompare
} from './state.js';
import {
  getAvailableUpstreamNics,
  getSwitchDraftFor,
  getSwitchEngineBadge,
  getSwitchModeToneClass,
  getSwitchReadOnlyReason,
  isHcnSwitch,
  isSwitchDraftDirty,
  resetSwitchCreateDraft,
  validateSwitchConfig
} from './switch-helpers.js';
import { t, tf } from '../i18n.js';
import { bindNoticeDetailsModal, closeNoticeDetailsModal, openNoticeDetailsModal } from '../notice-modal.js';

export function bindSwitchWorkspaceEvents(rootEl) {
  if (!rootEl || rootEl.dataset.swBound === 'true') return;
  rootEl.dataset.swBound = 'true';
  bindNoticeDetailsModal();

  rootEl.addEventListener('click', (e) => {
    if (e.target.closest('#hostNoticeDetailsBtn')) {
      openNoticeDetailsModal(hostState.notice?.detail || hostState.notice?.text || '');
      return;
    }
    if (e.target.closest('#hostNoticeCloseBtn')) {
      hostState.notice = null;
      closeNoticeDetailsModal();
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
                  ? draft.upstream || t('宿主 ICS 共享出口转发')
                  : allowMgmt
                    ? t('宿主与虚拟机二层互通')
                    : t('仅虚拟机之间二层互通'),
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
            hostState.topoInspector = null;
            hostState.topoRightInset = 0;
          }
        },
        { severity: 'success', text: tf('已创建虚拟交换机“{0}”', swName) },
        () => {
          hostState.switchViewMode = 'detail';
          const created = (hostState.switches || []).find((s) => s.name === swName);
          if (created) {
            hostState.selectedSwitchId = created.id;
          }
          if (hostState.topoInspector?.kind === 'create-switch') {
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
                  ? draft.upstream || t('宿主 ICS 共享出口转发')
                  : sw.allowManagementOs
                    ? t('宿主与虚拟机二层互通')
                    : t('仅虚拟机之间二层互通');
          }
          delete hostState.switchEditDrafts[sw.id];
          syncSwitchEndpointsFromAdapters();
        },
        { severity: 'success', text: t('已保存') },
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
          { severity: 'success', text: tf('已删除虚拟交换机“{0}”', removedName) },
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
          { severity: 'success', text: t('已应用') }
        );
        return;
      }
      if (e.target.closest('#hostSaveMacBtn')) {
        const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
        const minMac = normalizeMacForCompare(hostState.draft.macMin);
        const maxMac = normalizeMacForCompare(hostState.draft.macMax);
        if (!macRe.test(minMac) || !macRe.test(maxMac)) {
          hostState.notice = {
            severity: 'error',
            text: t('MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）')
          };
          renderHostAndNetworkPages();
          return;
        }
        if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
          hostState.notice = {
            severity: 'error',
            text: t('MAC 地址范围无效：起始地址不能大于结束地址')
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
          { severity: 'success', text: t('已应用') }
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
                const dirtyDot = isSwitchDraftDirty(sw) ? `<span class="host-sw-item-dot" title="${t('有未保存更改')}"></span>` : '';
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
                      <span class="host-sw-item-count">${tf('{0} 台 VM', sw.endpoints.length)}</span>
                    </div>
                  </button>
                `;
              })
              .join('')
          : `<div class="host-sw-list-empty">${q ? t('没有匹配的虚拟交换机') : t('暂无交换机')}</div>`;
      }
      return;
    }
    if (rootEl.id === 'pageNetwork' && (e.target.id === 'hostMacMinInput' || e.target.id === 'hostMacMaxInput')) {
      if (e.target.id === 'hostMacMinInput') hostState.draft.macMin = e.target.value;
      else hostState.draft.macMax = e.target.value;
      const saveMacBtn = rootEl.querySelector('#hostSaveMacBtn');
      const resetMacBtn = rootEl.querySelector('#hostResetMacBtn');
      if (saveMacBtn) saveMacBtn.disabled = !isMacPoolDirty() || Boolean(hostState.policyBusy);
      if (resetMacBtn) resetMacBtn.disabled = isMacPoolDefault() || Boolean(hostState.policyBusy);
    }
  });
}
