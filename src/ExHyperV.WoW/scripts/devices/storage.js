import { t, tf } from '../i18n.js';
import { isVmRunningState } from '../vm-state.js';
import {
  bindSteppedEnergySlider,
  escapeDeviceHtml,
  formatStorageFileName,
  renderDeviceStepIconHtml,
  renderStorageInlineBannerHtml,
  withFreshVmContext
} from './shared.js';
import {
  ST_BLOCK_STOPS,
  ST_CAPACITY_STOPS,
  ST_PARENT_DISK_SCENARIOS,
  ST_SECTOR_STOPS,
  applyMatrixSelection,
  cleanStorageMessage,
  deriveMatrixFromState,
  ensureSelectedStorageSlot,
  ensureStorageSettingsDraft,
  ensureStorageState,
  formatCapacityEquiv,
  getAvailableStorageLocations,
  getCapacityStopPos,
  getExpandedStorageIdSet,
  getStorageAddExistingDiskPath,
  getStorageAddNewDiskPath,
  getStorageItemStableKey,
  getStorageMediaModificationCondition,
  getStorageRemovalCondition,
  hasVmUnresolvedStorageChange,
  inspectExistingPathState,
  inspectNewDiskCapState,
  inspectNewDiskPathState,
  inspectNewIsoOutputState,
  isAddStorageConfirmDisabled,
  isStorageItemExpanded,
  normalizeVirtualDiskType,
  planBestStorageSlot,
  planStorageSlotBatch,
  recordVmUnresolvedStorageChangeIfNeeded,
  renderParentInspectHtml,
  renderStorageAddLayoutHtml,
  renderStorageAddRowCardHtml,
  renderStorageDetailGridHtml,
  renderStorageIconBadgeHtml,
  renderUnresolvedStorageBannerHtml,
  resolvePhysicalOpticalSelection,
  resolvePhysicalSelection,
  resolveStorageTypeMeta,
  setStorageItemExpanded,
  syncIsoOutputFromVolume,
  syncVmDisksFromStorageState
} from './storage-helpers.js';
import {
  bindStorageSettingsEvents,
  getLiveStorageChainEntry,
  makeCreateChainCacheKey,
  makeEditChainCacheKey,
  renderStorageSettingsSubpageHtml
} from './storage-settings.js';

