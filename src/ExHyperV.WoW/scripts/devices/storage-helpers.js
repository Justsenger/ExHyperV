import { escapeDeviceHtml, formatStorageFileName } from './shared.js';
import {
  deriveMatrixFromState,
  findAttachedParent,
  formatStorageBytesBinary,
  formatStorageFromGiBBinary,
  getStorageAddExistingDiskPath,
  getStorageAddNewDiskPath,
  getStorageItemStableKey,
  normalizePhysicalDrivePath,
  normalizeVirtualDiskType,
  parseStorageSizeGiB,
  planStorageSlotBatch,
  resolveVirtualDiskLockInfo,
  resolveVmStoragePowerState,
  toBinaryStorageUnitText
} from './storage-model.js';
import {
  inspectExistingPathState,
  inspectNewDiskCapState,
  inspectNewDiskPathState,
  inspectNewIsoOutputState,
  inspectParentDiskState
} from './storage-path-inspection.js';
import { t, tf } from '../i18n.js';
import { formatVmSummaryConfigText, storageItemsToVmDisks } from '../ui-design-data.js';

export { getAvailableStorageLocations, cleanStorageMessage, getStorageItemSlotKey, getStorageItemStableKey, isStorageItemExpanded, setStorageItemExpanded, getExpandedStorageIdSet, getVmUnresolvedStorageChange, hasVmUnresolvedStorageChange, recordVmUnresolvedStorageChangeIfNeeded, renderUnresolvedStorageBannerHtml, resolveVmStoragePowerState, isVmStoragePoweredOff, getStorageMediaModificationCondition, getStorageRemovalCondition, formatStorageBytesBinary, formatStorageFromGiBBinary, toBinaryStorageUnitText, parseStorageSizeGiB, isAbsoluteStoragePath, planBestStorageSlot, planStorageSlotBatch, ensureSelectedStorageSlot, normalizeVirtualDiskType, inferVirtualDiskLockFromPath, normalizeCoreLayoutMode, mapLiveDiskInspectionToAccess, resolveVirtualDiskLockInfo, ST_CAPACITY_STOPS, ST_SECTOR_STOPS, ST_BLOCK_STOPS, getCapacityStopPos, formatCapacityEquiv, deriveMatrixFromState, applyMatrixSelection, getStorageAddExistingDiskPath, getStorageAddNewDiskPath, syncIsoOutputFromVolume, resolvePhysicalSelection, resolvePhysicalOpticalSelection } from './storage-model.js';
export { ST_PARENT_DISK_SCENARIOS, inspectParentDiskState, inspectExistingPathState, inspectCreateDiskPathState, inspectNewDiskPathState, inspectNewDiskCapState, inspectNewIsoOutputState, renderParentInspectHtml } from './storage-path-inspection.js';
export { renderStorageSlotGridHtml, renderStorageAddLayoutHtml } from './storage-attach-view.js';

