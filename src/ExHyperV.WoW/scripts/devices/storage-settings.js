import { t, tf, tk } from '../i18n.js';
import {
  bindSteppedEnergySlider,
  escapeDeviceHtml,
  formatStorageFileName,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml,
  renderStorageInlineBannerHtml
} from './shared.js';
import {
  ST_CAPACITY_STOPS,
  ST_PARENT_DISK_SCENARIOS,
  cleanStorageMessage,
  ensureSelectedStorageSlot,
  ensureStorageSettingsDraft,
  ensureStorageState,
  formatCapacityEquiv,
  getCapacityStopPos,
  getStorageItemStableKey,
  hasVmUnresolvedStorageChange,
  inferVirtualDiskLockFromPath,
  inspectCreateDiskPathState,
  inspectParentDiskState,
  isAbsoluteStoragePath,
  mapLiveDiskInspectionToAccess,
  normalizeCoreLayoutMode,
  normalizeVirtualDiskType,
  parseStorageSizeGiB,
  recordVmUnresolvedStorageChangeIfNeeded,
  renderParentInspectHtml,
  renderStorageSlotGridHtml,
  renderUnresolvedStorageBannerHtml,
  resolveStorageTypeMeta,
  resolveVirtualDiskLockInfo,
  resolveVmStoragePowerState,
  syncVmDisksFromStorageState
} from './storage-helpers.js';

function resolveStorageDisabledReason(access) {
  if (!access) return '';
  switch (access.kind) {
    case 'running':
      return t('关闭虚拟机后可修改或执行磁盘维护');
    case 'vm-saved':
      return t('请彻底关闭虚拟机后再编辑');
    case 'missing':
      return t('介质文件缺失，请先在路径页重新定位');
    case 'host-mounted':
      return t('已在宿主机挂载，请先卸载后再操作');
    case 'locked-vm':
    case 'locked-process':
    case 'locked-external':
      return t('正被其他虚拟机或进程占用，请先解除占用');
    case 'parent-in-use':
      return t('其他磁盘正在引用此文件');
    case 'unavailable':
      return cleanStorageMessage(access.detail || access.bannerText || '');
    default:
      return '';
  }
}

function wrapDimmedLabelHtml(innerHtml, dimmed) {
  return dimmed ? `<div style="opacity:0.45;">${innerHtml}</div>` : innerHtml;
}

function inspectVirtualDiskAccessState(item, { running = false, vm = null, items = [], isLive = false, liveInspection = null } = {}) {
  const powerState = resolveVmStoragePowerState(vm);
  const isSavedOrPaused = powerState !== 'PoweredOff' && powerState !== 'Running';
  const isActiveVm = Boolean(running) || isSavedOrPaused;
  const isVhd = /\.vhd$/i.test(item?.path || '');
  const vhdMeta = normalizeVirtualDiskType(item);
  const isDifferencing = vhdMeta.vhdType === 'Differencing';
  const isFixed = vhdMeta.vhdType === 'Fixed';
  const canOnlineExpand = Boolean(running) && !isSavedOrPaused && !isDifferencing && item?.controllerType === 'SCSI' && !isVhd;

  if (isLive) {
    if (liveInspection?.status === 'ready' && liveInspection.data) {
      return mapLiveDiskInspectionToAccess(liveInspection.data, item, { running, isSavedOrPaused });
    }
    const allowEditSlotLive = !isActiveVm;
    const allowEditMediaLive = item?.driveType === 'DvdDrive' ? !isSavedOrPaused : !isActiveVm;
    if (isSavedOrPaused) {
      return {
        kind: 'vm-saved',
        detail: '',
        isSavedOrPaused: true,
        canOpenFile: false,
        canExpand: false,
        canShrink: false,
        canChangeType: false,
        canCompact: false,
        canUpgradeVhdx: false,
        canExport: false,
        canMerge: false,
        canEditParentPath: false,
        canDeleteFile: false,
        canEditSlot: false,
        canEditMedia: false,
        bannerSeverity: null,
        bannerText: '',
        bannerAction: null
      };
    }
    if (running) {
      return {
        kind: 'running',
        detail: '',
        isSavedOrPaused: false,
        canOpenFile: false,
        canExpand: canOnlineExpand,
        canShrink: false,
        canChangeType: false,
        canCompact: false,
        canUpgradeVhdx: false,
        canExport: false,
        canMerge: false,
        canEditParentPath: false,
        canDeleteFile: false,
        canEditSlot: false,
        canEditMedia: item?.driveType === 'DvdDrive',
        bannerSeverity: null,
        bannerText: '',
        bannerAction: null
      };
    }
    if (liveInspection?.status === 'loading') {
      return {
        kind: 'loading',
        detail: '',
        isSavedOrPaused: false,
        canOpenFile: false,
        canExpand: false,
        canShrink: false,
        canChangeType: false,
        canCompact: false,
        canUpgradeVhdx: false,
        canExport: false,
        canMerge: false,
        canEditParentPath: false,
        canDeleteFile: false,
        canEditSlot: allowEditSlotLive,
        canEditMedia: allowEditMediaLive,
        bannerSeverity: 'info',
        bannerText: t('正在检测磁盘访问状态…'),
        bannerAction: null
      };
    }
    if (liveInspection?.status === 'error') {
      return {
        kind: 'unavailable',
        detail: liveInspection.error || '',
        isSavedOrPaused: false,
        canOpenFile: false,
        canExpand: false,
        canShrink: false,
        canChangeType: false,
        canCompact: false,
        canUpgradeVhdx: false,
        canExport: false,
        canMerge: false,
        canEditParentPath: false,
        canDeleteFile: false,
        canEditSlot: allowEditSlotLive,
        canEditMedia: allowEditMediaLive,
        bannerSeverity: 'warning',
        bannerText: liveInspection.error || t('暂时无法确认磁盘访问状态'),
        bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') }
      };
    }
    // Live mode before inspection API responds (or if inspectDisk unavailable on older adapter): safe conservative access without regex
    return {
      kind: 'unavailable',
      detail: '',
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: !isDifferencing,
      canShrink: false,
      canChangeType: !isDifferencing,
      canCompact: !isFixed,
      canUpgradeVhdx: isVhd && !isDifferencing,
      canExport: isDifferencing,
      canMerge: isDifferencing,
      canEditParentPath: isDifferencing,
      canDeleteFile: true,
      canEditSlot: allowEditSlotLive,
      canEditMedia: allowEditMediaLive,
      bannerSeverity: 'info',
      bannerText: liveInspection?.unavailableReason || t('未读取到宿主机磁盘详检结果，已禁用安全边界依赖项'),
      bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') }
    };
  }

  const lockInfo = resolveVirtualDiskLockInfo(item, items, { isLive: false });

  const allowEditSlot = !isActiveVm;
  const allowEditMedia = item?.driveType === 'DvdDrive' ? !isSavedOrPaused : !isActiveVm;

  if (lockInfo.kind === 'missing') {
    return {
      kind: 'missing',
      detail: lockInfo.detail,
      isSavedOrPaused,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: allowEditSlot,
      canEditMedia: allowEditMedia,
      bannerSeverity: 'error',
      bannerText: t('未找到虚拟磁盘文件'),
      bannerAction: { id: 'stSetLocateMediaBtn', label: t('定位路径') }
    };
  }

  if (isSavedOrPaused) {
    return {
      kind: 'vm-saved',
      detail: '',
      isSavedOrPaused: true,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: false,
      canEditMedia: false,
      bannerSeverity: null,
      bannerText: '',
      bannerAction: null
    };
  }

  if (running) {
    return {
      kind: 'running',
      detail: '',
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: canOnlineExpand,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: false,
      canEditMedia: false,
      bannerSeverity: null,
      bannerText: '',
      bannerAction: null
    };
  }

  if (lockInfo.kind === 'host-mounted') {
    return {
      kind: 'host-mounted',
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: !isFixed,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: isDifferencing
        ? t('已挂载到宿主机，卸载后可导出、合并或删除')
        : t('已挂载到宿主机，卸载后可调整配置或删除'),
      bannerAction: { id: 'stSetDismountHostBtn', label: t('卸载挂载') }
    };
  }

  if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process') {
    const ownerText = lockInfo.kind === 'locked-vm'
      ? `“${lockInfo.detail || t('其他虚拟机')}”`
      : tf('宿主进程（{0}）', lockInfo.detail || t('外部进程'));
    return {
      kind: lockInfo.kind,
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: tf('正被{0}占用，暂不可修改', ownerText),
      bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') }
    };
  }

  if (lockInfo.kind === 'parent-in-use') {
    return {
      kind: 'parent-in-use',
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: true,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: isDifferencing,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: tf('正作为“{0}”的父盘，部分操作已锁定', lockInfo.detail || t('其他差异磁盘')),
      bannerAction: null
    };
  }

  return {
    kind: 'none',
    detail: '',
    isSavedOrPaused: false,
    canOpenFile: true,
    canExpand: true,
    canShrink: !isVhd,
    canChangeType: true,
    canCompact: !isFixed,
    canUpgradeVhdx: isVhd && !isDifferencing,
    canExport: isDifferencing,
    canMerge: isDifferencing,
    canEditParentPath: isDifferencing,
    canDeleteFile: true,
    canEditSlot: true,
    canEditMedia: true,
    bannerSeverity: null,
    bannerText: '',
    bannerAction: null
  };
}