export function renderStorageWorkbench(host, ctx) {
  const {
    state,
    vm,
    HOST_PHYSICAL_DISKS = [],
    HOST_OPTICAL_DRIVES = [],
    INITIAL_STORAGE_ITEMS = [],
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    bindHostControls
  } = ctx;

  const rerender = () => {
    if (!ctx.isLive) syncVmDisksFromStorageState(state, vm);
    renderStorageWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const expandedStorageIds = getExpandedStorageIdSet(state, vm.id);
  let items = ensureStorageState(state, vm, INITIAL_STORAGE_ITEMS);
  if (ctx.isLive && state.storageForm) {
    const f = state.storageForm;
    const liveDir = String(ctx.defaultVhdPath || '').replace(/[\\/]+$/, '');
    const DEMO_EXISTING_DEFAULT = 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx';
    const DEMO_NEW_DEFAULT = 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx';
    const DEMO_ISO_SRC = 'C:\\Drivers\\Qualcomm_GPU';
    if (!f._liveDefaultsApplied) {
      f._liveDefaultsApplied = true;
      if (f.isoSourceDir === DEMO_ISO_SRC) {
        f.isoSourceDir = '';
        if (!f.isoOutputCustom) {
          f.isoVolumeLabel = 'NewISO';
          f.isoOutputPath = liveDir ? `${liveDir}\\NewISO.iso` : '';
        }
      }
      if (f.filePath === DEMO_EXISTING_DEFAULT) f.filePath = '';
      if (f.existingFilePath === DEMO_EXISTING_DEFAULT) f.existingFilePath = '';
      if (liveDir) {
        f.defaultVhdDir = liveDir;
        if (!f.newDiskPath || f.newDiskPath === DEMO_NEW_DEFAULT) {
          f.newDiskPath = `${liveDir}\\new_disk.vhdx`;
        }
        if (!f.isoOutputCustom && !f.isoOutputPath) {
          syncIsoOutputFromVolume(f);
        }
      }
    } else if (liveDir && !f.defaultVhdDir) {
      f.defaultVhdDir = liveDir;
      if (!f.newDiskPath || f.newDiskPath === DEMO_NEW_DEFAULT) {
        f.newDiskPath = `${liveDir}\\new_disk.vhdx`;
      }
      if (!f.isoOutputCustom && !f.isoOutputPath) {
        syncIsoOutputFromVolume(f);
      }
    }
  }
  if (ctx.isLive) {
    const synced = (Array.isArray(vm.storageItems) ? vm.storageItems : []).map((st) => ({
      ...st,
      expanded: isStorageItemExpanded(expandedStorageIds, st)
    }));
    (state.storageItemsByVm ||= {})[vm.id] = synced;
    items = synced;
  } else {
    items.forEach((st) => {
      if (st.expanded === true) setStorageItemExpanded(expandedStorageIds, st, true);
    });
  }
  if (vm.id === 'vm-test') state.storageItems = items;
  if (!ctx.isLive) syncVmDisksFromStorageState(state, vm);
  ctx.setPageTabsTrailingAction?.('', null);
  const generation = Number(vm.generation) === 1 ? 1 : 2;
  const running = isVmRunningState(vm);
  const canWrite = !hasVmUnresolvedStorageChange(state, vm.id);
  const unresolvedBannerHtml = renderUnresolvedStorageBannerHtml(state, vm.id);

  const clearTimer = () => {
    if (state.storageTaskTimer) {
      clearTimeout(state.storageTaskTimer);
      state.storageTaskTimer = null;
    }
  };

  const runProgressFlow = ({ steps, progressStepIndex = -1, returnMode = 'list', onComplete }) => {
    clearTimer();
    state.storageMode = 'progress';
    state.storageProgress = {
      steps,
      activeIdx: 0,
      pct: progressStepIndex === 0 ? 0 : null,
      progressStepIndex,
      returnMode,
      done: false
    };
    rerender();

    const advance = () => {
      const p = state.storageProgress;
      if (!p || state.storageMode !== 'progress') return;
      if (p.activeIdx === p.progressStepIndex) {
        const nextPct = Math.min(100, (p.pct ?? 0) + 12);
        p.pct = nextPct;
        const pctEl = host.querySelector('.dev-task-pct');
        const fillEl = host.querySelector('.dev-task-progress-fill');
        if (pctEl && fillEl && nextPct < 100) {
          pctEl.textContent = `${nextPct}%`;
          fillEl.style.width = `${nextPct}%`;
          state.storageTaskTimer = setTimeout(advance, 90);
          return;
        }
        if (nextPct >= 100) {
          p.pct = null;
          p.activeIdx += 1;
        } else {
          state.storageTaskTimer = setTimeout(advance, 90);
          return;
        }
      } else {
        p.activeIdx += 1;
      }

      if (p.activeIdx >= p.steps.length) {
        const hasProblem = Boolean(p.error || p.failed);
        p.done = true;
        clearTimer();
        onComplete?.();
        if (!hasProblem) {
          const nextMode = p.returnMode === 'settings' && state.storageSettingsTargetId ? 'settings' : 'list';
          state.storageMode = nextMode;
          state.storageProgress = null;
          renderDashboardSummary?.();
        }
        rerender();
        return;
      }
      if (p.activeIdx === p.progressStepIndex) p.pct = 0;
      rerender();
      state.storageTaskTimer = setTimeout(advance, p.activeIdx === p.progressStepIndex ? 90 : 380);
    };

    state.storageTaskTimer = setTimeout(advance, pInitialDelay(progressStepIndex));
  };

  function pInitialDelay(progressIdx) {
    return progressIdx === 0 ? 90 : 380;
  }

  // =========================================================================
  // View 3: 异步任务进度视图（打包 ISO / 磁盘维护与转换 — 复用 .dev-task-list）
  // =========================================================================
  if (state.storageMode === 'progress' && state.storageProgress) {
    const p = state.storageProgress;
    const rowsHtml = p.steps
      .map((label, idx) => {
        const isFailedRow = Boolean(p.failed) && idx === Math.min(p.activeIdx, p.steps.length - 1);
        const done = !isFailedRow && ((p.done && !p.failed) || idx < p.activeIdx);
        const active = !p.done && !p.failed && idx === p.activeIdx;
        const iconHtml = renderDeviceStepIconHtml({ done, failed: isFailedRow, active });
        const showPct = active && Number.isFinite(p.pct);
        const clamped = showPct ? Math.min(100, Math.max(0, Math.round(p.pct))) : 0;
        const progressBarHtml = active
          ? showPct
            ? `<div class="dev-task-progress"><div class="dev-task-progress-fill" style="width:${clamped}%;"></div></div>`
            : '<div class="dev-task-progress is-indeterminate"><div class="dev-task-progress-fill" style="width:40%;"></div></div>'
          : '';
        return `
          <div class="dev-task-row ${isFailedRow ? 'is-error' : active ? 'is-active' : done ? 'is-done' : 'is-pending'}">
            <div class="dev-task-icon">${iconHtml}</div>
            <div style="font-size:14.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);min-width:0;">${escapeDeviceHtml(label)}</div>
            ${showPct ? `<span class="dev-task-pct">${clamped}%</span>` : ''}
            ${progressBarHtml}
          </div>
        `;
      })
      .join('');
    const errBannerHtml = p.failed && p.error
      ? renderStorageInlineBannerHtml({ severity: 'error', text: p.error })
      : '';

    if (p.done || p.failed) {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="stProgressDoneBtn" type="button">${t('返回')}</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }

    host.innerHTML = `
      <div class="dev-stack">
        ${unresolvedBannerHtml}
        <div class="dev-task-list">${rowsHtml}</div>
        ${errBannerHtml}
      </div>
    `;

    (document.getElementById('stProgressDoneBtn') || host.querySelector('#stProgressDoneBtn'))?.addEventListener('click', () => {
      const nextMode = p.returnMode === 'settings' && state.storageSettingsTargetId ? 'settings' : 'list';
      state.storageMode = nextMode;
      state.storageProgress = null;
      renderDashboardSummary?.();
      rerender();
    });
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 4: 存储设备设置子页（齿轮按钮进入：容量编辑 / 差异链修复 / 类型转换 / 插槽 / 删除）
  // =========================================================================
  if (state.storageMode === 'settings') {
    let targetIdx = items.findIndex((x) => x.id === state.storageSettingsTargetId);
    if (targetIdx < 0 && state.storageSettingsTargetKey) {
      targetIdx = items.findIndex((x) => getStorageItemStableKey(x) === state.storageSettingsTargetKey);
      if (targetIdx >= 0 && items[targetIdx]) {
        state.storageSettingsTargetId = items[targetIdx].id;
      }
    }
    if (targetIdx < 0 && state.storageSettingsTargetId === '__auto__') {
      targetIdx = items.findIndex((x) => x.driveType === 'HardDisk' && x.diskType !== 'Physical');
      if (targetIdx < 0) targetIdx = 0;
      if (items[targetIdx]) {
        state.storageSettingsTargetId = items[targetIdx].id;
        state.storageSettingsTargetKey = getStorageItemStableKey(items[targetIdx]);
      }
    }
    const targetItem = targetIdx >= 0 ? items[targetIdx] : null;
    if (!targetItem) {
      state.storageMode = 'list';
      state.storageSettingsTargetId = null;
      state.storageSettingsTargetKey = null;
      state.storageSettingsDraft = null;
      rerender();
      return;
    }
    const targetStableKey = getStorageItemStableKey(targetItem);
    state.storageSettingsTargetKey = targetStableKey;
    const isSameSettingsTarget = () =>
      state.storageMode === 'settings' &&
      (state.storageSettingsTargetId === targetItem.id || state.storageSettingsTargetKey === targetStableKey);

    const isLiveStorage = Boolean(ctx.isLive && ctx.serverAdapter);
    if (isLiveStorage && targetItem.diskType !== 'Physical') {
      const cacheKey = `${vm.id}::${getStorageItemStableKey(targetItem)}`;
      const pathSig = `${String(targetItem.path || '').trim()}|r=${running ? 1 : 0}|s=${String(vm.state ?? vm.stateRaw ?? '')}`;
      const store = (state.storageLiveInspectByKey ||= {});
      const entry = store[cacheKey];
      const isHardDiskTarget = targetItem.driveType !== 'DvdDrive';
      const targetVhdMeta = normalizeVirtualDiskType(targetItem);
      const isDiffTarget = isHardDiskTarget && targetVhdMeta.vhdType === 'Differencing';
      if (!entry || entry.sig !== pathSig) {
        const seq = (state.storageInspectSeq || 0) + 1;
        state.storageInspectSeq = seq;
        const nextEntry = {
          sig: pathSig,
          seq,
          disk: { status: 'loading' },
          resize: isHardDiskTarget && !isDiffTarget ? { status: 'loading' } : null
        };
        store[cacheKey] = nextEntry;
        const canInspectDisk = typeof ctx.serverAdapter.inspectDisk === 'function';
        const canInspectResize = isHardDiskTarget && !isDiffTarget && typeof ctx.serverAdapter.inspectResizeSafety === 'function';
        if (canInspectDisk) {
          void ctx.serverAdapter
            .inspectDisk(vm.id, targetItem)
            .then((res) => {
              if (store[cacheKey]?.seq !== seq) return;
              store[cacheKey].disk = { status: 'ready', data: res };
              if (isSameSettingsTarget()) rerender();
            })
            .catch((err) => {
              if (store[cacheKey]?.seq !== seq) return;
              store[cacheKey].disk = { status: 'error', error: err?.message || t('无法读取磁盘访问状态') };
              if (isSameSettingsTarget()) rerender();
            });
        } else if (!canInspectResize) {
          nextEntry.disk = { status: 'unavailable', unavailableReason: t('当前服务端适配器未提供磁盘详检接口') };
        }
        if (canInspectResize) {
          void ctx.serverAdapter
            .inspectResizeSafety(vm.id, targetItem)
            .then((res) => {
              if (store[cacheKey]?.seq !== seq) return;
              store[cacheKey].resize = { status: 'ready', data: res };
              const accessFromResize = res?.access ?? res?.Access;
              if (!canInspectDisk && accessFromResize) {
                store[cacheKey].disk = { status: 'ready', data: accessFromResize };
              }
              if (isSameSettingsTarget()) rerender();
            })
            .catch((err) => {
              if (store[cacheKey]?.seq !== seq) return;
              store[cacheKey].resize = { status: 'error', error: err?.message || t('无法确认安全收缩下限') };
              if (!canInspectDisk && store[cacheKey].disk?.status === 'loading') {
                store[cacheKey].disk = { status: 'error', error: err?.message || t('无法读取磁盘访问状态') };
              }
              if (isSameSettingsTarget()) rerender();
            });
        }
      }
      if (isDiffTarget && typeof ctx.serverAdapter.inspectDifferencingChain === 'function' && targetItem.path) {
        const curDraft = ensureStorageSettingsDraft(state, vm, targetItem);
        const chainStore = (state.storageLiveChainByKey ||= {});
        const savedParent = String(targetItem.parentPath || '').trim();
        const draftParent = String(curDraft.parentPath || '').trim();
        const ensureChainCheck = (parentPathVal, overrideVal, ignoreId) => {
          if (!parentPathVal) return;
          const ck = makeEditChainCacheKey(targetItem.path, parentPathVal, ignoreId);
          if (chainStore[ck]) return;
          const seq = (state.storageChainSeq || 0) + 1;
          state.storageChainSeq = seq;
          chainStore[ck] = { status: 'loading', seq };
          void ctx.serverAdapter
            .inspectDifferencingChain(targetItem.path, overrideVal, ignoreId)
            .then((data) => {
              if (chainStore[ck]?.seq !== seq) return;
              chainStore[ck] = { status: 'ready', data, seq };
              if (isSameSettingsTarget()) rerender();
            })
            .catch((err) => {
              if (chainStore[ck]?.seq !== seq) return;
              chainStore[ck] = { status: 'error', error: err?.message || t('无法检查父盘链状态'), seq };
              if (isSameSettingsTarget()) rerender();
            });
        };
        if (savedParent) ensureChainCheck(savedParent, null, false);
        if (draftParent && (draftParent.toLowerCase() !== savedParent.toLowerCase() || curDraft.ignoreParentId)) {
          ensureChainCheck(draftParent, draftParent.toLowerCase() === savedParent.toLowerCase() ? null : draftParent, Boolean(curDraft.ignoreParentId));
        }
      }
    }

    host.innerHTML = renderStorageSettingsSubpageHtml({
      state,
      vm,
      item: targetItem,
      items,
      generation,
      running,
      isLive: isLiveStorage,
      renderSettingLabelHtml,
      setPageTabsTrailingAction: ctx.setPageTabsTrailingAction
    });

    bindStorageSettingsEvents({
      host,
      state,
      vm,
      item: targetItem,
      targetIdx,
      items,
      HOST_PHYSICAL_DISKS,
      generation,
      running,
      rerender,
      renderDashboardSummary,
      showNotice,
      runProgressFlow,
      ctx
    });

    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 2: 添加存储（对齐 WinUI 3 VmStorageSettingsView.Add）
  // =========================================================================
  if (state.storageMode === 'add') {
    const f = state.storageForm;
    const intent = state.storageAddIntent || 'existing';
    const effectiveDriveType =
      intent === 'new-iso'
        ? 'DvdDrive'
        : intent === 'new-disk'
          ? 'HardDisk'
          : intent === 'physical'
            ? (generation === 1 && f.physicalKind === 'optical' ? 'DvdDrive' : 'HardDisk')
            : f.driveType || 'HardDisk';

    const slotMeta = ensureSelectedStorageSlot(f, generation, running, effectiveDriveType, items);
    const bestSlot = planBestStorageSlot(generation, running, effectiveDriveType, items);
    const activeSlot = f.autoLocation
      ? bestSlot
      : slotMeta.locs.includes(Number(f.location))
        ? { controllerType: f.controllerType, controllerNumber: Number(f.controllerNumber), location: Number(f.location) }
        : null;

    const isLiveAdd = Boolean(ctx.isLive && ctx.serverAdapter);
    const getLiveCreateParentChain = () =>
      isLiveAdd ? getLiveStorageChainEntry(state, makeCreateChainCacheKey(f.parentPath)) : null;
    if (
      isLiveAdd &&
      intent === 'new-disk' &&
      f.vhdType === 'Differencing' &&
      /\.(?:a?vhdx?)$/i.test(String(f.parentPath || '').trim()) &&
      typeof ctx.serverAdapter.inspectDifferencingChain === 'function'
    ) {
      const ck = makeCreateChainCacheKey(f.parentPath);
      const chainStore = (state.storageLiveChainByKey ||= {});
      if (!chainStore[ck]) {
        const seq = (state.storageChainSeq || 0) + 1;
        state.storageChainSeq = seq;
        chainStore[ck] = { status: 'loading', seq };
        void ctx.serverAdapter
          .inspectDifferencingChain(String(f.parentPath).trim(), null, false)
          .then((data) => {
            if (chainStore[ck]?.seq !== seq) return;
            chainStore[ck] = { status: 'ready', data, seq };
            if (state.storageMode === 'add') rerender();
          })
          .catch((err) => {
            if (chainStore[ck]?.seq !== seq) return;
            chainStore[ck] = { status: 'error', error: err?.message || t('无法检查父盘链状态'), seq };
            if (state.storageMode === 'add') rerender();
          });
      }
    }
    const confirmDisabled = isAddStorageConfirmDisabled({
      intent,
      effectiveDriveType,
      generation,
      running,
      vm,
      f,
      activeSlot,
      items,
      isLive: isLiveAdd,
      liveCreateParentChain: getLiveCreateParentChain(),
      canWrite
    });
    const addActionBtnsHtml = `<button class="winui-btn" id="stAddCancelBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="stAddConfirmBtn" type="button" ${confirmDisabled ? 'disabled' : ''}>${t('添加')}</button>`;

    host.innerHTML = renderStorageAddLayoutHtml({
      state,
      f,
      intent,
      effectiveDriveType,
      slotMeta,
      activeSlot,
      generation,
      running,
      vm,
      items,
      HOST_PHYSICAL_DISKS,
      HOST_OPTICAL_DRIVES,
      renderSettingLabelHtml,
      addActionBtnsHtml,
      setPageTabsTrailingAction: ctx.setPageTabsTrailingAction,
      isLive: isLiveAdd,
      liveCreateParentChain: getLiveCreateParentChain(),
      unresolvedBannerHtml
    });

    const syncConfirmButtonState = () => {
      const btn = document.getElementById('stAddConfirmBtn');
      if (!btn) return;
      btn.disabled = isAddStorageConfirmDisabled({
        intent,
        effectiveDriveType,
        generation,
        running,
        vm,
        f,
        activeSlot,
        items,
        isLive: isLiveAdd,
        liveCreateParentChain: getLiveCreateParentChain(),
        canWrite
      });
    };

    const syncExistingInspectHost = () => {
      const box = host.querySelector('#stExistingInspectHost');
      if (!box) return;
      const st = inspectExistingPathState(f, effectiveDriveType);
      box.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
    };

    const syncNewDiskInspectHosts = () => {
      const pBox = host.querySelector('#stNewDiskPathInspectHost');
      if (pBox) {
        const st = inspectNewDiskPathState(f, { items, isLive: isLiveAdd });
        pBox.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
      }
      const cBox = host.querySelector('#stNewDiskCapInspectHost');
      if (cBox) {
        const cst = inspectNewDiskCapState(f);
        cBox.innerHTML = cst
          ? renderStorageInlineBannerHtml({
              severity: cst.severity,
              text: cst.text,
              actionHtml: cst.fixVhdx
                ? `<button class="winui-btn st-pinspect-fix-btn" type="button" id="stCapFixVhdxBtn">${t('改存 .vhdx')}</button>`
                : ''
            })
          : '';
        cBox.querySelector('#stCapFixVhdxBtn')?.addEventListener('click', () => {
          const curSave = getStorageAddNewDiskPath(f);
          f.newDiskPath = /\.vhd$/i.test(curSave) ? curSave.replace(/\.vhd$/i, '.vhdx') : `${curSave}.vhdx`;
          const saveInp = host.querySelector('#stNewDiskPathInput');
          if (saveInp) saveInp.value = f.newDiskPath;
          syncNewDiskInspectHosts();
          syncConfirmButtonState();
          showNotice?.(t('已将保存路径改为 .vhdx'));
        });
      }
    };

    const syncNewIsoInspectHost = () => {
      const box = host.querySelector('#stNewIsoInspectHost');
      if (!box) return;
      const st = inspectNewIsoOutputState(f, { items, isLive: isLiveAdd });
      box.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
    };

    const goBackToList = () => {
      state.storageMode = 'list';
      rerender();
    };

    host.querySelectorAll('[data-st-matrix-drive]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextDrive = btn.getAttribute('data-st-matrix-drive') || 'HardDisk';
        const curMatrix = deriveMatrixFromState(state, f);
        applyMatrixSelection(state, f, nextDrive, curMatrix.sourceMode);
        rerender();
      });
    });

    host.querySelectorAll('[data-st-matrix-source]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextSource = btn.getAttribute('data-st-matrix-source') || 'existing';
        const curMatrix = deriveMatrixFromState(state, f);
        applyMatrixSelection(state, f, curMatrix.driveType, nextSource);
        rerender();
      });
    });

    host.querySelector('#stSwitchToVirtualDvdBtn')?.addEventListener('click', () => {
      applyMatrixSelection(state, f, 'DvdDrive', 'existing');
      rerender();
    });

    host.querySelector('#stExistingPathInput')?.addEventListener('input', (e) => {
      if (effectiveDriveType === 'HardDisk') f.existingFilePath = e.target.value;
      else f.isoPath = e.target.value;
      syncExistingInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stExistingBrowseBtn')?.addEventListener('click', async () => {
      if (effectiveDriveType === 'HardDisk') {
        if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
          const picked = await ctx.openHostFsPicker({
            title: t('选择宿主机现有虚拟硬盘 (.vhdx / .vhd / .avhdx / .avhd)'),
            mode: 'file',
            ext: '.vhdx,.vhd,.avhdx,.avhd',
            initialPath: getStorageAddExistingDiskPath(f) || ctx.defaultVhdPath || ''
          });
          if (picked) {
            f.existingFilePath = picked;
            rerender();
          }
          return;
        }
        const candidates = [
          'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\ubuntu_data.vhdx'
        ];
        const cur = getStorageAddExistingDiskPath(f);
        f.existingFilePath = candidates.find((c) => c !== cur) || candidates[0];
      } else {
        if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
          const picked = await ctx.openHostFsPicker({
            title: t('选择宿主机 ISO 光盘映像 (.iso)'),
            mode: 'file',
            ext: '.iso',
            initialPath: f.isoPath || ctx.defaultVhdPath || ''
          });
          if (picked) {
            f.isoPath = picked;
            rerender();
          }
          return;
        }
        const isoCandidates = [
          'D:\\ISO\\Win11_24H2_ARM64.iso',
          'D:\\ISO\\ubuntu-24.04.1-live-server-arm64.iso'
        ];
        f.isoPath = isoCandidates.find((c) => c !== f.isoPath) || isoCandidates[0];
      }
      rerender();
    });

    const bindParentInspectControls = () => {
      const inspectHost = host.querySelector('#stParentInspectHost');
      if (!inspectHost) return;
      inspectHost.querySelector('[data-st-parent-fix-ext]')?.addEventListener('click', (e) => {
        const nextExt = e.currentTarget.getAttribute('data-st-parent-fix-ext') || '.vhdx';
        const curSave = getStorageAddNewDiskPath(f);
        f.newDiskPath = /\.(vhdx?|vhd)$/i.test(curSave) ? curSave.replace(/\.(vhdx?|vhd)$/i, nextExt) : `${curSave}${nextExt}`;
        const saveInp = host.querySelector('#stNewDiskPathInput');
        if (saveInp) saveInp.value = f.newDiskPath;
        inspectHost.innerHTML = renderParentInspectHtml(f, { isLive: isLiveAdd, liveChain: getLiveCreateParentChain() });
        bindParentInspectControls();
        syncNewDiskInspectHosts();
        syncConfirmButtonState();
        showNotice?.(tf('已将保存路径后缀对齐为 {0}', nextExt));
      });
    };

    const syncParentInspectHost = () => {
      const inspectHost = host.querySelector('#stParentInspectHost');
      if (!inspectHost) return;
      inspectHost.innerHTML = renderParentInspectHtml(f, { isLive: isLiveAdd, liveChain: getLiveCreateParentChain() });
      bindParentInspectControls();
    };

    const triggerCreateParentChainInspect = () => {
      if (!isLiveAdd || typeof ctx.serverAdapter?.inspectDifferencingChain !== 'function') return;
      const trimmed = String(f.parentPath || '').trim();
      if (!/\.(?:a?vhdx?)$/i.test(trimmed)) return;
      if (state.storageCreateChainTimer) {
        clearTimeout(state.storageCreateChainTimer);
        state.storageCreateChainTimer = null;
      }
      state.storageCreateChainTimer = setTimeout(async () => {
        state.storageCreateChainTimer = null;
        if (state.storageMode !== 'add') return;
        const ck = makeCreateChainCacheKey(trimmed);
        const chainStore = (state.storageLiveChainByKey ||= {});
        const seq = (state.storageChainSeq || 0) + 1;
        state.storageChainSeq = seq;
        chainStore[ck] = { status: 'loading', seq };
        syncParentInspectHost();
        syncConfirmButtonState();
        try {
          const data = await ctx.serverAdapter.inspectDifferencingChain(trimmed, null, false);
          if (chainStore[ck]?.seq !== seq) return;
          chainStore[ck] = { status: 'ready', data, seq };
          if (state.storageMode === 'add') {
            syncParentInspectHost();
            syncConfirmButtonState();
          }
        } catch (err) {
          if (chainStore[ck]?.seq !== seq) return;
          chainStore[ck] = { status: 'error', error: err?.message || t('无法检查父盘链状态'), seq };
          if (state.storageMode === 'add') {
            syncParentInspectHost();
            syncConfirmButtonState();
          }
        }
      }, 350);
    };

    host.querySelector('#stNewDiskPathInput')?.addEventListener('input', (e) => {
      f.newDiskPath = e.target.value;
      syncNewDiskInspectHosts();
      syncParentInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stNewDiskBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: t('选择新建虚拟硬盘保存路径'),
          mode: 'saveFile',
          ext: '.vhdx,.vhd',
          initialPath: getStorageAddNewDiskPath(f) || ctx.defaultVhdPath || '',
          defaultFileName: `${vm.name || 'vm'}_disk_${items.length + 1}.vhdx`
        });
        if (picked) {
          f.newDiskPath = picked;
          rerender();
        }
        return;
      }
      f.newDiskPath = `D:\\Hyper-V\\Virtual Hard Disks\\disk_${items.length + 1}.vhdx`;
      rerender();
    });
    host.querySelectorAll('[data-st-vhdtype]').forEach((btn) => {
      btn.addEventListener('click', () => {
        f.vhdType = btn.getAttribute('data-st-vhdtype') || 'Dynamic';
        rerender();
      });
    });
    host.querySelector('#stParentDiskInput')?.addEventListener('input', (e) => {
      f.parentPath = e.target.value;
      syncParentInspectHost();
      syncConfirmButtonState();
      triggerCreateParentChainInspect();
    });
    host.querySelector('#stParentBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: t('选择父级虚拟磁盘文件'),
          mode: 'file',
          ext: '.vhdx,.vhd,.avhdx,.avhd',
          initialPath: f.parentPath || ctx.defaultVhdPath || ''
        });
        if (picked) {
          f.parentPath = picked;
          rerender();
        }
        return;
      }
      const paths = ST_PARENT_DISK_SCENARIOS.map((s) => s.path);
      const curIdx = paths.findIndex((p) => p.toLowerCase() === String(f.parentPath || '').trim().toLowerCase());
      f.parentPath = paths[(curIdx + 1) % paths.length];
      rerender();
    });
    bindParentInspectControls();
    const capInput = host.querySelector('#stNewDiskSizeInput');
    const capSlider = host.querySelector('#stCapacitySlider');
    const capTip = host.querySelector('#stCapacityTooltip');
    const syncCapReadout = (gbNum, syncInputText = true) => {
      const valid = Number.isFinite(gbNum) && gbNum >= 1;
      if (syncInputText && capInput && valid) {
        const text = String(gbNum);
        capInput.value = text;
        capInput.style.width = `${Math.max(2, text.length + 0.5)}ch`;
      }
      const safeNum = valid ? gbNum : 128;
      const equiv = valid ? formatCapacityEquiv(safeNum) : '';
      if (capTip) capTip.textContent = valid ? `${safeNum} GiB${equiv}` : t('请输入有效容量');
      if (capSlider && valid) {
        const pos = getCapacityStopPos(safeNum);
        capSlider.style.setProperty('--energy-ratio', (pos / Math.max(1, ST_CAPACITY_STOPS.length - 1)).toFixed(4));
        capSlider.setAttribute('aria-valuenow', String(Math.round(pos)));
      }
    };

    bindSteppedEnergySlider(capSlider, {
      count: ST_CAPACITY_STOPS.length,
      onStep: (idx) => {
        const nextGb = ST_CAPACITY_STOPS[idx];
        f.sizeGb = String(nextGb);
        syncCapReadout(nextGb, true);
        syncNewDiskInspectHosts();
        syncConfirmButtonState();
      }
    });

    capInput?.addEventListener('input', (e) => {
      const raw = e.target.value;
      f.sizeGb = raw;
      capInput.style.width = `${Math.max(2, String(raw || '0').length + 0.5)}ch`;
      const parsed = Number.parseInt(String(raw || ''), 10);
      syncCapReadout(parsed, false);
      syncNewDiskInspectHosts();
      syncConfirmButtonState();
    });
    syncNewDiskInspectHosts();

    host.querySelector('#stAdvancedToggleRow')?.addEventListener('click', () => {
      f.showAdvancedDiskOptions = !f.showAdvancedDiskOptions;
      rerender();
    });

    bindSteppedEnergySlider(host.querySelector('#stSectorSlider'), {
      count: ST_SECTOR_STOPS.length,
      onStep: (idx) => {
        const stop = ST_SECTOR_STOPS[idx];
        f.sectorFormat = stop.value;
        const valEl = host.querySelector('#stSectorValText');
        const tipEl = host.querySelector('#stSectorTooltip');
        if (valEl) valEl.textContent = stop.label;
        if (tipEl) tipEl.textContent = stop.tip;
      }
    });

    bindSteppedEnergySlider(host.querySelector('#stBlockSlider'), {
      count: ST_BLOCK_STOPS.length,
      onStep: (idx) => {
        const stop = ST_BLOCK_STOPS[idx];
        f.blockSize = stop.value;
        const numEl = host.querySelector('#stBlockNumText');
        const unitEl = host.querySelector('#stBlockUnitText');
        const tipEl = host.querySelector('#stBlockTooltip');
        if (numEl) numEl.textContent = stop.num;
        if (unitEl) {
          unitEl.textContent = stop.unit;
          unitEl.style.display = stop.unit ? '' : 'none';
        }
        if (tipEl) tipEl.textContent = stop.tip;
      }
    });

    host.querySelector('#stIsoSourceInput')?.addEventListener('input', (e) => {
      f.isoSourceDir = e.target.value;
      const tail = formatStorageFileName(e.target.value, '');
      if (tail) {
        f.isoVolumeLabel = tail;
        const volEl = host.querySelector('#stIsoVolumeInput');
        if (volEl) volEl.value = tail;
        if (syncIsoOutputFromVolume(f)) {
          const outEl = host.querySelector('#stIsoOutputInput');
          if (outEl) outEl.value = f.isoOutputPath;
        }
      }
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoVolumeInput')?.addEventListener('input', (e) => {
      f.isoVolumeLabel = e.target.value;
      if (syncIsoOutputFromVolume(f)) {
        const outEl = host.querySelector('#stIsoOutputInput');
        if (outEl) outEl.value = f.isoOutputPath;
      }
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoOutputInput')?.addEventListener('input', (e) => {
      f.isoOutputCustom = true;
      f.isoOutputPath = e.target.value;
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoFolderBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: t('选择用于打包 ISO 的宿主机目录'),
          mode: 'dir',
          initialPath: f.isoSourceDir || ''
        });
        if (picked) {
          f.isoSourceDir = picked;
          f.isoVolumeLabel = formatStorageFileName(picked, 'NewISO');
          f.isoOutputCustom = false;
          syncIsoOutputFromVolume(f);
          rerender();
        }
        return;
      }
      const folderCandidates = ['C:\\Drivers\\Qualcomm_GPU', 'C:\\Tools\\VirtIO_Drivers'];
      f.isoSourceDir = folderCandidates.find((c) => c !== f.isoSourceDir) || folderCandidates[0];
      f.isoVolumeLabel = formatStorageFileName(f.isoSourceDir, 'NewISO');
      f.isoOutputCustom = false;
      syncIsoOutputFromVolume(f);
      rerender();
    });
    host.querySelector('#stIsoOutputBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: t('选择 ISO 输出文件路径'),
          mode: 'saveFile',
          ext: '.iso',
          initialPath: f.isoOutputPath || ctx.defaultVhdPath || '',
          defaultFileName: `${f.isoVolumeLabel || 'NewISO'}.iso`
        });
        if (picked) {
          f.isoOutputCustom = true;
          f.isoOutputPath = picked;
          rerender();
        }
        return;
      }
      f.isoOutputCustom = false;
      syncIsoOutputFromVolume(f);
      rerender();
    });

    host.querySelectorAll('[data-phys-kind]').forEach((btn) => {
      btn.addEventListener('click', () => {
        f.physicalKind = btn.getAttribute('data-phys-kind') || 'disk';
        rerender();
      });
    });
    host.querySelectorAll('[data-phys-disk]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const diskNum = Number(btn.getAttribute('data-phys-disk'));
        const cur = Array.isArray(f.selectedPhysicalDiskNumbers) ? f.selectedPhysicalDiskNumbers : [];
        f.selectedPhysicalDiskNumbers = cur.includes(diskNum) ? cur.filter((x) => x !== diskNum) : [...cur, diskNum];
        rerender();
      });
    });
    host.querySelectorAll('[data-phys-optical]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const optId = btn.getAttribute('data-phys-optical');
        if (!optId) return;
        const cur = Array.isArray(f.selectedPhysicalOpticalIds) ? f.selectedPhysicalOpticalIds : [];
        f.selectedPhysicalOpticalIds = cur.includes(optId) ? cur.filter((x) => x !== optId) : [...cur, optId];
        rerender();
      });
    });

    host.querySelector('#stSlimSlotTrigger')?.addEventListener('click', () => {
      f.showSlimSlotDrawer = !f.showSlimSlotDrawer;
      rerender();
    });
    host.querySelector('#stAutoSlotSwitch')?.addEventListener('click', () => {
      f.autoLocation = !f.autoLocation;
      rerender();
    });
    host.querySelectorAll('[data-st-ctrl-type]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        f.controllerType = btn.getAttribute('data-st-ctrl-type') || 'SCSI';
        rerender();
      });
    });
    host.querySelector('#stCtrlNumberSelect')?.addEventListener('change', (e) => {
      f.controllerNumber = Number(e.target.value);
      rerender();
    });
    host.querySelector('#stCtrlLocationSelect')?.addEventListener('change', (e) => {
      f.location = Number(e.target.value);
      rerender();
    });

    host.querySelector('#stAddBackBtn')?.addEventListener('click', goBackToList);
    document.getElementById('stAddCancelBtn')?.addEventListener('click', goBackToList);

    document.getElementById('stAddConfirmBtn')?.addEventListener('click', async () => {
      if (!canWrite || !activeSlot || isAddStorageConfirmDisabled({ intent, effectiveDriveType, generation, running, vm, f, activeSlot, items, isLive: isLiveAdd, liveCreateParentChain: getLiveCreateParentChain(), canWrite })) return;
      if (ctx.isLive && ctx.serverAdapter) {
        const addBtn = document.getElementById('stAddConfirmBtn');
        if (addBtn) addBtn.disabled = true;
        try {
          if (intent === 'existing') {
            const isDisk = effectiveDriveType === 'HardDisk';
            const chosenPath = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: false,
              isPhysical: false,
              driveType: effectiveDriveType,
              pathOrNumber: chosenPath,
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.(isDisk ? t('已挂载虚拟硬盘') : chosenPath ? t('已挂载 ISO 光盘映像') : t('已添加空光驱'));
          } else if (intent === 'new-disk') {
            const savePath = getStorageAddNewDiskPath(f).trim();
            const vhdType = f.vhdType || 'Dynamic';
            const sizeNum = Math.max(1, parseInt(String(f.sizeGb || '128'), 10) || 128);
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: true,
              isPhysical: false,
              driveType: 'HardDisk',
              pathOrNumber: savePath,
              vhdType,
              sizeGiB: vhdType === 'Differencing' ? null : sizeNum,
              parentPath: vhdType === 'Differencing' ? String(f.parentPath || '').trim() : null,
              sectorFormat: f.sectorFormat || 'Default',
              blockSizeBytes: f.blockSize && Number(f.blockSize) > 0 ? Number(f.blockSize) : null,
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.(t('已创建并挂载虚拟硬盘'));
          } else if (intent === 'new-iso') {
            const outPath = String(f.isoOutputPath || '').trim();
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: true,
              isPhysical: false,
              driveType: 'DvdDrive',
              isoSourcePath: String(f.isoSourceDir || '').trim(),
              isoOutputPath: outPath,
              isoVolumeLabel: String(f.isoVolumeLabel || 'CDROM').trim() || 'CDROM',
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.(t('ISO 打包完成并已挂载'));
          } else if (intent === 'physical') {
            const safeOpticals = Array.isArray(HOST_OPTICAL_DRIVES) ? HOST_OPTICAL_DRIVES : [];
            const safeDisks = Array.isArray(HOST_PHYSICAL_DISKS) ? HOST_PHYSICAL_DISKS : [];
            if (f.physicalKind === 'optical') {
              const { isOpticalAttached, selectedSet } = resolvePhysicalOpticalSelection(safeOpticals, items, f);
              const pickedOpticals = safeOpticals.filter((o) => selectedSet.has(o.id) && o.canPassthrough !== false && !isOpticalAttached(o));
              const slots = planStorageSlotBatch(pickedOpticals.length, {
                f,
                activeSlot,
                generation,
                running,
                driveType: 'DvdDrive',
                items
              });
              if (slots.length < pickedOpticals.length) {
                if (addBtn) addBtn.disabled = false;
                showNotice?.(t('可用插槽不足，请减少所选设备'), 'error');
                return;
              }
              for (let idx = 0; idx < pickedOpticals.length; idx++) {
                const pickedOpt = pickedOpticals[idx];
                const slot = slots[idx];
                if (!slot) break;
                await ctx.serverAdapter.addStorageDrive(vm.id, {
                  isNew: false,
                  isPhysical: true,
                  driveType: 'DvdDrive',
                  pathOrNumber: pickedOpt.drive || pickedOpt.pnpDeviceId || String(pickedOpt.number),
                  controllerType: slot.controllerType,
                  controllerNumber: slot.controllerNumber,
                  location: slot.location
                });
              }
              f.selectedPhysicalOpticalIds = undefined;
            } else {
              const { attachedDiskNums, selectedSet } = resolvePhysicalSelection(safeDisks, items, f);
              const pickedDisks = safeDisks.filter((d) => selectedSet.has(d.number) && d.canPassthrough && !attachedDiskNums.has(d.number));
              const slots = planStorageSlotBatch(pickedDisks.length, {
                f,
                activeSlot,
                generation,
                running,
                driveType: 'HardDisk',
                items
              });
              if (slots.length < pickedDisks.length) {
                if (addBtn) addBtn.disabled = false;
                showNotice?.(t('可用插槽不足，请减少所选设备'), 'error');
                return;
              }
              for (let idx = 0; idx < pickedDisks.length; idx++) {
                const pickedDisk = pickedDisks[idx];
                const slot = slots[idx];
                if (!slot) break;
                await ctx.serverAdapter.addStorageDrive(vm.id, {
                  isNew: false,
                  isPhysical: true,
                  driveType: 'HardDisk',
                  pathOrNumber: String(pickedDisk.number),
                  physicalDisk: pickedDisk,
                  controllerType: slot.controllerType,
                  controllerNumber: slot.controllerNumber,
                  location: slot.location
                });
              }
              f.selectedPhysicalDiskNumbers = undefined;
            }
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.(t('已添加宿主机物理设备直通'));
          }
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice?.(unresolvedMsg, 'error');
          } else {
            if (addBtn) addBtn.disabled = false;
            showNotice?.(err?.message || t('添加存储设备失败'), 'error');
          }
        }
        return;
      }
      const appendAttachment = (attachment) => {
        items.push({
          ...attachment,
          controllerType: activeSlot.controllerType,
          controllerNumber: activeSlot.controllerNumber,
          controllerLocation: activeSlot.location,
          expanded: false
        });
      };

      if (intent === 'existing') {
        const isDisk = effectiveDriveType === 'HardDisk';
        const chosenPath = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
        if (isDisk && !chosenPath) {
          showNotice?.(t('请填写虚拟磁盘文件路径'));
          return;
        }
        appendAttachment({
          id: `st-${Date.now()}`,
          driveType: effectiveDriveType,
          diskType: isDisk || chosenPath ? 'Virtual' : 'Empty',
          vhdType: isDisk ? 'Dynamic' : '',
          vhdFormat: isDisk ? t('动态扩展') : '',
          displayName: chosenPath ? formatStorageFileName(chosenPath, isDisk ? t('虚拟硬盘.vhdx') : t('光驱')) : t('光驱'),
          sizeText: isDisk ? '32.0 GiB' : chosenPath ? '4.7 GiB' : '',
          capacityText: isDisk ? '128.0 GiB' : '',
          path: chosenPath,
          hasIsoMedia: !isDisk && Boolean(chosenPath),
          isPassthroughStale: false
        });
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(isDisk ? t('已挂载虚拟硬盘') : chosenPath ? t('已挂载 ISO 光盘映像') : t('已添加空光驱'));
        return;
      }

      if (intent === 'new-disk') {
        const savePath = getStorageAddNewDiskPath(f).trim() || `D:\\Hyper-V\\Virtual Hard Disks\\disk_${items.length + 1}.vhdx`;
        const vhdType = f.vhdType || 'Dynamic';
        const vhdTypeText = vhdType === 'Fixed' ? t('固定大小') : vhdType === 'Differencing' ? t('差异') : t('动态扩展');
        const sizeNum = Math.max(1, parseInt(String(f.sizeGb || '128'), 10) || 128);
        const capText = vhdType === 'Differencing' ? '128.0 GiB' : `${sizeNum}.0 GiB`;
        appendAttachment({
          id: `st-${Date.now()}`,
          driveType: 'HardDisk',
          diskType: 'Virtual',
          vhdType,
          vhdFormat: vhdTypeText,
          parentPath: vhdType === 'Differencing' ? String(f.parentPath || '').trim() : '',
          displayName: formatStorageFileName(savePath, 'new_disk.vhdx'),
          sizeText: vhdType === 'Fixed' ? capText : '4.0 MiB',
          capacityText: capText,
          path: savePath,
          hasIsoMedia: false,
          isPassthroughStale: false
        });
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(tf('已创建并挂载 {0}', vhdTypeText));
        return;
      }

      if (intent === 'new-iso') {
        const outPath = String(f.isoOutputPath || '').trim() || `D:\\Hyper-V\\ISO\\${f.isoVolumeLabel || 'NewISO'}.iso`;
        runProgressFlow({
          steps: [t('统计来源目录大小'), t('生成 ISO / UDF 映像'), t('挂载光驱到虚拟机')],
          progressStepIndex: 1,
          onComplete: () => {
            appendAttachment({
              id: `st-${Date.now()}`,
              driveType: 'DvdDrive',
              diskType: 'Virtual',
              displayName: formatStorageFileName(outPath, 'NewISO.iso'),
              sizeText: '760.0 MiB',
              path: outPath,
              hasIsoMedia: true,
              isPassthroughStale: false
            });
            showNotice?.(t('ISO 打包完成并已挂载'));
          }
        });
        return;
      }

      if (intent === 'physical') {
        const allocateNextSlot = (idx) => {
          if (idx === 0) return activeSlot;
          if (!f.autoLocation) {
            const sameCtrlLocs = getAvailableStorageLocations(f.controllerType, f.controllerNumber, items);
            if (sameCtrlLocs.length > 0) {
              return { controllerType: f.controllerType, controllerNumber: Number(f.controllerNumber), location: sameCtrlLocs[0] };
            }
          }
          return planBestStorageSlot(generation, running, effectiveDriveType, items);
        };

        const safeDemoOpticals = Array.isArray(HOST_OPTICAL_DRIVES) ? HOST_OPTICAL_DRIVES : [];
        const safeDemoDisks = Array.isArray(HOST_PHYSICAL_DISKS) ? HOST_PHYSICAL_DISKS : [];
        if (f.physicalKind === 'optical') {
          if (generation !== 1) return;
          const { isOpticalAttached, selectedSet } = resolvePhysicalOpticalSelection(safeDemoOpticals, items, f);
          const pickedOpticals = safeDemoOpticals.filter(
            (o) => selectedSet.has(o.id) && o.canPassthrough !== false && !isOpticalAttached(o)
          );
          if (!pickedOpticals.length) return;
          const plannedSlots = planStorageSlotBatch(pickedOpticals.length, {
            f,
            activeSlot,
            generation,
            running,
            driveType: 'DvdDrive',
            items
          });
          if (plannedSlots.length < pickedOpticals.length) {
            showNotice?.(t('可用插槽不足，请减少所选设备'), 'error');
            return;
          }
          let addedCount = 0;
          pickedOpticals.forEach((pickedOpt, idx) => {
            const nextSlot = plannedSlots[idx];
            if (!nextSlot) return;
            items.push({
              id: `st-${Date.now()}-${idx}`,
              driveType: 'DvdDrive',
              diskType: 'Physical',
              displayName: pickedOpt.model,
              pnpDeviceId: pickedOpt.pnpDeviceId,
              sizeText: '',
              path: `\\\\.\\CDROM${pickedOpt.number ?? idx}`,
              hasIsoMedia: false,
              isPassthroughStale: false,
              controllerType: nextSlot.controllerType,
              controllerNumber: nextSlot.controllerNumber,
              controllerLocation: nextSlot.location,
              expanded: false
            });
            addedCount += 1;
          });
          if (!addedCount) {
            showNotice?.(t('当前没有足够的空闲光驱插槽'));
            return;
          }
          f.selectedPhysicalOpticalIds = undefined;
          state.storageMode = 'list';
          renderDashboardSummary?.();
          rerender();
          showNotice?.(addedCount > 1 ? tf('已添加 {0} 个宿主物理光驱直通', addedCount) : t('已添加宿主物理光驱直通'));
          return;
        }

        const { attachedDiskNums, selectedSet } = resolvePhysicalSelection(safeDemoDisks, items, f);
        const pickedDisks = safeDemoDisks.filter(
          (d) => selectedSet.has(d.number) && d.canPassthrough && !attachedDiskNums.has(d.number)
        );
        if (!pickedDisks.length) return;
        const plannedSlots = planStorageSlotBatch(pickedDisks.length, {
          f,
          activeSlot,
          generation,
          running,
          driveType: 'HardDisk',
          items
        });
        if (plannedSlots.length < pickedDisks.length) {
          showNotice?.(t('可用插槽不足，请减少所选设备'), 'error');
          return;
        }
        let addedCount = 0;
        const offlinedNums = [];
        pickedDisks.forEach((pickedDisk, idx) => {
          const nextSlot = plannedSlots[idx];
          if (!nextSlot) return;
          const wasOnline = String(pickedDisk.status || '').toLowerCase() === 'online';
          if (wasOnline) {
            pickedDisk.status = 'Offline';
            offlinedNums.push(pickedDisk.number);
          }
          items.push({
            id: `st-${Date.now()}-${idx}`,
            driveType: 'HardDisk',
            diskType: 'Physical',
            displayName: pickedDisk.friendlyName,
            sizeText: pickedDisk.sizeText,
            diskNumber: pickedDisk.number,
            serialNumber: pickedDisk.serialNumber,
            path: `\\\\.\\PhysicalDrive${pickedDisk.number}`,
            hasIsoMedia: false,
            isPassthroughStale: false,
            controllerType: nextSlot.controllerType,
            controllerNumber: nextSlot.controllerNumber,
            controllerLocation: nextSlot.location,
            expanded: false
          });
          addedCount += 1;
        });
        if (!addedCount) {
          showNotice?.(t('当前没有足够的空闲磁盘插槽'));
          return;
        }
        f.selectedPhysicalDiskNumbers = undefined;
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        const noticeMsg =
          addedCount > 1
            ? offlinedNums.length > 0
              ? tf('已添加 {0} 块物理硬盘（磁盘 {1} 已自动脱机）', addedCount, offlinedNums.join(t('、')))
              : tf('已添加 {0} 块宿主物理硬盘直通', addedCount)
            : offlinedNums.length === 1
              ? tf('已将磁盘 {0} 自动脱机并添加直通', offlinedNums[0])
              : t('已添加宿主物理存储直通');
        showNotice?.(noticeMsg);
      }
    });
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 存储列表主视图（完全对齐显卡 .dev-b-card + 展开 .dt-kv-grid + .dev-add-card-row）
  // =========================================================================
  const cardsHtml =
    items.length === 0
      ? renderStorageAddRowCardHtml(true, !canWrite)
      : items
          .map((item, idx) => {
            const meta = resolveStorageTypeMeta(item, items, { isLive: Boolean(ctx.isLive) });
            const expanded = isStorageItemExpanded(expandedStorageIds, item) || item.expanded === true;
            const canEjectIsoFirst = meta.isDvd && !meta.isPhysical && item.hasIsoMedia;
            const mediaCond = canEjectIsoFirst
              ? getStorageMediaModificationCondition(item, vm)
              : getStorageRemovalCondition(item, vm);
            const mediaDisabled = !canWrite || !mediaCond.canModify;
            const ejectTitle = !mediaCond.canModify ? cleanStorageMessage(mediaCond.reason) : t('弹出 ISO');
            const removeTitle = !mediaCond.canModify ? cleanStorageMessage(mediaCond.reason) : t('移除存储设备');

            const actionsHtml = `
              <div class="dev-b-actions">
                <div class="dev-b-actions-group" style="display:inline-flex;align-items:center;gap:6px;" data-stop-prop>
                  <button class="round-icon-btn" title="${escapeDeviceHtml(t('设备设置与磁盘工具'))}" data-st-settings="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF6AA;</span></button>
                  ${canEjectIsoFirst
                      ? `<button class="round-icon-btn" title="${escapeDeviceHtml(ejectTitle)}" data-st-eject="${idx}" ${mediaDisabled ? 'disabled' : ''} type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xE0BE;</span></button>`
                      : `<button class="round-icon-btn" title="${escapeDeviceHtml(removeTitle)}" data-st-remove="${idx}" ${mediaDisabled ? 'disabled' : ''} type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span></button>`}
                </div>
                <button class="dev-b-chevron" type="button" data-st-chevron="${idx}" aria-label="${expanded ? t('折叠') : t('展开')}" aria-expanded="${expanded ? 'true' : 'false'}"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></button>
              </div>
            `;

            const detailGridHtml = expanded ? renderStorageDetailGridHtml(meta, renderTitleFirstKvItemHtml) : '';

            const staleText = cleanStorageMessage(item.passthroughStatus) || t('物理磁盘直通引用已失效，请核对当前设备后重新挂载');
            const staleBannerHtml = item.isPassthroughStale
              ? `<div style="margin-bottom:8px;">${renderStorageInlineBannerHtml({
                  severity: 'warning',
                  text: staleText,
                  actionHtml: `<button class="winui-btn st-pinspect-fix-btn" data-st-rescan-stale="${idx}" type="button">${t('重新检测')}</button>`
                })}</div>`
              : '';

            const displayTitle = t(item.displayName);
            const sizeSubPart = meta.isEmptyOptical ? t('未挂载') : meta.sizeDisplay;
            const subHtmlParts = [];
            if (sizeSubPart) {
              subHtmlParts.push(`<span class="dev-b-sub-part">${escapeDeviceHtml(sizeSubPart)}</span>`);
            }
            if (meta.statusText) {
              subHtmlParts.push(`<span class="dev-b-sub-part dev-b-sub-status is-caution">${escapeDeviceHtml(meta.statusText)}</span>`);
            }

            return `
              <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
                <div class="dev-b-head" data-st-toggle="${idx}">
                  ${renderStorageIconBadgeHtml(meta, 38)}
                  <div class="dev-b-identity">
                    <div class="dev-b-title" title="${escapeDeviceHtml(displayTitle)}">${escapeDeviceHtml(displayTitle)}</div>
                    <div class="dev-b-sub">${subHtmlParts.join('')}</div>
                  </div>
                  ${actionsHtml}
                </div>
                ${
                  expanded
                    ? `<div class="dev-b-body">${staleBannerHtml}${detailGridHtml}</div>`
                    : ''
                }
              </div>
            `;
          })
          .join('');

  host.innerHTML = `
    <div class="dev-stack">
      ${unresolvedBannerHtml}
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${items.length > 0 ? renderStorageAddRowCardHtml(false, !canWrite) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });
  const toggleStorageCard = (idx) => {
    const target = items[idx];
    if (!target) return;
    const nextExpanded = !(isStorageItemExpanded(expandedStorageIds, target) || target.expanded === true);
    setStorageItemExpanded(expandedStorageIds, target, nextExpanded);
    target.expanded = nextExpanded;
    rerender();
  };
  host.querySelectorAll('[data-st-chevron]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      toggleStorageCard(Number(btn.getAttribute('data-st-chevron')));
    });
  });
  host.querySelectorAll('[data-st-toggle]').forEach((hdr) => {
    hdr.addEventListener('click', (e) => {
      if (e.target?.closest?.('[data-stop-prop], [data-st-chevron]')) return;
      toggleStorageCard(Number(hdr.getAttribute('data-st-toggle')));
    });
  });
  host.querySelectorAll('[data-st-rescan-stale]').forEach((btn) => {
    btn.addEventListener('click', async (e) => {
      e.stopPropagation();
      const idx = Number(btn.getAttribute('data-st-rescan-stale'));
      const target = items[idx];
      if (!target) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          await ctx.serverAdapter.findStalePassthroughDisks?.(vm.id).catch(() => {});
          await ctx.refreshVm?.(vm.id);
          rerender();
        } catch (err) {
          btn.disabled = false;
          showNotice?.(err?.message || t('读取存储设备失败'), 'error');
        }
        return;
      }
      const diskNum = Number(target.diskNumber);
      const matched = HOST_PHYSICAL_DISKS.find((d) => Number(d.number) === diskNum);
      if (matched && String(matched.status || '').toLowerCase() === 'online') {
        matched.status = 'Offline';
      }
      target.isPassthroughStale = false;
      syncVmDisksFromStorageState(state, vm);
      renderDashboardSummary?.();
      rerender();
      showNotice?.(t('已重新校验物理直通状态'));
    });
  });
  host.querySelectorAll('[data-st-settings]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-st-settings'));
      const target = items[idx];
      if (!target) return;
      state.storageSettingsTargetId = target.id;
      state.storageSettingsTargetKey = getStorageItemStableKey(target);
      state.storageSettingsDraft = null;
      ensureStorageSettingsDraft(state, vm, target);
      state.storageMode = 'settings';
      rerender();
    });
  });
  host.querySelectorAll('[data-st-eject]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled || !canWrite) return;
      const idx = Number(btn.getAttribute('data-st-eject'));
      const target = items[idx];
      if (!target || !getStorageMediaModificationCondition(target, vm).canModify) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.modifyDvdMedia(vm.id, target, '');
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(t('已弹出介质，光驱保留'));
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice(unresolvedMsg, 'error');
          } else {
            btn.disabled = false;
            showNotice(err?.message || t('弹出介质失败'), 'error');
          }
        }
        return;
      }
      target.path = '';
      target.diskType = 'Empty';
      target.hasIsoMedia = false;
      target.displayName = t('光驱');
      target.sizeText = '';
      target.sizeTextBinary = '';
      target.fileSizeBytes = null;
      renderDashboardSummary?.();
      rerender();
      showNotice(t('已弹出介质，光驱保留'));
    });
  });
  host.querySelectorAll('[data-st-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled || !canWrite) return;
      const idx = Number(btn.getAttribute('data-st-remove'));
      const target = items[idx];
      if (!target || !getStorageRemovalCondition(target, vm).canModify) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.removeStorageDrive(vm.id, target);
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(t('已移除磁盘（文件已保留）'));
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice(unresolvedMsg, 'error');
          } else {
            btn.disabled = false;
            showNotice(err?.message || t('移除存储设备失败'), 'error');
          }
        }
        return;
      }
      items.splice(idx, 1);
      renderDashboardSummary?.();
      rerender();
      showNotice(t('已移除磁盘（文件已保留）'));
    });
  });
  host.querySelector('#stOpenAddBtn')?.addEventListener('click', () => {
    if (!canWrite) return;
    state.storageMode = 'add';
    rerender();
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
