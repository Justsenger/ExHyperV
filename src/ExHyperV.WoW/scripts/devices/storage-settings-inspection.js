import {
  cleanStorageMessage,
  ensureSelectedStorageSlot,
  getStorageItemStableKey,
  hasVmUnresolvedStorageChange,
  inferVirtualDiskLockFromPath,
  inspectParentDiskState,
  isAbsoluteStoragePath,
  mapLiveDiskInspectionToAccess,
  normalizeCoreLayoutMode,
  normalizeVirtualDiskType,
  parseStorageSizeGiB,
  resolveStorageTypeMeta,
  resolveVirtualDiskLockInfo,
  resolveVmStoragePowerState
} from './storage-helpers.js';
import { isAttachedAncestor, isAttachedDisk } from './storage-model.js';
import { diskConflictError, duplicateDiskError } from './storage-path-inspection.js';
import { t, tf } from '../i18n.js';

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

function inspectSettingsMediaPathState(item, pathStr, { isLive = false, items = [] } = {}) {
  if (item.driveType === 'HardDisk' && isAttachedDisk(pathStr, items, item)) return duplicateDiskError();
  if (item.driveType === 'HardDisk' && isAttachedAncestor(pathStr, items, item)) return diskConflictError();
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
  const mediaState = !meta.isPhysical ? inspectSettingsMediaPathState(item, draft.mediaPath, { isLive, items }) : { valid: true, text: '' };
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
  const maintenanceDirty = parentDirty || resizeDirty || typeDirty;
  const hasError = Boolean(mediaError || parentError || resizeError || (mediaDirty && maintenanceDirty));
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

export { computeStorageSettingsApplyState, getLiveStorageInspectCache, inspectStorageResizeState, inspectSettingsMediaPathState, resolveStorageDisabledReason, wrapDimmedLabelHtml };