function inspectDiskPartitionLayout(item, access, curGb) {
  if (!access?.canOpenFile) {
    return { readable: false, mode: 'unavailable', floorGb: curGb };
  }
  const p = String(item?.path || '').trim();
  const explicitMode = String(item?.partitionMode || '').trim();
  let mode = explicitMode || 'ntfs';
  if (!explicitMode) {
    if (/(?:linux|ubuntu|debian|ext4|wsl|alpine|arch)/i.test(p)) mode = 'linux';
    else if (/(?:bitlocker|encrypted|fve)/i.test(p)) mode = 'bitlocker';
    else if (/(?:empty|raw|blank|uninit)/i.test(p)) mode = 'empty';
    else if (/(?:corrupt|damage)/i.test(p)) mode = 'corrupt';
    else mode = 'ntfs';
  }

  let floorGb;
  if (Number.isFinite(Number(item?.shrinkFloorGb))) {
    floorGb = Math.max(4, Math.min(curGb, Math.round(Number(item.shrinkFloorGb))));
  } else if (mode === 'empty') {
    floorGb = Math.min(curGb, 4);
  } else if (/(?:full[-_]?part|no[-_]?free|nospace)/i.test(p)) {
    floorGb = curGb;
  } else {
    floorGb = Math.min(curGb, Math.max(16, Math.round(curGb * 0.5)));
  }

  return { readable: mode !== 'corrupt', mode, floorGb };
}