export function resolveStorageTypeMeta(item, items = [], { isLive = false } = {}) {
  const isDvd = item.driveType === 'DvdDrive';
  const isPhysical = item.diskType === 'Physical';
  const isStale = isPhysical && Boolean(item.isPassthroughStale);
  const resolvedPath = isPhysical && !isDvd ? normalizePhysicalDrivePath(item) : String(item.path || '').trim();
  const hasPath = Boolean(resolvedPath);
  const isEmptyOptical = isDvd && !isPhysical && !hasPath;
  const glyph = isDvd ? '&#xE958;' : '&#xEC59;';
  const slotDisplay = `${item.controllerType} ${item.controllerNumber}:${item.controllerLocation}`;
  const slotDetailDisplay = tf('{0} 控制器 {1}（位置 {2}）', item.controllerType, item.controllerNumber, item.controllerLocation);

  const rawFileBytes = item.fileSizeBytes ?? item.currentSizeBytes;
  const hasFileBytes = rawFileBytes != null && rawFileBytes !== '' && Number.isFinite(Number(rawFileBytes)) && Number(rawFileBytes) >= 0;
  const rawCapGiB = item.virtualCapacityGiB;
  const hasCapGiB = rawCapGiB != null && rawCapGiB !== '' && Number.isFinite(Number(rawCapGiB)) && Number(rawCapGiB) > 0;
  const rawCapBytes = item.capacityBytes ?? item.virtualCapacityBytes;
  const hasCapBytes = rawCapBytes != null && rawCapBytes !== '' && Number.isFinite(Number(rawCapBytes)) && Number(rawCapBytes) > 0;
  const rawSizeBin = String(item.sizeTextBinary || '').trim();
  const rawSizeTxt = String(item.sizeText || '').trim();
  const rawCapBin = String(item.capacityTextBinary || '').trim();
  const rawCapTxt = String(item.capacityText || '').trim();

  const headerFileSize = hasFileBytes
    ? formatStorageBytesBinary(Number(rawFileBytes), 1)
    : rawSizeBin && rawSizeBin !== '--'
      ? toBinaryStorageUnitText(rawSizeBin)
      : rawSizeTxt && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(rawSizeTxt)
        : '';
  const detailFileSize = hasFileBytes
    ? formatStorageBytesBinary(Number(rawFileBytes), 2)
    : rawSizeBin && rawSizeBin !== '--'
      ? toBinaryStorageUnitText(rawSizeBin)
      : rawSizeTxt && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(rawSizeTxt)
        : '';
  const resolvedVirtualCap = hasCapGiB
    ? formatStorageFromGiBBinary(Number(rawCapGiB), 1)
    : hasCapBytes
      ? formatStorageFromGiBBinary(Number(rawCapBytes) / 1073741824, 1)
      : rawCapBin && rawCapBin !== '--'
        ? toBinaryStorageUnitText(rawCapBin)
        : rawCapTxt && rawCapTxt !== '--'
          ? toBinaryStorageUnitText(rawCapTxt)
          : '';

  const subParts = [];
  let sourceLabel = t('虚拟介质文件');
  let diskTypeLabel = '';
  let isDifferencing = false;
  let sizeDisplay = headerFileSize;
  let fileSizeDetailText = detailFileSize;
  let virtualCapText = '';
  let serialText = '';
  let parentPath = '';
  let pathText = resolvedPath;
  let fileStatusText = '';
  let statusText = '';
  const vhdFormatRaw = String(item.vhdFormatRaw || '').replace(/^\./, '').trim().toUpperCase();

  if (isPhysical && isDvd) {
    sourceLabel = t('宿主机物理设备');
    sizeDisplay =
      rawSizeTxt && rawSizeTxt !== '物理光驱' && rawSizeTxt !== t('物理光驱') && rawSizeTxt !== '--'
        ? toBinaryStorageUnitText(t(rawSizeTxt))
        : '';
    serialText = String(item.serialNumber || '').trim();
    pathText = resolvedPath || '\\\\.\\CDROM0';
    if (sizeDisplay) subParts.push(sizeDisplay);
    if (isStale) {
      statusText = t('直通引用失效');
      subParts.push(statusText);
    }
  } else if (isPhysical) {
    sourceLabel = t('宿主机物理设备');
    diskTypeLabel = t('物理直通');
    sizeDisplay = headerFileSize || resolvedVirtualCap || t('容量未知');
    serialText = String(item.serialNumber || '').trim();
    subParts.push(sizeDisplay);
    if (isStale) {
      statusText = t('直通引用失效');
      subParts.push(statusText);
    }
  } else if (isDvd) {
    sourceLabel = isEmptyOptical ? t('空光驱') : t('虚拟介质文件');
    diskTypeLabel = t('虚拟光驱');
    sizeDisplay = isEmptyOptical ? '' : headerFileSize;
    fileSizeDetailText = isEmptyOptical ? '' : (detailFileSize || t('容量未知'));
    if (isEmptyOptical) {
      subParts.push(t('未挂载'));
    } else if (sizeDisplay) {
      subParts.push(sizeDisplay);
    }
    if (!isEmptyOptical) {
      const lockInfo = resolveVirtualDiskLockInfo(item, items, { isLive });
      if (lockInfo.kind === 'missing') fileStatusText = t('文件缺失');
      else if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process' || lockInfo.kind === 'locked-external') {
        fileStatusText = t('介质被占用');
      }
      if (fileStatusText) {
        statusText = fileStatusText;
        subParts.push(fileStatusText);
      }
    }
  } else {
    sourceLabel = t('虚拟介质文件');
    const vhdMeta = normalizeVirtualDiskType(item);
    diskTypeLabel = vhdMeta.label;
    isDifferencing = vhdMeta.vhdType === 'Differencing';
    parentPath = String(item.parentPath || '').trim();
    const currentDisplay = headerFileSize || t('容量未知');
    virtualCapText = resolvedVirtualCap || '';
    fileSizeDetailText = detailFileSize || t('容量未知');
    if (virtualCapText) {
      sizeDisplay = `${currentDisplay} / ${virtualCapText}`;
    } else {
      sizeDisplay = currentDisplay;
    }
    subParts.push(sizeDisplay);
    const lockInfo = resolveVirtualDiskLockInfo(item, items, { isLive });
    if (lockInfo.kind === 'missing') fileStatusText = t('文件缺失');
    else if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process' || lockInfo.kind === 'locked-external') {
      fileStatusText = t('介质被占用');
    }
    if (fileStatusText) {
      statusText = fileStatusText;
      subParts.push(fileStatusText);
    }
  }

  return {
    isDvd,
    isPhysical,
    isStale,
    isDifferencing,
    hasPath,
    isEmptyOptical,
    hasCaution: Boolean(statusText),
    glyph,
    slotDisplay,
    slotDetailDisplay,
    sourceLabel,
    diskTypeLabel,
    vhdFormatRaw,
    sizeDisplay,
    fileSizeDetailText,
    virtualCapText,
    serialText,
    parentPath,
    pathText,
    fileStatusText,
    statusText,
    subParts,
    subtitle: subParts.join(' ')
  };
}

