import { renderGpuDeployment } from './gpu-deployment.js';
import { getVmExpectedLinuxArch, inspectLocalBundlePathOnly, inspectLocalLinuxPvBundle } from './gpu-linux-bundle.js';
import {
  createDefaultGpuQuota,
  formatGpuQuotaListSummary,
  getSavedGpuQuota,
  hasActiveGpuQuota,
  inspectGpuQuotaExtension,
  normalizeGpuQuota,
  renderGpuQuotaSubpage,
  resolveGpuQuotaAdapterKey,
  setSavedGpuQuota
} from './gpu-quota.js';
import { renderGpuSelection } from './gpu-selection.js';
import { escapeDeviceHtml, fitAttachedDevices, formatStorageFileName, withFreshVmContext } from './shared.js';
import { t, tf, tk } from '../i18n.js';
import { isUmaSharedVram } from '../vm-conditions.js';

function resolveManu(g) {
  if (g.manu) return g.manu;
  const n = (g.name || '').toUpperCase();
  if (n.includes('NVIDIA') || n.includes('GEFORCE') || n.includes('RTX') || n.includes('GTX') || n.includes('QUADRO') || n.includes('TESLA')) return 'NVIDIA';
  if (n.includes('AMD') || n.includes('RADEON')) return 'AMD';
  if (n.includes('INTEL') || n.includes('ARC') || n.includes('IRIS') || n.includes('UHD')) return 'Intel';
  if (n.includes('QUALCOMM') || n.includes('ADRENO') || n.includes('HEXAGON') || n.includes('SNAPDRAGON')) return 'Qualcomm Incorporated';
  if (n.includes('LISUAN') || n.includes('砺算')) return 'Lisuan';
  if (n.includes('MOORE') || n.includes('MTT') || n.includes('摩尔线程')) return 'Moore Threads';
  if (n.includes('GLENFLY') || n.includes('ARISE') || n.includes('格兰菲')) return 'Glenfly';
  if (n.includes('ZHAOXIN') || n.includes('兆芯')) return 'Zhaoxin';
  if (n.includes('INNOSILICON') || n.includes('FANTASY') || n.includes('芯动')) return 'Innosilicon';
  if (n.includes('MATROX')) return 'Matrox';
  return '';
}

function resolveVendor(g) {
  return g.vendor || resolveManu(g);
}

function resolveGpuVendorKey(g) {
  const manu = (resolveManu(g) || '').toUpperCase();
  const name = (g.name || '').toLowerCase();
  if (manu.includes('NVIDIA') || name.includes('nvidia') || name.includes('geforce') || name.includes('rtx') || name.includes('gtx') || name.includes('quadro') || name.includes('tesla')) {
    return 'nvidia';
  }
  if (manu.includes('AMD') || manu.includes('ADVANCED') || name.includes('radeon') || name.includes('amd')) {
    return 'amd';
  }
  if (manu.includes('QUALCOMM') || name.includes('qualcomm') || name.includes('adreno') || name.includes('hexagon') || name.includes('snapdragon')) {
    return 'qualcomm';
  }
  if (manu.includes('INTEL') || name.includes('intel')) {
    return 'intel';
  }
  if (manu.includes('LISUAN') || manu.includes('砺算') || name.includes('lisuan') || name.includes('砺算')) {
    return 'lisuan';
  }
  if (manu.includes('MOORE') || manu.includes('摩尔') || name.includes('moore') || name.includes('mtt ') || name.includes('摩尔')) {
    return 'moore-threads';
  }
  if (manu.includes('GLENFLY') || manu.includes('格兰菲') || name.includes('glenfly') || name.includes('arise') || name.includes('格兰菲')) {
    return 'glenfly';
  }
  if (manu.includes('ZHAOXIN') || manu.includes('兆芯') || name.includes('zhaoxin') || name.includes('兆芯')) {
    return 'zhaoxin';
  }
  if (manu.includes('INNOSILICON') || manu.includes('芯动') || name.includes('innosilicon') || name.includes('fantasy') || name.includes('芯动')) {
    return 'innosilicon';
  }
  if (manu.includes('MATROX') || name.includes('matrox')) {
    return 'matrox';
  }
  return 'generic';
}

function renderGpuIconBadgeHtml(g, size = 38) {
  const vendorKey = resolveGpuVendorKey(g);
  const vectorPath = `/ui-design/gpu/${vendorKey}.svg`;
  return `<div class="dev-gpu-vector-box dev-gpu-vector-box--${vendorKey}" style="width:${size}px;height:${size}px;"><img src="${vectorPath}" alt="" draggable="false" /></div>`;
}

function renderUpdateIconSvg(size = 15) {
  return `<span class="fi" style="font-size:${size}px;" aria-hidden="true">&#xE898;</span>`;
}

function normalizeGpuDeviceTitle(name, isNpu) {
  const trimmed = String(name || '').trim();
  if (!trimmed || trimmed.toLowerCase() === 'unknown device') {
    return isNpu ? 'NPU' : 'GPU';
  }
  return trimmed;
}

function normalizeGpuPartitionOsType(raw) {
  const s = String(raw ?? '').trim();
  const map = {
    '0': 'Unknown',
    Unknown: 'Unknown',
    '1': 'Windows',
    Windows: 'Windows',
    '2': 'Linux',
    Linux: 'Linux',
    '3': 'EFI',
    EFI: 'EFI',
    '4': 'Other',
    Other: 'Other'
  };
  return map[s] || s || 'Other';
}

function formatGpuPartitionSize(p) {
  const rawBytes = p?.sizeInBytes ?? p?.SizeInBytes;
  const rawGiB = p?.sizeGiB ?? p?.SizeGiB;
  let gib = NaN;
  if (rawBytes != null && rawBytes !== '' && Number.isFinite(Number(rawBytes))) {
    const b = Number(rawBytes);
    if (b <= 0) return '0 B';
    gib = b / 1073741824;
  } else if (rawGiB != null && rawGiB !== '' && Number.isFinite(Number(rawGiB))) {
    gib = Number(rawGiB);
    if (gib <= 0) return '0 B';
  }
  if (!Number.isFinite(gib)) return '--';
  if (gib >= 1024) return `${(gib / 1024).toFixed(1)} TB`;
  if (gib >= 1) return `${gib.toFixed(1)} GB`;
  const mib = gib * 1024;
  if (mib >= 1) return `${mib.toFixed(1).replace(/\.0$/, mib < 10 ? '.0' : '')} MB`;
  return `${Math.max(1, Math.round(mib * 1024))} KB`;
}

function resolveGpuDeployFailureSummary(stateName, rawText, outcomeUnknown) {
  if (outcomeUnknown) return t('无法确认是否成功，请刷新查看');
  if (stateName === 'CleanupRequired') return t('部分文件未清理完毕');
  if (stateName === 'Cancelled') return t('部署已取消');
  const text = String(rawText || '');
  if (/REPOSITORY_MISSING|FileRepository\s*不存在|FileRepository\s+was\s+not\s+found/i.test(text)) {
    return t('找不到宿主机驱动目录，无法安装');
  }
  if (/REPARSE_POINT|重解析点|MERGED_REFERENCE_UNSAFE|越界|outside\s+DriverStore|DriverStore\s*之外/i.test(text)) {
    return t('宿主机驱动目录异常，已停止安装');
  }
  if (/PRIMARY_PACKAGE_INVALID/i.test(text)) {
    return t('未找到该显卡的宿主机驱动，请先重装驱动');
  }
  if (/磁盘空间不足|空间不足|0x80070070|0x80070027|not\s+enough\s+space|disk\s+is\s+full/i.test(text)) {
    return t('虚拟机磁盘空间不足，无法安装驱动');
  }
  if (/未能在任何硬盘上识别到有效分区|NoPartFound/i.test(text)) {
    return t('未找到可用的系统分区');
  }
  if (/\[GPU Partition\]|所选分区不可用|不是支持的\s*Windows\s*系统分区|磁盘身份|映像文件身份|分区身份/i.test(text)) {
    return t('所选分区已失效，请重新尝试');
  }
  if (/下载部署包失败|获取在线部署包失败|在线发布/i.test(text)) {
    return t('驱动包下载失败');
  }
  if (/SHA-256|ELF64|manifest\.json|校验失败|压缩包|部署包(?:缺少|包含|架构|清单|预编译)/i.test(text)) {
    return t('驱动包校验失败');
  }
  if (/Linux\s*用户态运行库|伴随驱动包|同名内容冲突|缺少映射文件|Linux\s*映射项/i.test(text)) {
    return t('驱动光盘生成失败');
  }
  if (/挂载.*光盘|光驱|MountLinuxIso|MountIso/i.test(text)) {
    return t('驱动光盘挂载失败');
  }
  if (/注入失败|DriverStore|写入|拒绝访问|Access\s+is\s+denied/i.test(text)) {
    return t('驱动文件写入失败');
  }
  return stateName === 'Failed' ? t('驱动安装失败') : t('状态提示');
}

