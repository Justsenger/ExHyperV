import { escapeDeviceHtml, sortPickerByAvailability } from './shared.js';
import { t } from '../i18n.js';

export function renderGpuSelection({
  ctx,
  assigns,
  kindHostGpus,
  state,
  vm,
  isNpuTab,
  showNotice,
  resolveVendor,
  renderGpuIconBadgeHtml,
  host,
  isLiveMode,
  startLiveGpuSession,
  renderDashboardSummary,
  rerender,
  advanceDeploySimulation,
  onLayoutNeeded
}) {
  ctx.setPageTabsTrailingAction?.('', null);
  const assignedInstanceIds = new Set(assigns.map((a) => a.instanceId));
  const allowMultiGpu = true;
  const validIds = new Set(
    kindHostGpus
      .filter((g) => g.partitionable && !assignedInstanceIds.has(g.instanceId))
      .map((g) => g.id)
  );
  if (!Array.isArray(state.selectedHostGpuIds)) {
    state.selectedHostGpuIds = [];
  } else {
    state.selectedHostGpuIds = state.selectedHostGpuIds.filter((id) => validIds.has(id));
  }
  if (!allowMultiGpu && state.selectedHostGpuIds.length > 1) {
    state.selectedHostGpuIds = [state.selectedHostGpuIds[0]];
  }
  const selectedSet = new Set(state.selectedHostGpuIds);
  state.selectedHostGpuId = state.selectedHostGpuIds[0] || '';

  const sortedHostGpus = sortPickerByAvailability(kindHostGpus, (g) => {
    if (!g.partitionable) return 2;
    return assignedInstanceIds.has(g.instanceId) ? 1 : 0;
  });

  const emptyPickerKey = `${vm.id}:${isNpuTab ? 'npu' : 'gpu'}:${ctx.isLive ? 'live' : 'demo'}`;
  if (sortedHostGpus.length === 0) {
    if (state._gpuEmptyPickerNoticeKey !== emptyPickerKey) {
      state._gpuEmptyPickerNoticeKey = emptyPickerKey;
      showNotice?.(isNpuTab ? t('未找到宿主机 NPU') : t('未找到宿主机 GPU'), 'info');
    }
  } else {
    state._gpuEmptyPickerNoticeKey = '';
  }

  const hostRowsHtml = sortedHostGpus.map((g) => {
        const alreadyAdded = g.partitionable && assignedInstanceIds.has(g.instanceId);
        const disabled = !g.partitionable || alreadyAdded;
        const sel = !disabled && selectedSet.has(g.id);
        const tagName = disabled ? 'div' : 'button';
        const rightNote = !g.partitionable
          ? `<span class="dev-picker-tag">${t('不支持分区')}</span>`
          : alreadyAdded
            ? `<span class="dev-picker-tag">${t('已添加')}</span>`
            : '';
        const boardVendor = resolveVendor(g);
        const selectorHtml = allowMultiGpu
          ? `<span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>`
          : `<span class="dev-radio"></span>`;

        return `
          <${tagName}
            class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
            ${disabled ? '' : `data-host-gpu="${escapeDeviceHtml(g.id)}" type="button"`}
          >
            ${selectorHtml}
            ${renderGpuIconBadgeHtml(g, 38)}
            <div style="min-width:0;">
              <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(g.name)}</div>
              <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                ${escapeDeviceHtml(boardVendor)}
              </div>
            </div>
            ${rightNote}
          </${tagName}>
        `;
      }).join('');

  const canStartSetup = state.selectedHostGpuIds.length > 0;
  const disabledAttr = canStartSetup ? '' : 'disabled';
  ctx.setPageTabsTrailingAction?.(
    `<button class="winui-btn" id="gpuBackListBtn" type="button">${t('返回')}</button><div class="winui-split-btn accent ${canStartSetup ? '' : 'is-disabled'}" id="gpuStartDeploySplit"><button class="winui-split-main" id="gpuStartDeployBtn" type="button" ${disabledAttr}>${t('开始配置')}</button><span class="winui-split-sep" aria-hidden="true"></span><button class="winui-split-drop" id="gpuStartDeployMenuBtn" type="button" aria-haspopup="menu" aria-expanded="false" aria-label="${t('更多配置选项')}" ${disabledAttr}><span class="fi" style="font-size:10px;">&#xE70D;</span></button></div>`,
    null
  );

  host.innerHTML = `
    <div class="dev-stack">
      <div class="dev-picker-list">${hostRowsHtml}</div>
    </div>
  `;

  const closeGpuSplitMenu = () => {
    document.getElementById('gpuStartDeployMenu')?.remove();
    document.getElementById('gpuStartDeployMenuBtn')?.setAttribute('aria-expanded', 'false');
  };
  closeGpuSplitMenu();

  const startGpuDeploy = (deployMode) => {
    closeGpuSplitMenu();
    const pickedList = kindHostGpus.filter((g) => g.partitionable && selectedSet.has(g.id));
    if (!pickedList.length) return;
    if (isLiveMode) {
      void startLiveGpuSession(pickedList, deployMode);
      return;
    }
    const existing = [...(state.gpuAssignmentsByVm[vm.id] || [])];
    pickedList.forEach((picked, offset) => {
      const newAssign = {
        id: `gpu-${Date.now()}-${offset}`,
        deviceKind: picked.deviceKind || 'gpu',
        name: picked.name,
        manu: picked.manu,
        vendor: picked.vendor || picked.manu,
        memoryText: picked.memoryText || t('未知'),
        sharedMemoryText: picked.sharedMemoryText || '',
        memoryUsedText: picked.memoryUsedText || '',
        driverVersion: existing.find((x) => x.instanceId === picked.instanceId)?.driverVersion ?? null,
        instanceId: picked.instanceId,
        partitionPath: picked.partitionPath,
        expanded: false
      };
      const hitIdx = existing.findIndex((x) => x.instanceId === picked.instanceId);
      if (hitIdx >= 0) {
        existing[hitIdx] = { ...newAssign, id: existing[hitIdx].id };
      } else {
        existing.push(newAssign);
      }
    });
    state.gpuAssignmentsByVm[vm.id] = existing;
    state.gpuScenario = 'normal';
    state.gpuDeployMode = deployMode;
    state.gpuDeployTargetOs = null;
    state.gpuDeployPartitionResolved = false;
    state.gpuDeployPendingFinish = null;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    state.gpuDeployFailedStepIdx = -1;
    state.gpuDeploySimIdx = 0;
    state.gpuDeployDecision = 'Running';
    state.gpuMode = 'deploy';
    state.gpuLogExpanded = false;
    renderDashboardSummary();
    rerender();
    advanceDeploySimulation();
  };

  document.getElementById('gpuBackListBtn')?.addEventListener('click', () => {
    closeGpuSplitMenu();
    state.gpuMode = 'list';
    rerender();
  });
  host.querySelectorAll('[data-host-gpu]').forEach((el) => {
    el.addEventListener('click', () => {
      closeGpuSplitMenu();
      const gpuId = el.getAttribute('data-host-gpu');
      if (!gpuId) return;
      if (allowMultiGpu) {
        if (selectedSet.has(gpuId)) {
          state.selectedHostGpuIds = state.selectedHostGpuIds.filter((id) => id !== gpuId);
        } else {
          state.selectedHostGpuIds = [...state.selectedHostGpuIds, gpuId];
        }
      } else {
        state.selectedHostGpuIds = [gpuId];
      }
      state.selectedHostGpuId = state.selectedHostGpuIds[0] || '';
      rerender();
    });
  });
  document.getElementById('gpuStartDeployBtn')?.addEventListener('click', () => {
    startGpuDeploy('add-with-drivers');
  });
  document.getElementById('gpuStartDeployMenuBtn')?.addEventListener('click', (e) => {
    e.stopPropagation();
    const splitEl = document.getElementById('gpuStartDeploySplit');
    const dropBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('gpuStartDeployMenuBtn'));
    if (!splitEl || !dropBtn || dropBtn.disabled) return;
    const existingMenu = document.getElementById('gpuStartDeployMenu');
    if (existingMenu) {
      closeGpuSplitMenu();
      return;
    }
    const flyout = document.createElement('div');
    flyout.id = 'gpuStartDeployMenu';
    flyout.className = 'winui-split-flyout';
    flyout.setAttribute('role', 'menu');
    flyout.innerHTML = `<button class="winui-split-flyout-item" id="gpuAssignOnlyBtn" type="button" role="menuitem"><span class="fi" style="font-size:14px;">&#xE710;</span><span>${isNpuTab ? t('仅添加 NPU') : t('仅添加 GPU')}</span></button>`;
    const mountRoot = splitEl.closest('.winui-window') || document.body;
    mountRoot.appendChild(flyout);
    const rect = splitEl.getBoundingClientRect();
    flyout.style.top = `${Math.round(rect.bottom + 4)}px`;
    flyout.style.left = `${Math.round(Math.max(8, rect.right - flyout.offsetWidth))}px`;
    dropBtn.setAttribute('aria-expanded', 'true');

    const cleanupListeners = () => {
      document.removeEventListener('mousedown', onOutsideMouseDown, true);
      document.removeEventListener('keydown', onEscapeKey, true);
    };
    const dismiss = () => {
      cleanupListeners();
      closeGpuSplitMenu();
    };
    const onOutsideMouseDown = (evt) => {
      if (flyout.contains(evt.target) || dropBtn.contains(evt.target)) return;
      dismiss();
    };
    const onEscapeKey = (evt) => {
      if (evt.key === 'Escape') dismiss();
    };
    document.addEventListener('mousedown', onOutsideMouseDown, true);
    document.addEventListener('keydown', onEscapeKey, true);

    flyout.querySelector('#gpuAssignOnlyBtn')?.addEventListener('click', () => {
      cleanupListeners();
      startGpuDeploy('assign-only');
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
  return;
}