export function renderStorageIconBadgeHtml(meta, size = 38) {
  const fontSize = Math.max(15, Math.round(size * 0.45));
  const dimCls = meta.isEmptyOptical ? 'is-dimmed' : '';
  return `<div class="tc-head-icon-box ${dimCls}" style="width:${size}px;height:${size}px;font-size:${fontSize}px;"><span class="fi">${meta.glyph}</span></div>`;
}

export function renderStorageDetailGridHtml(meta, renderTitleFirstKvItemHtml) {
  const safeKv = (opts) =>
    renderTitleFirstKvItemHtml({
      ...opts,
      stateText: escapeDeviceHtml(opts.stateText ?? ''),
      copyVal: opts.copyVal ? escapeDeviceHtml(opts.copyVal) : '',
      revealVal: opts.revealVal ? escapeDeviceHtml(opts.revealVal) : ''
    });

  const shortDefs = [
    { title: t('存储来源'), stateText: meta.sourceLabel },
    { title: t('类型'), stateText: meta.diskTypeLabel || (meta.isDvd ? (meta.isPhysical ? t('物理光驱') : t('虚拟光驱')) : t('虚拟硬盘')) },
    { title: t('插槽'), stateText: meta.slotDetailDisplay }
  ];
  const pathDefs = [];

  if (meta.isPhysical) {
    shortDefs.push({ title: t('序列号'), stateText: meta.serialText || '--', copyVal: meta.serialText || '' });
    if (meta.pathText) {
      pathDefs.push({
        title: t('介质路径'),
        stateText: meta.pathText,
        copyVal: meta.isStale ? '' : meta.pathText,
        wide: true
      });
    }
  } else if (!meta.isEmptyOptical) {
    const extMatch = String(meta.pathText || '').match(/\.([a-z0-9]+)$/i);
    const formatText = meta.isDvd ? 'ISO' : (meta.vhdFormatRaw || (extMatch ? extMatch[1].toUpperCase() : '--'));
    shortDefs.push({ title: t('格式'), stateText: formatText || '--' });
    const fileSizeVal = meta.fileSizeDetailText || (meta.sizeDisplay ? String(meta.sizeDisplay).split(/\s*\/\s*/)[0] : '') || t('容量未知');
    shortDefs.push({ title: t('文件大小'), stateText: fileSizeVal });
    if (!meta.isDvd) {
      shortDefs.push({ title: t('虚拟容量'), stateText: meta.virtualCapText || t('容量未知') });
    }
    if (meta.isDifferencing) {
      pathDefs.push({
        title: t('父盘路径'),
        stateText: meta.parentPath || '--',
        copyVal: meta.parentPath || '',
        revealVal: meta.parentPath || '',
        wide: true
      });
    }
    if (meta.pathText) {
      pathDefs.push({
        title: t('介质路径'),
        stateText: meta.pathText,
        copyVal: meta.pathText,
        revealVal: meta.pathText,
        wide: true
      });
    }
  }

  const kvItems = [...shortDefs, ...pathDefs].map(safeKv);
  return `<div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>`;
}