function normalizeGpuDeployState(raw) {
  const s = String(raw ?? '').trim();
  const map = {
    '0': 'Created',
    Created: 'Created',
    '1': 'Running',
    Running: 'Running',
    '2': 'WaitingForDecision',
    WaitingForDecision: 'WaitingForDecision',
    '3': 'Completed',
    Completed: 'Completed',
    '4': 'Failed',
    Failed: 'Failed',
    '5': 'Cancelled',
    Cancelled: 'Cancelled',
    '6': 'CleanupRequired',
    CleanupRequired: 'CleanupRequired'
  };
  return map[s] || s;
}

function getGuestSetupCommand(snap) {
  return String(snap?.guestSetupCommand ?? snap?.GuestSetupCommand ?? '').trim();
}

function hasGpuAllowedAction(snap, name, numVal) {
  const actions = snap?.allowedActions ?? snap?.AllowedActions;
  if (!Array.isArray(actions)) return false;
  return actions.some((a) => a === name || a === numVal || String(a) === String(numVal));
}

function isEligibleGpuPartition(p) {
  return Boolean(p && !p.locked && (p.osType === 'Windows' || p.osType === 'Linux'));
}

function resolveDeviceMemoryDisplay(g) {
  const isNpu = String(g?.deviceKind || '').toLowerCase() === 'npu';
  const rawDedicated = String(g?.memoryText || '').replace(/,/g, '').trim();
  const rawShared = String(g?.sharedMemoryText || '').replace(/,/g, '').trim();
  if (isNpu) {
    const val = rawShared || (rawDedicated && rawDedicated !== '--' ? rawDedicated : '--');
    return { title: t('共享内存'), value: val, copy: val !== '--' ? val : '' };
  }
  const dedicatedBytes = Number(g?.dedicatedMemoryBytes ?? g?.dedicatedBytes ?? g?.memoryBytes);
  const m = rawDedicated.match(/^([\d.]+)\s*(TB|TiB|GB|GiB|MB|MiB)$/i);
  let dedicatedMib = 0;
  if (m) {
    const n = parseFloat(m[1]) || 0;
    const u = m[2].toUpperCase();
    dedicatedMib = u.startsWith('T') ? n * 1024 * 1024 : u.startsWith('G') ? n * 1024 : n;
  }
  const isUma = isUmaSharedVram({ dedicatedBytes, dedicatedMiB: dedicatedMib });
  const val = isUma && rawShared && rawShared !== '--'
    ? rawShared
    : (rawDedicated && rawDedicated !== '--' ? rawDedicated : (rawShared || '--'));
  return { title: t('显存'), value: val, copy: val !== '--' ? val : '' };
}

function normalizeWowGpuKey(raw) {
  let s = String(raw || '').trim().toUpperCase();
  if (s.startsWith('\\\\?\\')) s = s.slice(4);
  const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
  if (brace >= 0) s = s.slice(0, brace);
  return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
}

function resolveGpuDriverDisplay(g, hostGpus, gpuDriverMismatch, isLive = false) {
  const targetKey = normalizeWowGpuKey(g.instanceId);
  const matchedHost = targetKey
    ? (hostGpus || []).find((h) => h.instanceId && normalizeWowGpuKey(h.instanceId) === targetKey)
    : null;
  const rawGuest = typeof g.guestDriverVersion === 'string'
    ? g.guestDriverVersion.trim()
    : (typeof g.driverVersion === 'string' ? g.driverVersion.trim() : '');
  const hasRecordedGuest = Boolean(rawGuest && rawGuest !== '--' && rawGuest !== '未部署' && rawGuest !== t('未部署'));
  const matchedHostVer =
    typeof matchedHost?.driverVersion === 'string' && matchedHost.driverVersion.trim() && matchedHost.driverVersion.trim() !== '--'
      ? matchedHost.driverVersion.trim()
      : (typeof g.hostDriverVersion === 'string' && g.hostDriverVersion.trim() && g.hostDriverVersion.trim() !== '--'
        ? g.hostDriverVersion.trim()
        : '');
  const guestDriver = hasRecordedGuest ? rawGuest : '--';
  const hostDriver = matchedHostVer || (hasRecordedGuest ? rawGuest : '');
  const isGpu = String(g.deviceKind || 'gpu').toLowerCase() === 'gpu';
  const cardMismatch = Boolean(g.hasDriverUpdate && (!isGpu || matchedHostVer)) ||
    Boolean(matchedHostVer && (!hasRecordedGuest || matchedHostVer !== rawGuest));
  const hasDriverUpdate = isLive
    ? cardMismatch
    : Boolean(cardMismatch || (gpuDriverMismatch && Boolean(hostDriver)));
  const driverText = hasDriverUpdate && hostDriver ? tf('{0}（宿主机 {1}）', guestDriver, hostDriver) : guestDriver;
  return {
    guestDriver,
    hasRecordedGuest,
    hostDriver,
    hasDriverUpdate,
    canRedeploy: !hasDriverUpdate && Boolean(targetKey && targetKey !== '--' &&
      (isGpu || (hasRecordedGuest && matchedHostVer && matchedHostVer === rawGuest))),
    driverText,
    copyValue: hasRecordedGuest ? rawGuest : ''
  };
}

function markVmGpuDriversDeployed(assigns, hostGpus) {
  (assigns || []).forEach((item) => {
    const targetKey = normalizeWowGpuKey(item.instanceId);
    const matchedHost = targetKey
      ? (hostGpus || []).find((h) => h.instanceId && normalizeWowGpuKey(h.instanceId) === targetKey)
      : null;
    if (matchedHost?.driverVersion) {
      item.driverVersion = matchedHost.driverVersion;
      item.guestDriverVersion = matchedHost.driverVersion;
    }
  });
}

