import { formatStorageFileName, escapeDeviceHtml, renderDeviceStepIconHtml, renderStorageInlineBannerHtml, withFreshVmContext } from './shared.js';
import { renderStorageAddWorkbench } from './storage-add-workbench.js';
import {
  cleanStorageMessage,
  ensureStorageSettingsDraft,
  ensureStorageState,
  getExpandedStorageIdSet,
  getStorageItemStableKey,
  getStorageMediaModificationCondition,
  getStorageRemovalCondition,
  hasVmUnresolvedStorageChange,
  isStorageItemExpanded,
  normalizeVirtualDiskType,
  recordVmUnresolvedStorageChangeIfNeeded,
  renderStorageAddRowCardHtml,
  renderStorageDetailGridHtml,
  renderStorageIconBadgeHtml,
  renderUnresolvedStorageBannerHtml,
  resolveStorageTypeMeta,
  setStorageItemExpanded,
  syncIsoOutputFromVolume,
  syncVmDisksFromStorageState
} from './storage-helpers.js';
import { bindStorageSettingsEvents, makeEditChainCacheKey, renderStorageSettingsSubpageHtml } from './storage-settings.js';
import { t, tf } from '../i18n.js';
import { isVmRunningState } from '../vm-state.js';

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
    return renderStorageAddWorkbench({
      state,
      generation,
      running,
      items,
      ctx,
      rerender,
      vm,
      canWrite,
      host,
      HOST_PHYSICAL_DISKS,
      HOST_OPTICAL_DRIVES,
      renderSettingLabelHtml,
      unresolvedBannerHtml,
      showNotice,
      renderDashboardSummary,
      runProgressFlow,
      bindHostControls,
      onLayoutNeeded
    });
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
      showNotice?.(t('已重新检查物理设备直通状态'));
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
      const mediaName = formatStorageFileName(target.path, target.displayName);
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.modifyDvdMedia(vm.id, target, '');
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(tf('已弹出“{0}”，光驱已保留', mediaName));
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice(unresolvedMsg, 'warning');
          } else {
            btn.disabled = false;
            showNotice({ summary: tf('无法弹出“{0}”', mediaName), detail: err?.message }, 'error');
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
      showNotice(tf('已弹出“{0}”，光驱已保留', mediaName));
    });
  });
  host.querySelectorAll('[data-st-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled || !canWrite) return;
      const idx = Number(btn.getAttribute('data-st-remove'));
      const target = items[idx];
      if (!target || !getStorageRemovalCondition(target, vm).canModify) return;
      const deviceName = formatStorageFileName(target.path, target.displayName);
      const removed = target.driveType !== 'DvdDrive' && target.path
        ? tf('已从“{0}”移除“{1}”，磁盘文件已保留', vm.name, deviceName)
        : tf('已从“{0}”移除“{1}”', vm.name, deviceName);
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.removeStorageDrive(vm.id, target);
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(removed);
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice(unresolvedMsg, 'warning');
          } else {
            btn.disabled = false;
            showNotice({ summary: tf('无法移除存储设备“{0}”', deviceName), detail: err?.message }, 'error');
          }
        }
        return;
      }
      items.splice(idx, 1);
      renderDashboardSummary?.();
      rerender();
      showNotice(removed);
    });
  });
  host.querySelector('#stOpenAddBtn')?.addEventListener('click', () => {
    if (!canWrite) return;
    state.storageMode = 'add';
    rerender();
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