export function renderStorageAddRowCardHtml(isEmpty = false, disabled = false) {
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="stOpenAddBtn" type="button" ${disabled ? 'disabled' : ''}>
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${t('添加存储')}</div>
        </div>
      </div>
    </button>
  `;
}

export function ensureStorageState(state, vm, initialItems) {
  if (!state.storageItemsByVm) state.storageItemsByVm = {};
  if (!state.storageItemsByVm[vm.id]) {
    if (vm.id === 'vm-test' && Array.isArray(state.storageItems)) {
      state.storageItemsByVm[vm.id] = state.storageItems;
    } else if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(vm.storageItems));
    } else if (Array.isArray(vm.disks) && vm.disks.length > 0) {
      state.storageItemsByVm[vm.id] = vm.disks.map((d, i) => {
        const vhdMeta = normalizeVirtualDiskType(d);
        return {
          id: d.key || `st-${vm.id}-${i}`,
          driveType: d.driveType || 'HardDisk',
          diskType: d.diskType || 'Virtual',
          vhdType: vhdMeta.vhdType,
          vhdFormat: vhdMeta.label,
          displayName: d.title || formatStorageFileName(d.path, t('虚拟磁盘.vhdx')),
          sizeText: d.fileSizeText || d.capacityText || t('容量未知'),
          capacityText: d.capacityText || '',
          parentPath: d.parentPath || '',
          basePath: d.basePath || '',
          diffDepth: d.diffDepth,
          controllerType: d.controllerType || 'SCSI',
          controllerNumber: d.controllerNumber ?? 0,
          controllerLocation: d.controllerLocation ?? i,
          path: d.path || '',
          hasIsoMedia: Boolean(d.hasIsoMedia),
          isPassthroughStale: false,
          shrinkFloorGb: d.shrinkFloorGb,
          partitionMode: d.partitionMode,
          lockState: d.lockState,
          lockDetail: d.lockDetail,
          expanded: false
        };
      });
    } else {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(initialItems || []));
    }
  }
  if (!state.storageMode) state.storageMode = 'list';
  if (!state.storageAddIntent) state.storageAddIntent = 'existing';
  if (!state.storageAddVariant) state.storageAddVariant = 'pivot-2x3';
  if (!state.storageForm) {
    state.storageForm = {
      driveType: 'HardDisk',
      sourceMode: 'existing',
      filePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      existingFilePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      newDiskPath: 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx',
      isoPath: '',
      vhdType: 'Dynamic',
      sizeGb: '128',
      sectorFormat: 'Default',
      blockSize: 'Default',
      parentPath: '',
      showAdvancedDiskOptions: false,
      isoSourceDir: 'C:\\Drivers\\Qualcomm_GPU',
      isoVolumeLabel: 'Qualcomm_GPU',
      isoOutputPath: 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso',
      isoOutputCustom: false,
      physicalKind: 'disk',
      selectedPhysicalDiskNumber: 2,
      selectedPhysicalOpticalId: 'opt-0',
      autoLocation: true,
      controllerType: 'SCSI',
      controllerNumber: 0,
      location: 3
    };
  }
  if (state.storageForm.existingFilePath === undefined) {
    state.storageForm.existingFilePath = state.storageForm.filePath || 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx';
  }
  if (state.storageForm.newDiskPath === undefined) {
    state.storageForm.newDiskPath = 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx';
  }
  if (!state.storageForm.sourceMode) {
    state.storageForm.sourceMode = deriveMatrixFromState(state, state.storageForm).sourceMode;
  }
  return state.storageItemsByVm[vm.id];
}

export function syncVmDisksFromStorageState(state, vm) {
  if (!vm) return;
  const items = state.storageItemsByVm?.[vm.id];
  if (!Array.isArray(items)) return;
  const prevDisks = Array.isArray(vm.disks) ? vm.disks : [];
  vm.storageItems = items;
  vm.disks = storageItemsToVmDisks(items, prevDisks);
  vm.configText = formatVmSummaryConfigText(vm);
}

export function isAddStorageConfirmDisabled({
  intent,
  effectiveDriveType,
  generation,
  running,
  vm = null,
  f,
  activeSlot,
  items = [],
  isLive = false,
  liveCreateParentChain = null,
  canWrite = true
}) {
  if (!canWrite) return true;
  const powerState = resolveVmStoragePowerState(vm);
  if (powerState !== 'PoweredOff' && powerState !== 'Running') return true;
  if (generation === 1 && (running || powerState === 'Running') && effectiveDriveType === 'DvdDrive') return true;
  if (!activeSlot) return true;
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
    if (isDisk) {
      if (!raw) return true;
      return inspectExistingPathState(f, effectiveDriveType, items)?.severity === 'error';
    }
    if (!raw) return false;
    return inspectExistingPathState(f, effectiveDriveType, items)?.severity === 'error';
  }
  if (intent === 'new-disk') {
    const rawNew = getStorageAddNewDiskPath(f).trim();
    if (!rawNew || inspectNewDiskPathState(f, { items, isLive })?.severity === 'error') return true;
    if (f.vhdType === 'Differencing') {
      if (findAttachedParent(f, items)) return true;
      return inspectParentDiskState(f, { isLive, liveChain: liveCreateParentChain }).severity !== 'success';
    }
    return Boolean(inspectNewDiskCapState(f));
  }
  if (intent === 'new-iso') {
    const srcRaw = String(f.isoSourceDir || '').trim();
    const outRaw = String(f.isoOutputPath || '').trim();
    if (!srcRaw || !outRaw) return true;
    return inspectNewIsoOutputState(f, { items, isLive })?.severity === 'error';
  }
  if (intent === 'physical') {
    if (f.physicalKind === 'optical') {
      if (generation !== 1 || !Array.isArray(f.selectedPhysicalOpticalIds) || f.selectedPhysicalOpticalIds.length === 0) {
        return true;
      }
      const planned = planStorageSlotBatch(f.selectedPhysicalOpticalIds.length, {
        f,
        activeSlot,
        generation,
        running,
        driveType: 'DvdDrive',
        items
      });
      return planned.length < f.selectedPhysicalOpticalIds.length;
    }
    if (!Array.isArray(f.selectedPhysicalDiskNumbers) || f.selectedPhysicalDiskNumbers.length === 0) return true;
    const planned = planStorageSlotBatch(f.selectedPhysicalDiskNumbers.length, {
      f,
      activeSlot,
      generation,
      running,
      driveType: 'HardDisk',
      items
    });
    return planned.length < f.selectedPhysicalDiskNumbers.length;
  }
  return false;
}

export function ensureStorageSettingsDraft(state, vm, item) {
  const prev = state.storageSettingsDraft;
  const itemKey = getStorageItemStableKey(item);
  if (prev && prev.vmId === vm.id && (prev.itemId === item.id || (itemKey && prev.itemKey === itemKey))) {
    prev.itemId = item.id;
    prev.itemKey = itemKey;
    return prev;
  }
  const vhdMeta = normalizeVirtualDiskType(item);
  const rawCapGiB = Number(item.virtualCapacityGiB);
  const capGb = Math.max(
    1,
    Math.round(
      (Number.isFinite(rawCapGiB) && rawCapGiB > 0
        ? rawCapGiB
        : parseStorageSizeGiB(item.capacityTextBinary || item.capacityText || item.sizeTextBinary || item.sizeText)) || 128
    )
  );
  const rawItemPath = String(item.path || 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx');
  const defaultExportPath = /\.(vhdx?|vhd)$/i.test(rawItemPath)
    ? rawItemPath.replace(/(?:_diff)?(\.(?:vhdx?|vhd))$/i, '_full$1')
    : `${rawItemPath}_full.vhdx`;
  const draft = {
    vmId: vm.id,
    itemId: item.id,
    itemKey,
    parentPath: item.parentPath || '',
    ignoreParentId: false,
    exportOpen: false,
    exportPath: defaultExportPath,
    mergeDepth: 1,
    mergeConfirm: false,
    resizeGb: String(capGb),
    targetVhdType: vhdMeta.vhdType === 'Fixed' ? 'Fixed' : 'Dynamic',
    mediaPath: item.path || '',
    controllerType: item.controllerType || 'SCSI',
    controllerNumber: Number(item.controllerNumber ?? 0),
    controllerLocation: Number(item.controllerLocation ?? 0),
    activeTab: 'disk'
  };
  state.storageSettingsDraft = draft;
  return draft;
}