function renderAddGpuRowCardHtml(isEmpty = false, isNpu = false) {
  const label = isNpu ? t('添加 NPU') : t('添加 GPU');
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="gpuOpenSelectBtn" type="button">
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${label}</div>
        </div>
      </div>
    </button>
  `;
}

function getDriverStepLabel(deployMode) {
  return deployMode === 'update-drivers' ? tk('升级驱动') : tk('安装驱动');
}

function getDeployStepsForMode(deployMode, targetOs, bundleSource = 'online', isNpu = false, hasQuotaStep = false) {
  const assignStep = isNpu ? tk('添加 NPU') : tk('添加 GPU');
  if (deployMode === 'apply-quota') {
    return [tk('关闭虚拟机'), tk('选择分区'), tk('应用 GPU 配额')];
  }
  if (deployMode === 'remove-quota') {
    return [tk('关闭虚拟机'), tk('选择分区'), tk('移除 GPU 配额')];
  }
  if (deployMode === 'assign-only') {
    return [tk('参数调整'), assignStep];
  }
  const baseSteps =
    deployMode === 'update-drivers'
      ? [tk('关闭虚拟机'), tk('选择分区')]
      : [tk('关闭虚拟机'), tk('参数调整'), assignStep, tk('选择分区')];
  if (targetOs === 'windows') {
    return !isNpu && hasQuotaStep
      ? [...baseSteps, getDriverStepLabel(deployMode), tk('应用 GPU 配额')]
      : [...baseSteps, getDriverStepLabel(deployMode)];
  }
  if (targetOs === 'linux') {
    return bundleSource === 'local'
      ? [...baseSteps, tk('选择部署包'), tk('合成驱动'), tk('挂载光盘')]
      : [...baseSteps, tk('选择部署包'), tk('下载驱动'), tk('合成驱动'), tk('挂载光盘')];
  }
  return baseSteps;
}

function getDeployActiveStepIdx(deployMode, decision, simIdx, targetOs, bundleSource = 'online', isNpu = false, hasQuotaStep = false) {
  const steps = getDeployStepsForMode(deployMode, targetOs, bundleSource, isNpu, hasQuotaStep);
  if (
    decision === 'Completed' ||
    decision === 'CompletedSkipped' ||
    decision === 'CompletedLinuxMount' ||
    decision === 'CompletedQuotaNotice'
  ) {
    return steps.length;
  }
  if (Number.isInteger(simIdx) && simIdx >= 0) return Math.min(simIdx, steps.length - 1);
  if (deployMode === 'update-drivers' || deployMode === 'apply-quota' || deployMode === 'remove-quota') {
    return decision === 'PowerOff' ? 0 : 1;
  }
  if (deployMode === 'assign-only') {
    return 1;
  }
  if (decision === 'PowerOff') return 0;
  return 3;
}

export function renderGpuWorkbench(host, ctx) {
  const {
    state,
    vm,
    HOST_GPUS,
    INITIAL_GPU_PARTITIONS,
    INITIAL_GPU_ASSIGNMENTS,
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    notifyParentGpuState
  } = ctx;

  const rerender = () => {
    renderGpuWorkbench(host, withFreshVmContext(ctx, vm));
    ctx.bindHostControls?.(host);
    notifyParentGpuState?.();
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  if (ctx.isLive) {
    state.gpuAssignmentsByVm[vm.id] = (Array.isArray(vm.gpus) ? vm.gpus : []).map(g => ({ ...g }));
  } else if (!state.gpuAssignmentsByVm[vm.id]) {
    state.gpuAssignmentsByVm[vm.id] = [];
  }
  const isNpuTab = ctx.deviceKind === 'npu';
  const matchesKind = (item) => (String(item?.deviceKind || 'gpu').toLowerCase() === 'npu') === isNpuTab;
  const allAssigns = state.gpuAssignmentsByVm[vm.id];
  const assigns = allAssigns.filter(matchesKind);
  const kindHostGpus = HOST_GPUS.filter(matchesKind);
  const effectiveDriverMismatch = ctx.isLive ? false : Boolean(state.gpuDriverMismatch);

  // =========================================================================
  // View 2: 选择宿主显卡 (Restrained WinUI 3)
  // =========================================================================
  const clearDeployTimer = () => {
    if (state.gpuDeployTimer) {
      clearTimeout(state.gpuDeployTimer);
      state.gpuDeployTimer = null;
    }
    if (state.gpuBundleInspectTimer) {
      clearTimeout(state.gpuBundleInspectTimer);
      state.gpuBundleInspectTimer = null;
    }
  };

  const resolveAfterScanDecision = () => {
    if (INITIAL_GPU_PARTITIONS.length === 0) {
      return 'FallbackOptions';
    }
    if (INITIAL_GPU_PARTITIONS.length === 1) {
      const only = INITIAL_GPU_PARTITIONS[0];
      if (!only.locked && (only.osType === 'Windows' || only.osType === 'Linux')) {
        state.gpuSelectedPartitionId = only.id;
        state.gpuDeployTargetOs = only.osType === 'Linux' ? 'linux' : 'windows';
        return only.osType === 'Linux' ? 'SelectBundle' : 'AutoWindows';
      }
    }
    return 'SelectPartition';
  };

  const isLiveMode = Boolean(ctx.isLive && ctx.serverAdapter);

  const shouldAutoReturnOnCompleted = (snap, refreshOk = true) => {
    if (!refreshOk || !snap || typeof snap !== 'object') return false;
    if (normalizeGpuDeployState(snap.state ?? snap.State) !== 'Completed') return false;
    const errText = String(snap.error ?? snap.Error ?? '').trim();
    const cleanupErr = String(snap.cleanupError ?? snap.CleanupError ?? '').trim();
    const hasPendingCleanup = Boolean(snap.hasPendingCleanup ?? snap.HasPendingCleanup);
    const outcomeUnknown = Boolean(snap.outcomeUnknown ?? snap.OutcomeUnknown);
    const isDriverSkipped = Boolean(snap.isDriverSkipped ?? snap.IsDriverSkipped);
    const hasLinuxCmd = Boolean(getGuestSetupCommand(snap));
    return !hasPendingCleanup && !outcomeUnknown && !isDriverSkipped && !hasLinuxCmd && !errText && !cleanupErr;
  };

  const resetLiveDeployState = () => {
    state.gpuDeployTargetOs = null;
    state.gpuDeployQuotaContext = null;
    state.gpuDeployQuotaNotice = null;
    state.gpuSelectedWindowsPartitionId = null;
    state.gpuDeployPendingFinish = null;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    state.gpuDeployFailedStepIdx = -1;
    state.gpuDeployLiveSnap = null;
    state.gpuDeployLiveSteps = null;
    state.gpuDeployLivePartitions = null;
    state.gpuDeployFullFallback = null;
    state.gpuDeployFullSyncAccepted = false;
    state._gpuLastSnapRevision = null;
    state._gpuLastNoticeSig = '';
    state._gpuLastBundleErrSig = '';
  };

  const mapLiveGpuSnapshot = (snap) => {
    if (!snap || typeof snap !== 'object') return;
    const rawRev = snap.revision ?? snap.Revision;
    const rev = rawRev != null && Number.isFinite(Number(rawRev)) ? Number(rawRev) : null;
    if (rev !== null && state._gpuLastSnapRevision !== null && rev < state._gpuLastSnapRevision) {
      return;
    }
    if (rev !== null) state._gpuLastSnapRevision = rev;
    state.gpuDeployLiveSnap = snap;
    const stateName = normalizeGpuDeployState(snap.state ?? snap.State);
    const pending = snap.pendingDecision ?? snap.PendingDecision ?? null;
    const rawKind = String(pending?.kind ?? pending?.Kind ?? '');
    if (Array.isArray(snap.steps ?? snap.Steps)) {
      state.gpuDeployLiveSteps = (snap.steps ?? snap.Steps).map((s) => ({
        name: String(s.name ?? s.Name ?? t('处理中')),
        description: String(s.description ?? s.Description ?? ''),
        type: String(s.type ?? s.Type ?? ''),
        status: String(s.status ?? s.Status ?? 'Pending')
      }));
    }
    const pct = snap.stepProgressPercent ?? snap.StepProgressPercent;
    state.gpuDeployProgressPct = Number.isFinite(Number(pct)) ? Number(pct) : null;
    const errText = String(snap.error ?? snap.Error ?? '').trim();
    const cleanupErr = String(snap.cleanupError ?? snap.CleanupError ?? '').trim();
    const bundleErr = String(snap.bundleError ?? snap.BundleError ?? '').trim();
    const hasPendingCleanup = Boolean(snap.hasPendingCleanup ?? snap.HasPendingCleanup);
    const outcomeUnknown = Boolean(snap.outcomeUnknown ?? snap.OutcomeUnknown);
    state.gpuDeployBundleError = bundleErr || errText;

    const hasErrors = Boolean(errText || cleanupErr);
    const suppressCleanCancelNotice =
      Boolean(state._gpuSuppressCleanCancel) &&
      stateName === 'Cancelled' &&
      !hasErrors &&
      !hasPendingCleanup &&
      !outcomeUnknown;
    if (
      !suppressCleanCancelNotice &&
      (stateName === 'Failed' || stateName === 'CleanupRequired' || stateName === 'Cancelled' || hasErrors)
    ) {
      const noticeSig = `${rev ?? ''}|${stateName}|${errText}|${cleanupErr}|${outcomeUnknown ? 1 : 0}`;
      if (state._gpuLastNoticeSig !== noticeSig) {
        state._gpuLastNoticeSig = noticeSig;
        const severity =
          stateName === 'Failed' || stateName === 'CleanupRequired'
            ? 'error'
            : stateName === 'Cancelled'
              ? 'warning'
              : 'info';
        const errors = [...new Set([errText, cleanupErr].filter(Boolean))];
        const detail = errors.join('\n');
        const summary = resolveGpuDeployFailureSummary(stateName, detail, outcomeUnknown);
        showNotice?.(detail ? { summary, detail } : summary, severity);
      }
    }

    if (rawKind === 'PowerOff' || rawKind === '0') state.gpuDeployDecision = 'PowerOff';
    else if (rawKind === 'SelectPartition' || rawKind === '1') {
      state.gpuDeployDecision = 'SelectPartition';
      const parts = Array.isArray(pending?.partitions ?? pending?.Partitions) ? (pending.partitions ?? pending.Partitions) : [];
      state.gpuDeployLivePartitions = parts.map((p, idx) => {
        const locked = Boolean(p.isBitLocker ?? p.IsBitLocker);
        const osType = normalizeGpuPartitionOsType(p.osType ?? p.OsType);
        const typeDesc = String(p.typeDescription ?? p.TypeDescription ?? '').trim();
        const diskPath = String(p.diskPath ?? p.DiskPath ?? '').trim();
        const diskDisplay = String(p.diskDisplayName ?? p.DiskDisplayName ?? '').trim();
        const diskLabel = diskDisplay || (diskPath ? formatStorageFileName(diskPath, '--') : '--');
        return {
          id: String(p.id ?? p.Id ?? `part-${idx}`),
          title: locked ? t('BitLocker 加密分区') : (typeDesc || osType),
          diskLabel,
          diskPath,
          partitionNumber: Number(p.partitionNumber ?? p.PartitionNumber ?? idx + 1),
          osType,
          locked,
          sizeText: formatGpuPartitionSize(p)
        };
      });
      if (
        state.gpuDeployLivePartitions.length > 0 &&
        !state.gpuDeployLivePartitions.some((p) => p.id === state.gpuSelectedPartitionId)
      ) {
        const preferred = state.gpuDeployLivePartitions.find(isEligibleGpuPartition) || state.gpuDeployLivePartitions[0];
        state.gpuSelectedPartitionId = preferred.id;
      }
    } else if (rawKind === 'DriverFallback' || rawKind === '2') {
      const allowFull = Boolean(
        pending?.allowFullRepositoryFallback ??
          pending?.AllowFullRepositoryFallback ??
          pending?.fallback?.allowFullRepositoryFallback ??
          pending?.Fallback?.AllowFullRepositoryFallback
      );
      if (allowFull) {
        const allowSkipRaw =
          pending?.allowSkipDriver ??
          pending?.AllowSkipDriver ??
          pending?.fallback?.allowSkipDriver ??
          pending?.Fallback?.AllowSkipDriver;
        state.gpuDeployDecision = 'FullFallback';
        state.gpuDeployFullFallback = {
          reasonCode: String(
            pending?.fallbackReasonCode ??
              pending?.FallbackReasonCode ??
              pending?.fallback?.reasonCode ??
              pending?.Fallback?.ReasonCode ??
              ''
          ),
          message: String(pending?.message ?? pending?.Message ?? ''),
          allowSkipDriver: allowSkipRaw === undefined ? true : Boolean(allowSkipRaw)
        };
      } else {
        state.gpuDeployFullFallback = null;
        state.gpuDeployDecision = 'FallbackOptions';
      }
    } else if (rawKind === 'SelectLinuxBundle' || rawKind === '3') {
      state.gpuDeployTargetOs = 'linux';
      state.gpuDeployDecision = 'SelectBundle';
      if (bundleErr) {
        const bSig = `${rev ?? ''}|${bundleErr}`;
        if (state._gpuLastBundleErrSig !== bSig) {
          state._gpuLastBundleErrSig = bSig;
          showNotice?.(bundleErr, 'error');
        }
      }
    } else if (stateName === 'Completed') {
      if (getGuestSetupCommand(snap)) {
        state.gpuDeployTargetOs = 'linux';
        state.gpuDeployDecision = 'CompletedLinuxMount';
      } else {
        state.gpuDeployDecision = snap.isDriverSkipped || snap.IsDriverSkipped ? 'CompletedSkipped' : 'Completed';
      }
    } else if (stateName === 'Failed' || stateName === 'CleanupRequired') {
      state.gpuDeployDecision = 'Failed';
    } else if (stateName === 'Cancelled') {
      state.gpuDeployDecision = 'Cancelled';
    } else {
      state.gpuDeployDecision = 'Running';
    }
    rerender();
  };

  const buildLiveQuotaNotice = (mode, action, quotaResult, fallbackError = '') => {
    const outcomeRaw = String(quotaResult?.outcome || 'Failed').toLowerCase();
    const authRaw = String(quotaResult?.authorization || 'unknown').toLowerCase();
    const hadPrev = Boolean(quotaResult?.previousQuotaDetected);
    const diagId = String(quotaResult?.diagnosticId || '').trim();
    const msg = String(quotaResult?.message || fallbackError || '').trim();
    const isApplyOnly = mode === 'apply-quota';
    if (outcomeRaw === 'unconfirmed') {
      return {
        outcome: 'unconfirmed',
        severity: 'warning',
        text: isApplyOnly
          ? t('未能确认扩展授权状态，GPU 配额未应用')
          : mode === 'update-drivers' && hadPrev
            ? t('驱动已更新，但未能确认扩展授权，原有 GPU 配额未能延续')
            : t('常规驱动已完成，但未能确认扩展授权状态，GPU 配额未应用')
      };
    }
    if (outcomeRaw === 'skipped') {
      return {
        outcome: 'skipped',
        severity: isApplyOnly || hadPrev ? 'warning' : 'info',
        text: mode === 'update-drivers' && hadPrev
          ? t('驱动已更新，但未能延续原有 GPU 配额。请确认扩展授权后重新应用配额。')
          : isApplyOnly
            ? t('扩展未授权，GPU 配额未应用')
            : t('常规驱动已安装，GPU 配额因扩展未授权已跳过')
      };
    }
    if (outcomeRaw === 'unknown') {
      return {
        outcome: 'unknown',
        severity: 'warning',
        text: diagId
          ? tf('上次配额操作未返回最终确认（诊断编号 {0}），请刷新并核对后再继续', diagId)
          : t('上次配额操作未返回最终确认，请刷新并核对后再继续')
      };
    }
    if (outcomeRaw === 'none') {
      return {
        outcome: 'skipped',
        severity: 'warning',
        text: t('需要安装扩展')
      };
    }
    if (outcomeRaw === 'blocked') {
      return {
        outcome: 'failed',
        severity: 'warning',
        text: diagId
          ? tf('GPU 配额扩展被阻止（诊断编号 {0}）', diagId)
          : (msg || t('GPU 配额扩展不可用'))
      };
    }
    return {
      outcome: 'failed',
      severity: 'error',
      text: msg || (diagId
        ? tf('上次应用 GPU 配额失败（诊断编号 {0}）', diagId)
        : (action === 'remove' ? t('移除 GPU 配额失败') : t('上次应用 GPU 配额失败')))
    };
  };

  const applyLiveQuotaOutcomeToState = (quotaCtx, action, quotaResult) => {
    const outcomeRaw = String(quotaResult?.outcome || 'Failed').toLowerCase();
    const authRaw = String(quotaResult?.authorization || 'unknown').toLowerCase();
    const diagId = String(quotaResult?.diagnosticId || '');
    const hadPrev = Boolean(quotaResult?.previousQuotaDetected);
    const targetKeys = quotaCtx?.targetKeys || [];
    if (outcomeRaw === 'completed' && (action === 'remove' || authRaw === 'granted')) {
      targetKeys.forEach((key) => {
        if (action === 'remove') {
          setSavedGpuQuota(state, vm.id, { instanceId: key }, createDefaultGpuQuota());
        } else {
          const reqQuota = normalizeGpuQuota(quotaCtx?.quotasByKey?.[key]);
          setSavedGpuQuota(state, vm.id, { instanceId: key }, {
            ...reqQuota,
            status: hasActiveGpuQuota(reqQuota) ? 'applied' : 'none',
            previousQuotaDetected: false,
            diagnosticId: ''
          });
        }
      });
      return true;
    }
    targetKeys.forEach((key) => {
      const existing = getSavedGpuQuota(state, vm.id, { instanceId: key });
      setSavedGpuQuota(state, vm.id, { instanceId: key }, {
        ...existing,
        status: ['skipped', 'unconfirmed', 'unknown', 'failed'].includes(outcomeRaw) ? outcomeRaw : 'failed',
        previousQuotaDetected: hadPrev || existing.previousQuotaDetected,
        diagnosticId: diagId
      });
    });
    return false;
  };

  const finishLiveGpuStep = async (session, snap) => {
    mapLiveGpuSnapshot(snap);
    const stName = normalizeGpuDeployState(snap?.state ?? snap?.State);
    if (stName === 'Completed') {
      // Standalone live GPU quota session result handling
      if (session?.isQuotaSession) {
        const mode = state.gpuDeployMode || 'apply-quota';
        const action = snap?.quotaAction || (mode === 'remove-quota' ? 'remove' : 'apply');
        const quotaResult = snap?.quotaResult || null;
        const quotaCtx = state.gpuDeployQuotaContext;
        const appliedOk = applyLiveQuotaOutcomeToState(quotaCtx, action, quotaResult);
        try {
          await ctx.refreshVm?.(vm.id);
        } catch (err) {
          showNotice?.(tf('刷新 GPU 列表失败：{0}', err?.message || ''), 'warning');
        }
        if (appliedOk && state.gpuLiveSession === session) {
          await session.release().catch(() => {});
          state.gpuLiveSession = null;
          resetLiveDeployState();
          state.gpuQuotaDraft = null;
          state.gpuMode = 'list';
          renderDashboardSummary?.();
          rerender();
          showNotice?.(action === 'remove' ? t('已移除 GPU 配额') : t('已应用 GPU 配额'));
          return;
        }
        state.gpuDeployQuotaNotice = buildLiveQuotaNotice(mode, action, quotaResult, snap?.error || '');
        state.gpuDeployDecision = 'CompletedQuotaNotice';
        renderDashboardSummary?.();
        rerender();
        return;
      }

      // Add GPU with drivers + requested inline quotas: apply quota on the Windows partition after driver sync
      const pendingQuotaCtx = state.gpuDeployQuotaContext;
      const shouldChainQuota = Boolean(
        !isNpuTab &&
        state.gpuDeployMode === 'add-with-drivers' &&
        pendingQuotaCtx &&
        Array.isArray(pendingQuotaCtx.targetKeys) &&
        pendingQuotaCtx.targetKeys.length > 0 &&
        shouldAutoReturnOnCompleted(snap, true) &&
        typeof ctx.serverAdapter?.applyVmGpuQuota === 'function'
      );
      if (shouldChainQuota) {
        const targetGpus = pendingQuotaCtx.targetGpus || [];
        const quotasPayload = [];
        for (const gpu of targetGpus) {
          const key = resolveGpuQuotaAdapterKey(gpu);
          const rawQ = pendingQuotaCtx.quotasByKey?.[key];
          if (!key || !rawQ) continue;
          const q = normalizeGpuQuota(rawQ);
          if (!hasActiveGpuQuota(q)) continue;
          const haystack = `${gpu.instanceId || ''} ${gpu.manu || ''} ${gpu.name || ''}`.toUpperCase();
          const vendor = haystack.includes('VEN_10DE') || haystack.includes('NVIDIA')
            ? 'nvidia'
            : haystack.includes('VEN_1002') || haystack.includes('AMD')
              ? 'amd'
              : haystack.includes('VEN_8086') || haystack.includes('INTEL')
                ? 'intel'
                : haystack.includes('VEN_QCOM') || haystack.includes('QUALCOMM')
                  ? 'qualcomm'
                  : 'unknown';
          const item = { deviceRef: String(gpu.instanceId || gpu.partitionPath || key), vendor };
          if (q.performancePercent < 100) item.computePercent = q.performancePercent;
          if (q.memoryMiB !== null) item.memoryMiB = q.memoryMiB;
          if (q.maxEncodeSessions !== null) item.maxEncodeSessions = q.maxEncodeSessions;
          if (q.maxDecodeSessions !== null) item.maxDecodeSessions = q.maxDecodeSessions;
          quotasPayload.push(item);
        }
        if (quotasPayload.length > 0) {
          if (Array.isArray(state.gpuDeployLiveSteps)) {
            state.gpuDeployLiveSteps = [
              ...state.gpuDeployLiveSteps,
              { name: t('应用 GPU 配额'), description: '', type: 'Quota', status: 'Running' }
            ];
            rerender();
          }
          try {
            const quotaResp = await ctx.serverAdapter.applyVmGpuQuota(vm.id, {
              partitionId: state.gpuSelectedWindowsPartitionId || null,
              quotas: quotasPayload
            });
            const qRes = quotaResp.success
              ? quotaResp.result
              : {
                  outcome: quotaResp.errorKind === 'OutcomeUnknown' ? 'Unknown' : 'Failed',
                  authorization: 'unknown',
                  message: quotaResp.error || t('GPU 配额操作失败')
                };
            const appliedOk = quotaResp.success && applyLiveQuotaOutcomeToState(pendingQuotaCtx, 'apply', qRes);
            if (!appliedOk) {
              if (!quotaResp.success) applyLiveQuotaOutcomeToState(pendingQuotaCtx, 'apply', qRes);
              if (Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0) {
                const lastIdx = state.gpuDeployLiveSteps.length - 1;
                state.gpuDeployLiveSteps[lastIdx] = {
                  ...state.gpuDeployLiveSteps[lastIdx],
                  status: String(qRes?.outcome || '').toLowerCase() === 'failed' ? 'Failed' : 'Success'
                };
              }
              await session.release().catch(() => {});
              state.gpuLiveSession = null;
              await ctx.refreshVm?.(vm.id).catch(() => {});
              state.gpuDeployQuotaNotice = buildLiveQuotaNotice('add-with-drivers', 'apply', qRes, quotaResp.error || '');
              state.gpuDeployDecision = 'CompletedQuotaNotice';
              renderDashboardSummary?.();
              rerender();
              return;
            }
          } catch (err) {
            await session.release().catch(() => {});
            state.gpuLiveSession = null;
            await ctx.refreshVm?.(vm.id).catch(() => {});
            state.gpuDeployQuotaNotice = buildLiveQuotaNotice('add-with-drivers', 'apply', { outcome: 'Failed', message: err?.message || '' });
            state.gpuDeployDecision = 'CompletedQuotaNotice';
            renderDashboardSummary?.();
            rerender();
            return;
          }
        }
      }

      let refreshOk = true;
      try {
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        refreshOk = false;
        showNotice?.(tf('刷新 GPU 列表失败：{0}', err?.message || ''), 'warning');
      }
      if (shouldAutoReturnOnCompleted(snap, refreshOk) && state.gpuLiveSession === session) {
        await session.release().catch(() => {});
        state.gpuLiveSession = null;
        resetLiveDeployState();
        state.gpuMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(t('已应用'));
      }
    } else if (stName === 'Cancelled' || stName === 'Failed' || stName === 'CleanupRequired') {
      try {
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        showNotice?.(tf('刷新 GPU 列表失败：{0}', err?.message || ''), 'warning');
      }
    }
  };

  const startLiveGpuSession = async (pickedHostGpus, deployMode, quotasByKey = null) => {
    const coreModeMap = { 'add-with-drivers': 'AddWithDrivers', 'assign-only': 'AddWithoutDrivers', 'update-drivers': 'UpdateDrivers' };
    if (state.gpuLiveSession?.release) {
      await state.gpuLiveSession.release().catch(() => {});
      state.gpuLiveSession = null;
    }
    state.gpuDeployMode = deployMode;
    resetLiveDeployState();
    if (!isNpuTab && deployMode === 'add-with-drivers' && quotasByKey && Object.keys(quotasByKey).length > 0) {
      state.gpuDeployQuotaContext = {
        action: 'apply',
        targetKeys: Object.keys(quotasByKey),
        targetGpus: pickedHostGpus,
        quotasByKey,
        previousDetected: false
      };
    }
    state.gpuDeployDecision = 'Running';
    state.gpuMode = 'deploy';
    rerender();
    try {
      const session = await ctx.serverAdapter.startGpuDeploymentSession({
        vmId: vm.id,
        vmName: vm.name,
        gpus: pickedHostGpus,
        mode: coreModeMap[deployMode] || 'AddWithDrivers',
        onSnapshot: mapLiveGpuSnapshot
      });
      state.gpuLiveSession = session;
      const finalSnap = await session.start();
      await finishLiveGpuStep(session, finalSnap);
    } catch (err) {
      state.gpuDeployDecision = 'Failed';
      state.gpuDeployBundleError = err?.message || t('GPU 配置会话执行失败');
      rerender();
      showNotice?.(state.gpuDeployBundleError, 'error');
    }
  };

  const advanceDeploySimulation = () => {
    if (isLiveMode) return;
    clearDeployTimer();
    const mode = state.gpuDeployMode || 'add-with-drivers';
    const isQuotaOnlyMode = mode === 'apply-quota' || mode === 'remove-quota';
    const hasQuotaStep = Boolean(!isNpuTab && (isQuotaOnlyMode || state.gpuDeployQuotaContext));
    const driverStepLabel = getDriverStepLabel(mode);
    const bundleSource = state.gpuLinuxBundleSource || 'online';
    const steps = getDeployStepsForMode(mode, state.gpuDeployTargetOs, bundleSource, isNpuTab, hasQuotaStep);
    const curIdx = Number.isInteger(state.gpuDeploySimIdx) ? state.gpuDeploySimIdx : 0;
    const curLabel = steps[curIdx];

    if (curLabel === '关闭虚拟机' && vm.running) {
      state.gpuDeployDecision = 'PowerOff';
      rerender();
      return;
    }
    if (curLabel === '选择分区' && !state.gpuDeployPartitionResolved) {
      const nextDec = isQuotaOnlyMode
        ? (INITIAL_GPU_PARTITIONS.length === 0
            ? 'FallbackOptions'
            : INITIAL_GPU_PARTITIONS.length === 1 && !INITIAL_GPU_PARTITIONS[0].locked && INITIAL_GPU_PARTITIONS[0].osType === 'Windows'
              ? ((state.gpuSelectedPartitionId = INITIAL_GPU_PARTITIONS[0].id), (state.gpuDeployTargetOs = 'windows'), 'AutoWindows')
              : 'SelectPartition')
        : resolveAfterScanDecision();
      if (nextDec === 'SelectPartition' || nextDec === 'FallbackOptions') {
        state.gpuDeployDecision = nextDec;
        rerender();
        return;
      }
      state.gpuDeployPartitionResolved = true;
      if (nextDec === 'SelectBundle') {
        const linuxSteps = getDeployStepsForMode(mode, 'linux', bundleSource, isNpuTab, false);
        state.gpuDeploySimIdx = linuxSteps.indexOf('选择部署包');
        state.gpuDeployDecision = 'SelectBundle';
        rerender();
        return;
      }
      const winSteps = getDeployStepsForMode(mode, 'windows', 'online', isNpuTab, hasQuotaStep);
      state.gpuDeploySimIdx = isQuotaOnlyMode ? winSteps.length - 1 : winSteps.indexOf(driverStepLabel);
      state.gpuDeployDecision = 'Running';
      rerender();
      advanceDeploySimulation();
      return;
    }

    if (curLabel === '下载驱动') {
      const curPct = Number.isFinite(state.gpuDeployProgressPct) ? state.gpuDeployProgressPct : 0;
      if (curPct < 100) {
        state.gpuDeployProgressPhase = 'download';
        state.gpuDeployTimer = setTimeout(() => {
          if (state.gpuMode !== 'deploy') return;
          state.gpuDeployProgressPct = Math.min(100, curPct + 25);
          rerender();
          advanceDeploySimulation();
        }, 160);
        return;
      }
    }

    if (curLabel === '合成驱动') {
      const curPct = Number.isFinite(state.gpuDeployProgressPct) ? state.gpuDeployProgressPct : 0;
      const isOnline = bundleSource === 'online';
      if (curPct < 100) {
        if (!state.gpuDeployProgressPhase) {
          state.gpuDeployProgressPhase = 'verify';
        }
        state.gpuDeployTimer = setTimeout(async () => {
          if (state.gpuMode !== 'deploy') return;
          if (!isOnline && state.gpuDeployProgressPhase === 'verify' && curPct >= 20) {
            const expectedArch = getVmExpectedLinuxArch(vm);
            const verifyRes = state.gpuLinuxLocalFile
              ? await inspectLocalLinuxPvBundle(state.gpuLinuxLocalFile, expectedArch)
              : inspectLocalBundlePathOnly(state.gpuLinuxLocalBundlePath, expectedArch);
            if (state.gpuMode !== 'deploy') return;
            if (!verifyRes.ok) {
              clearDeployTimer();
              state.gpuDeployProgressPct = null;
              state.gpuDeployProgressPhase = null;
              state.gpuDeployBundleError = verifyRes.error || t('部署包校验失败');
              state.gpuDeployFailedStepIdx = curIdx;
              state.gpuDeployDecision = 'Failed';
              rerender();
              showNotice?.(tf('{0}：{1}', t('部署失败'), state.gpuDeployBundleError), 'error');
              return;
            }
          }
          let nextPct = curPct;
          if (curPct < 36) {
            state.gpuDeployProgressPhase = 'verify';
            nextPct = Math.min(36, curPct + 18);
          } else {
            state.gpuDeployProgressPhase = 'merge';
            nextPct = Math.min(100, (curPct < 40 ? 40 : curPct) + 20);
          }
          state.gpuDeployProgressPct = nextPct;
          rerender();
          advanceDeploySimulation();
        }, 160);
        return;
      }
    }

    state.gpuDeployTimer = setTimeout(() => {
      if (state.gpuMode !== 'deploy') return;
      const nextIdx = curIdx + 1;
      if (nextIdx >= steps.length) {
        if (mode === 'assign-only') {
          state.gpuDriverMismatch = true;
        } else if (!isQuotaOnlyMode) {
          markVmGpuDriversDeployed(state.gpuAssignmentsByVm[vm.id], HOST_GPUS);
          state.gpuDriverMismatch = false;
        }
        if (state.gpuDeployTargetOs === 'linux') {
          clearDeployTimer();
          state.gpuDeployPendingFinish = null;
          state.gpuDeployProgressPct = null;
          state.gpuDeployProgressPhase = null;
          state.gpuDeployDecision = 'CompletedLinuxMount';
          rerender();
          return;
        }

        const shouldProcessQuota = !isNpuTab && (isQuotaOnlyMode || (Boolean(state.gpuDeployQuotaContext) && state.gpuDeployTargetOs === 'windows'));
        if (shouldProcessQuota) {
          const quotaCtx = state.gpuDeployQuotaContext || {
            action: mode === 'remove-quota' ? 'remove' : 'apply',
            targetKeys: [],
            quotasByKey: {},
            previousDetected: false
          };
          const slotInfo = inspectGpuQuotaExtension(ctx.extensions);
          if (mode === 'remove-quota' || quotaCtx.action === 'remove') {
            (quotaCtx.targetKeys || []).forEach((key) => {
              setSavedGpuQuota(state, vm.id, { instanceId: key }, createDefaultGpuQuota());
            });
            clearDeployTimer();
            state.gpuDeployQuotaContext = null;
            state.gpuDeployQuotaNotice = null;
            state.gpuDeployTargetOs = null;
            state.gpuQuotaDraft = null;
            state.gpuMode = 'list';
            renderDashboardSummary();
            rerender();
            showNotice?.(t('已移除 GPU 配额'));
            return;
          }
          if (slotInfo?.usable) {
            (quotaCtx.targetKeys || []).forEach((key) => {
              const reqQuota = normalizeGpuQuota(quotaCtx.quotasByKey?.[key]);
              setSavedGpuQuota(state, vm.id, { instanceId: key }, {
                ...reqQuota,
                status: hasActiveGpuQuota(reqQuota) ? 'applied' : 'none',
                previousQuotaDetected: false,
                diagnosticId: ''
              });
            });
            clearDeployTimer();
            state.gpuDeployQuotaContext = null;
            state.gpuDeployQuotaNotice = null;
            state.gpuDeployTargetOs = null;
            state.gpuQuotaDraft = null;
            state.gpuMode = 'list';
            renderDashboardSummary();
            rerender();
            showNotice?.(mode === 'apply-quota' ? t('已应用 GPU 配额') : t('已应用'));
            return;
          }
          const isUnconfirmed = slotInfo?.authorization === 'unknown';
          const outcome = isUnconfirmed ? 'unconfirmed' : 'skipped';
          const hadPrev = Boolean(quotaCtx.previousDetected);
          (quotaCtx.targetKeys || []).forEach((key) => {
            const existing = getSavedGpuQuota(state, vm.id, { instanceId: key });
            setSavedGpuQuota(state, vm.id, { instanceId: key }, {
              ...existing,
              status: outcome,
              previousQuotaDetected: hadPrev
            });
          });
          const noticeText = isUnconfirmed
            ? (mode === 'update-drivers' && hadPrev
                ? t('驱动已更新，但未能确认扩展授权，原有 GPU 配额未能延续')
                : mode === 'apply-quota'
                  ? t('未能确认扩展授权状态，GPU 配额未应用')
                  : t('常规驱动已完成，但未能确认扩展授权状态，GPU 配额未应用'))
            : (mode === 'update-drivers' && hadPrev
                ? t('驱动已更新，但未能延续原有 GPU 配额。请确认扩展授权后重新应用配额。')
                : mode === 'apply-quota'
                  ? t('扩展未授权，GPU 配额未应用')
                  : t('常规驱动已安装，GPU 配额因扩展未授权已跳过'));
          clearDeployTimer();
          state.gpuDeployPendingFinish = null;
          state.gpuDeployProgressPct = null;
          state.gpuDeployProgressPhase = null;
          state.gpuDeployQuotaNotice = {
            outcome,
            severity: isUnconfirmed || hadPrev || mode === 'apply-quota' ? 'warning' : 'info',
            text: noticeText
          };
          state.gpuDeployDecision = 'CompletedQuotaNotice';
          renderDashboardSummary();
          rerender();
          return;
        }

        const finalDecision = state.gpuDeployPendingFinish || 'Completed';
        state.gpuDeployPendingFinish = null;
        state.gpuDeployFullFallback = null;
        state.gpuDeployFullSyncAccepted = false;
        state.gpuDeployDecision = finalDecision;
        if (finalDecision === 'Completed') {
          clearDeployTimer();
          state.gpuDeployProgressPct = null;
          state.gpuDeployProgressPhase = null;
          state.gpuDeployTargetOs = null;
          state.gpuMode = 'list';
          renderDashboardSummary();
          rerender();
          showNotice?.(t('已应用'));
          return;
        }
        rerender();
        return;
      }
      const nextStepLabel = steps[nextIdx];
      state.gpuDeployProgressPct = nextStepLabel === '下载驱动' || nextStepLabel === '合成驱动' ? 0 : null;
      state.gpuDeployProgressPhase =
        nextStepLabel === '下载驱动' ? 'download' : nextStepLabel === '合成驱动' ? 'verify' : null;
      state.gpuDeploySimIdx = nextIdx;
      state.gpuDeployDecision = 'Running';
      rerender();
      advanceDeploySimulation();
    }, 460);
  };

  const startQuotaTask = ({ mode, targetGpus, quotasByKey }) => {
    if (isLiveMode) {
      if (typeof ctx.serverAdapter?.startGpuQuotaSession === 'function') {
        void (async () => {
          if (state.gpuLiveSession?.release) {
            await state.gpuLiveSession.release().catch(() => {});
            state.gpuLiveSession = null;
          }
          state.gpuDeployMode = mode;
          resetLiveDeployState();
          state.gpuDeployQuotaContext = {
            action: mode === 'remove-quota' ? 'remove' : 'apply',
            targetKeys: Object.keys(quotasByKey || {}),
            targetGpus: targetGpus || [],
            quotasByKey: quotasByKey || {},
            previousDetected: false
          };
          state.gpuDeployDecision = 'Running';
          state.gpuMode = 'deploy';
          rerender();
          try {
            const session = await ctx.serverAdapter.startGpuQuotaSession({
              vmId: vm.id,
              vmName: vm.name,
              gpus: targetGpus,
              action: mode === 'remove-quota' ? 'remove' : 'apply',
              quotasByKey,
              onSnapshot: mapLiveGpuSnapshot
            });
            state.gpuLiveSession = session;
            const finalSnap = await session.start();
            await finishLiveGpuStep(session, finalSnap);
          } catch (err) {
            state.gpuDeployDecision = 'Failed';
            state.gpuDeployBundleError = err?.message || t('GPU 配额操作失败');
            rerender();
            showNotice?.(state.gpuDeployBundleError, 'error');
          }
        })();
        return;
      }
      showNotice?.(t('当前服务端暂未提供独立 GPU 配额接口'), 'info');
      return;
    }
    state.gpuDeployMode = mode;
    state.gpuDeployQuotaContext = {
      action: mode === 'remove-quota' ? 'remove' : 'apply',
      targetKeys: Object.keys(quotasByKey || {}),
      quotasByKey: quotasByKey || {},
      previousDetected: false
    };
    state.gpuDeployQuotaNotice = null;
    state.gpuDeployTargetOs = null;
    state.gpuDeployPartitionResolved = false;
    state.gpuDeployPendingFinish = null;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    state.gpuDeployFailedStepIdx = -1;
    state.gpuDeployFullFallback = null;
    state.gpuDeployFullSyncAccepted = false;
    state.gpuDeploySimIdx = 0;
    state.gpuDeployDecision = 'Running';
    state.gpuMode = 'deploy';
    rerender();
    advanceDeploySimulation();
  };

  if (!isNpuTab && state.gpuMode === 'quota') {
    return renderGpuQuotaSubpage({
      host,
      ctx,
      state,
      vm,
      assigns,
      HOST_GPUS,
      renderGpuIconBadgeHtml,
      renderSettingLabelHtml,
      rerender,
      onStartQuotaTask: startQuotaTask,
      onLayoutNeeded
    });
  }

  if (state.gpuMode === 'select') {
    return renderGpuSelection({
      ctx,
      assigns,
      kindHostGpus,
      state,
      vm,
      isNpuTab,
      resolveVendor,
      renderGpuIconBadgeHtml,
      host,
      isLiveMode,
      startLiveGpuSession,
      renderDashboardSummary,
      rerender,
      advanceDeploySimulation,
      onLayoutNeeded
    });
  }

  // =========================================================================
  // View 3: 显卡配置与驱动部署工作台 (Restrained WinUI 3)
  // =========================================================================
  if (state.gpuMode === 'deploy') {
    return renderGpuDeployment({
      ctx,
      state,
      getDriverStepLabel,
      isLiveMode,
      getDeployStepsForMode,
      isNpuTab,
      getDeployActiveStepIdx,
      INITIAL_GPU_PARTITIONS,
      isEligibleGpuPartition,
      getGuestSetupCommand,
      host,
      clearDeployTimer,
      normalizeGpuDeployState,
      hasGpuAllowedAction,
      mapLiveGpuSnapshot,
      vm,
      showNotice,
      resetLiveDeployState,
      renderDashboardSummary,
      rerender,
      finishLiveGpuStep,
      advanceDeploySimulation,
      markVmGpuDriversDeployed,
      HOST_GPUS,
      onLayoutNeeded
    });
  }

  // =========================================================================
  // View 1: 主视图 — 极净无技术术语、聚焦显卡自身（第一行直接对齐左侧导航）
  // =========================================================================
  const openSelect = () => {
    state.gpuMode = 'select';
    rerender();
  };

  ctx.setPageTabsTrailingAction?.('', null);

  const quotaSlotInfo = !isNpuTab ? inspectGpuQuotaExtension(ctx.extensions) : null;
  const showQuotaUi = Boolean(quotaSlotInfo && quotaSlotInfo.visible);

  const cardsHtml =
    assigns.length === 0
      ? renderAddGpuRowCardHtml(true, isNpuTab)
      : assigns
          .map((g, idx) => {
            const { hasRecordedGuest, hostDriver, hasDriverUpdate, canRedeploy, driverText, copyValue } = resolveGpuDriverDisplay(
              g,
              HOST_GPUS,
              effectiveDriverMismatch,
              ctx.isLive
            );
            const memInfo = resolveDeviceMemoryDisplay(g);
            const savedQuota = showQuotaUi ? getSavedGpuQuota(state, vm.id, g) : null;
            const quotaSummary = showQuotaUi ? formatGpuQuotaListSummary(savedQuota, quotaSlotInfo) : null;
            const hasSavedOrWarnQuota = Boolean(
              savedQuota &&
                (hasActiveGpuQuota(savedQuota) ||
                  savedQuota.previousQuotaDetected ||
                  ['applied', 'skipped', 'unconfirmed', 'unknown'].includes(savedQuota.status))
            );
            const canOpenQuota = Boolean(
              showQuotaUi &&
                (quotaSlotInfo.usable || (quotaSlotInfo.status === 'unavailable' && hasSavedOrWarnQuota))
            );
            const quotaBtnTitle = canOpenQuota
              ? t('GPU 配额')
              : (quotaSlotInfo?.reason || t('GPU 配额不可用'));
            const quotaActionBtnHtml = showQuotaUi
              ? canOpenQuota
                ? `<button class="round-icon-btn" title="${escapeDeviceHtml(quotaBtnTitle)}" aria-label="${escapeDeviceHtml(quotaBtnTitle)}" data-gpu-quota="${idx}" type="button"><span class="fi" style="font-size:15px;" aria-hidden="true">&#xE9E9;</span>${quotaSummary?.caution ? '<span class="round-icon-dot" aria-hidden="true"></span>' : ''}</button>`
                : `<button class="round-icon-btn is-disabled" title="${escapeDeviceHtml(quotaBtnTitle)}" aria-label="${escapeDeviceHtml(quotaBtnTitle)}" aria-disabled="true" data-gpu-quota-disabled="${idx}" data-info-desc="${escapeDeviceHtml(quotaBtnTitle)}" type="button"><span class="fi" style="font-size:15px;" aria-hidden="true">&#xE9E9;</span></button>`
              : '';
            const quotaSubHtml =
              showQuotaUi && quotaSummary && (quotaSummary.caution || (savedQuota && hasActiveGpuQuota(savedQuota)))
                ? `<div class="dev-b-sub${quotaSummary.caution ? ' is-caution' : ''}"><span class="dev-b-sub-part">${escapeDeviceHtml(quotaSummary.text)}</span></div>`
                : '';
            const kvItems = [
              renderTitleFirstKvItemHtml({ title: t('芯片厂商'), stateText: resolveManu(g), copyVal: resolveManu(g) }),
              renderTitleFirstKvItemHtml({ title: t('板卡厂商'), stateText: resolveVendor(g), copyVal: resolveVendor(g) }),
              renderTitleFirstKvItemHtml({ title: t('驱动版本'), stateText: driverText, copyVal: copyValue }),
              renderTitleFirstKvItemHtml({ title: memInfo.title, stateText: memInfo.value, copyVal: memInfo.copy }),
              renderTitleFirstKvItemHtml({ title: t('设备实例路径'), stateText: g.instanceId || '--', copyVal: g.instanceId || '', wide: true })
            ].join('');

            return `
              <div class="dev-b-card">
                <div class="dev-b-head" data-gpu-toggle="${idx}">
                  ${renderGpuIconBadgeHtml(g, 38)}
                  <div class="dev-b-identity">
                    <div class="dev-b-title">${escapeDeviceHtml(g.name)}</div>
                    ${quotaSubHtml}
                  </div>
                  <div class="dev-b-actions">
                    <div class="dev-b-actions-group" style="display:inline-flex;align-items:center;gap:6px;" data-stop-prop>
                      ${quotaActionBtnHtml}
                      ${
                        hasDriverUpdate
                          ? `<button class="round-icon-btn" title="${hasRecordedGuest ? tf('更新驱动（宿主机新版本 {0}）', escapeDeviceHtml(hostDriver)) : tf('安装/更新驱动（宿主机版本 {0}）', escapeDeviceHtml(hostDriver))}" data-gpu-update="${idx}" type="button">${renderUpdateIconSvg(15)}<span class="round-icon-dot" aria-hidden="true"></span></button>`
                          : canRedeploy
                            ? `<button class="round-icon-btn" title="${t('重新部署驱动')}" aria-label="${t('重新部署驱动')}" data-gpu-update="${idx}" type="button"><span class="fi" style="font-size:15px;" aria-hidden="true">&#xE72C;</span></button>`
                            : ''
                      }
                      <button class="round-icon-btn" title="${isNpuTab ? t('移除 NPU') : t('移除 GPU')}" data-gpu-remove="${idx}" type="button"><span class="fi fi-fluent" style="font-size:15.5px;">&#xF34D;</span></button>
                    </div>
                    <button class="dev-b-chevron" type="button" data-gpu-chevron="${idx}"><span class="fi"></span></button>
                  </div>
                </div>
                <div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>
              </div>
            `;
          })
          .join('');

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${assigns.length > 0 ? renderAddGpuRowCardHtml(false, isNpuTab) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  // Event Bindings
  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });
  // Live refresh replaces the assignment objects. Keep only explicit choices in UI state.
  const manual = state.gpuManualExpansion ??= new Map();
  fitAttachedDevices(host, Array.from(host.querySelectorAll('[data-gpu-toggle]'), (head, idx) => {
    const gpu = assigns[idx];
    const key = JSON.stringify([vm.id, isNpuTab, gpu.id || gpu.instanceId || gpu.name]);
    return {
      card: head.parentElement, head, details: head.nextElementSibling,
      chevron: head.querySelector('[data-gpu-chevron]'), toggleTitle: true,
      manual: manual.get(key) ?? (isNpuTab ? false : undefined),
      remember: open => manual.set(key, open)
    };
  }));

  host.querySelector('#gpuOpenSelectBtn')?.addEventListener('click', openSelect);

  host.querySelectorAll('[data-gpu-quota]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-gpu-quota'));
      const item = assigns[idx];
      if (!item) return;
      state.gpuQuotaTargetKey = resolveGpuQuotaAdapterKey(item);
      state.gpuQuotaDraft = null;
      state.gpuQuotaDraftAdapterKey = '';
      state.gpuMode = 'quota';
      rerender();
    });
  });

  host.querySelectorAll('[data-gpu-update]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-gpu-update'));
      const item = assigns[idx];
      if (isLiveMode) {
        const targetKey = normalizeWowGpuKey(item?.instanceId);
        const hostGpu = targetKey
          ? (kindHostGpus.find((hg) => hg.instanceId && normalizeWowGpuKey(hg.instanceId) === targetKey) ||
             HOST_GPUS.find((hg) => hg.instanceId && normalizeWowGpuKey(hg.instanceId) === targetKey) ||
             null)
          : null;
        if (!hostGpu) {
          showNotice?.(
            t(isNpuTab ? '找不到对应的宿主机 NPU，无法确认可同步的驱动版本' : '找不到对应的宿主机 GPU，无法确认可同步的驱动版本'),
            'error'
          );
          return;
        }
        void startLiveGpuSession([hostGpu], 'update-drivers');
        return;
      }
      const adapterKey = item ? resolveGpuQuotaAdapterKey(item) : '';
      const existingQuota = !isNpuTab && item ? getSavedGpuQuota(state, vm.id, item) : null;
      const hasPrevQuota = Boolean(
        existingQuota &&
          (hasActiveGpuQuota(existingQuota) || existingQuota.previousQuotaDetected)
      );
      state.gpuDeployMode = 'update-drivers';
      state.gpuDeployQuotaContext = !isNpuTab && adapterKey && hasPrevQuota
        ? {
            action: 'apply',
            targetKeys: [adapterKey],
            quotasByKey: { [adapterKey]: existingQuota },
            previousDetected: true
          }
        : null;
      state.gpuDeployQuotaNotice = null;
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      state.gpuDeployPendingFinish = null;
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      state.gpuDeployFailedStepIdx = -1;
      state.gpuDeployFullFallback = null;
      state.gpuDeployFullSyncAccepted = false;
      state.gpuDeploySimIdx = 0;
      state.gpuDeployDecision = 'Running';
      state.gpuMode = 'deploy';
      rerender();
      advanceDeploySimulation();
    });
  });

  host.querySelectorAll('[data-gpu-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const idx = Number(btn.getAttribute('data-gpu-remove'));
      const removed = assigns[idx];
      const removedName = normalizeGpuDeviceTitle(removed?.name || removed?.title, isNpuTab);
      const removedMsg = isNpuTab ? tf('已移除 NPU“{0}”', removedName) : tf('已移除 GPU“{0}”', removedName);
      if (isLiveMode && removed) {
        try {
          btn.disabled = true;
          await ctx.serverAdapter.removeVmGpu(vm.id, removed);
          await ctx.refreshVm?.(vm.id);
          renderDashboardSummary();
          rerender();
          showNotice(removedMsg);
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || tf('移除{0} 失败', isNpuTab ? ' NPU' : ' GPU'), 'error');
        }
        return;
      }
      const fullIdx = allAssigns.indexOf(removed);
      if (fullIdx >= 0) allAssigns.splice(fullIdx, 1);
      renderDashboardSummary();
      rerender();
      showNotice(removedMsg);
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