function inspectStorageResizeState({
  item,
  targetGbText,
  running,
  vm = null,
  items = [],
  access = null,
  isLive = false,
  liveResizeSafety = null
}) {
  const liveCapBytes = Number(liveResizeSafety?.data?.currentCapacityBytes ?? liveResizeSafety?.data?.CurrentCapacityBytes);
  const rawCapGiB = Number(item.virtualCapacityGiB);
  const derivedCurGb =
    isLive && Number.isFinite(liveCapBytes) && liveCapBytes > 0
      ? Math.max(1, Math.round(liveCapBytes / 1073741824))
      : Math.max(
          1,
          Math.round(
            (Number.isFinite(rawCapGiB) && rawCapGiB > 0
              ? rawCapGiB
              : parseStorageSizeGiB(item.capacityTextBinary || item.capacityText || item.sizeTextBinary || item.sizeText)) || 128
          )
        );
  const curGb = derivedCurGb;
  const raw = String(targetGbText ?? '').trim();
  const isInt = /^\d+$/.test(raw);
  const parsed = isInt ? Number.parseInt(raw, 10) : NaN;
  const isVhd = /\.vhd$/i.test(item.path || '');
  const effAccess = access || inspectVirtualDiskAccessState(item, { running, vm, items, isLive });

  if (!effAccess.canExpand && !effAccess.canShrink) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: true,
      curGb,
      parsed
    };
  }
  if (!raw || !isInt || !Number.isFinite(parsed) || parsed < 1) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed: curGb
    };
  }
  if (parsed === curGb) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  if (parsed > curGb) {
    const rawMaxGiB = Number(liveResizeSafety?.data?.maximumGiB ?? liveResizeSafety?.data?.MaximumGiB);
    const maxGiB = isLive && Number.isFinite(rawMaxGiB) && rawMaxGiB > 0 ? rawMaxGiB : (isVhd ? 2040 : 65536);
    const withinLimit = parsed <= maxGiB;
    return {
      severity: withinLimit ? null : 'error',
      text: withinLimit ? '' : tf('容量须为 1 至 {0} GiB 的整数', maxGiB),
      canApply: withinLimit && Boolean(effAccess.canExpand),
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  if (isLive) {
    if (isVhd || running) {
      return { severity: null, text: '', canApply: false, sliderDisabled: false, curGb, parsed };
    }
    if (!liveResizeSafety || liveResizeSafety.status === 'loading') {
      return {
        severity: 'info',
        text: t('正在检测分区收缩安全边界…'),
        canApply: false,
        sliderDisabled: false,
        curGb,
        parsed
      };
    }
    if (liveResizeSafety.status === 'error' || !liveResizeSafety.data) {
      return {
        severity: 'warning',
        text: liveResizeSafety.error || t('无法确认安全收缩下限，暂不可收缩容量'),
        canApply: false,
        sliderDisabled: false,
        curGb,
        parsed
      };
    }
    const rs = liveResizeSafety.data;
    const rawSafeMin = rs.safeMinimumGiB ?? rs.SafeMinimumGiB;
    const safeMin = rawSafeMin != null && Number.isFinite(Number(rawSafeMin)) ? Number(rawSafeMin) : null;
    const layoutMode = normalizeCoreLayoutMode(rs.layout ?? rs.Layout);
    const msg = String(rs.message ?? rs.Message ?? '').trim();
    if (safeMin === null || safeMin < 1 || layoutMode === 'Corrupt' || layoutMode === 'Unavailable' || safeMin >= curGb || parsed < safeMin) {
      return {
        severity: 'error',
        text: msg || t('收缩到此容量之下，会导致文件系统被截断'),
        canApply: false,
        sliderDisabled: false,
        curGb,
        parsed
      };
    }
    return {
      severity: null,
      text: '',
      canApply: Boolean(effAccess.canShrink),
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  if (isVhd || running || parsed < 4) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }

  const layout = inspectDiskPartitionLayout(item, effAccess, curGb);
  if (!layout.readable || layout.mode === 'corrupt' || layout.floorGb >= curGb || parsed < layout.floorGb) {
    return {
      severity: 'error',
      text: t('收缩到此容量之下，会导致文件系统被截断'),
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  return {
    severity: null,
    text: '',
    canApply: true,
    sliderDisabled: false,
    curGb,
    parsed
  };
}

function inspectSettingsMediaPathState(item, pathStr, { isLive = false } = {}) {
  const isDvd = item.driveType === 'DvdDrive';
  const raw = String(pathStr || '').trim();
  if (!isDvd && !raw) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  if (!raw) {
    return { severity: 'success', text: t('将连接空光驱'), valid: true };
  }
  if (!isAbsoluteStoragePath(raw)) {
    return { severity: 'error', text: t('请输入完整的介质文件路径'), valid: false };
  }
  const extOk = isDvd ? /\.iso$/i.test(raw) : /\.(?:a?vhdx?)$/i.test(raw);
  if (!extOk) {
    return {
      severity: 'error',
      text: isDvd ? t('请选择 .iso 文件') : t('请选择 VHD 或 VHDX 磁盘文件'),
      valid: false
    };
  }
  if (isLive) {
    return { severity: null, text: '', valid: true };
  }
  const lockInfo = inferVirtualDiskLockFromPath(raw);
  if (lockInfo.kind === 'missing') {
    return { severity: 'error', text: isDvd ? t('未找到该 ISO 映像文件') : t('未找到该虚拟磁盘文件'), valid: false };
  }
  if (!isDvd) {
    if (lockInfo.kind === 'host-mounted') {
      return { severity: 'warning', text: t('目标磁盘已在宿主机挂载，应用后需卸载才能修改容量或删除'), valid: true };
    }
    if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process') {
      return { severity: 'warning', text: t('目标磁盘正被占用锁定，应用后暂不可修改容量或压缩'), valid: true };
    }
    if (lockInfo.kind === 'parent-in-use') {
      return { severity: 'warning', text: t('目标磁盘正被作为父盘依赖，应用后将锁定容量与类型修改'), valid: true };
    }
  }
  return { severity: null, text: '', valid: true };
}

function getLiveStorageInspectCache(state, vmId, item) {
  const key = `${vmId || ''}::${getStorageItemStableKey(item)}`;
  const root = (state.storageLiveInspectByKey ||= {});
  return root[key] || null;
}

export function getLiveStorageChainEntry(state, cacheKey) {
  const root = (state.storageLiveChainByKey ||= {});
  return root[cacheKey] || null;
}

export function makeEditChainCacheKey(diskPath, parentPath, ignoreParentId) {
  return `edit::${String(diskPath || '').trim().toLowerCase()}::${String(parentPath || '').trim().toLowerCase()}::${ignoreParentId ? '1' : '0'}`;
}

export function makeCreateChainCacheKey(parentPath) {
  return `create::${String(parentPath || '').trim().toLowerCase()}`;
}

function computeStorageSettingsApplyState({
  item,
  draft,
  items,
  vm = null,
  generation,
  running,
  isLive = false,
  state = null
}) {
  const liveCache = isLive && state ? getLiveStorageInspectCache(state, vm?.id, item) : null;
  const liveDiskInspect = liveCache?.disk || null;
  const liveResizeSafety = liveCache?.resize || null;
  const meta = resolveStorageTypeMeta(item, items, { isLive });
  const canWrite = !(state && vm?.id && hasVmUnresolvedStorageChange(state, vm.id));
  const powerState = resolveVmStoragePowerState(vm);
  const isSavedOrPaused = powerState !== 'PoweredOff' && powerState !== 'Running';
  let access;
  if (!meta.isPhysical && !meta.isDvd) {
    access = inspectVirtualDiskAccessState(item, { running, vm, items, isLive, liveInspection: liveDiskInspect });
  } else if (meta.isDvd) {
    if (isLive && liveDiskInspect?.status === 'ready' && liveDiskInspect.data) {
      access = mapLiveDiskInspectionToAccess(liveDiskInspect.data, item, { running, isSavedOrPaused });
    } else if (isLive && liveDiskInspect?.status === 'loading') {
      access = {
        kind: 'loading',
        detail: '',
        isSavedOrPaused,
        canEditSlot: !running && !isSavedOrPaused,
        canEditMedia: !isSavedOrPaused,
        canDeleteFile: false,
        bannerSeverity: 'info',
        bannerText: t('正在检测磁盘访问状态…'),
        bannerAction: null
      };
    } else if (isLive && liveDiskInspect?.status === 'error') {
      access = {
        kind: 'unavailable',
        detail: liveDiskInspect.error || '',
        isSavedOrPaused,
        canEditSlot: !running && !isSavedOrPaused,
        canEditMedia: !isSavedOrPaused,
        canDeleteFile: false,
        bannerSeverity: 'warning',
        bannerText: liveDiskInspect.error || t('暂时无法确认磁盘访问状态'),
        bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') }
      };
    } else if (!isLive && item.hasIsoMedia) {
      const dvdLock = resolveVirtualDiskLockInfo(item, items, { isLive: false });
      if (dvdLock.kind === 'missing') {
        access = {
          kind: 'missing',
          detail: dvdLock.detail,
          isSavedOrPaused,
          canEditSlot: !running && !isSavedOrPaused,
          canEditMedia: !isSavedOrPaused,
          canDeleteFile: false,
          bannerSeverity: 'error',
          bannerText: t('未找到 ISO 映像文件'),
          bannerAction: { id: 'stSetLocateMediaBtn', label: t('定位路径') }
        };
      } else if (dvdLock.kind === 'host-mounted') {
        access = {
          kind: 'host-mounted',
          detail: dvdLock.detail,
          isSavedOrPaused,
          canEditSlot: !running && !isSavedOrPaused,
          canEditMedia: !isSavedOrPaused,
          canDeleteFile: false,
          bannerSeverity: 'warning',
          bannerText: t('已挂载到宿主机，卸载后可调整配置或删除'),
          bannerAction: { id: 'stSetDismountHostBtn', label: t('卸载挂载') }
        };
      } else if (dvdLock.kind === 'locked-vm' || dvdLock.kind === 'locked-process') {
        access = {
          kind: dvdLock.kind,
          detail: dvdLock.detail,
          isSavedOrPaused,
          canEditSlot: !running && !isSavedOrPaused,
          canEditMedia: !isSavedOrPaused,
          canDeleteFile: false,
          bannerSeverity: 'warning',
          bannerText: t('介质文件正被占用，暂不可修改'),
          bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: t('重新检测') }
        };
      } else {
        access = {
          kind: isSavedOrPaused ? 'vm-saved' : running ? 'running' : 'none',
          isSavedOrPaused,
          canEditSlot: !running && !isSavedOrPaused,
          canEditMedia: !isSavedOrPaused,
          canDeleteFile: !running && !isSavedOrPaused,
          bannerSeverity: null,
          bannerText: '',
          bannerAction: null
        };
      }
    } else {
      access = {
        kind: isSavedOrPaused ? 'vm-saved' : running ? 'running' : 'none',
        isSavedOrPaused,
        canEditSlot: !running && !isSavedOrPaused,
        canEditMedia: !isSavedOrPaused,
        canDeleteFile: !running && !isSavedOrPaused,
        bannerSeverity: null,
        bannerText: '',
        bannerAction: null
      };
    }
  } else {
    access = {
      kind: isSavedOrPaused ? 'vm-saved' : running ? 'running' : 'none',
      isSavedOrPaused,
      canEditSlot: !running && !isSavedOrPaused,
      canEditMedia: false,
      canDeleteFile: false,
      bannerSeverity: null,
      bannerText: '',
      bannerAction: null
    };
  }

  const slotDisabled = !canWrite || !access.canEditSlot;
  const otherItems = items.filter((x) => x.id !== item.id);
  const slotForm = {
    controllerType: draft.controllerType,
    controllerNumber: draft.controllerNumber,
    location: draft.controllerLocation
  };
  const slotMeta = ensureSelectedStorageSlot(slotForm, generation, false, item.driveType, otherItems);
  draft.controllerType = slotForm.controllerType;
  draft.controllerNumber = slotForm.controllerNumber;
  draft.controllerLocation = slotForm.location;
  const slotDirty =
    !slotDisabled &&
    slotMeta.locs.length > 0 &&
    (slotForm.controllerType !== item.controllerType ||
      Number(slotForm.controllerNumber) !== Number(item.controllerNumber) ||
      Number(slotForm.location) !== Number(item.controllerLocation));

  const mediaLocked = !canWrite || !access.canEditMedia;
  const mediaState = !meta.isPhysical ? inspectSettingsMediaPathState(item, draft.mediaPath, { isLive }) : { valid: true, text: '' };
  const mediaDirty =
    !meta.isPhysical &&
    !mediaLocked &&
    String(draft.mediaPath || '').trim() !== String(item.path || '').trim();
  const mediaError = mediaDirty && !mediaState.valid;

  const isHardDisk = !meta.isPhysical && !meta.isDvd;
  const vhdMeta = normalizeVirtualDiskType(item);
  const isDifferencing = isHardDisk && vhdMeta.vhdType === 'Differencing';

  let parentDirty = false;
  let parentError = false;
  let parentInsp = null;
  let savedParentInsp = null;
  if (isDifferencing) {
    const draftChain = isLive && state
      ? getLiveStorageChainEntry(state, makeEditChainCacheKey(item.path, draft.parentPath, draft.ignoreParentId))
      : null;
    const savedChain = isLive && state
      ? getLiveStorageChainEntry(state, makeEditChainCacheKey(item.path, item.parentPath, false))
      : null;
    parentInsp = inspectParentDiskState(
      { parentPath: draft.parentPath, ignoreParentId: draft.ignoreParentId },
      { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath, isLive, liveChain: draftChain }
    );
    savedParentInsp = inspectParentDiskState(
      { parentPath: item.parentPath },
      { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath, isLive, liveChain: savedChain }
    );
    const nextParent = String(draft.parentPath || '').trim();
    const savedParent = String(item.parentPath || '').trim();
    parentDirty = Boolean(canWrite && access.canEditParentPath) && Boolean(nextParent) && (nextParent !== savedParent || Boolean(draft.ignoreParentId));
    parentError =
      Boolean(canWrite && access.canEditParentPath) &&
      nextParent !== savedParent &&
      (!nextParent ||
        parentInsp.loading ||
        parentInsp.uninspected ||
        parentInsp.severity === 'error' ||
        (Boolean(parentInsp.idMismatch) && !draft.ignoreParentId));
  }

  let resizeDirty = false;
  let resizeError = false;
  let resizeInsp = null;
  let typeDirty = false;
  if (isHardDisk && !isDifferencing) {
    resizeInsp = inspectStorageResizeState({
      item,
      targetGbText: draft.resizeGb,
      running,
      vm,
      items,
      access,
      isLive,
      liveResizeSafety
    });
    resizeDirty =
      !resizeInsp.sliderDisabled &&
      String(draft.resizeGb ?? '').trim() !== String(resizeInsp.curGb);
    resizeError = resizeDirty && !resizeInsp.canApply;
    typeDirty = Boolean(access.canChangeType) && draft.targetVhdType !== vhdMeta.vhdType;
  }

  const hasDirty = Boolean(slotDirty || mediaDirty || parentDirty || resizeDirty || typeDirty);
  const hasError = Boolean(mediaError || parentError || resizeError);
  return {
    meta,
    access,
    slotMeta,
    slotDisabled,
    slotDirty,
    mediaState,
    mediaDirty,
    mediaError,
    vhdMeta,
    isDifferencing,
    parentInsp,
    savedParentInsp,
    parentDirty,
    parentError,
    resizeInsp,
    resizeDirty,
    resizeError,
    typeDirty,
    canWrite,
    liveResizeSafety,
    hasDirty,
    hasError,
    canApply: canWrite && hasDirty && !hasError
  };
}

function renderStorageSettingsActionsHtml(canApply) {
  return `
    <button class="winui-btn" id="stSettingsBackBtn" type="button">${t('返回')}</button>
    <button class="winui-btn accent" id="stSettingsApplyBtn" type="button" ${canApply ? '' : 'disabled'}>${t('应用')}</button>
  `;
}

export function renderStorageSettingsSubpageHtml({
  state,
  vm,
  item,
  items,
  generation,
  running,
  isLive = false,
  renderSettingLabelHtml,
  setPageTabsTrailingAction = null
}) {
  const draft = ensureStorageSettingsDraft(state, vm, item);
  const st = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running, isLive, state });
  const {
    meta,
    access,
    canWrite,
    liveResizeSafety,
    slotMeta,
    slotDisabled,
    mediaState,
    mediaDirty,
    vhdMeta,
    isDifferencing,
    parentInsp,
    parentError,
    savedParentInsp,
    resizeInsp
  } = st;
  const unresolvedBannerHtml = renderUnresolvedStorageBannerHtml(state, vm?.id);
  const disabledReason = resolveStorageDisabledReason(access);
  const buildAccessBannerHtml = () => {
    if (!access?.bannerText || access.kind === 'none' || access.kind === 'running' || access.kind === 'vm-saved') {
      return '';
    }
    const actionDisabled = access.bannerAction?.id === 'stSetDismountHostBtn' && !canWrite;
    return renderStorageInlineBannerHtml({
      severity: access.bannerSeverity || 'warning',
      text: cleanStorageMessage(access.bannerText),
      actionHtml: access.bannerAction
        ? `<button class="winui-btn st-pinspect-fix-btn" id="${access.bannerAction.id}" type="button" ${actionDisabled ? 'disabled' : ''}>${access.bannerAction.label}</button>`
        : ''
    });
  };
  const isVhd = /\.vhd$/i.test(item.path || '');
  const actionBtnsHtml = renderStorageSettingsActionsHtml(st.canApply);
  const slotGridHtml = renderStorageSlotGridHtml({
    slotMeta,
    controllerType: draft.controllerType,
    controllerNumber: draft.controllerNumber,
    location: draft.controllerLocation,
    generation,
    typeAttr: 'data-st-set-ctrl-type',
    numberId: 'stSetCtrlNumberSelect',
    locationId: 'stSetCtrlLocationSelect',
    disabled: slotDisabled
  });

  if (meta.isPhysical) {
    setPageTabsTrailingAction?.(actionBtnsHtml, null);
    const staleBannerText = cleanStorageMessage(item.passthroughStatus) || t('物理直通引用已失效');
    const topNoticeHtml = item.isPassthroughStale
      ? renderStorageInlineBannerHtml({
          severity: 'warning',
          text: staleBannerText,
          actionHtml: `<button class="winui-btn st-pinspect-fix-btn" id="stSetRecheckPhysBtn" type="button">${t('重新检测')}</button>`
        })
      : '';

    return `
      <div class="dev-stack">
        ${unresolvedBannerHtml}
        ${topNoticeHtml}
        <div class="winui-card" style="margin-bottom:0;">
          ${slotGridHtml}
        </div>
      </div>
    `;
  }

  if (meta.isDvd) {
    setPageTabsTrailingAction?.(actionBtnsHtml, null);
    const deleteFileDisabled = !canWrite || !access.canDeleteFile;
    const canEditDvdMedia = canWrite && access?.canEditMedia !== false;
    const topNoticeHtml = buildAccessBannerHtml();
    const dvdPathLabelHtml = !canEditDvdMedia && disabledReason
      ? wrapDimmedLabelHtml(renderSettingLabelHtml(t('ISO 映像路径'), '', disabledReason), true)
      : wrapDimmedLabelHtml(`<span class="st-field-title">${t('ISO 映像路径')}</span>`, !canEditDvdMedia);
    const dvdDeleteTitleAttr = deleteFileDisabled && disabledReason
      ? ` title="${escapeDeviceHtml(disabledReason)}"`
      : '';

    return `
      <div class="dev-stack">
        ${unresolvedBannerHtml}
        ${topNoticeHtml}
        <div class="winui-card" style="margin-bottom:0;">
          <div class="st-field-stack ${canEditDvdMedia ? '' : 'is-row-disabled'}">
            <div class="st-field-head">
              ${dvdPathLabelHtml}
            </div>
            <div class="st-input-group">
              <input type="text" class="winui-textbox is-mono" id="stSetMediaInput" value="${escapeDeviceHtml(draft.mediaPath)}" placeholder="${t('D:\\ISO\\system.iso（可留空弹出介质）')}" ${canEditDvdMedia ? '' : 'disabled'} />
              <button class="winui-btn" id="stSetMediaBrowseBtn" type="button" ${canEditDvdMedia ? '' : 'disabled'}>${t('浏览')}</button>
              ${item.hasIsoMedia && canEditDvdMedia ? `<button class="winui-btn" id="stSetClearMediaBtn" type="button">${t('清空介质')}</button>` : ''}
            </div>
            <div id="stSetMediaInspectHost">${mediaDirty && mediaState.text ? renderStorageInlineBannerHtml(mediaState) : ''}</div>
          </div>
          ${slotGridHtml}
          ${item.hasIsoMedia
              ? `
                <div class="winui-card-row ${deleteFileDisabled ? 'is-row-disabled' : ''}">
                  <div class="setting-row-title" style="${deleteFileDisabled ? 'opacity:0.45;' : ''}">${t('彻底删除 ISO 文件')}</div>
                  <button class="winui-btn danger" id="stSetDeleteToggleBtn" type="button"${deleteFileDisabled ? ' disabled' : ''}${dvdDeleteTitleAttr}>${t('删除')}</button>
                </div>
              `
              : ''}
        </div>
      </div>
    `;
  }

  const activeTab = draft.activeTab === 'mount' ? 'mount' : 'disk';
  const isFixed = vhdMeta.vhdType === 'Fixed';
  const vmPowerLocked = access.kind === 'running' || access.kind === 'vm-saved';
  const parentChainBroken = savedParentInsp?.severity === 'error';
  const savedParentLocked =
    Boolean(savedParentInsp?.locked) ||
    (savedParentInsp?.severity === 'warning' && (savedParentInsp?.title === '父盘文件正被占用' || savedParentInsp?.title === t('父盘文件正被占用')));
  const hasSavedParent = Boolean(String(item.parentPath || '').trim());
  const chainComplete = hasSavedParent && !parentChainBroken && !savedParentLocked && (!isLive || savedParentInsp?.severity === 'success');
  const exportDisabled = !canWrite || !isDifferencing || !access.canExport || !chainComplete;
  const mergeDisabled = !canWrite || !isDifferencing || !access.canMerge || !chainComplete;
  const parentEditDisabled = !canWrite || !access.canEditParentPath;
  const mediaEditDisabled = !canWrite || !access.canEditMedia;
  const typeChangeDisabled = !canWrite || !access.canChangeType;
  const upgradeVhdxDisabled = !canWrite || !access.canUpgradeVhdx;

  const resizeNum = Math.max(1, Number.parseInt(String(draft.resizeGb || resizeInsp?.curGb || 128), 10) || 128);
  const capPos = getCapacityStopPos(resizeNum);
  const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
  const capEquiv = formatCapacityEquiv(resizeNum);
  const resizeDisabled = !canWrite || Boolean(resizeInsp?.sliderDisabled);
  const resizeSafetyMsg = cleanStorageMessage(liveResizeSafety?.data?.message ?? liveResizeSafety?.data?.Message ?? '');
  const resizeLockReason = !resizeDisabled || !canWrite || access.kind === 'loading'
    ? ''
    : (isLive && !liveResizeSafety?.data && !vmPowerLocked && access.kind === 'none')
      ? t('当前无法取得可调整的容量范围')
      : (resizeSafetyMsg || disabledReason);
  const compactDisabled = !canWrite || !access.canCompact || isFixed;
  const deleteFileDisabled = !canWrite || !access.canDeleteFile;

  const compactDescText = isFixed
    ? t('固定大小磁盘不支持压缩体积')
    : access.kind === 'host-mounted' && access.canCompact
      ? t('已在宿主机挂载，压缩将直接执行文件系统感知回收')
      : t('回收未分配空闲块以缩小宿主机磁盘文件体积');
  const compactDisabledReason = compactDisabled ? (isFixed ? t('固定大小磁盘不支持压缩体积') : disabledReason) : '';

  const exportDescText = (access.kind === 'loading' || chainComplete || vmPowerLocked)
    ? t('将整条父盘链与当前增量合成为新的独立虚拟磁盘文件，不改动现有差异链与父盘')
    : t('当前差异链未验证完整，暂不支持导出完整磁盘');
  const exportDisabledReason = exportDisabled
    ? (vmPowerLocked ? disabledReason : (!chainComplete ? exportDescText : disabledReason))
    : '';

  const mergeDescText = (access.kind === 'loading' || chainComplete || vmPowerLocked)
    ? t('将增量写入所选父盘并清理已并入的差异磁盘，同时自动切换当前磁盘挂载路径')
    : t('当前差异链未验证完整，暂不支持合并操作');
  const mergeDisabledReason = mergeDisabled
    ? (vmPowerLocked ? disabledReason : (!chainComplete ? mergeDescText : disabledReason))
    : '';

  const topNoticeHtml = buildAccessBannerHtml();

  const settingsTabsHtml = renderPivotTrackHtml(
    `
      <button
        class="st-pivot-btn ${activeTab === 'disk' ? 'active' : ''}"
        data-st-settings-tab="disk"
        type="button"
        role="tab"
        aria-selected="${activeTab === 'disk'}"
      >
        <span class="fi" style="font-size:15px;">&#xE90F;</span>
        <span>${t('编辑')}</span>
      </button>
      <button
        class="st-pivot-btn ${activeTab === 'mount' ? 'active' : ''}"
        data-st-settings-tab="mount"
        type="button"
        role="tab"
        aria-selected="${activeTab === 'mount'}"
      >
        <span class="fi" style="font-size:15px;">&#xE71B;</span>
        <span>${t('路径')}</span>
      </button>
    `,
    actionBtnsHtml,
    { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction }
  );

  const deleteDiskTitleAttr = deleteFileDisabled && disabledReason
    ? ` title="${escapeDeviceHtml(disabledReason)}"`
    : '';
  const deleteDiskSectionHtml = `
    <div class="winui-card-row ${deleteFileDisabled ? 'is-row-disabled' : ''}">
      <div class="setting-row-title" style="${deleteFileDisabled ? 'opacity:0.45;' : ''}">${t('彻底删除磁盘文件')}</div>
      <button class="winui-btn danger" id="stSetDeleteToggleBtn" type="button"${deleteFileDisabled ? ' disabled' : ''}${deleteDiskTitleAttr}>${t('删除')}</button>
    </div>
  `;

  const activeChainNodes =
    isDifferencing && !parentError && Array.isArray(parentInsp?.chain) && parentInsp.chain.length >= 2
      ? parentInsp.chain
      : isDifferencing && Array.isArray(savedParentInsp?.chain) && savedParentInsp.chain.length >= 2
        ? savedParentInsp.chain
        : [];
  const mergeAncestors = activeChainNodes.slice(1).map((node, idx) => ({
    depth: idx + 1,
    name: node.name || tf('父盘 {0}', idx + 1),
    path: node.path || node.name || ''
  }));
  if (isDifferencing && mergeAncestors.length === 0) {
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
  draft.mergeDepth = selectedMergeDepth;
  const selectedMergeAncestor = mergeAncestors[selectedMergeDepth - 1] || mergeAncestors[0];
  const exportPathTrimmed = String(draft.exportPath || '').trim();
  const exportPathState = exportPathTrimmed ? inspectCreateDiskPathState(exportPathTrimmed, { items, isLive }) : null;
  const exportPathValid = canWrite && Boolean(exportPathTrimmed) && !exportPathState;

  const diskToolsCardHtml = isDifferencing
    ? `
      <div class="winui-card" style="margin-bottom:0;">
        <div class="st-field-stack ${parentEditDisabled ? 'is-row-disabled' : ''}">
          <div class="st-field-head">
            ${wrapDimmedLabelHtml(
              renderSettingLabelHtml(
                t('父盘路径'),
                t('重新定位差异磁盘父盘。容量与扇区格式由父盘继承，如需调整容量请先导出完整磁盘或合并到父盘。'),
                parentEditDisabled ? disabledReason : ''
              ),
              parentEditDisabled
            )}
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stSetParentInput" value="${escapeDeviceHtml(draft.parentPath)}" placeholder="${t('输入父盘路径 (.vhd / .vhdx)')}" ${parentEditDisabled ? 'disabled' : ''} />
            <button class="winui-btn" id="stSetParentBrowseBtn" type="button" ${parentEditDisabled ? 'disabled' : ''}>${t('浏览')}</button>
          </div>
          <div id="stSetParentInspectHost">${access.kind === 'running' || access.kind === 'vm-saved' ? '' : renderParentInspectHtml({ parentPath: draft.parentPath, newDiskPath: item.path, ignoreParentId: draft.ignoreParentId }, { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath, isLive, liveChain: isLive ? getLiveStorageChainEntry(state, makeEditChainCacheKey(item.path, draft.parentPath, draft.ignoreParentId)) : null, forceDisabled: parentEditDisabled })}</div>
        </div>
        <div class="winui-card-row ${exportDisabled ? 'is-row-disabled' : ''}">
          ${wrapDimmedLabelHtml(renderSettingLabelHtml(t('导出完整磁盘'), exportDescText, exportDisabledReason), exportDisabled)}
          <button class="winui-btn" id="stSetExportToggleBtn" type="button" ${exportDisabled ? 'disabled' : ''}>${t('导出')}</button>
        </div>
        ${draft.exportOpen && !exportDisabled
            ? `
              <div class="st-field-stack" style="background:var(--SubtleFillColorTertiaryBrush);">
                <div class="st-field-head">
                  <span class="st-field-title">${t('导出目标路径')}</span>
                </div>
                <div class="st-input-group">
                  <input type="text" class="winui-textbox is-mono" id="stSetExportPathInput" value="${escapeDeviceHtml(draft.exportPath)}" placeholder="D:\\Hyper-V\\Virtual Hard Disks\\exported_full.vhdx" />
                  <button class="winui-btn" id="stSetExportBrowseBtn" type="button">${t('浏览')}</button>
                </div>
                <div id="stSetExportInspectHost">${exportPathState ? renderStorageInlineBannerHtml(exportPathState) : ''}</div>
                <div style="display:flex;align-items:center;justify-content:flex-end;gap:8px;margin-top:4px;">
                  <button class="winui-btn" id="stSetExportCancelBtn" type="button">${t('取消')}</button>
                  <button class="winui-btn accent" id="stSetExportConfirmBtn" type="button" ${exportPathValid ? '' : 'disabled'}>${t('开始导出')}</button>
                </div>
              </div>
            `
            : ''}
        <div class="winui-card-row ${mergeDisabled ? 'is-row-disabled' : ''}">
          ${wrapDimmedLabelHtml(renderSettingLabelHtml(t('合并到父盘'), mergeDescText, mergeDisabledReason), mergeDisabled)}
          <button class="winui-btn" id="stSetMergeBtn" type="button" ${mergeDisabled ? 'disabled' : ''}>${t('合并')}</button>
        </div>
        ${draft.mergeConfirm && !mergeDisabled
            ? `
              <div class="st-field-stack" style="background:var(--SubtleFillColorTertiaryBrush);">
                <div class="st-mchain-list" role="radiogroup" aria-label="${t('选择合并目标父盘')}">
                  <div class="st-mchain-node">
                    <div class="st-mchain-rail">
                      <span class="st-mchain-dot is-source"></span>
                      <span class="st-mchain-line is-active"></span>
                    </div>
                    <div class="st-mchain-card is-source" title="${escapeDeviceHtml(item.path || '')}">
                      <div class="st-mchain-main">
                        <span class="st-mchain-badge">${t('当前')}</span>
                        <span class="st-mchain-name">${escapeDeviceHtml(t(item.displayName))}</span>
                      </div>
                    </div>
                  </div>
                  ${mergeAncestors
                    .map((anc, idx) => {
                      const d = anc.depth;
                      const isTarget = d === selectedMergeDepth;
                      const isPassThrough = d < selectedMergeDepth;
                      const isLast = idx === mergeAncestors.length - 1;
                      const stateCls = isTarget ? 'is-target' : isPassThrough ? 'is-passthrough' : 'is-untouched';
                      const dotCls = isTarget ? 'is-target' : isPassThrough ? 'is-passthrough' : '';
                      const lineCls = d < selectedMergeDepth ? 'is-active' : 'is-dim';
                      const statusText = isTarget ? t('写入目标') : isPassThrough ? t('并入') : '';
                      const badgeText = isLast && mergeAncestors.length > 1 ? t('根父盘') : tf('深度 {0}', d);
                      return `
                        <div class="st-mchain-node">
                          <div class="st-mchain-rail">
                            <span class="st-mchain-dot ${dotCls}"></span>
                            ${isLast ? '' : `<span class="st-mchain-line ${lineCls}"></span>`}
                          </div>
                          <button
                            type="button"
                            class="st-mchain-card ${stateCls}"
                            data-st-merge-depth="${d}"
                            title="${escapeDeviceHtml(anc.path)}"
                            role="radio"
                            aria-checked="${isTarget}"
                          >
                            <div class="st-mchain-main">
                              <span class="st-mchain-badge">${badgeText}</span>
                              <span class="st-mchain-name">${escapeDeviceHtml(anc.name)}</span>
                            </div>
                            ${statusText ? `<span class="st-mchain-status">${statusText}</span>` : ''}
                          </button>
                        </div>
                      `;
                    })
                    .join('')}
                </div>
                ${renderStorageInlineBannerHtml({
                  severity: 'warning',
                  text: tf('将改写“{0}”并删除原差异磁盘，完成后自动切换磁盘路径', selectedMergeAncestor?.name || ''),
                  actionHtml: `
                    <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                      <button class="winui-btn st-pinspect-fix-btn" id="stSetMergeCancelBtn" type="button">${t('取消')}</button>
                      <button class="winui-btn danger st-pinspect-fix-btn" id="stSetMergeConfirmBtn" type="button" ${mergeDisabled ? 'disabled' : ''}>${t('确认合并')}</button>
                    </div>
                  `
                })}
              </div>
            `
            : ''}
        <div class="winui-card-row ${compactDisabled ? 'is-row-disabled' : ''}">
          ${wrapDimmedLabelHtml(renderSettingLabelHtml(t('释放空间'), compactDescText, compactDisabledReason), compactDisabled)}
          <button class="winui-btn" id="stSetCompactBtn" type="button" ${compactDisabled ? 'disabled' : ''}>${t('压缩')}</button>
        </div>
        ${deleteDiskSectionHtml}
      </div>
    `
    : `
      <div class="winui-card" style="margin-bottom:0;">
        <div class="st-slider-block ${resizeDisabled ? 'is-row-disabled' : ''}">
          <div class="energy-card-head">
            ${wrapDimmedLabelHtml(
              renderSettingLabelHtml(
                t('修改容量'),
                t('自动检测分区末尾与安全收缩下限，.vhd 不支持收缩，SCSI .vhdx 支持联机扩展'),
                resizeLockReason
              ),
              resizeDisabled
            )}
            <div class="energy-val-inline" style="${resizeDisabled ? 'opacity:0.45;' : ''}">
              <input
                type="text"
                class="energy-num-input compact-num"
                id="stSetResizeInput"
                value="${escapeDeviceHtml(draft.resizeGb)}"
                style="width:${Math.max(2, String(draft.resizeGb || '0').length + 0.5)}ch;"
                ${resizeDisabled ? 'disabled' : ''}
              />
              <span class="energy-num-unit">GiB</span>
            </div>
          </div>
          ${renderEnergySliderTrackHtml({
            id: 'stSetResizeSlider',
            max: ST_CAPACITY_STOPS.length - 1,
            value: Math.round(capPos),
            ratio: capRatio,
            tooltipText: `${resizeNum} GiB${capEquiv}`,
            tooltipId: 'stSetResizeTooltip',
            disabled: resizeDisabled
          })}
          <div id="stSetResizeInspectHost">${resizeInsp.text ? renderStorageInlineBannerHtml({ severity: resizeInsp.severity || 'info', text: resizeInsp.text }) : ''}</div>
        </div>
        <div class="winui-card-row ${typeChangeDisabled ? 'is-row-disabled' : ''}">
          ${wrapDimmedLabelHtml(
            renderSettingLabelHtml(
              t('修改类型'),
              t('动态扩展按需分配空间，固定大小一次性预分配全部空间'),
              typeChangeDisabled ? disabledReason : ''
            ),
            typeChangeDisabled
          )}
          <div class="isa-pill-track inline-width" role="tablist">
            <button class="isa-pill-btn ${draft.targetVhdType === 'Dynamic' ? 'active' : ''}" data-st-set-vhdtype="Dynamic" type="button" ${typeChangeDisabled ? 'disabled' : ''}>${t('动态扩展')}</button>
            <button class="isa-pill-btn ${draft.targetVhdType === 'Fixed' ? 'active' : ''}" data-st-set-vhdtype="Fixed" type="button" ${typeChangeDisabled ? 'disabled' : ''}>${t('固定大小')}</button>
          </div>
        </div>
        <div class="winui-card-row ${compactDisabled ? 'is-row-disabled' : ''}">
          ${wrapDimmedLabelHtml(renderSettingLabelHtml(t('释放空间'), compactDescText, compactDisabledReason), compactDisabled)}
          <button class="winui-btn" id="stSetCompactBtn" type="button" ${compactDisabled ? 'disabled' : ''}>${t('压缩')}</button>
        </div>
        ${isVhd
            ? `
              <div class="winui-card-row ${upgradeVhdxDisabled ? 'is-row-disabled' : ''}">
                ${wrapDimmedLabelHtml(
                  renderSettingLabelHtml(
                    t('升级为 VHDX 格式'),
                    t('转换为 .vhdx 容器以突破 2040 GB 容量限制并启用日志保护'),
                    upgradeVhdxDisabled ? disabledReason : ''
                  ),
                  upgradeVhdxDisabled
                )}
                <button class="winui-btn" id="stSetUpgradeVhdxBtn" type="button" ${upgradeVhdxDisabled ? 'disabled' : ''}>${t('转换格式')}</button>
              </div>
            `
            : ''}
        ${deleteDiskSectionHtml}
      </div>
    `;

  const diskPathLabelHtml = mediaEditDisabled && disabledReason
    ? wrapDimmedLabelHtml(renderSettingLabelHtml(t('磁盘文件路径'), '', disabledReason), true)
    : wrapDimmedLabelHtml(`<span class="st-field-title">${t('磁盘文件路径')}</span>`, mediaEditDisabled);
  const mountSettingsCardHtml = `
    <div class="winui-card" style="margin-bottom:0;">
      <div class="st-field-stack ${mediaEditDisabled ? 'is-row-disabled' : ''}">
        <div class="st-field-head">
          ${diskPathLabelHtml}
        </div>
        <div class="st-input-group">
          <input type="text" class="winui-textbox is-mono" id="stSetMediaInput" value="${escapeDeviceHtml(draft.mediaPath)}" placeholder="${t('输入 .vhd / .vhdx 路径')}" ${mediaEditDisabled ? 'disabled' : ''} />
          <button class="winui-btn" id="stSetMediaBrowseBtn" type="button" ${mediaEditDisabled ? 'disabled' : ''}>${t('浏览')}</button>
        </div>
        <div id="stSetMediaInspectHost">${mediaDirty && mediaState.text ? renderStorageInlineBannerHtml(mediaState) : ''}</div>
      </div>
      ${slotGridHtml}
    </div>
  `;

  return `
    <div class="dev-stack">
      ${unresolvedBannerHtml}
      ${settingsTabsHtml}
      ${topNoticeHtml}
      ${activeTab === 'disk' ? diskToolsCardHtml : mountSettingsCardHtml}
    </div>
  `;
}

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
        showNotice?.(tf('已应用“{0}”设置', currentItem.displayName));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        if (unresolvedMsg) {
          rerender();
          showNotice?.(unresolvedMsg, 'error');
        } else {
          if (btn) btn.disabled = false;
          showNotice?.(err?.message || tf('应用“{0}”设置失败', item.displayName), 'error');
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
          showNotice?.(tf('已应用“{0}”设置', item.displayName));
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
    showNotice?.(usedForceParent ? tf('已忽略父盘 ID 并连接到“{0}”', formatStorageFileName(nextParent)) : tf('已应用“{0}”设置', item.displayName));
  });

  host.querySelector('#stSetRecheckPhysBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && ctx.serverAdapter) {
      try {
        await ctx.serverAdapter.findStalePassthroughDisks(vm.id);
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.(t('已重新校验物理直通状态'));
      } catch (err) {
        showNotice?.(err?.message || t('校验物理直通状态失败'), 'error');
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
    showNotice?.(t('已重新校验物理直通状态'));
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
        showNotice?.(t('已卸载宿主机挂载'));
      } catch (err) {
        const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
        if (unresolvedMsg) {
          rerender();
          showNotice?.(unresolvedMsg, 'error');
        } else {
          showNotice?.(err?.message || t('卸载宿主机挂载失败'), 'error');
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
        showNotice?.(tf('已导出虚拟磁盘：{0}', outPath));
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
        showNotice?.(tf('已导出虚拟磁盘：{0}', outPath));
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
        showNotice?.(tf('已合并至“{0}”，已清理原差异磁盘并切换挂载路径', targetName));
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
    const equiv = validNum ? formatCapacityEquiv(safeNum) : '';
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
        showNotice?.(tf('“{0}”压缩完成', item.displayName));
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
        showNotice?.(isAlreadyAttached ? tf('“{0}”原地压缩完成（已保留宿主机挂载）', item.displayName) : tf('“{0}”压缩完成', item.displayName));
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
        showNotice?.(t('已升级为 VHDX 格式'));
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
        showNotice?.(tf('已升级为 VHDX 格式：{0}', item.displayName));
      }
    });
  });

  const syncMediaSection = () => {
    const isDirty = String(draft.mediaPath || '').trim() !== String(item.path || '').trim();
    const mState = inspectSettingsMediaPathState(item, draft.mediaPath, { isLive });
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
          showNotice?.(isDvdItem ? t('已彻底删除 ISO 文件') : t('已彻底删除磁盘文件'));
        } catch (err) {
          const unresolvedMsg = recordVmUnresolvedStorageChangeIfNeeded(state, vm.id, err);
          if (unresolvedMsg) {
            rerender();
            showNotice?.(unresolvedMsg, 'error');
          } else {
            showNotice?.(err?.message || t('删除磁盘文件失败'), 'error');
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
          ? tf('已彻底删除 ISO 文件：{0}', removedPath)
          : tf('已彻底删除磁盘文件：{0}', removedPath)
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
