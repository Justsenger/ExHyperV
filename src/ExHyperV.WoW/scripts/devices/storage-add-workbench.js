import { isNewDiskVhd, findAttachedParent } from './storage-model.js';
import { renderSectorOptions, renderBlockOptions } from './storage-attach-view.js';
import { bindSteppedEnergySlider, formatStorageFileName, renderStorageInlineBannerHtml } from './shared.js';
import {
  ST_BLOCK_STOPS,
  ST_CAPACITY_STOPS,
  ST_PARENT_DISK_SCENARIOS,
  ST_SECTOR_STOPS,
  applyMatrixSelection,
  deriveMatrixFromState,
  ensureSelectedStorageSlot,
  formatCapacityEquiv,
  getAvailableStorageLocations,
  getCapacityStopPos,
  getStorageAddExistingDiskPath,
  getStorageAddNewDiskPath,
  inspectExistingPathState,
  inspectNewDiskCapState,
  inspectNewDiskPathState,
  inspectNewIsoOutputState,
  isAddStorageConfirmDisabled,
  planBestStorageSlot,
  planStorageSlotBatch,
  recordVmUnresolvedStorageChangeIfNeeded,
  renderParentInspectHtml,
  renderStorageAddLayoutHtml,
  resolvePhysicalOpticalSelection,
  resolvePhysicalSelection,
  syncIsoOutputFromVolume
} from './storage-helpers.js';
import { getLiveStorageChainEntry, makeCreateChainCacheKey } from './storage-settings.js';
import { t, tf } from '../i18n.js';

export function renderStorageAddWorkbench({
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
}) {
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
    const btn = /** @type {HTMLButtonElement | null} */ (document.getElementById('stAddConfirmBtn'));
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
    const st = inspectExistingPathState(f, effectiveDriveType, items);
    box.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
  };

  function bindSectorSlider() {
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
  }

  function bindBlockSlider() {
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
  }

  const syncNewDiskInspectHosts = () => {
    const defaultOnly = isNewDiskVhd(f);
    if (defaultOnly) {
      f.sectorFormat = 'Default';
      f.blockSize = 'Default';
    }
    const column = host.querySelector('#stSectorColumn');
    if (column && Boolean(column.querySelector('#stSectorSlider')) === defaultOnly) {
      column.innerHTML = renderSectorOptions(f, renderSettingLabelHtml);
      bindSectorSlider();
      const block = host.querySelector('#stBlockColumn');
      if (block) {
        block.innerHTML = renderBlockOptions(f, renderSettingLabelHtml);
        bindBlockSlider();
      }
    }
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
        showNotice?.(t('已将文件扩展名改为 .vhdx'), 'info');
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
      syncParentInspectHost();
      syncNewDiskInspectHosts();
      syncConfirmButtonState();
      showNotice?.(tf('已将文件扩展名改为 {0}', nextExt), 'info');
    });
  };

  const syncParentInspectHost = () => {
    const inspectHost = host.querySelector('#stParentInspectHost');
    if (!inspectHost) return;
    const conflict = findAttachedParent(f, items);
    const slot = host.querySelector('#stAddSlotCard');
    if (slot) slot.style.display = conflict ? 'none' : '';
    if (conflict) {
      inspectHost.innerHTML = renderStorageInlineBannerHtml({
        severity: 'error', text: t('父盘已挂载到当前虚拟机，无法添加差异磁盘。')
      });
      return;
    }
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
  syncParentInspectHost();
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
    const equiv = valid ? formatCapacityEquiv() : '';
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

  bindSectorSlider();

  bindBlockSlider();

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
      const addBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('stAddConfirmBtn'));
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
          showNotice?.(isDisk ? tf('已挂载虚拟磁盘“{0}”', formatStorageFileName(chosenPath))
            : chosenPath ? tf('已挂载 ISO 映像“{0}”', formatStorageFileName(chosenPath))
              : tf('已为“{0}”添加空光驱', vm.name));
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
            sectorFormat: vhdType === 'Differencing' || isNewDiskVhd(f) ? 'Default' : f.sectorFormat || 'Default',
            blockSizeBytes: vhdType !== 'Differencing' && !isNewDiskVhd(f) && f.blockSize && Number(f.blockSize) > 0 ? Number(f.blockSize) : null,
            controllerType: activeSlot.controllerType,
            controllerNumber: activeSlot.controllerNumber,
            location: activeSlot.location
          });
          await ctx.refreshVm?.(vm.id);
          state.storageMode = 'list';
          rerender();
          showNotice?.(tf('已创建并挂载虚拟磁盘“{0}”', formatStorageFileName(savePath)));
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
          showNotice?.(tf('已打包并挂载“{0}”', formatStorageFileName(outPath)));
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
              showNotice?.(t('插槽不足，请减少所选设备'), 'warning');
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
              showNotice?.(t('插槽不足，请减少所选设备'), 'warning');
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
          showNotice?.(unresolvedMsg, 'warning');
        } else {
          if (addBtn) addBtn.disabled = false;
          showNotice?.({ summary: tf('无法为“{0}”添加存储设备', vm.name), detail: err?.message }, 'error');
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
        showNotice?.(t('请输入虚拟磁盘文件路径'), 'warning');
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
      showNotice?.(isDisk ? tf('已挂载虚拟磁盘“{0}”', formatStorageFileName(chosenPath))
            : chosenPath ? tf('已挂载 ISO 映像“{0}”', formatStorageFileName(chosenPath))
              : tf('已为“{0}”添加空光驱', vm.name));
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
      showNotice?.(tf('已创建并挂载虚拟磁盘“{0}”', formatStorageFileName(savePath)));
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
          showNotice?.(tf('已打包并挂载“{0}”', formatStorageFileName(outPath)));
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
          showNotice?.(t('插槽不足，请减少所选设备'), 'warning');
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
          showNotice?.(t('空闲光驱插槽不足'), 'warning');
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
        showNotice?.(t('插槽不足，请减少所选设备'), 'warning');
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
        showNotice?.(t('空闲磁盘插槽不足'), 'warning');
        return;
      }
      f.selectedPhysicalDiskNumbers = undefined;
      state.storageMode = 'list';
      renderDashboardSummary?.();
      rerender();
      const noticeMsg =
        addedCount > 1
          ? offlinedNums.length > 0
            ? tf('已直通 {0} 块物理硬盘，宿主机上的磁盘 {1} 已自动脱机', addedCount, offlinedNums.join(t('、')))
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
