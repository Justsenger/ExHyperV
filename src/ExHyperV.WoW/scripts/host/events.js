import { applyHostTopoFocusDom, executeTopoWireHistory, syncHostTopoViewport } from './network-overview.js';
import { bindNetworkTopologyEvents } from './network-topology-events.js';
import { bindEnginePicker } from './gpu-engine-picker.js';
import {
  applyKeys,
  renderHostAndNetworkPages,
  renderHostPage,
  showFlyout,
  syncHostCpuGridColumns,
  syncHostLedTooltip
} from './page.js';
import {
  UNIFIED_VM_PATH_PRESETS,
  dispatchHostMutation,
  saveScheduler,
  hostRuntime,
  hostState,
  toggleIov,
  isMacPoolDefault,
  isMacPoolDirty,
  normalizeMacForCompare,
  toggleSelectionKey,
  writePersistedUnifiedVmPath
} from './state.js';
import { isHcnSwitch, resetSwitchCreateDraft } from './switch-helpers.js';
import { bindSwitchWorkspaceEvents } from './switch-workspace-events.js';
import { resolveHyperVRowFromState } from './tabs.js';
import { t, tf } from '../i18n.js';
import { bindNoticeDetailsModal, closeNoticeDetailsModal, openNoticeDetailsModal } from '../notice-modal.js';

