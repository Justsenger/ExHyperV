import { bindSteppedEnergySlider, formatStorageFileName, renderStorageInlineBannerHtml } from './shared.js';
import {
  ST_CAPACITY_STOPS,
  ST_PARENT_DISK_SCENARIOS,
  ensureStorageSettingsDraft,
  ensureStorageState,
  formatCapacityEquiv,
  getCapacityStopPos,
  getStorageItemStableKey,
  inspectCreateDiskPathState,
  normalizeVirtualDiskType,
  parseStorageSizeGiB,
  recordVmUnresolvedStorageChangeIfNeeded,
  renderParentInspectHtml,
  syncVmDisksFromStorageState
} from './storage-helpers.js';
import {
  computeStorageSettingsApplyState,
  getLiveStorageChainEntry,
  getLiveStorageInspectCache,
  inspectSettingsMediaPathState,
  inspectStorageResizeState,
  makeEditChainCacheKey
} from './storage-settings-inspection.js';
import { t, tf, tk } from '../i18n.js';

export function bindStorageSettingsEvents({
  host,
  state,
  vm,
  item,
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
}) {
  const isLive = Boolean(ctx?.isLive && ctx?.serverAdapter);
  const draft = ensureStorageSettingsDraft(state, vm, item);
  const initSt = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running, isLive, state });
  const initAccess = initSt.access;
  const canWrite = initSt.canWrite !== false;
  const parentChainBroken = initSt.savedParentInsp?.severity === 'error';
  const savedParentLocked =
    Boolean(initSt.savedParentInsp?.locked) ||
    (initSt.savedParentInsp?.severity === 'warning' && (initSt.savedParentInsp?.title === '父盘文件正被占用' || initSt.savedParentInsp?.title === t('父盘文件正被占用')));
  const hasSavedParent = Boolean(String(item.parentPath || '').trim());
  const chainComplete = hasSavedParent && !parentChainBroken && !savedParentLocked && (!isLive || initSt.savedParentInsp?.severity === 'success');
  const exportDisabled = !canWrite || !initSt.isDifferencing || !initAccess.canExport || !chainComplete;
  const mergeDisabled = !canWrite || !initSt.isDifferencing || !initAccess.canMerge || !chainComplete;
  const activeChainNodes =
    initSt.isDifferencing && !initSt.parentError && Array.isArray(initSt.parentInsp?.chain) && initSt.parentInsp.chain.length >= 2
      ? initSt.parentInsp.chain
      : initSt.isDifferencing && Array.isArray(initSt.savedParentInsp?.chain) && initSt.savedParentInsp.chain.length >= 2
        ? initSt.savedParentInsp.chain
        : [];
  const mergeAncestors = activeChainNodes.slice(1).map((node, idx) => ({
    depth: idx + 1,
    name: node.name || tf('父盘 {0}', idx + 1),
    path: node.path || node.name || ''
  }));
  if (initSt.isDifferencing && mergeAncestors.length === 0) {
    const fallbackParent = String(draft.parentPath || item.parentPath || '').trim();
    mergeAncestors.push({
      depth: 1,
      name: formatStorageFileName(fallbackParent, 'parent.vhdx'),
      path: fallbackParent
    });
  }
  const selectedMergeDepth = Math.min(
    Math.max(1, Number(draft.mergeDepth) || 1),
    Math.max(1, mergeAncestors.length)
  );
  const selectedMergeAncestor = mergeAncestors[selectedMergeDepth - 1] || mergeAncestors[0];

  const goBackToList = () => {
    state.storageMode = 'list';
    state.storageSettingsTargetId = null;
    state.storageSettingsTargetKey = null;
    state.storageSettingsDraft = null;
    rerender();
  };

  const syncApplyButtonState = () => {
    const applyBtn = document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn');
    if (!applyBtn) return;
    const nextSt = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running, isLive, state });
    applyBtn.disabled = !nextSt.canApply;
    const compact = host.querySelector('#stSetCompactBtn');
    if (compact) {
      compact.disabled = !canWrite || !initAccess.canCompact || normalizeVirtualDiskType(item).vhdType === 'Fixed' || nextSt.hasDirty;
      compact.closest('.winui-card-row')?.classList.toggle('is-row-disabled', compact.disabled);
    }
  };

  host.querySelectorAll('[data-st-settings-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextTab = btn.getAttribute('data-st-settings-tab');
      if (!nextTab || nextTab === draft.activeTab) return;
      draft.activeTab = nextTab === 'mount' ? 'mount' : 'disk';
      rerender();
    });
  });

  (document.getElementById('stSettingsBackBtn') || host.querySelector('#stSettingsBackBtn'))?.addEventListener('click', goBackToList);

  (document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn'))?.addEventListener('click', async () => {
    const st = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running, isLive, state });
    if (!st.canApply) return;

    const doResize = Boolean(st.resizeDirty && st.resizeInsp?.canApply);
    const nextGb = st.resizeInsp?.parsed;
    const prevCapGb = st.resizeInsp?.curGb;
    const doConvert = Boolean(st.typeDirty);
    const toFixed = draft.targetVhdType === 'Fixed';
    const doParent = Boolean(st.parentDirty);
    const nextParent = String(draft.parentPath || '').trim();
    const doMedia = Boolean(st.mediaDirty);
    const nextMedia = String(draft.mediaPath || '').trim();
    const doSlot = Boolean(st.slotDirty);

    if (ctx.isLive && ctx.serverAdapter) {
      const btn = document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn');
      if (btn) btn.disabled = true;
      try {
        let currentItem = item;
        const resolveLatestItem = () => {
          const refreshed = ensureStorageState(state, vm, []);
          const found = refreshed.find((x) =>
            (currentItem.id && x.id === currentItem.id) ||
            (currentItem.controllerType === x.controllerType &&
              Number(currentItem.controllerNumber) === Number(x.controllerNumber) &&
              Number(currentItem.controllerLocation) === Number(x.controllerLocation))
          );
          if (found) currentItem = found;
        };
        resolveLatestItem();
        const runWithStorageSync = async (fn) => {
          const prevRef = vm.storageItems;
          await fn();
          if (vm.storageItems === prevRef) {
            await ctx.refreshVm?.(vm.id);
          }
          resolveLatestItem();
        };
        if (doResize) {
          await runWithStorageSync(() => ctx.serverAdapter.resizeVirtualDisk(vm.id, currentItem, nextGb));
        }
        if (doConvert) {
          await runWithStorageSync(() => ctx.serverAdapter.convertVirtualDiskType(vm.id, currentItem, draft.targetVhdType));
        }
        if (doParent) {
          await runWithStorageSync(() => ctx.serverAdapter.reconnectParentDisk(vm.id, currentItem, nextParent, Boolean(draft.ignoreParentId)));
        }
        if (doMedia) {
          await runWithStorageSync(() => (
            currentItem.driveType === 'DvdDrive'
              ? ctx.serverAdapter.modifyDvdMedia(vm.id, currentItem, nextMedia)
              : ctx.serverAdapter.modifyHardDrivePath(vm.id, currentItem, nextMedia)
          ));
        }
        if (doSlot) {
          await runWithStorageSync(() => ctx.serverAdapter.modifyDriveSlot(
            vm.id,
            currentItem,
            draft.controllerType,
            draft.controllerNumber,
            draft.controllerLocation
          ));
        }
        state.storageSettingsDraft = null;
        rerender();
        showNotice?.(tf('已应用“{0}”的设置', currentItem.displayName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        if (unresolvedMsg) {
          rerender();
          showNotice?.(unresolvedMsg, 'warning');
        } else {
          if (btn) btn.disabled = false;
          showNotice?.(err?.message || tf('应用“{0}”的设置失败', item.displayName), 'error');
        }
      }
      return;
    }

    const commitLightweight = () => {
      if (doMedia) {
        item.path = nextMedia;
        item.lockState = undefined;
        item.lockDetail = undefined;
        item.partitionMode = undefined;
        item.shrinkFloorGb = undefined;
        if (item.driveType === 'DvdDrive') {
          item.diskType = nextMedia ? 'Virtual' : 'Empty';
          item.hasIsoMedia = Boolean(nextMedia);
          item.displayName = nextMedia ? formatStorageFileName(nextMedia, t('光驱')) : t('光驱');
          item.sizeText = nextMedia ? item.sizeText || '4.7 GiB' : '';
        } else {
          item.displayName = formatStorageFileName(nextMedia, item.displayName);
          if (!doConvert && !doParent) {
            item.vhdType = 'Dynamic';
            item.vhdFormat = tk('动态扩展');
            item.parentPath = '';
          }
        }
      }
      if (doParent) {
        item.parentPath = nextParent;
        item.linkedParentPath = nextParent;
        item.vhdType = 'Differencing';
        item.vhdFormat = tk('差异');
      }
      if (doSlot) {
        item.controllerType = draft.controllerType;
        item.controllerNumber = Number(draft.controllerNumber);
        item.controllerLocation = Number(draft.controllerLocation);
      }
    };

    const usedForceParent = Boolean(doParent && draft.ignoreParentId);

    if (doResize || doConvert) {
      const steps = [];
      if (doResize) {
        steps.push(tf('调整容量至 {0} GiB', nextGb));
      }
      if (doConvert) {
        steps.push(toFixed ? t('转换为固定磁盘') : t('转换为动态磁盘'));
      }
      if (doMedia) {
        steps.push(t('更新文件路径'));
      }
      if (doSlot) {
        steps.push(t('调整挂载插槽'));
      }
      runProgressFlow({
        steps,
        progressStepIndex: doConvert ? steps.indexOf(toFixed ? t('转换为固定磁盘') : t('转换为动态磁盘')) : 0,
        returnMode: 'settings',
        onComplete: () => {
          commitLightweight();
          if (doResize) {
            item.capacityText = `${nextGb}.0 GiB`;
            if (nextGb < prevCapGb && Number.isFinite(Number(item.shrinkFloorGb))) {
              item.shrinkFloorGb = Math.min(Number(item.shrinkFloorGb), nextGb);
            }
            if (normalizeVirtualDiskType(item).vhdType === 'Fixed') {
              item.sizeText = `${nextGb}.0 GiB`;
            }
          }
          if (doConvert) {
            item.vhdType = toFixed ? 'Fixed' : 'Dynamic';
            item.vhdFormat = toFixed ? tk('固定大小') : tk('动态扩展');
            if (toFixed) {
              item.sizeText = item.capacityText || item.sizeText || '128.0 GiB';
            } else {
              const capGb = Math.max(8, Math.round((parseStorageSizeGiB(item.capacityText) || 128) * 0.3));
              item.sizeText = `${capGb}.0 GiB`;
            }
          }
          state.storageSettingsDraft = null;
          ensureStorageSettingsDraft(state, vm, item);
          syncVmDisksFromStorageState(state, vm);
          renderDashboardSummary?.();
          showNotice?.(tf('已应用“{0}”的设置', item.displayName));
        }
      });
      return;
    }

    commitLightweight();
    state.storageSettingsDraft = null;
    ensureStorageSettingsDraft(state, vm, item);
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.(usedForceParent ? tf('已忽略父盘 ID，强制连接到“{0}”', formatStorageFileName(nextParent)) : tf('已应用“{0}”的设置', item.displayName), usedForceParent ? 'warning' : 'success');
  });

  host.querySelector('#stSetRecheckPhysBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && ctx.serverAdapter) {
      try {
        await ctx.serverAdapter.findStalePassthroughDisks(vm.id);
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.(t('已重新检查物理设备直通状态'));
      } catch (err) {
        showNotice?.(err?.message || t('检查物理设备直通状态失败'), 'error');
      }
      return;
    }
    const diskNum = Number(item.diskNumber);
    const matched = HOST_PHYSICAL_DISKS.find((d) => Number(d.number) === diskNum);
    if (matched && String(matched.status || '').toLowerCase() === 'online') {
      matched.status = 'Offline';
    }
    item.isPassthroughStale = false;
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.(t('已重新检查物理设备直通状态'));
  });

  host.querySelector('#stSetLocateMediaBtn')?.addEventListener('click', () => {
    if (item.driveType === 'DvdDrive' || draft.activeTab === 'mount') {
      requestAnimationFrame(() => host.querySelector('#stSetMediaInput')?.focus?.());
      return;
    }
    draft.activeTab = 'mount';
    rerender();
    requestAnimationFrame(() => host.querySelector('#stSetMediaInput')?.focus?.());
  });

  host.querySelector('#stSetDismountHostBtn')?.addEventListener('click', async () => {
    if (!canWrite) return;
    if (ctx.isLive && ctx.serverAdapter && item.path) {
      try {
        await ctx.serverAdapter.dismountVhdx(item.path);
        await ctx.refreshVm?.(vm.id);
        const cacheKey = `${vm.id}::${getStorageItemStableKey(item)}`;
        if (state.storageLiveInspectByKey) delete state.storageLiveInspectByKey[cacheKey];
        rerender();
        showNotice?.(tf('已从宿主机卸载“{0}”', item.displayName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        if (unresolvedMsg) {
          rerender();
          showNotice?.(unresolvedMsg, 'warning');
        } else {
          showNotice?.({ summary: tf('无法从宿主机卸载“{0}”', item.displayName), detail: err?.message }, 'error');
        }
      }
      return;
    }
    item.lockState = 'none';
    item.lockDetail = '';
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.(t('已卸载宿主机挂载，已完成分区边界检测'));
  });

  host.querySelector('#stSetRecheckDiskAccessBtn')?.addEventListener('click', () => {
    if (isLive) {
      const cacheKey = `${vm.id}::${getStorageItemStableKey(item)}`;
      if (state.storageLiveInspectByKey) delete state.storageLiveInspectByKey[cacheKey];
      if (item.path && state.storageLiveChainByKey) {
        const prefix = `edit::${String(item.path).trim().toLowerCase()}::`;
        Object.keys(state.storageLiveChainByKey).forEach((k) => {
          if (k.startsWith(prefix)) delete state.storageLiveChainByKey[k];
        });
      }
      rerender();
      return;
    }
    item.lockState = 'none';
    item.lockDetail = '';
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.(t('磁盘占用已解除，已完成分区边界检测'));
  });

  const triggerEditParentChainInspect = (immediate = false) => {
    if (!isLive || typeof ctx.serverAdapter?.inspectDifferencingChain !== 'function') return;
    const rawParent = String(draft.parentPath || '').trim();
    const diskPath = String(item.path || '').trim();
    if (!diskPath || !/\.(?:a?vhdx?)$/i.test(rawParent)) return;
    const savedParent = String(item.parentPath || '').trim();
    const overrideParent = rawParent.toLowerCase() === savedParent.toLowerCase() ? null : rawParent;
    const ignoreMismatch = Boolean(draft.ignoreParentId);
    const cacheKey = makeEditChainCacheKey(diskPath, rawParent, ignoreMismatch);
    const run = async () => {
      const store = (state.storageLiveChainByKey ||= {});
      const seq = (state.storageChainSeq || 0) + 1;
      state.storageChainSeq = seq;
      store[cacheKey] = { status: 'loading', seq };
      syncParentSection();
      try {
        const data = await ctx.serverAdapter.inspectDifferencingChain(diskPath, overrideParent, ignoreMismatch);
        if (store[cacheKey]?.seq !== seq) return;
        store[cacheKey] = { status: 'ready', data, seq };
        if (state.storageMode === 'settings' && state.storageSettingsTargetId === item.id) {
          syncParentSection();
        }
      } catch (err) {
        if (store[cacheKey]?.seq !== seq) return;
        store[cacheKey] = { status: 'error', error: err?.message || t('无法检查父盘链状态'), seq };
        if (state.storageMode === 'settings' && state.storageSettingsTargetId === item.id) {
          syncParentSection();
        }
      }
    };
    if (state.storageEditChainTimer) {
      clearTimeout(state.storageEditChainTimer);
      state.storageEditChainTimer = null;
    }
    if (immediate) void run();
    else {
      state.storageEditChainTimer = setTimeout(() => {
        state.storageEditChainTimer = null;
        void run();
      }, 350);
    }
  };

  const bindEditParentInspectControls = () => {
    const inspectEl = host.querySelector('#stSetParentInspectHost');
    inspectEl?.querySelector('[data-st-parent-force-connect]')?.addEventListener('click', (e) => {
      if (!canWrite || !initAccess.canEditParentPath) return;
      draft.ignoreParentId = e.currentTarget.getAttribute('data-st-parent-force-connect') === 'true';
      syncParentSection();
      if (isLive) triggerEditParentChainInspect(true);
    });
  };

  const syncParentSection = () => {
    const inspectEl = host.querySelector('#stSetParentInspectHost');
    if (inspectEl) {
      const liveChain = isLive
        ? getLiveStorageChainEntry(state, makeEditChainCacheKey(item.path, draft.parentPath, draft.ignoreParentId))
        : null;
      inspectEl.innerHTML = renderParentInspectHtml(
        { parentPath: draft.parentPath, newDiskPath: item.path, ignoreParentId: draft.ignoreParentId },
        { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath, isLive, liveChain, forceDisabled: !canWrite || !initAccess.canEditParentPath }
      );
    }
    bindEditParentInspectControls();
    syncApplyButtonState();
  };

  bindEditParentInspectControls();

  host.querySelector('#stSetParentInput')?.addEventListener('input', (e) => {
    if (!canWrite || !initAccess.canEditParentPath) return;
    draft.parentPath = e.target.value;
    draft.ignoreParentId = false;
    syncParentSection();
    if (isLive) triggerEditParentChainInspect(false);
  });

  host.querySelector('#stSetParentBrowseBtn')?.addEventListener('click', async () => {
    if (!canWrite || !initAccess.canEditParentPath) return;
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: t('选择父级虚拟磁盘文件'),
        mode: 'file',
        ext: '.vhdx,.vhd,.avhdx,.avhd',
        initialPath: draft.parentPath || item.path || ''
      });
      if (picked) {
        draft.parentPath = picked;
        draft.ignoreParentId = false;
        rerender();
      }
      return;
    }
    const candidates = [
      'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
      ...ST_PARENT_DISK_SCENARIOS.map((s) => s.path)
    ];
    const curIdx = candidates.findIndex((p) => p.toLowerCase() === String(draft.parentPath || '').trim().toLowerCase());
    draft.parentPath = candidates[(curIdx + 1) % candidates.length];
    draft.ignoreParentId = false;
    rerender();
  });

  host.querySelector('#stSetExportToggleBtn')?.addEventListener('click', () => {
    if (exportDisabled) return;
    draft.exportOpen = !draft.exportOpen;
    if (draft.exportOpen) {
      draft.mergeConfirm = false;
    }
    rerender();
  });

  host.querySelector('#stSetExportPathInput')?.addEventListener('input', (e) => {
    draft.exportPath = e.target.value;
    const trimmed = String(draft.exportPath || '').trim();
    const expState = trimmed ? inspectCreateDiskPathState(trimmed, { items, isLive }) : null;
    const expHost = host.querySelector('#stSetExportInspectHost');
    if (expHost) {
      expHost.innerHTML = expState ? renderStorageInlineBannerHtml(expState) : '';
    }
    const confirmBtn = host.querySelector('#stSetExportConfirmBtn');
    if (confirmBtn) {
      confirmBtn.disabled = !canWrite || !trimmed || Boolean(expState);
    }
  });

  host.querySelector('#stSetExportBrowseBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: t('选择导出目标虚拟磁盘路径'),
        mode: 'saveFile',
        ext: '.vhdx,.vhd',
        initialPath: draft.exportPath || item.path || '',
        defaultFileName: formatStorageFileName(item.path, 'exported_full.vhdx')
      });
      if (picked) {
        draft.exportPath = picked;
        rerender();
      }
      return;
    }
    const candidates = [
      'D:\\Hyper-V\\Virtual Hard Disks\\win11_dev_full.vhdx',
      'D:\\Hyper-V\\Exports\\Win11_24H2_Standalone.vhdx',
      'E:\\Archive\\win11_exported.vhdx'
    ];
    const curIdx = candidates.findIndex((p) => p.toLowerCase() === String(draft.exportPath || '').trim().toLowerCase());
    draft.exportPath = candidates[(curIdx + 1) % candidates.length];
    rerender();
  });

  host.querySelector('#stSetExportCancelBtn')?.addEventListener('click', () => {
    draft.exportOpen = false;
    rerender();
  });

  host.querySelector('#stSetExportConfirmBtn')?.addEventListener('click', async () => {
    if (!canWrite || exportDisabled) return;
    const outPath = String(draft.exportPath || '').trim();
    if (!outPath || inspectCreateDiskPathState(outPath, { items, isLive })) return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: [t('导出差异磁盘为独立虚拟磁盘')], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.exportDifferencingDisk(vm.id, item, outPath, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          const pctVal = Number(last?.Item2 ?? last?.item2 ?? last?.Percent);
          if (Number.isFinite(pctVal)) {
            state.storageProgress.pct = pctVal;
            rerender();
          }
        });
        draft.exportOpen = false;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(tf('已导出虚拟磁盘“{0}”', formatStorageFileName(outPath)));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        const msg = unresolvedMsg || err?.message || t('导出差异磁盘失败');
        if (state.storageProgress) {
          state.storageProgress.done = true;
          state.storageProgress.failed = true;
          state.storageProgress.error = unresolvedMsg ? '' : msg;
        }
        rerender();
        showNotice?.(msg, 'error');
      }
      return;
    }
    const outName = formatStorageFileName(outPath, 'exported_full.vhdx');
    runProgressFlow({
      steps: [
        t('检查差异磁盘链'),
        t('导出虚拟磁盘'),
        t('校验导出文件')
      ],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        draft.exportOpen = false;
        showNotice?.(tf('已导出虚拟磁盘“{0}”', formatStorageFileName(outPath)));
      }
    });
  });

  host.querySelectorAll('[data-st-merge-depth]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (mergeDisabled) return;
      draft.mergeDepth = Math.max(1, Number(btn.getAttribute('data-st-merge-depth')) || 1);
      rerender();
    });
  });

  host.querySelector('#stSetMergeBtn')?.addEventListener('click', () => {
    if (mergeDisabled) return;
    draft.mergeConfirm = !draft.mergeConfirm;
    if (draft.mergeConfirm) {
      draft.exportOpen = false;
    }
    rerender();
  });

  host.querySelector('#stSetMergeCancelBtn')?.addEventListener('click', () => {
    draft.mergeConfirm = false;
    rerender();
  });

  host.querySelector('#stSetMergeConfirmBtn')?.addEventListener('click', async () => {
    if (mergeDisabled) return;
    const targetAnc = selectedMergeAncestor;
    const targetName = targetAnc?.name || 'parent.vhdx';
    const targetPath = targetAnc?.path || item.parentPath || '';
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: [t('合并差异磁盘并更新挂载')], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.mergeDifferencingDisk(vm.id, item, targetPath, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          const pctVal = Number(last?.Item2 ?? last?.item2 ?? last?.Percent);
          if (Number.isFinite(pctVal)) {
            state.storageProgress.pct = pctVal;
            rerender();
          }
        });
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(tf('已合并至“{0}”', targetName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        const msg = unresolvedMsg || err?.message || t('合并差异磁盘失败');
        if (state.storageProgress) {
          state.storageProgress.done = true;
          state.storageProgress.failed = true;
          state.storageProgress.error = unresolvedMsg ? '' : msg;
        }
        rerender();
        showNotice?.(msg, 'error');
      }
      return;
    }
    const mergedToRoot = selectedMergeDepth >= mergeAncestors.length;
    const nextParentAnc = !mergedToRoot ? mergeAncestors[selectedMergeDepth] : null;
    runProgressFlow({
      steps: [
        t('检查差异磁盘链'),
        t('合并差异磁盘'),
        t('切换磁盘挂载路径'),
        t('清理已合并的差异磁盘')
      ],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        const diffGb = parseStorageSizeGiB(item.sizeText) || 4;
        const mergedGb = Math.min(parseStorageSizeGiB(item.capacityText) || 128, Math.max(24, Math.round((diffGb + 22.4) * 10) / 10));
        if (targetPath) {
          item.path = targetPath;
          item.displayName = formatStorageFileName(targetPath, targetName);
        }
        item.lockState = undefined;
        item.lockDetail = undefined;
        if (mergedToRoot || !nextParentAnc?.path) {
          item.vhdType = 'Dynamic';
          item.vhdFormat = tk('动态扩展');
          item.parentPath = '';
          item.linkedParentPath = '';
        } else {
          item.vhdType = 'Differencing';
          item.vhdFormat = tk('差异');
          item.parentPath = nextParentAnc.path;
          item.linkedParentPath = nextParentAnc.path;
        }
        item.sizeText = `${mergedGb} GiB`;
        state.storageSettingsDraft = null;
        ensureStorageSettingsDraft(state, vm, item);
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(tf('已切换到合并后的“{0}”，原差异盘已删除', targetName));
      }
    });
  });

  const resizeInput = host.querySelector('#stSetResizeInput');
  const resizeSlider = host.querySelector('#stSetResizeSlider');
  const resizeTip = host.querySelector('#stSetResizeTooltip');
  const resizeInspectEl = host.querySelector('#stSetResizeInspectHost');

  const syncResizeReadout = (gbVal, syncInputText = true) => {
    const validNum = Number.isFinite(gbVal) && gbVal >= 1;
    if (syncInputText && resizeInput && validNum) {
      const text = String(gbVal);
      resizeInput.value = text;
      resizeInput.style.width = `${Math.max(2, text.length + 0.5)}ch`;
    }
    const liveResizeSafety = isLive ? getLiveStorageInspectCache(state, vm?.id, item)?.resize || null : null;
    const insp = inspectStorageResizeState({ item, targetGbText: draft.resizeGb, running, vm, items, access: initAccess, isLive, liveResizeSafety });
    const safeNum = validNum ? gbVal : insp.curGb;
    const equiv = validNum ? formatCapacityEquiv() : '';
    if (resizeTip) resizeTip.textContent = validNum ? `${safeNum} GiB${equiv}` : t('请输入有效容量');
    if (resizeSlider && validNum) {
      const pos = getCapacityStopPos(safeNum);
      resizeSlider.style.setProperty('--energy-ratio', (pos / Math.max(1, ST_CAPACITY_STOPS.length - 1)).toFixed(4));
      resizeSlider.setAttribute('aria-valuenow', String(Math.round(pos)));
    }
    if (resizeInspectEl) {
      resizeInspectEl.innerHTML = insp.text
        ? renderStorageInlineBannerHtml({ severity: insp.severity || 'info', text: insp.text })
        : '';
    }
    syncApplyButtonState();
  };

  bindSteppedEnergySlider(resizeSlider, {
    count: ST_CAPACITY_STOPS.length,
    onStep: (idx) => {
      if (!canWrite || initSt.resizeInsp?.sliderDisabled) return;
      const nextGb = ST_CAPACITY_STOPS[idx];
      draft.resizeGb = String(nextGb);
      syncResizeReadout(nextGb, true);
    }
  });

  resizeInput?.addEventListener('input', (e) => {
    if (!canWrite || initSt.resizeInsp?.sliderDisabled) return;
    draft.resizeGb = e.target.value;
    resizeInput.style.width = `${Math.max(2, String(e.target.value || '0').length + 0.5)}ch`;
    const parsed = /^\d+$/.test(String(e.target.value || '').trim()) ? Number.parseInt(String(e.target.value || '').trim(), 10) : NaN;
    syncResizeReadout(parsed, false);
  });

  host.querySelector('#stSetCompactBtn')?.addEventListener('click', async () => {
    if (!canWrite || !initAccess.canCompact || normalizeVirtualDiskType(item).vhdType === 'Fixed') return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: [t('压缩虚拟磁盘以回收空间')], activeIdx: 0, pct: null, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.compactDisk(vm.id, item);
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(tf('已压缩“{0}”', item.displayName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        const msg = unresolvedMsg || err?.message || t('压缩虚拟磁盘失败');
        if (state.storageProgress) {
          state.storageProgress.done = true;
          state.storageProgress.failed = true;
          state.storageProgress.error = unresolvedMsg ? '' : msg;
        }
        rerender();
        showNotice?.(msg, 'error');
      }
      return;
    }
    const isAlreadyAttached = initAccess.kind === 'host-mounted';
    runProgressFlow({
      steps: isAlreadyAttached
        ? [t('检测宿主机已挂载卷'), t('原地执行文件系统感知压缩')]
        : [t('检查磁盘'), t('回收容量')],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        const curFileGb = parseStorageSizeGiB(item.sizeText);
        if (curFileGb && curFileGb >= 2) {
          const nextFileGb = Math.max(1, Math.round(curFileGb * 0.86 * 10) / 10);
          item.sizeText = `${nextFileGb} GiB`;
        }
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(isAlreadyAttached ? tf('已原地压缩“{0}”，磁盘仍挂载在宿主机上', item.displayName) : tf('已压缩“{0}”', item.displayName));
      }
    });
  });

  host.querySelectorAll('[data-st-set-vhdtype]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (!canWrite || btn.disabled || !initAccess.canChangeType) return;
      draft.targetVhdType = btn.getAttribute('data-st-set-vhdtype') || 'Dynamic';
      rerender();
    });
  });

  host.querySelector('#stSetUpgradeVhdxBtn')?.addEventListener('click', async () => {
    if (!canWrite || !initAccess.canUpgradeVhdx || !/\.vhd$/i.test(item.path || '') || normalizeVirtualDiskType(item).vhdType === 'Differencing') return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: [t('升级 VHD 容器至 VHDX')], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.upgradeVhdToVhdx(vm.id, item, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          if (Number.isFinite(Number(last))) {
            state.storageProgress.pct = Number(last);
            rerender();
          }
        });
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(tf('已将“{0}”转换为 VHDX', item.displayName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        const msg = unresolvedMsg || err?.message || t('升级 VHDX 失败');
        if (state.storageProgress) {
          state.storageProgress.done = true;
          state.storageProgress.failed = true;
          state.storageProgress.error = unresolvedMsg ? '' : msg;
        }
        rerender();
        showNotice?.(msg, 'error');
      }
      return;
    }
    runProgressFlow({
      steps: [t('创建目标 VHDX 容器'), t('复制扇区并切换到新容器')],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        item.path = String(item.path || '').replace(/\.vhd$/i, '.vhdx');
        item.displayName = formatStorageFileName(item.path, String(item.displayName || '').replace(/\.vhd$/i, '.vhdx'));
        draft.mediaPath = item.path;
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(tf('已将“{0}”转换为 VHDX', item.displayName));
      }
    });
  });

  const syncMediaSection = () => {
    const isDirty = String(draft.mediaPath || '').trim() !== String(item.path || '').trim();
    const mState = inspectSettingsMediaPathState(item, draft.mediaPath, { isLive, items });
    const mInspect = host.querySelector('#stSetMediaInspectHost');
    if (mInspect) {
      mInspect.innerHTML = isDirty && mState.text ? renderStorageInlineBannerHtml(mState) : '';
    }
    syncApplyButtonState();
  };

  host.querySelector('#stSetMediaInput')?.addEventListener('input', (e) => {
    if (!canWrite || !initAccess.canEditMedia) return;
    draft.mediaPath = e.target.value;
    syncMediaSection();
  });

  host.querySelector('#stSetMediaBrowseBtn')?.addEventListener('click', async () => {
    if (!canWrite || !initAccess.canEditMedia) return;
    const isDvd = item.driveType === 'DvdDrive';
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: isDvd ? t('选择宿主机 ISO 光盘映像') : t('选择宿主机虚拟硬盘文件'),
        mode: 'file',
        ext: isDvd ? '.iso' : '.vhdx,.vhd,.avhdx,.avhd',
        initialPath: draft.mediaPath || item.path || ''
      });
      if (picked) {
        draft.mediaPath = picked;
        rerender();
      }
      return;
    }
    const candidates = isDvd
      ? ['D:\\ISO\\Win11_24H2_ARM64.iso', 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso', '']
      : [
          'D:\\Hyper-V\\Virtual Hard Disks\\system_updated.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\full_partition_nospace.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\wsl_ubuntu_ext4.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\host_mounted_data.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\shared_locked_vm.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\missing_disk.vhdx'
        ];
    const curIdx = candidates.findIndex((c) => c.toLowerCase() === String(draft.mediaPath || '').trim().toLowerCase());
    draft.mediaPath = candidates[(curIdx + 1) % candidates.length];
    rerender();
  });

  host.querySelector('#stSetClearMediaBtn')?.addEventListener('click', () => {
    if (!canWrite || !initAccess.canEditMedia) return;
    draft.mediaPath = '';
    rerender();
  });

  host.querySelectorAll('[data-st-set-ctrl-type]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (!canWrite || btn.disabled || initSt.slotDisabled) return;
      draft.controllerType = btn.getAttribute('data-st-set-ctrl-type') || 'SCSI';
      rerender();
    });
  });

  host.querySelector('#stSetCtrlNumberSelect')?.addEventListener('change', (e) => {
    if (!canWrite || initSt.slotDisabled) return;
    draft.controllerNumber = Number(e.target.value);
    rerender();
  });

  host.querySelector('#stSetCtrlLocationSelect')?.addEventListener('change', (e) => {
    if (!canWrite || initSt.slotDisabled) return;
    draft.controllerLocation = Number(e.target.value);
    rerender();
  });

  host.querySelector('#stSetDeleteToggleBtn')?.addEventListener('click', () => {
    if (!canWrite || !initAccess.canDeleteFile) return;
    const modal = document.getElementById('stDeleteConfirmModal');
    const titleEl = document.getElementById('stDeleteConfirmTitle');
    const descEl = document.getElementById('stDeleteConfirmDesc');
    const pathEl = document.getElementById('stDeleteConfirmPath');
    const cancelBtn = document.getElementById('stDeleteConfirmCancelBtn');
    const okBtn = document.getElementById('stDeleteConfirmOkBtn');
    const isDvdItem = item.driveType === 'DvdDrive';
    const pathText = initSt.meta?.pathText || item.path || '';
    const executeDelete = async () => {
      if (!canWrite) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          await ctx.serverAdapter.deleteAttachedMediaFile(vm.id, item);
          await ctx.refreshVm?.(vm.id);
          goBackToList();
          showNotice?.(isDvdItem ? tf('已永久删除 ISO 文件“{0}”', item.displayName) : tf('已永久删除磁盘文件“{0}”', item.displayName));
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice?.(unresolvedMsg, 'warning');
          } else {
            showNotice?.({ summary: tf('无法删除文件“{0}”', item.displayName), detail: err?.message }, 'error');
          }
        }
        return;
      }
      const removed = items.splice(targetIdx, 1)[0];
      syncVmDisksFromStorageState(state, vm);
      renderDashboardSummary?.();
      goBackToList();
      const removedPath = removed?.path || removed?.displayName || '';
      showNotice?.(
        removed?.driveType === 'DvdDrive'
          ? tf('已永久删除 ISO 文件“{0}”', formatStorageFileName(removedPath))
          : tf('已永久删除磁盘文件“{0}”', formatStorageFileName(removedPath))
      );
    };
    if (!modal || !cancelBtn || !okBtn) {
      executeDelete();
      return;
    }
    if (titleEl) {
      titleEl.textContent = isDvdItem
        ? t('确认彻底删除 ISO 文件')
        : t('确认彻底删除磁盘文件');
    }
    if (descEl) {
      descEl.textContent = isDvdItem
        ? t('确定要从宿主机永久删除该 ISO 文件吗？此操作不可撤销。')
        : t('确定要从宿主机永久删除该磁盘文件吗？此操作不可撤销。');
    }
    if (pathEl) {
      pathEl.textContent = pathText || t('未知路径');
      pathEl.hidden = !pathText;
    }
    const closeModal = () => {
      modal.hidden = true;
      cancelBtn.onclick = null;
      okBtn.onclick = null;
      modal.onclick = null;
      document.removeEventListener('keydown', onKeyDown);
    };
    const onKeyDown = (ev) => {
      if (ev.key === 'Escape') closeModal();
    };
    cancelBtn.onclick = closeModal;
    modal.onclick = (ev) => {
      if (ev.target === modal) closeModal();
    };
    okBtn.onclick = () => {
      closeModal();
      executeDelete();
    };
    document.addEventListener('keydown', onKeyDown);
    modal.hidden = false;
  });
}