export function initHostPage(options = {}) {
  hostRuntime.onHostRenderCallback = options.onRender || null;
  hostRuntime.onHostFullscreenChangeCallback = options.onFullscreenChange || options.onImmersiveChange || null;
  const page = document.getElementById('pageHost');
  if (!page || page.dataset.bound === 'true') return;
  page.dataset.bound = 'true';
  bindNoticeDetailsModal();

  page.addEventListener('keydown', e => {
    if (e.target instanceof HTMLButtonElement && e.target.matches('[data-host-sched]')) {
      const step = { ArrowLeft: -1, ArrowUp: -1, ArrowRight: 1, ArrowDown: 1 }[e.key];
      if (step) {
        e.preventDefault();
        const cards = /** @type {HTMLButtonElement[]} */ ([...page.querySelectorAll('[data-host-sched]:enabled')]);
        cards[(cards.indexOf(e.target) + step + cards.length) % cards.length]?.focus();
        return;
      }
    }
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
    const swTarget = (/** @type {Element} */ (e.target))?.closest?.('[data-host-draft-switch]');
    if (swTarget && (e.key === 'Enter' || e.key === ' ')) {
      if (swTarget.classList.contains('disabled') || swTarget.getAttribute('aria-disabled') === 'true') return;
      e.preventDefault();
      if (!e.repeat) (/** @type {HTMLElement} */ (swTarget)).click();
      return;
    }
    if (['Enter', ' '].includes(e.key) && (/** @type {Element} */ (e.target)).matches('[data-topo-node]')) {
      e.preventDefault();
      if (!e.repeat) (/** @type {HTMLElement} */ (e.target)).click();
    }
  });

  const topology = bindNetworkTopologyEvents({ page });

  page.addEventListener('click', (e) => {
    const copyBtn = (/** @type {Element} */ (e.target)).closest('[data-copy]');
    if (copyBtn) {
      e.stopPropagation();
      const val = copyBtn.getAttribute('data-copy') || '';
      if (val) {
        navigator.clipboard?.writeText(val).catch(() => {});
        hostState.notice = { severity: 'success', text: tf('已复制到剪贴板：{0}', val) };
        renderHostPage();
      }
      return;
    }

    const infoBtn = (/** @type {Element} */ (e.target)).closest('[data-info-desc]');
    if (infoBtn) {
      e.stopPropagation();
      showFlyout(infoBtn);
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostNoticeDetailsBtn')) {
      openNoticeDetailsModal(hostState.notice?.detail || hostState.notice?.text || '');
      return;
    }
    if ((/** @type {Element} */ (e.target)).closest('#hostNoticeCloseBtn')) {
      hostState.notice = null;
      closeNoticeDetailsModal();
      renderHostPage();
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostTopoFullscreenBtn')) {
      e.stopPropagation();
      hostState.topoFullscreen = !hostState.topoFullscreen;
      hostState.topoAutoFit = true;
      renderHostPage();
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostTopoZoomInBtn') || (/** @type {Element} */ (e.target)).closest('#hostTopoZoomOutBtn')) {
      e.stopPropagation();
      const stage = page.querySelector?.('#hostTopoStage');
      const curZoom = Number(hostState.topoZoom) || 1;
      const step = (/** @type {Element} */ (e.target)).closest('#hostTopoZoomInBtn') ? 0.15 : -0.15;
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

    if ((/** @type {Element} */ (e.target)).closest('#hostTopoZoomResetBtn')) {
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

    if ((/** @type {Element} */ (e.target)).closest('#hostTopoCreateSwitchBtn')) {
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
      hostState.topoRightInset = 0;
      renderHostPage();
      requestAnimationFrame(() => {
        /** @type {HTMLInputElement | null} */
        const input = page.querySelector('#hostSwCreateNameInput');
        input?.focus();
        input?.select();
      });
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('[data-topo-drawer-close]')) {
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

    if ((/** @type {Element} */ (e.target)).closest('[data-topo-socket]')) {
      topology.clearDragClick();
      return;
    }

    const topoEditBtn = (/** @type {Element} */ (e.target)).closest?.('[data-topo-edit]');
    if (topoEditBtn) {
      if (topology.consumeDragClick()) {
        return;
      }
      e.stopPropagation();
      const swId = topoEditBtn.getAttribute('data-topo-edit');
      const clickedSw = (hostState.switches || []).find((s) => s.id === swId);
      if (!clickedSw || isHcnSwitch(clickedSw)) return;
      if (hostState.topoInspector?.kind === 'switch' && hostState.topoInspector.switchId === clickedSw.id) {
        discardTopoSwitchDraft();
        hostState.topoInspector = null;
        hostState.switchDeleteConfirmId = null;
        hostState.switchComboOpen = null;
        hostState.topoRightInset = 0;
        renderHostPage();
        return;
      }
      discardTopoSwitchDraft();
      hostState.selectedTopoNode = `sw:${clickedSw.id}`;
      hostState.suppressedHoverTopoNode = null;
      hostState.switchDeleteConfirmId = null;
      hostState.switchComboOpen = null;
      hostState.topoInspector = { kind: 'switch', switchId: clickedSw.id };
      hostState.topoRightInset = 0;
      renderHostPage();
      return;
    }

    const topoNode = (/** @type {Element} */ (e.target)).closest?.('[data-topo-node], [data-topo-legend]');
    if (topoNode) {
      if (topology.consumeDragClick()) {
        return;
      }
      e.stopPropagation();
      const nodeId = topoNode.getAttribute('data-topo-node') || topoNode.getAttribute('data-topo-legend');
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

    if ((/** @type {Element} */ (e.target)).closest('[data-topo-keep-open]')) {
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostTopoStage')) {
      if (topology.consumeDragClick()) {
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

    const ledChip = (/** @type {Element} */ (e.target)).closest('[data-host-led-vm]');
    if (ledChip) {
      const vmKey = ledChip.getAttribute('data-host-led-vm');
      hostState.selectedLedVms = toggleSelectionKey(hostState.selectedLedVms, vmKey);
      hostState.selectedLedLp = null;
      if (hostState.hoveredLedVm !== vmKey) hostState.hoveredLedVm = null;
      renderHostPage();
      return;
    }

    const lpTile = (/** @type {Element} */ (e.target)).closest('[data-led-lp]');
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
      !(/** @type {Element} */ (e.target)).closest('button') &&
      !(/** @type {Element} */ (e.target)).closest('[data-led-lp]') &&
      !(/** @type {Element} */ (e.target)).closest('[data-host-led-vm]')
    ) {
      hostState.selectedLedLp = null;
      hostState.selectedLedVms = [];
      hostState.hoveredLedVm = null;
      hostState.hoveredLedLp = null;
      renderHostPage();
      return;
    }

    const memChip = (/** @type {Element} */ (e.target)).closest('[data-mem-key]');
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
      !(/** @type {Element} */ (e.target)).closest('button') &&
      !(/** @type {Element} */ (e.target)).closest('[data-mem-key]') &&
      !(/** @type {Element} */ (e.target)).closest('[data-mem-seg]')
    ) {
      hostState.selectedMemKeys = [];
      hostState.hoveredMemKey = null;
      renderHostPage();
      return;
    }

    const gpuChip = (/** @type {Element} */ (e.target)).closest('[data-gpu-key]');
    if (gpuChip) {
      const gpuKey = gpuChip.getAttribute('data-gpu-key');
      hostState.selectedGpuKeys = toggleSelectionKey(hostState.selectedGpuKeys, gpuKey);
      hostState.selectedGpuEngine = null;
      if (hostState.hoveredGpuKey !== gpuKey) hostState.hoveredGpuKey = null;
      renderHostPage();
      return;
    }

    if (
      hostState.activeTab === 'overview' &&
      (hostState.overviewResource === 'gpu' || hostState.overviewResource === 'npu') &&
      (hostState.selectedGpuKeys || []).length > 0 &&
      !(/** @type {Element} */ (e.target)).closest('button') &&
      !(/** @type {Element} */ (e.target)).closest('[data-gpu-key]') &&
      !(hostState.overviewResource === 'gpu' && (/** @type {Element} */ (e.target)).closest('[data-gpu-eng-card]'))
    ) {
      hostState.selectedGpuEngine = null;
      hostState.selectedGpuKeys = [];
      hostState.hoveredGpuKey = null;
      hostState.hoveredGpuEngine = null;
      renderHostPage();
      return;
    }

    const storageChip = (/** @type {Element} */ (e.target)).closest('[data-storage-key]');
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
      !(/** @type {Element} */ (e.target)).closest('button') &&
      !(/** @type {Element} */ (e.target)).closest('[data-storage-key]')
    ) {
      hostState.selectedStorageKeys = [];
      hostState.hoveredStorageKey = null;
      renderHostPage();
      return;
    }

    const tabBtn = (/** @type {Element} */ (e.target)).closest('[data-host-tab]');
    if (tabBtn) {
      hostState.activeTab = tabBtn.getAttribute('data-host-tab') || 'overview';
      if (hostState.activeTab !== 'overview') hostState.topoFullscreen = false;
      renderHostPage();
      return;
    }

    const resourceButton = (/** @type {Element} */ (e.target)).closest('[data-overview-resource]');
    if (resourceButton) {
      hostState.overviewResource = (/** @type {HTMLElement} */ (resourceButton)).dataset.overviewResource;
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

    const jumpBtn = (/** @type {Element} */ (e.target)).closest('[data-host-jump]');
    if (jumpBtn) {
      const [tab, section] = (jumpBtn.getAttribute('data-host-jump') || 'policy:general').split(':');
      hostState.activeTab = tab === 'switches' ? 'switches' : 'policy';
      if (hostState.activeTab === 'policy' && section) {
        hostState.policySub = section;
      }
      renderHostPage();
      return;
    }

    const policySubBtn = (/** @type {Element} */ (e.target)).closest('[data-host-policy-sub]');
    if (policySubBtn) {
      hostState.policySub = policySubBtn.getAttribute('data-host-policy-sub') || 'general';
      renderHostPage();
      return;
    }

    const expHead = (/** @type {Element} */ (e.target)).closest('[data-host-expand]');
    if (expHead) {
      const [kind, id] = (expHead.getAttribute('data-host-expand') || '').split(':');
      if (kind === 'switch') {
        const sw = hostState.switches.find((x) => x.id === id);
        if (sw) sw.expanded = !sw.expanded;
      }
      renderHostPage();
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostToggleHyperVBtn')) {
      const cur = resolveHyperVRowFromState();
      const op = cur.action?.op;
      if (op === 'disable') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: false },
          () => {
            hostState.hyperVServiceState = 'pending-disable';
            hostState.hyperVEnabled = true;
          },
          { severity: 'info', text: t('重启宿主机后，Hyper-V 将不再自动启动') },
          () => {
            hostState.hyperVServiceState = 'pending-disable';
          }
        );
      } else if (op === 'enable') {
        dispatchHostMutation(
          'toggleHyperV',
          { enabled: true },
          () => {
            hostState.hyperVServiceState = 'pending-enable';
            hostState.hyperVEnabled = false;
          },
          { severity: 'info', text: t('重启宿主机后将启用 Hyper-V') },
          () => {
            hostState.hyperVServiceState = 'pending-enable';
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
          { severity: 'success', text: t('已启动 Hyper-V 管理服务') }
        );
      }
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostRefreshSwitchesBtn')) {
      if (hostState.isLive) dispatchHostMutation('refreshNetwork', {}, null, null);
      else renderHostAndNetworkPages();
      return;
    }

    const schedBtn = /** @type {HTMLButtonElement | null} */ ((/** @type {Element} */ (e.target)).closest('[data-host-sched]'));
    if (schedBtn && !schedBtn.disabled && !hostState.policyBusy) {
      const next = schedBtn.getAttribute('data-host-sched') || 'Core';
      saveScheduler(next);
      return;
    }

    const pickBtn = /** @type {HTMLButtonElement | null} */ ((/** @type {Element} */ (e.target)).closest('[data-host-pick]'));
    if (pickBtn && !pickBtn.disabled && !hostState.policyBusy) {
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
          { severity: 'success', text: t('已应用') },
          () => {
            hostState.draft.defaultVmPath = nextPath;
            hostState.saved.defaultVmPath = nextPath;
            hostState.draft.defaultVhdPath = nextPath;
            hostState.saved.defaultVhdPath = nextPath;
          }
        );
      };
      if (hostState.isLive && typeof hostRuntime.hostFsPickerHandler === 'function') {
        Promise.resolve(
          hostRuntime.hostFsPickerHandler({
            title: t('选择宿主机默认虚拟机存储目录'),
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

    const draftSw = (/** @type {Element} */ (e.target)).closest('[data-host-draft-switch]');
    if (draftSw && !draftSw.classList.contains('disabled') && draftSw.getAttribute('aria-disabled') !== 'true' && !hostState.policyBusy) {
      const key = draftSw.getAttribute('data-host-draft-switch');
      if (key && key in hostState.draft) {
        if (key === 'iovEnabled') {
          toggleIov();
          return;
        }
        const curVal = hostState.draft[key];
        if (curVal === null) return;
        const next = !curVal;
        const notice = key === 'multiPlaneOverlay'
          ? { severity: 'info', text: t('多平面叠加设置已更改，请重启宿主机生效') }
          : key === 'hardwareGpuScheduling'
            ? { severity: 'info', text: t('硬件加速 GPU 计划设置已更改，请重启宿主机生效') }
            : { severity: 'success', text: t('已应用') };
        dispatchHostMutation(key, { enabled: next }, () => {
          hostState.draft[key] = next;
          hostState.saved[key] = next;
        }, notice);
      }
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostResetMacBtn') && !hostState.policyBusy) {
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
        { severity: 'success', text: t('已应用') },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        }
      );
      return;
    }

    if ((/** @type {Element} */ (e.target)).closest('#hostSaveMacBtn') && !hostState.policyBusy) {
      const macRe = /^([0-9A-F]{2}-){5}[0-9A-F]{2}$/;
      const minMac = normalizeMacForCompare(hostState.draft.macMin);
      const maxMac = normalizeMacForCompare(hostState.draft.macMax);
      if (!macRe.test(minMac) || !macRe.test(maxMac)) {
        hostState.notice = {
          severity: 'error',
          text: t('MAC 地址格式无效，请输入有效的 12 位十六进制地址（格式 XX-XX-XX-XX-XX-XX）')
        };
        renderHostPage();
        return;
      }
      if (minMac.replace(/-/g, '') > maxMac.replace(/-/g, '')) {
        hostState.notice = {
          severity: 'error',
          text: t('MAC 地址范围无效：起始地址不能大于结束地址')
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
        { severity: 'success', text: t('已应用') },
        () => {
          hostState.draft.macMin = minMac;
          hostState.draft.macMax = maxMac;
          applyKeys(['macMin', 'macMax']);
        }
      );
      return;
    }
  });

  if (typeof document !== 'undefined') {
    document.addEventListener('click', (e) => {
      if (hostState.switchComboOpen && !(/** @type {Element} */ (e.target)).closest('[data-sw-combo]')) {
        hostState.switchComboOpen = null;
        renderHostAndNetworkPages();
      }
    });
    document.addEventListener('keydown', (e) => {
      const target = /** @type {HTMLElement | null} */ (
        typeof HTMLElement !== 'undefined' && e.target instanceof HTMLElement ? e.target : null
      );
      const isTextInput = Boolean(
        target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)
      );
      if (
        !isTextInput &&
        (e.ctrlKey || e.metaKey) &&
        !e.altKey &&
        hostState.activeTab === 'overview' &&
        hostState.overviewResource === 'net' &&
        !page.hidden &&
        page.offsetParent !== null
      ) {
        const lower = String(e.key || '').toLowerCase();
        const isUndo = lower === 'z' && !e.shiftKey;
        const isRedo = (lower === 'z' && e.shiftKey) || (lower === 'y' && !e.shiftKey);
        if (isUndo || isRedo) {
          if (executeTopoWireHistory(isRedo)) {
            e.preventDefault();
            renderHostAndNetworkPages();
          }
          return;
        }
      }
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
      } else if (hostState.activeTab === 'overview' && hostState.overviewResource === 'cpu') {
        syncHostCpuGridColumns(page);
      }
    });
  }

  bindEnginePicker(page, renderHostPage, () => {
    hostState.hoveredGpuEngine = null;
    syncHostLedTooltip(page);
  });
  bindSwitchWorkspaceEvents(page);

  page.addEventListener('input', (e) => {
    if ((/** @type {Element} */ (e.target)).id === 'hostMacMinInput' || (/** @type {Element} */ (e.target)).id === 'hostMacMaxInput') {
      if ((/** @type {Element} */ (e.target)).id === 'hostMacMinInput') hostState.draft.macMin = (/** @type {HTMLInputElement} */ (e.target)).value;
      else hostState.draft.macMax = (/** @type {HTMLInputElement} */ (e.target)).value;
      /** @type {HTMLButtonElement | null} */
      const saveMacBtn = page.querySelector('#hostSaveMacBtn');
      /** @type {HTMLButtonElement | null} */
      const resetMacBtn = page.querySelector('#hostResetMacBtn');
      if (saveMacBtn) saveMacBtn.disabled = !isMacPoolDirty() || Boolean(hostState.policyBusy);
      if (resetMacBtn) resetMacBtn.disabled = isMacPoolDefault() || Boolean(hostState.policyBusy);
    }
  });

  renderHostPage();
}
